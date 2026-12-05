using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace TTAirship;

internal static class R4Markings
{
    sealed record Block(int Offset,byte[] Data);
    sealed record Print(int ExpectedLength,Block[] Blocks);
    sealed record Pack(Dictionary<string,Print> Prints,byte[] Atlas,MeshData[] Hardware,
        Dictionary<string,MeshData> PrintedSurfaces);
    static readonly Lazy<Pack> pack = new(Read);

    static Pack Read()
    {
        using var source=Assembly.GetExecutingAssembly().GetManifestResourceStream("TTAirship.R4Markings.bin")
            ?? throw new InvalidDataException("Missing R4 panel markings");
        using var unzipped=new GZipStream(source,CompressionMode.Decompress);
        using var reader=new BinaryReader(unzipped,Encoding.UTF8);
        if(Encoding.ASCII.GetString(reader.ReadBytes(8))!="R4PRINT2")
            throw new InvalidDataException("Invalid R4 print format");
        byte[] Blob()=>reader.ReadBytes(reader.ReadInt32());
        var prints=new Dictionary<string,Print>(StringComparer.Ordinal);
        int count=reader.ReadInt32();
        for(int i=0;i<count;i++)
        {
            var name=Encoding.UTF8.GetString(Blob());
            int size=reader.ReadInt32();
            var blocks=new Block[reader.ReadInt32()];
            for(int n=0;n<blocks.Length;n++) blocks[n]=new Block(reader.ReadInt32(),Blob());
            prints.Add(name,new Print(size,blocks));
        }
        var atlas=Blob();
        MeshData[] Meshes()=>JsonSerializer.Deserialize<MeshData[]>(Blob())
            ?? throw new InvalidDataException("Invalid R4 hardware geometry");
        return new Pack(prints,atlas,Meshes(),Meshes().ToDictionary(m=>m.Name,StringComparer.Ordinal));
    }

    internal static MeshData FitPrintedSurface(MeshData mesh)=>
        pack.Value.PrintedSurfaces.TryGetValue(mesh.Name,out var fitted)?fitted:mesh;

    // The existing mip chain is already in memory for upload. Edit the affected
    // BC1 blocks in place so the shader and texture allocations stay shared.
    internal static void ApplyPrint(string name,byte[] bytes,int length)
    {
        if(!pack.Value.Prints.TryGetValue(name,out var print))return;
        if(print.ExpectedLength!=length)throw new InvalidDataException("R4 print size mismatch: "+name);
        foreach(var block in print.Blocks) Buffer.BlockCopy(block.Data,0,bytes,block.Offset,block.Data.Length);
    }

    internal static BoxCollider Install(Transform root,IReadOnlyDictionary<string,Transform> nodes,Action<UObject> own,
        R4Refinished artKit)
    {
        var data=pack.Value;
        var atlas=new Texture2D(1024,512,TextureFormat.DXT1,true,false){name="R4 steam hardware",
            filterMode=FilterMode.Trilinear,wrapMode=TextureWrapMode.Clamp,anisoLevel=4};
        own(atlas);
        atlas.LoadRawTextureData(new Il2CppStructArray<byte>(data.Atlas));
        atlas.Apply(false,true);
        var finish=new Material(Shader.Find("Standard")){name="R4 enamelled iron",mainTexture=atlas};
        own(finish);
        artKit.Labels.Bind("service",finish,atlas);
        finish.SetFloat("_Metallic",.22f);
        finish.SetFloat("_Glossiness",.34f);
        const string cover="boiler inspection cover";
        artKit.Add(root,"R4 boiler inspection equipment",cover);
        foreach(var part in data.Hardware)
        {
            // The moving crank on the rim now indicates the main valve position.
            if(part.Node=="INT_主蒸汽阀轮旋转")continue;
            var lettering=artKit.Print(cover) ?? throw new InvalidDataException("Missing original boiler face markings");
            var item=new GameObject("R4 inspection lettering and steam valve scale");
            item.transform.SetParent(root,false);
            var mesh=new Mesh{name=item.name};
            own(mesh);
            var vertices=new Vector3[part.Vertices.Length/3];
            var uv=new Vector2[vertices.Length];
            for(int i=0;i<vertices.Length;i++)
            {
                vertices[i]=new Vector3(part.Vertices[3*i],part.Vertices[3*i+1],part.Vertices[3*i+2]);
                uv[i]=new Vector2(part.UV[2*i],part.UV[2*i+1]);
            }
            mesh.vertices=new Il2CppStructArray<Vector3>(vertices);
            mesh.triangles=new Il2CppStructArray<int>(lettering.Triangles);
            mesh.uv=new Il2CppStructArray<Vector2>(uv);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            item.AddComponent<MeshFilter>().sharedMesh=mesh;
            item.AddComponent<MeshRenderer>().sharedMaterial=finish;
            mesh.UploadMeshData(true);
        }
        var target=new GameObject("R4 boiler repair cover");
        target.transform.SetParent(root,false);
        var box=target.AddComponent<BoxCollider>();
        box.isTrigger=true;
        box.center=new Vector3(1.381f,.640f,12.335f);
        box.size=new Vector3(.052f,.464f,.984f);
        return box;
    }
}
