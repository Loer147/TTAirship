using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace TTAirship;

internal sealed class R4CockpitHardware
{
    sealed record Wheel(string Input,string Node,float[] Outward,float[] Foot,float Scale);
    sealed record Rim(float[] Vertices,float[] Normals);
    sealed record Pack(byte[] Texture,MeshData[] Meshes,Wheel[] Wheels,Dictionary<string,Rim> Rims,float[] PanelPivot,float[] PanelUp);
    static readonly Lazy<Pack> art=new(Read);
    readonly Dictionary<string,(Transform Wheel,Vector3 Out,Vector3 PlaneCenter)> valves=new();
    readonly Transform cap;
    readonly MeshRenderer lens;
    readonly Material darkLens,litLens;
    bool? linked;
    readonly R4Presentation lensDisplay=new("同步按钮指示灯");

    static Pack Read()
    {
        using var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("TTAirship.R4CockpitHardware.bin")
            ?? throw new InvalidDataException("Missing R4 cockpit hardware");
        using var gzip=new GZipStream(resource,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Pack>(gzip) ?? throw new InvalidDataException("Invalid R4 cockpit hardware");
    }

    internal static MeshData FitWheelFace(MeshData mesh)
    {
        if(!art.Value.Rims.TryGetValue(mesh.Name,out var rim))return mesh;
        return new MeshData{Name=mesh.Name,Node=mesh.Node,Material=mesh.Material,Vertices=rim.Vertices,
            Normals=rim.Normals,UV=mesh.UV,Triangles=mesh.Triangles};
    }

    internal R4CockpitHardware(IReadOnlyDictionary<string,Transform> nodes,Action<UObject> own,
        Func<MeshData,Mesh> geometry,Action<Collider,string> register,Action<Collider,Collider> registerAssist,
        R4Refinished artKit)
    {
        var pack=art.Value;
        var atlas=new Texture2D(512,512,TextureFormat.DXT1,true,false){name="R4 cockpit hardware finishes",
            wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Trilinear,anisoLevel=4};
        own(atlas);
        atlas.LoadRawTextureData(new Il2CppStructArray<byte>(pack.Texture));
        atlas.Apply(false,true);
        var enamel=new Material(Shader.Find("Standard")){name="R4 turned wood and enamel",mainTexture=atlas};
        own(enamel);
        artKit.Labels.Bind("cockpit",enamel,atlas);
        enamel.SetFloat("_Metallic",.16f);
        enamel.SetFloat("_Glossiness",.36f);
        darkLens=new Material(artKit.Surface){name="R4 latching synchronizer lens",color=new Color(.65f,.59f,.38f),hideFlags=HideFlags.DontUnloadUnusedAsset};
        own(darkLens);
        var signal=new Texture2D(1,1,TextureFormat.RGBA32,false,true){name="R4 amber synchronizer",hideFlags=HideFlags.DontUnloadUnusedAsset};
        own(signal);
        signal.SetPixel(0,0,new Color(.94f,.62f,.155f,1));
        signal.Apply(false,true);
        litLens=new Material(Shader.Find("Unlit/Texture")){name="R4 powered synchronizer",mainTexture=signal,hideFlags=HideFlags.DontUnloadUnusedAsset};
        own(litLens);
        foreach(var spec in pack.Wheels){
            var wheel=nodes[spec.Node];
            var outward=AirshipAsset.V(spec.Outward);
            var foot=AirshipAsset.V(spec.Foot);
            var handle=artKit.Add(wheel,"R4 rim crank","R4 rim crank").transform;
            handle.localPosition=foot;
            handle.localRotation=Quaternion.FromToRotation(Vector3.up,outward);
            handle.localScale=Vector3.one*spec.Scale;
            var pick=handle.gameObject.AddComponent<CapsuleCollider>();
            pick.isTrigger=true;
            pick.center=new Vector3(0,.043f,0);
            pick.radius=.025f;
            pick.height=.098f;
            register(pick,spec.Input);
            // The small feed wheel has the same four-centimetre hand allowance.
            float padding=.04f/spec.Scale;
            var surround=handle.gameObject.AddComponent<CapsuleCollider>();
            surround.isTrigger=true;
            surround.center=pick.center;
            surround.radius=pick.radius+padding;
            surround.height=pick.height+2*padding;
            registerAssist(surround,pick);
            // Keep the cursor plane level with the middle of the wooden grip.
            valves.Add(spec.Input,(wheel,outward,outward*(Vector3.Dot(foot,outward)+.043f*spec.Scale)));
        }
        const string housing="R4 synchronizer housing";
        var panel=artKit.Add(nodes[""],housing,housing).transform;
        panel.localPosition=AirshipAsset.V(pack.PanelPivot);
        panel.localRotation=Quaternion.FromToRotation(Vector3.up,AirshipAsset.V(pack.PanelUp));
        if(artKit.Print(housing) is {} print){
            var label=new GameObject("R4 synchronizer plate").transform;
            label.SetParent(panel,false);
            var mesh=geometry(print);
            mesh.UploadMeshData(true);
            label.gameObject.AddComponent<MeshFilter>().sharedMesh=mesh;
            var renderer=label.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial=enamel;
            renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
        }
        const string plunger="R4 synchronizer illuminated plunger";
        lens=artKit.Add(panel,plunger,plunger,darkLens);
        cap=lens.transform;
        var button=panel.gameObject.AddComponent<BoxCollider>();
        button.isTrigger=true;
        button.center=new Vector3(0,.023f,0);
        button.size=new Vector3(.142f,.046f,.126f);
        register(button,"controls.link");
        SetLinked(false);
    }

    internal bool TryValveWheel(string id,out Vector3 worldCenter,out Vector3 worldOpeningAxis)
    {
        if(valves.TryGetValue(id,out var entry)){
            worldCenter=entry.Wheel.TransformPoint(entry.PlaneCenter);
            // Viewed from the service aisle, up -> screen right is a positive
            // angle around the outward shaft in the game's coordinate system.
            worldOpeningAxis=entry.Wheel.TransformDirection(entry.Out);
            return true;
        }
        worldCenter=worldOpeningAxis=default;
        return false;
    }

    internal void SetLinked(bool on)
    {
        if(linked==on || !lensDisplay.Ready)return;
        try{
            cap.localPosition=on ? Vector3.down*.008f : Vector3.zero;
            lens.sharedMaterial=on ? litLens : darkLens;
            linked=on;
        }catch(Exception error){linked=null;lensDisplay.Failed(error);}
    }
}
