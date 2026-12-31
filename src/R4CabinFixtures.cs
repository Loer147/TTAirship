using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using UObject=UnityEngine.Object;

namespace TTAirship;

internal sealed class R4CabinFixtures
{
    internal sealed record Instance(string Name,string Mesh,float[] Position,float[] Normal,float[] Up,string Role,string Action,float[] Pick,float Scale=1f);
    sealed record BounceData(string Name,float[] Position,float Radius,float Intensity);
    sealed record LampData(string Name,string Channel,float[] Position,float Radius,float Intensity,BounceData[] Bounces);
    internal sealed record SpotData(string Name,float[] Position,float[] Direction,float Radius,float Intensity,float Outer,float Inner);
    sealed record Pack(byte[] Texture,MeshData[] Meshes,Instance[] Instances,LampData[] Lamps,SpotData[] Spots,
        Dictionary<string,int[]> HullLampFaces,Dictionary<string,float[]> LampFinishes,byte[] LitOpal,R4RoomHighlights.Window[] Windows);
    static readonly Lazy<Pack> art=new(Read);
    internal static int[] OmittedFaces(string name)=>art.Value.HullLampFaces.TryGetValue(name,out var faces)?faces:Array.Empty<int>();
    readonly Circuit[] circuits={new("驾驶舱灯"),new("大厅灯"),new("卧室灯"),new("卫生间灯"),new("走廊灯")};
    readonly R4Presentation spotDisplay=new("探照灯"),spotAir=new("探照灯雾光"),thermometerDisplay=new("舱温表"),
        illuminationDisplay=new("舱内作业照明");
    readonly Il2Cpp.MissionIlluminationArea? illumination;
    readonly Material glass,litGlass,searchlightGlass,litSearchlightGlass;
    readonly Texture2D glowingAtlas,searchlightRadiance;
    readonly byte[] litOpalBytes;
    readonly List<Light> mainLights=new();
    readonly List<Light> bounceLights=new();
    readonly List<Light> searchlights=new();
    readonly List<Renderer> searchlightLenses=new();
    readonly R4LightAtmosphere atmosphere;
    readonly R4RoomHighlights highlights;
    int appliedTone=-1;
    bool? searchlightsOn;
    readonly Transform column;
    Transform hornCap=null!,searchlightCap=null!;
    float hornTravel,searchlightTravel;
    bool finishHornPress;
    readonly R4LampDisplay? collision;
    float columnFraction=float.NaN;

    sealed class Circuit
    {
        internal readonly R4Presentation Display;
        internal Circuit(string name)=>Display=new(name);
        internal readonly List<Light> Sources=new();
        internal readonly List<Light> MainLights=new();
        internal Transform Rocker=null!;
        internal Quaternion Rest;
        internal readonly List<Renderer> Globes=new();
        internal readonly List<Renderer> Fixture=new();
        internal bool? State;
    }

    static Pack Read()
    {
        using var source=Assembly.GetExecutingAssembly().GetManifestResourceStream("TTAirship.R4CabinFixtures.bin")
            ?? throw new InvalidDataException("Missing R4 cabin fixtures");
        using var unpack=new GZipStream(source,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Pack>(unpack) ?? throw new InvalidDataException("Invalid R4 cabin fixtures");
    }

    static int Channel(string name)=>name switch {
        "cockpit"=>0,"hall"=>1,"bedroom"=>2,"bathroom"=>3,"corridor"=>4,
        _=>throw new InvalidDataException("Unknown R4 lighting circuit "+name)
    };

    // Only the hall circuit excludes the private surfaces. Past its furthest
    // lamp's range, another batch cannot change the light reaching a face.
    internal static float HallReachAft()
        =>art.Value.Lamps.Where(lamp=>lamp.Channel=="hall").Min(lamp=>Math.Min(
            lamp.Position[2]-lamp.Radius,
            lamp.Bounces.Select(bounce=>bounce.Position[2]-bounce.Radius).DefaultIfEmpty(float.PositiveInfinity).Min()));

    // Remove the cockpit lamp moved into the fixtures and two obsolete wall
    // lamps. Other parts sharing those original materials remain in the hull.
    internal static MeshData? WithoutCockpitLamp(MeshData source)
    {
        if(!art.Value.HullLampFaces.TryGetValue(source.Name,out var faces))return source;
        var original=source.Triangles;
        if(original.Length==faces.Length*3)return null;
        var kept=new int[original.Length-faces.Length*3];
        int begin=0,write=0;
        foreach(int face in faces){
            int length=face*3-begin;
            Array.Copy(original,begin,kept,write,length);
            write+=length;
            begin=face*3+3;
        }
        Array.Copy(original,begin,kept,write,original.Length-begin);
        return new MeshData{Name=source.Name,Node=source.Node,Material=source.Material,Vertices=source.Vertices,
            Normals=source.Normals,UV=source.UV,Triangles=kept};
    }

    internal R4CabinFixtures(Transform root,Action<UObject> own,Action<Collider,string> register,
        Func<MeshData,Mesh> geometry,Func<string,Material> originalMaterial,R4LampDisplay.Finishes warningFinishes,
        R4Refinished artKit,MeshData glazing,List<(Mesh Geometry,Texture Paint)> windowSurfaces,bool furnished=false)
    {
        var pack=art.Value;
        var atlas=new Texture2D(1024,1024,TextureFormat.DXT1,true,false){name="R4 cabin enamel and markings",
            wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Trilinear,anisoLevel=4};
        own(atlas);
        atlas.LoadRawTextureData(new Il2CppStructArray<byte>(pack.Texture));
        atlas.Apply(false,true);
        var shader=Shader.Find("Standard");
        Material Material(string name,Color tint,float gloss){
            var value=new Material(shader){name=name,color=tint};
            own(value);
            value.SetFloat("_Glossiness",gloss);
            return value;
        }
        var finish=Material("R4 painted equipment",Color.white,.36f);
        finish.mainTexture=atlas;
        artKit.Labels.Bind("fixtures",finish,atlas);
        finish.SetFloat("_Metallic",.18f);
        // TLD's shipped "Standard" only exposes _Color and _MainTex. Its
        // compiled deferred program has no Unity Standard emission variant.
        litOpalBytes=pack.LitOpal;
        glowingAtlas=new Texture2D(128,256,TextureFormat.RGBAHalf,false,true){name="R4 illuminated opal atlas",hideFlags=HideFlags.DontUnloadUnusedAsset,
            wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Bilinear};
        own(glowingAtlas);
        glowingAtlas.LoadRawTextureData(new Il2CppStructArray<byte>(litOpalBytes));
        glowingAtlas.Apply(false,false);
        litGlass=new Material(Shader.Find("Unlit/Texture")){name="R4 opal · on",mainTexture=glowingAtlas,hideFlags=HideFlags.DontUnloadUnusedAsset};
        own(litGlass);
        searchlightGlass=artKit.Surface;
        searchlightGlass.hideFlags|=HideFlags.DontUnloadUnusedAsset;
        // The new lens has its own authored UVs. An unlit HDR swatch supplies
        // the powered state without mapping the old ceiling-glass atlas.
        searchlightRadiance=new Texture2D(1,1,TextureFormat.RGBAHalf,false,true){hideFlags=HideFlags.DontUnloadUnusedAsset};
        own(searchlightRadiance);
        var texel=new float[]{2.85f,2.20f,1.43f,1f}
            .SelectMany(value=>BitConverter.GetBytes(BitConverter.HalfToUInt16Bits((Half)value))).ToArray();
        searchlightRadiance.LoadRawTextureData(new Il2CppStructArray<byte>(texel));
        searchlightRadiance.Apply(false,false);
        litSearchlightGlass=new Material(Shader.Find("Unlit/Texture")){
            name="R4 searchlight · on",mainTexture=searchlightRadiance,hideFlags=HideFlags.DontUnloadUnusedAsset};
        own(litSearchlightGlass);
        var specular=R4EquipmentShader.Specular;
        var housingShader=specular!=null ? specular : Shader.Find("Legacy Shaders/VertexLit");
        Material Housing(string key){
            var source=originalMaterial(key);
            var material=new Material(housingShader){name=key+" · cabin lamp",color=source.color,mainTexture=source.mainTexture};
            own(material);
            var physical=pack.LampFinishes[key];
            float reflectivity=Mathf.Lerp(.055f,.70f,physical[0]),gloss=1f-physical[1];
            var highlight=key.EndsWith("暗黄铜轴衬",StringComparison.Ordinal)
                ? new Color(reflectivity,.74f*reflectivity,.38f*reflectivity,gloss)
                : new Color(reflectivity,reflectivity,reflectivity,gloss);
            if(specular!=null){
                var finishMap=new Texture2D(1,1,TextureFormat.RGBA32,false,true);
                own(finishMap);finishMap.SetPixel(0,0,highlight);finishMap.Apply(false,true);
                material.SetTexture("_SpecGlossMap",finishMap);
                material.SetFloat("_GlossMapScale",1);
                material.SetFloat("_NormalMapStrength",0);
            }else{
                material.SetColor("_SpecColor",highlight);
                material.SetColor("_Emission",Color.black);
                material.SetFloat("_Shininess",gloss);
            }
            return material;
        }
        var warning=Material("R4 collision warning lens",Color.white,.45f);
        var meshes=pack.Meshes.Where(m=>!artKit.Has(m.Name)).ToDictionary(m=>m.Name,m=>{
            var mesh=geometry(m);
            mesh.UploadMeshData(true);
            return mesh;
        });
        var lampMaterials=pack.Meshes.Where(m=>m.Name.StartsWith("ceiling lamp / ",StringComparison.Ordinal) ||
            m.Name.StartsWith("corridor wall lamp / ",StringComparison.Ordinal))
            .ToDictionary(m=>m.Name,m=>Housing(m.Material));
        glass=lampMaterials["ceiling lamp / HW07P / 暖象牙乳玻璃"];
        glass.hideFlags|=HideFlags.DontUnloadUnusedAsset;
        Transform Child(string name,Vector3 position){
            var part=new GameObject("R4 "+name);
            part.transform.SetParent(root,false);
            part.transform.localPosition=position;
            return part.transform;
        }
        Renderer? lens=null;
        Transform? fluid=null;
        // The fixture pack owns switch and corridor-lamp installation positions.
        // The refinished kit supplies their surfaces and the fitted deck hardware.
        static bool RoomMount(Instance item)=>item.Action.StartsWith("light.",StringComparison.Ordinal) ||
            item.Role.StartsWith("switch.",StringComparison.Ordinal) || item.Role is "shade.corridor" or "globe.corridor";
        foreach(var part in artKit.Instances.Where(item=>!RoomMount(item)).Concat(pack.Instances.Where(RoomMount))){
            var t=Child(part.Name,AirshipAsset.V(part.Position));
            t.localRotation=Quaternion.LookRotation(AirshipAsset.V(part.Up),AirshipAsset.V(part.Normal));
            if(furnished && R14Interior.Art.Value.Switch.TryGetValue(part.Name,out var mount)){
                t.localPosition=AirshipAsset.V(mount.Position);
                t.localRotation=Quaternion.LookRotation(AirshipAsset.V(mount.Up),AirshipAsset.V(mount.Normal));
            }
            if(part.Scale!=1f)t.localScale=Vector3.one*part.Scale;
            bool refinished=artKit.Has(part.Mesh);
            t.gameObject.AddComponent<MeshFilter>().sharedMesh=refinished?artKit.Mesh(part.Mesh):meshes[part.Mesh];
            var renderer=t.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial=refinished?artKit.Surface:finish;
            if(part.Action is "controls.horn" or "controls.searchlight"){
                var cap=artKit.Add(t,part.Name+" cap",part.Mesh+" cap").transform;
                if(part.Action=="controls.horn")hornCap=cap;else searchlightCap=cap;
            }
            var print=artKit.Print(part.Mesh);
            if(print!=null){
                var label=new GameObject("R4 printed plate").transform;
                label.SetParent(t,false);
                var decal=geometry(print);
                decal.UploadMeshData(true);
                label.gameObject.AddComponent<MeshFilter>().sharedMesh=decal;
                var drawing=label.gameObject.AddComponent<MeshRenderer>();
                drawing.sharedMaterial=finish;
                drawing.shadowCastingMode=ShadowCastingMode.Off;
            }
            R4RoomLighting.MarkFixture(t,part.Role);
            if(part.Action.Length>0){
                var pick=t.gameObject.AddComponent<BoxCollider>();
                pick.isTrigger=true;
                pick.size=AirshipAsset.V(part.Pick);
                pick.center=new Vector3(0,pick.size.y*.5f,0);
                register(pick,part.Action);
            }
            if(part.Role=="collision"){
                if(!refinished)renderer.sharedMaterial=warning;
                lens=renderer;
            }else if(part.Role=="searchlight.lens"){
                renderer.sharedMaterial=searchlightGlass;
                searchlightLenses.Add(renderer);
            }else if(part.Role=="temperature"){
                fluid=t;
            }else if(part.Role.StartsWith("switch.",StringComparison.Ordinal)){
                var c=circuits[Channel(part.Role.Substring(7))];
                c.Rocker=t;c.Rest=t.localRotation;
            }else if(lampMaterials.TryGetValue(part.Mesh,out var surface)){
                var c=circuits[Channel(part.Role.Substring(6))];
                renderer.sharedMaterial=surface;
                c.Fixture.Add(renderer);
                if(part.Role.StartsWith("globe.",StringComparison.Ordinal))c.Globes.Add(renderer);
            }
        }
        column=fluid??throw new InvalidDataException("R4 thermometer column missing");
        if(lens!=null)collision=new R4LampDisplay(lens,"warning.collision",warningFinishes,
            useTexturedGrey:artKit.Has("collision annunciator lens"));
        else MelonLoader.MelonLogger.Warning("Airship collision warning lens is missing.");
        Light AddLight(List<Light> sources,string name,Vector3 point,float radius,float intensity,Color color,
            Vector3 direction=default,float outer=0,float inner=0,bool castsShadows=true,bool publicRoom=false){
            var mounting=Child(name,point);
            var light=mounting.gameObject.AddComponent<Light>();
            light.enabled=false;
            light.type=outer>0 ? LightType.Spot : LightType.Point;
            if(outer>0){
                mounting.localRotation=Quaternion.LookRotation(direction,Mathf.Abs(direction.y)>.98f?Vector3.forward:Vector3.up);
                light.spotAngle=outer;
                light.innerSpotAngle=inner;
            }
            light.color=color;
            light.range=radius;
            light.intensity=intensity;
            light.renderMode=LightRenderMode.ForcePixel;
            light.shadows=castsShadows?LightShadows.Soft:LightShadows.None;
            if(outer==0 && castsShadows){
                // Grazing point-light shadows on the cabin walls need enough
                // cubemap depth precision to avoid rows of false self-shadow.
                light.shadowNearPlane=.20f;
                light.shadowBias=.10f;
                light.shadowNormalBias=.40f;
                light.shadowResolution=LightShadowResolution.High;
            }else{
                light.shadowNearPlane=.06f;
                light.shadowBias=.025f;
                light.shadowNormalBias=.10f;
            }
            if(publicRoom && R4RoomLighting.CanPartition)light.cullingMask&=~(1<<R4RoomLighting.Layer);
            sources.Add(light);
            return light;
        }
        var warmWhite=new Color(1f,.82f,.62f);
        foreach(var item in pack.Lamps){
            var c=circuits[Channel(item.Channel)];
            var position=AirshipAsset.V(item.Position);
            bool privateRoom=item.Channel is "bedroom" or "bathroom";
            if(privateRoom){
                // The diffuse glass lights the top of the walls as well as
                // the floor. A smaller shadow contribution gives furnishings
                // contact without stamping the cone of a downlight on the wall.
                mainLights.Add(AddLight(c.Sources,item.Name+" opal light",position,2.05f,item.Intensity*.23f,
                    warmWhite,castsShadows:false));
                var roomLight=AddLight(c.Sources,item.Name+" room light",position,item.Radius,item.Intensity*.86f,warmWhite);
                mainLights.Add(roomLight);
                c.MainLights.Add(roomLight);
            }else{
                var mainLight=AddLight(c.Sources,item.Name,position,item.Radius,item.Intensity,warmWhite,publicRoom:item.Channel=="hall");
                mainLights.Add(mainLight);
                c.MainLights.Add(mainLight);
            }
            foreach(var bounce in item.Bounces){
                bounceLights.Add(AddLight(c.Sources,item.Channel+" reflected light "+bounce.Name,AirshipAsset.V(bounce.Position),
                    bounce.Radius,bounce.Intensity,new Color(1f,.77f,.54f),castsShadows:false,publicRoom:item.Channel=="hall"));
            }
        }
        // Ground illumination for every room goes through its actual aperture.
        // The lamps still shade the cockpit, fixtures and furnishings normally.
        int ground=LayerMask.GetMask(new Il2CppStringArray(new[]{"Ground","GroundNoNavmesh"}));
        foreach(var circuit in circuits)
            foreach(var lamp in circuit.Sources)lamp.cullingMask&=~ground;
        foreach(var spot in artKit.Spots)
            AddLight(searchlights,spot.Name+" searchlight",AirshipAsset.V(spot.Position),spot.Radius,spot.Intensity,
                new Color(1f,.87f,.70f),AirshipAsset.V(spot.Direction),spot.Outer,spot.Inner);
        atmosphere=new R4LightAtmosphere(searchlights,own);
        highlights=new R4RoomHighlights(root,glazing,pack.Windows,Channel,own,windowSurfaces);
        var illuminationRoot=Child("cabin illumination",Vector3.zero);
        illumination=illuminationRoot.gameObject.AddComponent<Il2Cpp.MissionIlluminationArea>();
        if(illumination!=null)illumination.m_Radius=0f;
        ApplyTone(AirshipOptions.LightTone);
        Update(false,false,false,false,false,false,float.NaN,0);
    }

    internal void MoveButtons(bool horn,bool searchlight,float dt)
    {
        static void Move(Transform cap,bool held,float step,ref float travel,ref bool finishPress){
            if(held && travel==0)finishPress=true;
            float next=Mathf.MoveTowards(travel,held||finishPress?1:0,step);
            if(next>=1)finishPress=false;
            if(next!=travel)cap.localPosition=Vector3.down*(next*.008f);
            travel=next;
        }
        Move(hornCap,horn,dt*18f,ref hornTravel,ref finishHornPress);
        float next=Mathf.MoveTowards(searchlightTravel,searchlight?1f:0f,dt*18f);
        if(next!=searchlightTravel)searchlightCap.localPosition=Vector3.down*(next*.008f);
        searchlightTravel=next;
    }

    static bool CircuitReachesRoom(int index,string? roomDoor,bool bedroomDoorOpen,bool bathroomDoorOpen) => roomDoor switch {
        "bedroom.door" => index==2 || (bedroomDoorOpen && index is 1 or 4),
        "bathroom.door" => index==3 || (bathroomDoorOpen && index==4),
        _ => index is 0 or 1 or 4 || (bedroomDoorOpen && index==2) || (bathroomDoorOpen && index==3)
    };

    internal void UpdateIllumination(Transform? hullRoot,Vector3? playerWorldFeet,bool aboard,
        bool bedroomDoorOpen,bool bathroomDoorOpen,bool furnished)
    {
        if(!illuminationDisplay.Ready)return;
        try{
            if(illumination==null)return;
            if(!aboard || playerWorldFeet==null || hullRoot==null){
                illumination.m_Radius=0f;
                return;
            }
            var localFeet=hullRoot.InverseTransformPoint(playerWorldFeet.Value);
            if(!float.IsFinite(localFeet.sqrMagnitude)){
                illumination.m_Radius=0f;
                return;
            }
            var localChest=localFeet+Vector3.up;
            bool inCabin=R4CabinShape.Contains(localFeet) ||
                (localFeet.y>=R4CabinShape.FloorAt(localFeet)-.25f && R4CabinShape.Contains(localChest));
            if(!inCabin){
                illumination.m_Radius=0f;
                return;
            }
            var roomDoor=R4MachineMix.RoomDoorAt(localFeet.x,localFeet.z,furnished);
            bool lit=false;
            for(int i=0;i<circuits.Length && !lit;i++){
                if(!CircuitReachesRoom(i,roomDoor,bedroomDoorOpen,bathroomDoorOpen))continue;
                var c=circuits[i];
                if(c.State!=true)continue;
                foreach(var light in c.MainLights){
                    if(light==null || !light.enabled)continue;
                    float reach=light.range*.75f;
                    if((localChest-light.transform.localPosition).sqrMagnitude<=reach*reach){
                        lit=true;
                        break;
                    }
                }
            }
            if(lit){
                illumination.transform.localPosition=localChest;
                illumination.m_Radius=1.5f;
            }else{
                illumination.m_Radius=0f;
            }
        }catch(Exception error){
            try{if(illumination!=null)illumination.m_Radius=0f;}catch{}
            illuminationDisplay.Failed(error);
        }
    }

    internal void ClearIllumination()
    {
        try{if(illumination!=null)illumination.m_Radius=0f;}
        catch(Exception error){illuminationDisplay.Failed(error);}
    }

    internal void ReleaseWindowGlow()
    {
        ClearIllumination();
        try{highlights.Dispose();}
        catch(Exception error){MelonLoader.MelonLogger.Warning("清理飞艇夜窗绘制时发生错误。\n"+error);}
    }
    internal static IEnumerable<(int Circuit,Vector3 Position)> EntranceLights()
    {
        foreach(var lamp in art.Value.Lamps)
            foreach(var bounce in lamp.Bounces)
                if(bounce.Name is "helm return" or "boiler workface")
                    yield return (1<<Channel(lamp.Channel),AirshipAsset.V(bounce.Position));
    }

    internal void DrawWindowGround(Camera view,AirshipAsset ship)=>highlights.PrepareGround(view,ship);
    internal bool DrawWindowGlow(Il2Cpp.CameraGlobalRT rig,RenderTexture target)=>highlights.Prepare(rig,target);
    internal void FinishWindowGlow(Il2Cpp.CameraGlobalRT rig,RenderTexture? scene)=>highlights.Finish(rig,scene);

    internal void UpdateAtmosphere(Camera? view,float daylight,float weather,Func<Collider?,bool> outside)
    {
        if(searchlightsOn==true && spotAir.Ready)try{atmosphere.Update(view,daylight,weather,outside);}
        catch(Exception error){spotAir.Failed(error);}
        highlights.Update(daylight);
    }

    void SetLight(int index,bool on)
    {
        var c=circuits[index];
        if(c.State==on || !c.Display.Ready)return;
        c.State=null;
        try{
            highlights.SetPower(index,on);
            foreach(var light in c.Sources)light.enabled=on;
            foreach(var globe in c.Globes)globe.sharedMaterial=on ? litGlass : glass;
            // The light is inside the diffuser. Let light leave its own fitting,
            // while ceilings, doors, bulkheads and furnishings still cast shadows.
            foreach(var surface in c.Fixture)
                surface.shadowCastingMode=on ? ShadowCastingMode.Off : ShadowCastingMode.On;
            c.Rocker.localRotation=c.Rest*Quaternion.AngleAxis(on ? -15f : 15f,Vector3.right);
            c.State=on;
        }catch(Exception error){c.Display.Failed(error);}
    }

    void SetSearchlights(bool on)
    {
        if(searchlightsOn==on)return;
        if(searchlightsOn==null){
            searchlightTravel=on?1f:0f;
            searchlightCap.localPosition=Vector3.down*(searchlightTravel*.008f);
        }
        searchlightsOn=null;
        foreach(var light in searchlights)light.enabled=on;
        foreach(var lens in searchlightLenses)lens.sharedMaterial=on ? litSearchlightGlass : searchlightGlass;
        if(!on)atmosphere.Clear();
        searchlightsOn=on;
    }

    internal void ApplyTone(int tone)
    {
        tone=Math.Clamp(tone,0,2);
        if(tone==appliedTone)return;
        appliedTone=tone;
        Color main=tone switch { 0=>new(1f,.72f,.44f), 2=>new(.88f,.94f,1f), _=>new(1f,.82f,.62f) };
        Color bounce=tone switch { 0=>new(1f,.66f,.36f), 2=>new(.84f,.91f,1f), _=>new(1f,.77f,.54f) };
        Color spot=tone switch { 0=>new(1f,.78f,.52f), 2=>new(.88f,.95f,1f), _=>new(1f,.87f,.70f) };
        foreach(var light in mainLights)light.color=main;
        foreach(var light in bounceLights)light.color=bounce;
        foreach(var light in searchlights)light.color=spot;
        atmosphere.SetTone(tone);
        highlights.SetTone(tone);
        var spotTexel=(tone switch {
            0=>new[]{3.00f,2.00f,1.05f,1f}, 2=>new[]{2.25f,2.48f,2.75f,1f}, _=>new[]{2.85f,2.20f,1.43f,1f}
        }).SelectMany(value=>BitConverter.GetBytes(BitConverter.HalfToUInt16Bits((Half)value))).ToArray();
        searchlightRadiance.LoadRawTextureData(new Il2CppStructArray<byte>(spotTexel));
        searchlightRadiance.Apply(false,false);
        if(tone==1){
            glowingAtlas.LoadRawTextureData(new Il2CppStructArray<byte>(litOpalBytes));
        }else{
            var dst=new byte[litOpalBytes.Length];
            (float sr,float sg,float sb)=tone==0?(1.06f,.86f,.64f):(.76f,1.12f,2.15f);
            for(int o=0;o<litOpalBytes.Length;o+=8){
                float r=(float)BitConverter.UInt16BitsToHalf((ushort)(litOpalBytes[o]|(litOpalBytes[o+1]<<8)))*sr;
                float g=(float)BitConverter.UInt16BitsToHalf((ushort)(litOpalBytes[o+2]|(litOpalBytes[o+3]<<8)))*sg;
                float b=(float)BitConverter.UInt16BitsToHalf((ushort)(litOpalBytes[o+4]|(litOpalBytes[o+5]<<8)))*sb;
                ushort ur=BitConverter.HalfToUInt16Bits((Half)r),ug=BitConverter.HalfToUInt16Bits((Half)g),ub=BitConverter.HalfToUInt16Bits((Half)b);
                dst[o]=(byte)ur;dst[o+1]=(byte)(ur>>8);dst[o+2]=(byte)ug;dst[o+3]=(byte)(ug>>8);
                dst[o+4]=(byte)ub;dst[o+5]=(byte)(ub>>8);dst[o+6]=litOpalBytes[o+6];dst[o+7]=litOpalBytes[o+7];
            }
            glowingAtlas.LoadRawTextureData(new Il2CppStructArray<byte>(dst));
        }
        glowingAtlas.Apply(false,false);
    }

    internal void Update(bool cockpitLight,bool hallLight,bool bedroomLight,bool bathroomLight,bool corridorLight,bool searchlights,
        float cabinCelsius,float collisionWarning)
    {
        ApplyTone(AirshipOptions.LightTone);
        SetLight(0,cockpitLight);
        SetLight(1,hallLight);
        SetLight(2,bedroomLight);
        SetLight(3,bathroomLight);
        SetLight(4,corridorLight);
        if(spotDisplay.Ready)try{SetSearchlights(searchlights);}catch(Exception error){spotDisplay.Failed(error);}
        float level=float.IsFinite(cabinCelsius) ? Mathf.Clamp01((cabinCelsius+80f)/140f) : 0;
        if(level!=columnFraction && thermometerDisplay.Ready)try{
            column.localScale=new Vector3(1,1,level);
            columnFraction=level;
        }catch(Exception error){thermometerDisplay.Failed(error);}
        collision?.Update(collisionWarning,Time.time);
    }
}
