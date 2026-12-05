using System.IO.Compression;
using System.Text.Json;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using Object=UnityEngine.Object;

namespace TTAirship;

// The meshes and common albedo are exported from the editable Blender kit.
// Printed plates retain the original artwork and mounting planes.
internal sealed class R4Refinished
{
    sealed record Pack(byte[] Albedo,byte[] SpecGloss,Dictionary<string,MeshData> Meshes,
        Dictionary<string,MeshData> Legacy,R4CabinFixtures.Instance[] Instances,R4CabinFixtures.SpotData[] Spots);
    static readonly Lazy<Pack> art=new(()=>{
        using var resource=typeof(R4Refinished).Assembly.GetManifestResourceStream("TTAirship.R4Refinished.bin")
            ?? throw new InvalidDataException("Missing R4 equipment art");
        using var gzip=new GZipStream(resource,CompressionMode.Decompress);
        var pack=JsonSerializer.Deserialize<Pack>(gzip) ?? throw new InvalidDataException("Invalid R4 equipment art");
        SplitButton(pack.Meshes,"whistle push button",.022f,.019f);
        SplitButton(pack.Meshes,"searchlight switch",.023f,.018f);
        return pack;
    });

    // Each original mesh contains two separate turned parts. The cap starts
    // inside the bezel, so height alone would also select the bezel's top.
    static void SplitButton(Dictionary<string,MeshData> meshes,string name,float bottom,float radius)
    {
        var src=meshes[name];
        var cap=new List<int>();var housing=new List<int>();
        bool OnCap(int index){
            int v=index*3;float x=src.Vertices[v],z=src.Vertices[v+2]-.012f;
            return src.Vertices[v+1]>=bottom-.00005f && x*x+z*z<=(radius+.00005f)*(radius+.00005f);
        }
        for(int i=0;i<src.Triangles.Length;i+=3){
            int a=src.Triangles[i],b=src.Triangles[i+1],c=src.Triangles[i+2];
            var part=OnCap(a)&&OnCap(b)&&OnCap(c)?cap:housing;
            part.Add(a);part.Add(b);part.Add(c);
        }
        meshes[name+" cap"]=new MeshData{Name=name+" cap",Vertices=src.Vertices,UV=src.UV,
            Normals=src.Normals,Triangles=cap.ToArray()};
        src.Triangles=housing.ToArray();
    }

    internal readonly Material Surface;
    internal readonly R4PhysicalLabels Labels;
    readonly Func<MeshData,Mesh> build;
    readonly Dictionary<string,Mesh> meshes=new(StringComparer.Ordinal);
    internal R4CabinFixtures.Instance[] Instances=>art.Value.Instances;
    internal R4CabinFixtures.SpotData[] Spots=>art.Value.Spots;

    internal R4Refinished(Action<Object> own,Func<MeshData,Mesh> build,R4PhysicalLabels labels)
    {
        Labels=labels;
        this.build=build;
        Texture2D Texture(string name,byte[] data,bool linear){
            var texture=new Texture2D(2,2,TextureFormat.RGBA32,true,linear){
                name=name,wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Trilinear,anisoLevel=8};
            own(texture);
            if(!ImageConversion.LoadImage(texture,new Il2CppStructArray<byte>(data),true))
                throw new InvalidDataException("Cannot decode "+name);
            return texture;
        }
        var albedo=Texture("R4 equipment paint and wear",art.Value.Albedo,false);
        var specular=R4EquipmentShader.Specular;
        var shader=specular!=null ? specular : Shader.Find("Standard");
        Surface=new Material(shader){name="R4 equipment finish",mainTexture=albedo,color=Color.white};
        own(Surface);
        if(specular!=null){
            // TLD's deferred pass reads specular RGB and smoothness A directly.
            // These four channels are linear data, including under Gamma rendering.
            Surface.SetTexture("_SpecGlossMap",Texture("R4 equipment reflectivity",art.Value.SpecGloss,true));
            Surface.SetFloat("_GlossMapScale",1);
            Surface.SetFloat("_NormalMapStrength",0);
            MelonLoader.MelonLogger.Msg($"飞艇配件已绑定原版金属反光与光滑度：{specular.name}");
        }else MelonLoader.MelonLogger.Warning("飞艇配件反光着色器不可用，当前仅显示漆面底纹。");
    }

    internal bool Has(string name)=>art.Value.Meshes.ContainsKey(name);
    internal MeshData? Print(string name)=>art.Value.Legacy.GetValueOrDefault(name);

    internal Mesh Mesh(string name)
    {
        if(meshes.TryGetValue(name,out var existing))return existing;
        var mesh=build(art.Value.Meshes[name]);
        mesh.UploadMeshData(true);
        meshes.Add(name,mesh);
        return mesh;
    }

    internal MeshRenderer Add(Transform parent,string name,string geometry,Material? material=null)
    {
        var child=new GameObject(name);
        child.transform.SetParent(parent,false);
        child.AddComponent<MeshFilter>().sharedMesh=Mesh(geometry);
        var renderer=child.AddComponent<MeshRenderer>();
        renderer.sharedMaterial=material??Surface;
        return renderer;
    }
}
