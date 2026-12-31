using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Rendering;
using UObject = UnityEngine.Object;

namespace TTAirship;

internal class MeshData
{
    public string Name { get; set; } = "";
    public string Material { get; set; } = "";
    public string Node { get; set; } = "";
    public float[] Vertices { get; set; } = Array.Empty<float>();
    public float[] Normals { get; set; } = Array.Empty<float>();
    public float[] UV { get; set; } = Array.Empty<float>();
    public int[] Triangles { get; set; } = Array.Empty<int>();
    public string MorphInput { get; set; } = "";
    public float MorphWeight { get; set; }
    public float[] MorphDelta { get; set; } = Array.Empty<float>();
    public bool PrivateLighting { get; set; }
}
internal sealed class ColliderData : MeshData
{
    public string Group { get; set; } = "";
    public string Role { get; set; } = "";
    public string Shape { get; set; } = "";
    public bool BlocksPlayer { get; set; }
    public bool BlocksFlight { get; set; }
    public bool IsTrigger { get; set; }
    public string Input { get; set; } = "";
    public float[][][] Boxes { get; set; } = Array.Empty<float[][]>();
}
internal sealed class NodeData
{
    public string Name { get; set; } = "";
    public string Parent { get; set; } = "";
    public bool IndependentVisual { get; set; } = true;
    public bool RigDriven { get; set; }
    public float RigScale { get; set; } = 1f;
    public float[] Pivot { get; set; } = Array.Empty<float>();
    public float[] DoorPush { get; set; } = Array.Empty<float>();
    public float[] DoorSlide { get; set; } = Array.Empty<float>();
}
internal sealed class BoxData
{
    public string Node { get; set; } = "";
    public float[] Center { get; set; } = Array.Empty<float>();
    public float[] Size { get; set; } = Array.Empty<float>();
}
internal sealed class MotionData
{
    public string Node { get; set; } = "";
    public string Input { get; set; } = "";
    public float[] Times { get; set; } = Array.Empty<float>();
    public float[][] Keys { get; set; } = Array.Empty<float[]>();
}
internal sealed class AssetData
{
    public int Version { get; set; }
    public string Model { get; set; } = "";
    public string SourceSHA256 { get; set; } = "";
    public MeshData[] Meshes { get; set; } = Array.Empty<MeshData>();
    public ColliderData[] Colliders { get; set; } = Array.Empty<ColliderData>();
    public NodeData[] Nodes { get; set; } = Array.Empty<NodeData>();
    public BoxData[] Blockers { get; set; } = Array.Empty<BoxData>();
    public MotionData[] ExtraMotions { get; set; } = Array.Empty<MotionData>();
    public float[][] Bounds { get; set; } = Array.Empty<float[]>();
    public float[][] DoorBounds { get; set; } = Array.Empty<float[]>();
    public float[] SeatEye { get; set; } = Array.Empty<float>();
    public float[] SeatFeet { get; set; } = Array.Empty<float>();
    public float[] StandFeet { get; set; } = Array.Empty<float>();
    public float[] EntryFeet { get; set; } = Array.Empty<float>();
}

internal sealed partial class AirshipAsset : IDisposable
{
    internal readonly GameObject Root;
    internal readonly AirshipSound Sound=new();
    R4TailWind? tailWind;
    readonly R4Presentation wakeCreation=new("尾翼风迹初始化");
    R4ChimneySteam? chimneySteam;
    readonly R4Presentation chimneyCreation=new("烟囱蒸汽初始化");
    internal R4TailWind? TailWind
    {
        get
        {
            if(tailWind==null && wakeCreation.Ready)
                try{tailWind=new R4TailWind(this);}
                catch(Exception error){wakeCreation.Failed(error);}
            return tailWind;
        }
    }
    internal R4ChimneySteam? ChimneySteam
    {
        get
        {
            if(chimneySteam==null && chimneyCreation.Ready)
                try{chimneySteam=new R4ChimneySteam(Root.transform,Own);}
                catch(Exception error){chimneyCreation.Failed(error);}
            return chimneySteam;
        }
    }
    internal readonly AssetData Data;
    internal readonly HashSet<int> DoorHits = new(), ChairHits = new();
    readonly HashSet<int> collisionIds = new();
    readonly HashSet<int> hatchSurround = new();
    internal Transform HatchFrame => nodes["登艇梯匣 / 下翻盖横轴"];
    internal bool IsHatchSurround(Collider c) => hatchSurround.Contains(c.GetInstanceID());
    readonly Dictionary<int,string> actions = new();
    readonly HashSet<int> selectionPassThrough = new();
    readonly Dictionary<int,Collider> assistedGrips=new();
    readonly HashSet<int> boardingFloors=new();
    internal bool IsBoardingPlatform(Collider c)=>boardingFloors.Contains(c.GetInstanceID());
    internal static readonly Vector3 WaterPort=new(-.8833f,2.705f,12.8292f);
    readonly List<UObject> resources = new();
    void Own(UObject resource)
    {
        if(resource==null)return;
        resource.hideFlags|=HideFlags.DontUnloadUnusedAsset;
        resources.Add(resource);
    }
    readonly Dictionary<string,Transform> nodes = new(StringComparer.Ordinal);
    readonly List<(Transform Node, Vector3 Closed, Vector3 Push, Vector3 Slide)> doorNodes = new();
    readonly Dictionary<string,BoxCollider> openRoomPicks=new(StringComparer.Ordinal);
    readonly BoxCollider doorwayHit;
    readonly R4Materials materials;
    readonly R4FlightShape flight;
    readonly R4RigDriver rig;
    readonly R4CockpitHardware hardware;
    readonly R4EngineBelt engineBelt;
    internal readonly R4CabinFixtures Fixtures;
    internal readonly R4Navigation Navigation;
    readonly GameObject navBlockerRoot,boardingNavBlocker;
    bool? navBlockersActive,boardingBlockerActive;
    internal string? HitAction(Collider c)
    {
        if(!actions.TryGetValue(c.GetInstanceID(),out var action))return null;
        // In the stowed assembly the folded rungs and grip triggers can be
        // the first hit through the cover edge. All operate the same hatch.
        return action=="boarding.ladder" && rig.Value("boarding.ladder")<.001f?"boarding.toggle":action;
    }
    internal bool SkipForPicking(Collider c) => selectionPassThrough.Contains(c.GetInstanceID());
    internal Collider? AssistedGrip(Collider c)=>assistedGrips.TryGetValue(c.GetInstanceID(),out var grip)?grip:null;
    internal bool TryNode(string name,out Transform transform) => nodes.TryGetValue(name,out transform!);
    internal Vector3 SeatOffset => rig.SeatOffset;
    internal float RoomDoorPosition(string input) => rig.Value(input);
    internal bool TryValveWheel(string id,out Vector3 worldCenter,out Vector3 worldOpeningAxis) =>
        hardware.TryValveWheel(id,out worldCenter,out worldOpeningAxis);
    internal void SetRig(string input,float value){
        if(input=="controls.link"){hardware.SetLinked(value>.5f);return;}
        if(openRoomPicks.TryGetValue(input,out var pick) && (rig.Value(input)>.96f)!=(value>.96f))
            pick.enabled=value>.96f;
        rig.Set(input,value);
        if(input=="engine.crank")engineBelt.SetCrankDegrees(value);
    }
    internal void UpdateRig(){if(rig.Update())flight.Invalidate();}
    internal float AdvanceLadder(float start,float target,Func<Vector3,Vector3,Quaternion,bool> clearBox)
    {
        if(target<=start)return target;
        // On contact halve the step, so the last accepted pose is clear while
        // a small obstacle does not prematurely stop the outer door mechanism.
        float position=start;
        float step=1f/65;
        while(position!=target){
            var next=Mathf.MoveTowards(position,target,step);
            flight.RecordLadderPose();
            rig.PoseLadder(next);
            if(flight.ClearLadderSweep(clearBox)){position=next;continue;}
            rig.PoseLadder(position);
            if(step<=1f/520)break;
            step*=.5f;
        }
        if(position!=start){flight.Invalidate();Physics.SyncTransforms();}
        return position;
    }
    internal float GetRigValue(string input) => rig.Value(input);
    internal const int ObstacleMask = R4FlightLayers.ObstacleMask;
    internal bool Owns(Collider collider) => collisionIds.Contains(collider.GetInstanceID());
    internal BoxData[] SpawnBounds => flight.SpawnBounds;
    internal Bounds FlightBounds => flight.Bounds;
    internal float MaxRadius => flight.MaxRadius;
    static AssetData? cached,cachedInterior;
    internal readonly bool Furnished;
    internal readonly Dictionary<(int Layout,string Instance),GameObject?> PreparedFurniture=new();
    internal Collider HullSupport {get;private set;}=null!;
    internal Collider? CockpitFloor {get;private set;}
    const float DoorPushPhase = 7f / 23f;
    float doorPosition, doorTarget;
    internal float DoorOpenFraction => doorPosition;
    internal float DoorSlideFraction => Mathf.Clamp01((doorPosition-DoorPushPhase)/(1-DoorPushPhase));
    internal float PlatformOuterX => Root.transform.InverseTransformPoint(nodes["COL_MOV_PlatformDeck"].position).x;
    internal bool ClosingDoor=>doorPosition>0 && doorTarget==0;

    internal static Vector3 V(float[] a) => new(a[0], a[1], a[2]);
    internal static float[] A(Vector3 v) => new[]{v.x,v.y,v.z};
    internal static Vector3 Offset(float[]? a) => a is {Length:3} ? V(a) : Vector3.zero;
    internal static AssetData PeekData(bool furnished)=>Read(furnished);
    static AssetData Read(bool furnished)
    {
        if((furnished?cachedInterior:cached) is {} ready)return ready;
        using var input = Assembly.GetExecutingAssembly().GetManifestResourceStream("TTAirship.R4Geometry.json.gz")
            ?? throw new InvalidDataException("Missing R4 geometry");
        using var gzip = new GZipStream(input,CompressionMode.Decompress);
        var data = JsonSerializer.Deserialize<AssetData>(gzip);
        if(data==null || data.Version!=2 || data.Model!="R4") throw new InvalidDataException("Invalid R4 geometry version");
        if(furnished){R14Interior.PrepareHull(data);return cachedInterior=data;}
        return cached=data;
    }

    internal AirshipAsset(bool furnished=false)
    {
        Furnished=furnished;
        Data = Read(furnished);
        Root = new GameObject("TTAirship_R4");
        Root.SetActive(false);
        try {
            var definitions = Data.Nodes.ToDictionary(n=>n.Name,StringComparer.Ordinal);
            nodes.Add("",Root.transform);
            foreach(var node in Data.Nodes) nodes.Add(node.Name,new GameObject(node.Name).transform);
            foreach(var node in Data.Nodes){
                var transform = nodes[node.Name];
                var rest = V(node.Pivot) - (string.IsNullOrEmpty(node.Parent) ? Vector3.zero : V(definitions[node.Parent].Pivot));
                transform.SetParent(nodes[node.Parent ?? ""],false);
                transform.localPosition = rest;
                var push = Offset(node.DoorPush);
                var slide = Offset(node.DoorSlide);
                if(push.sqrMagnitude+slide.sqrMagnitude>1e-12f) doorNodes.Add((transform,rest,push,slide));
            }
            materials = new R4Materials(Own);
            InitRoomPlaques(materials,Own);
            var artKit=new R4Refinished(Own,part=>Geometry(part,true),materials.Labels);
            var warningFinishes=new R4LampDisplay.Finishes(Own);
            rig = new R4RigDriver(Data,definitions,nodes,warningFinishes);
            var visuals = R4VisualBatches.Build(Data.Meshes,definitions,materials,furnished);
            var windowSurfaces=new List<(Mesh Geometry,Texture Paint)>();
            foreach(var mesh in visuals){
                var go = Child(mesh.Name,nodes[mesh.Node]);
                if(mesh.Material==R4CabinWindows.MaterialName)go.layer=R4CabinWindows.LightingLayer;
                else if(mesh.PrivateLighting)go.layer=R4RoomLighting.Layer;
                var geometry = Geometry(mesh,true);
                Renderer renderer;
                if(mesh.MorphInput.Length>0){
                    var skin=go.AddComponent<SkinnedMeshRenderer>();
                    skin.sharedMesh=geometry;
                    skin.rootBone=go.transform;
                    skin.bones=new Il2CppReferenceArray<Transform>(new[]{go.transform});
                    skin.localBounds=geometry.bounds;
                    renderer=skin;
                }else{
                    go.AddComponent<MeshFilter>().sharedMesh=geometry;
                    renderer=go.AddComponent<MeshRenderer>();
                }
                renderer.sharedMaterial = materials.Get(mesh.Material);
                if(mesh.Node.Length==0 && (mesh.Material.StartsWith("外蒙皮 /",StringComparison.Ordinal) ||
                    mesh.Material.StartsWith("FT 主壳窗边 /",StringComparison.Ordinal))){
                    windowSurfaces.Add((geometry,renderer.sharedMaterial.mainTexture??Texture2D.whiteTexture));
                }
                bool transparent = materials.IsTransparent(mesh.Material);
                renderer.receiveShadows = !transparent;
                renderer.shadowCastingMode = transparent ? ShadowCastingMode.Off : ShadowCastingMode.On;
                materials.BindGlass(renderer,mesh.Material);
                rig.BindVisual(mesh,renderer);
                geometry.UploadMeshData(true);
            }
            foreach(var collider in Data.Colliders) CreateCollider(collider);
            if(furnished)R14Interior.FitStructure(Root.transform,nodes[Data.ExtraMotions.Single(m=>m.Input=="bathroom.door").Node],
                collider=>collisionIds.Add(collider.GetInstanceID()),materials);
            hardware=new R4CockpitHardware(nodes,Own,part=>Geometry(part,true),(collider,input)=>{
                RegisterDevice(collider,input);
                if(input=="controls.link")nodes[input]=collider.transform;
            },RegisterGripAssist,artKit);
            engineBelt=new R4EngineBelt(Root.transform,Own,part=>Geometry(part,true));
            Fixtures=new R4CabinFixtures(Root.transform,Own,(collider,input)=>{
                RegisterDevice(collider,input);
                if(input=="controls.searchlight" || input.StartsWith("light.",StringComparison.Ordinal))
                    nodes[input]=collider.transform;
            },part=>Geometry(part,true),materials.Get,warningFinishes,artKit,
                Data.Meshes.First(mesh=>mesh.Material==R4CabinWindows.MaterialName),windowSurfaces,furnished);
            Navigation=new R4Navigation(Root.transform,Own,RegisterDevice,artKit);
            AddLadderPicks();
            AddRoomPick("bedroom.door","COL_HIT_BedroomDoor_Handle","COL_MOV_BedroomDoor");
            AddRoomPick("bathroom.door","COL_HIT_WashroomDoor_Handle","COL_MOV_WashroomDoor");
            var service=R4Markings.Install(Root.transform,nodes,Own,artKit);
            collisionIds.Add(service.GetInstanceID());
            actions.Add(service.GetInstanceID(),"boiler.repair");
            // Once the door has slid behind the cabin side, the original doorway remains clickable.
            var doorMin = V(Data.DoorBounds[0]);
            var doorMax = V(Data.DoorBounds[1]);
            doorwayHit = Child("R4_OpenedDoorway",Root.transform).AddComponent<BoxCollider>();
            // Once the leaf is open its jamb remains usable without consuming
            // the rays through the open doorway to the sill or the ladder hatch.
            doorwayHit.center = new Vector3((doorMin.x+doorMax.x)*.5f,1.35f,doorMax.z-.055f);
            doorwayHit.size = new Vector3(doorMax.x-doorMin.x,.68f,.13f);
            doorwayHit.isTrigger = true;
            doorwayHit.enabled = false;
            int doorwayId = doorwayHit.GetInstanceID();
            DoorHits.Add(doorwayId);
            actions.Add(doorwayId,"door");
            collisionIds.Add(doorwayId);
            flight = new R4FlightShape(Data,definitions,nodes);
            navBlockerRoot = Child("R4_WildlifeNavBlocker",Root.transform);
            AddNavBlocker(navBlockerRoot.transform,"CabinBody",new Vector3(0f,1.4f,1.5f),new Vector3(8.9f,6.0f,29.0f));
            AddNavBlocker(navBlockerRoot.transform,"CockpitWide",new Vector3(0f,1.4f,18.0f),new Vector3(8.6f,6.0f,5.0f));
            AddNavBlocker(navBlockerRoot.transform,"CockpitNose",new Vector3(0f,1.4f,22.8f),new Vector3(5.6f,6.0f,5.6f));
            boardingNavBlocker = AddNavBlocker(navBlockerRoot.transform,"BoardingPlatform",new Vector3(-5.25f,-0.6f,14.25f),new Vector3(2.3f,6.2f,2.4f));
            navBlockerRoot.SetActive(false);
            boardingNavBlocker.SetActive(false);
            var body = Root.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            body.interpolation = RigidbodyInterpolation.None;
            MelonLoader.MelonLogger.Msg($"R4 airship: {Data.Meshes.Length} material sections / {visuals.Count} renderers, {Data.Colliders.Length} authored collision objects, {Data.Blockers.Length} flight surface cells.");
        } catch { Dispose(); throw; }
    }

    static GameObject AddNavBlocker(Transform parent,string name,Vector3 center,Vector3 size)
    {
        var go = Child(name,parent);
        var obstacle = go.AddComponent<NavMeshObstacle>();
        obstacle.shape = NavMeshObstacleShape.Box;
        obstacle.center = center;
        obstacle.size = size;
        obstacle.carving = true;
        obstacle.carveOnlyStationary = true;
        obstacle.carvingMoveThreshold = 0.5f;
        obstacle.carvingTimeToStationary = 0.35f;
        return go;
    }

    internal void UpdateWildlifeNavBlockers(bool stationary,bool boardingDeployed)
    {
        if(navBlockersActive != stationary){
            navBlockersActive = stationary;
            if(navBlockerRoot != null) navBlockerRoot.SetActive(stationary);
        }
        bool showPlatform = stationary && boardingDeployed;
        if(boardingBlockerActive != showPlatform){
            boardingBlockerActive = showPlatform;
            if(boardingNavBlocker != null) boardingNavBlocker.SetActive(showPlatform);
        }
    }

    static GameObject Child(string name,Transform parent)
    {
        var child = new GameObject(name);
        child.transform.SetParent(parent,false);
        return child;
    }

    void AddRoomPick(string action,string handleId,string leafId)
    {
        // In the authored open pose the bedroom handle retreats into the wall
        // pocket. Keep a narrow pick on its closing jamb available from either side.
        var motion=Data.ExtraMotions.Single(m=>m.Input==action);
        var frame=nodes[motion.Node];
        var oldPos=frame.localPosition;
        var oldRot=frame.localRotation;
        var key=motion.Keys[0];
        frame.localPosition=V(key);
        frame.localRotation=new Quaternion(key[3],key[4],key[5],key[6]);
        Vector3 Centre(string id){
            var c=Data.Colliders.Single(d=>d.Name==id);
            var vertices=Vectors(c.Vertices);
            var b=new Bounds(vertices[0],Vector3.zero);
            foreach(var p in vertices)b.Encapsulate(p);
            return Root.transform.InverseTransformPoint(nodes[c.Node].TransformPoint(b.center));
        }
        var handle=Centre(handleId);
        var centre=Vector3.Lerp(handle,Centre(leafId),.25f);
        centre.y=handle.y;
        frame.localPosition=oldPos;
        frame.localRotation=oldRot;
        var pick=Child("R4_OpenedJamb_"+action,Root.transform).AddComponent<BoxCollider>();
        pick.center=centre;
        pick.size=new Vector3(.27f,.35f,.27f);
        pick.isTrigger=true;
        pick.enabled=true;
        var id=pick.GetInstanceID();
        actions[id]=action;
        collisionIds.Add(id);
        openRoomPicks.Add(action,pick);
    }

    void AddLadderPicks()
    {
        void Box(string name,string action,Transform frame,Vector3 centre,Vector3 size,Quaternion rotation){
            var item=Child(name,frame);
            item.transform.localPosition=centre;
            item.transform.localRotation=rotation;
            var c=item.AddComponent<BoxCollider>();
            c.size=size;c.isTrigger=true;
            int id=c.GetInstanceID();actions[id]=action;collisionIds.Add(id);
        }
        var baseRung=new Vector3(-1.7113f,.2813f,13.295f);
        var lastRung=new Vector3(-1.486f,2.064f,13.1683f);
        var up=(lastRung-baseRung).normalized;
        var across=new Vector3(.4903f,0,.8716f);
        var facing=Quaternion.LookRotation(Vector3.Cross(across,up),up);
        Box("R4_BoilerLadderRungs","boiler.ladder",Root.transform,(baseRung+lastRung)*.5f,
            new Vector3(.55f,(lastRung-baseRung).magnitude+.11f,.10f),facing);
        Box("R4_BoilerLadderGripL","boiler.ladder",Root.transform,new Vector3(-1.173f,2.91f,13.286f),
            new Vector3(.105f,.10f,.11f),Quaternion.identity);
        Box("R4_BoilerLadderGripR","boiler.ladder",Root.transform,new Vector3(-1.418f,2.91f,12.851f),
            new Vector3(.105f,.10f,.11f),Quaternion.identity);
        // The original lid trigger follows its hinge. Leave the exposed circular
        // opening selectable after the player swings the cover aside as well.
        Box("R4_WaterPort","boiler.fill_lid",Root.transform,WaterPort,new Vector3(.36f,.065f,.36f),Quaternion.identity);
        foreach(var name in new[]{"COL_MOV_Handrail_Top_1","COL_MOV_Handrail_Top_2"}){
            var data=Data.Colliders.Single(c=>c.Name==name);
            var v=Vectors(data.Vertices);
            var bounds=new Bounds(v[0],Vector3.zero);
            foreach(var p in v)bounds.Encapsulate(p);
            var tip=bounds.center;tip.x=bounds.min.x+.045f;
            Box(name+"_OuterGrip","boarding.ladder",nodes[data.Node],tip,new Vector3(.14f,.08f,.09f),Quaternion.identity);
        }
    }

    void CreateCollider(ColliderData data)
    {
        if(!data.BlocksPlayer && !data.IsTrigger) return;
        // The authored wheel faces accept scrolling, and the separate crank handles still accept dragging.
        var owner = nodes[data.Node];
        if(data.Boxes is { Length: >0 }){
            foreach(var corners in data.Boxes){
                var p = V(corners[0]);
                var x = V(corners[1])-p;
                var y = V(corners[3])-p;
                var z = V(corners[4])-p;
                var child = Child(data.Name+"_Box",owner);
                child.transform.localPosition = p + .5f*(x+y+z);
                child.transform.localRotation = Quaternion.LookRotation(z,y);
                var box = child.AddComponent<BoxCollider>();
                box.size = new Vector3(x.magnitude,y.magnitude,z.magnitude);
                // On this authored box local X/Y span the steam wheel face and
                // local Z is its thin axle dimension. Include the widened rim.
                if(data.Name=="COL_HIT_MainSteamValve")box.size=new Vector3(.385f,.385f,z.magnitude);
                Register(box,data);
                if(data.Name is "COL_HIT_PortThrust" or "COL_HIT_StarboardThrust" or "COL_HIT_PortReverser"
                    or "COL_HIT_StarboardReverser" or "COL_HIT_CommonTilt" or "COL_HIT_Ballonet"){
                    var surround=child.AddComponent<BoxCollider>();
                    surround.isTrigger=true;
                    surround.size=box.size+new Vector3(.08f,.064f,.08f);
                    RegisterGripAssist(surround,box);
                }
            }
        } else {
            if(data.IsTrigger) throw new InvalidDataException($"R4 trigger has no authored boxes: {data.Name}");
            var child = Child(data.Name+"_Surface",owner);
            var mesh = child.AddComponent<MeshCollider>();
            mesh.convex = data.Shape is "convex" or "convex_mesh";
            mesh.sharedMesh = Geometry(data,false);
            Register(mesh,data);
        }
    }

    void RegisterGripAssist(Collider surround,Collider grip)
    {
        int id=surround.GetInstanceID();
        collisionIds.Add(id);
        assistedGrips.Add(id,grip);
    }

    void RegisterDevice(Collider collider,string input)
    {
        int id=collider.GetInstanceID();
        collisionIds.Add(id);
        actions.Add(id,input);
    }

    static bool IsExteriorStructureCollider(string name)
        => name is "COL_MOV_PlatformDeck" or "COL_MOV_LadderHatch"
        || name.StartsWith("COL_MOV_PlatformEdge_",StringComparison.Ordinal)
        || name.StartsWith("COL_MOV_Handrail_",StringComparison.Ordinal)
        || name.StartsWith("COL_MOV_Ladder_",StringComparison.Ordinal)
        || name.StartsWith("COL_EXT_",StringComparison.Ordinal);

    void Register(Collider collider, ColliderData data)
    {
        if(HullSupport==null && !data.IsTrigger && data.Name.StartsWith("COL_CAB_Floor_",StringComparison.Ordinal))HullSupport=collider;
        if(data.Name=="COL_CAB_Floor_Cockpit_Engine_Saloon" && !data.IsTrigger)CockpitFloor=collider;
        collider.isTrigger = data.IsTrigger;
        // Exterior hull and boarding platform/ladder surfaces sit on Buildings (11) so
        // IsPositionOverGround rejects outdoor ground placements (Rock Cache, Campfire)
        // while COL_CAB_* cabin floors/stairs remain on Default (0).
        if(!data.IsTrigger && IsExteriorStructureCollider(data.Name))
            collider.gameObject.layer = Il2Cpp.vp_Layer.Buildings;
        if(!data.IsTrigger && R4Footsteps.Surface(data.Name,data.Role) is string surface)
            collider.gameObject.tag=surface;
        int id = collider.GetInstanceID();
        collisionIds.Add(id);
        if(data.Input=="door") DoorHits.Add(id);
        if(data.Name is "COL_EXT_HullSkin" or "COL_CAB_Wall_StarboardWindowBand" or "COL_CAB_Floor_Cockpit_Engine_Saloon"
            or "COL_CAB_Cockpit_WallAndWindshield" || data.Name.StartsWith("COL_MOV_Handrail_",StringComparison.Ordinal))
            hatchSurround.Add(id);
        if(data.Input=="chair" || data.Name is "COL_EQ_SeatBack" or "COL_EQ_SeatCushion") ChairHits.Add(id);
        string? action = data.Name switch {
            "COL_HIT_BedroomDoor_Handle" or "COL_MOV_BedroomDoor" => "bedroom.door",
            "COL_HIT_WashroomDoor_Handle" or "COL_MOV_WashroomDoor" => "bathroom.door",
            "COL_MOV_LadderHatch" or "COL_MOV_PlatformDeck" or "COL_MOV_PlatformEdge_1" or "COL_MOV_PlatformEdge_2" or "COL_CAB_Entrance_Steel_Sill" or "COL_CAB_Entrance_Wood_Threshold" => "boarding.toggle",
            "COL_HIT_Climb_Lower" or "COL_HIT_Climb_Middle" or "COL_HIT_Climb_Upper" => "boarding.ladder",
            _ when data.Name.StartsWith("COL_MOV_Ladder_",StringComparison.Ordinal) => "boarding.ladder",
            "COL_EQ_FireboxDoor" => "boiler.firebox",
            _ when DoorHits.Contains(id) => "door",
            _ when ChairHits.Contains(id) => "chair",
            _ => rig.ActionFor(data.Name)
        };
        if(action!=null) actions.Add(id,action);
        if(data.Name is "COL_EQ_Yoke" or "COL_EQ_BoilerSideLadder") selectionPassThrough.Add(id);
        if(data.Name is "COL_MOV_PlatformDeck" or "COL_MOV_PlatformEdge_1" or "COL_MOV_PlatformEdge_2")boardingFloors.Add(id);
    }

    Mesh Geometry(MeshData data,bool visual)
    {
        var mesh = new Mesh{name=data.Name};
        Own(mesh);
        var vertices = Vectors(data.Vertices);
        var delta=Vectors(data.MorphDelta);
        if(delta.Length>0){
            if(delta.Length!=vertices.Length)throw new InvalidDataException("Liquid vertex count: "+data.Name);
            for(int i=0;i<vertices.Length;i++)vertices[i]-=delta[i]*data.MorphWeight;
        }
        mesh.indexFormat = vertices.Length>65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
        mesh.vertices = new Il2CppStructArray<Vector3>(vertices);
        mesh.triangles = new Il2CppStructArray<int>(data.Triangles);
        if(visual){
            mesh.normals = new Il2CppStructArray<Vector3>(Vectors(data.Normals));
            var uv = new Vector2[data.UV.Length/2];
            for(int i=0;i<uv.Length;i++) uv[i]=new Vector2(data.UV[2*i],data.UV[2*i+1]);
            mesh.uv = new Il2CppStructArray<Vector2>(uv);
            if(uv.Length==vertices.Length) mesh.RecalculateTangents();
        }
        mesh.RecalculateBounds();
        if(delta.Length>0){
            var weights=new BoneWeight[vertices.Length];
            for(int i=0;i<weights.Length;i++)weights[i]=new BoneWeight{weight0=1,boneIndex0=0};
            mesh.boneWeights=new Il2CppStructArray<BoneWeight>(weights);
            mesh.bindposes=new Il2CppStructArray<Matrix4x4>(new[]{Matrix4x4.identity});
            mesh.AddBlendShapeFrame(data.MorphInput,100,new Il2CppStructArray<Vector3>(delta),null,null);
            var bounds=mesh.bounds;
            for(int i=0;i<delta.Length;i++)bounds.Encapsulate(vertices[i]+delta[i]);
            mesh.bounds=bounds;
        }

        return mesh;
    }
    static Vector3[] Vectors(float[] flat)
    {
        var vectors = new Vector3[flat.Length/3];
        for(int i=0;i<vectors.Length;i++) vectors[i]=new Vector3(flat[3*i],flat[3*i+1],flat[3*i+2]);
        return vectors;
    }

    internal (float Position,float Target,bool DoorwayEnabled) CaptureDoorState() => (doorPosition,doorTarget,doorwayHit.enabled);
    internal void RestoreDoorState((float Position,float Target,bool DoorwayEnabled) saved)
    {
        doorTarget = saved.Target;
        doorwayHit.enabled = saved.DoorwayEnabled;
        SetDoorPosition(saved.Position);
    }
    internal void OpenDoor(bool open,bool instant=false)
    {
        doorTarget = open ? 1 : 0;
        doorwayHit.enabled = open;
        if(instant) SetDoorPosition(doorTarget);
    }
    internal void AnimateDoor(float dt)
    {
        if(doorPosition!=doorTarget && dt>0) SetDoorPosition(Mathf.MoveTowards(doorPosition,doorTarget,dt));
    }
    internal void AdvanceDoor(float dt,Func<Vector3,Vector3,Quaternion,bool> clearBox,out bool blocked)
    {
        blocked=false;
        if(doorPosition==doorTarget || dt<=0)return;
        float target=Mathf.MoveTowards(doorPosition,doorTarget,dt);
        if(target<=doorPosition){SetDoorPosition(target);return;}
        float start=doorPosition;
        R4FlightShape.RecordPose(flight.DoorParts);
        ApplyDoorNodes(target);
        if(R4FlightShape.ClearSweep(flight.DoorParts,clearBox)){
            SetDoorPosition(target);
            return;
        }
        ApplyDoorNodes(start);
        float position=start;
        float step=Mathf.Min(1f/64f,target-start);
        while(position<target){
            float next=Mathf.MoveTowards(position,target,step);
            R4FlightShape.RecordPose(flight.DoorParts);
            ApplyDoorNodes(next);
            if(R4FlightShape.ClearSweep(flight.DoorParts,clearBox)){position=next;continue;}
            ApplyDoorNodes(position);
            if(step<=1f/512f)break;
            step*=.5f;
        }
        SetDoorPosition(position);
        blocked=position<target-1e-4f;
    }
    internal float AdvanceTilt(float start,float target,Func<Vector3,Vector3,Quaternion,bool> clearBox,out bool blocked)
    {
        blocked=false;
        if(target==start)return start;
        R4FlightShape.RecordPose(flight.TiltParts);
        rig.PoseTilt(target);
        if(R4FlightShape.ClearSweep(flight.TiltParts,clearBox)){
            SetRig("thrust.tilt",target);
            flight.Invalidate();
            Physics.SyncTransforms();
            return target;
        }
        rig.PoseTilt(start);
        float position=start;
        float step=Mathf.Min(4f,Mathf.Abs(target-start));
        while(position!=target){
            float next=Mathf.MoveTowards(position,target,step);
            R4FlightShape.RecordPose(flight.TiltParts);
            rig.PoseTilt(next);
            if(R4FlightShape.ClearSweep(flight.TiltParts,clearBox)){position=next;continue;}
            rig.PoseTilt(position);
            if(step<=.125f)break;
            step*=.5f;
        }
        SetRig("thrust.tilt",position);
        flight.Invalidate();
        Physics.SyncTransforms();
        blocked=Mathf.Abs(position-target)>.05f;
        return position;
    }
    internal float AdvanceRudder(float start,float target,Func<Vector3,Vector3,Quaternion,bool> clearBox)
        => AdvanceTailAxis("tail.rudder",flight.RudderParts,rig.PoseRudder,start,target,clearBox);
    internal float AdvanceElevator(float start,float target,Func<Vector3,Vector3,Quaternion,bool> clearBox)
        => AdvanceTailAxis("tail.elevator",flight.ElevatorParts,rig.PoseElevator,start,target,clearBox);
    float AdvanceTailAxis(string input,R4FlightShape.Part[] group,Action<float> poseAxis,float start,float target,
        Func<Vector3,Vector3,Quaternion,bool> clearBox)
    {
        if(target==start)return start;
        R4FlightShape.RecordPose(group);
        poseAxis(target);
        if(R4FlightShape.ClearSweep(group,clearBox)){
            SetRig(input,target);
            flight.Invalidate();
            Physics.SyncTransforms();
            return target;
        }
        poseAxis(start);
        float position=start;
        float step=Mathf.Min(.08f,Mathf.Abs(target-start));
        while(position!=target){
            float next=Mathf.MoveTowards(position,target,step);
            R4FlightShape.RecordPose(group);
            poseAxis(next);
            if(R4FlightShape.ClearSweep(group,clearBox)){position=next;continue;}
            poseAxis(position);
            if(step<=.005f)break;
            step*=.5f;
        }
        SetRig(input,position);
        flight.Invalidate();
        Physics.SyncTransforms();
        return position;
    }
    void ApplyDoorNodes(float position)
    {
        doorPosition = position;
        var push = Mathf.Clamp01(position/DoorPushPhase);
        var slide = DoorSlideFraction;
        foreach(var part in doorNodes) part.Node.localPosition = part.Closed+part.Push*push+part.Slide*slide;
    }
    void SetDoorPosition(float position)
    {
        ApplyDoorNodes(position);
        flight.Invalidate();
        Physics.SyncTransforms();
    }
    internal bool ClearFlightPose(Vector3 position,Quaternion rotation,Vector3 translation,float angularPad,Func<Vector3,Vector3,Quaternion,bool> clearBox,
        Func<Vector3,Vector3,Quaternion,bool>? checkLeaf=null)
        => flight.ClearPose(position,rotation,translation,angularPad,clearBox,checkLeaf);
    internal void UpdateGlass(Vector3 camera) => materials.UpdateGlass(camera);
    public void Dispose()
    {
        Sound.Dispose();
        try{tailWind?.Dispose();}catch(Exception error){wakeCreation.Failed(error);}
        tailWind=null;
        try{chimneySteam?.Dispose();}catch(Exception error){chimneyCreation.Failed(error);}
        chimneySteam=null;
        try{Navigation?.ReleaseLiveChart();}catch(Exception error){MelonLoader.MelonLogger.Warning("清理飞艇航图时发生错误。\n"+error);}
        Fixtures?.ReleaseWindowGlow();
        if(Root!=null) UObject.Destroy(Root);
        foreach(var resource in resources) if(resource!=null) UObject.Destroy(resource);
        resources.Clear();
    }
}





