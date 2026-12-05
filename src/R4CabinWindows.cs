using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace TTAirship;

internal sealed class R4CabinWindows
{
    internal const string MaterialName = "原窗洞单层镶玻璃";
    // TLD's Trigger layer is visible to the world camera and the sun, moon and cabin lamps.
    // Only the glass renderer uses it here. The hull colliders are separate objects.
    internal const int LightingLayer = 21;
    readonly float[] uv;

    internal R4CabinWindows(Material material,Action<UnityEngine.Object> own)
    {
        using var resource=typeof(R4CabinWindows).Assembly.GetManifestResourceStream("TTAirship.R4CabinWindows.bin")
            ?? throw new InvalidDataException("Missing R4 window texture");
        using var gzip=new GZipStream(resource,CompressionMode.Decompress);
        using var reader=new BinaryReader(gzip,Encoding.UTF8);
        if(Encoding.ASCII.GetString(reader.ReadBytes(8))!="R4GLASS1")throw new InvalidDataException("Invalid R4 window texture");
        int width=reader.ReadInt32(),height=reader.ReadInt32();
        uv=new float[reader.ReadInt32()*2];
        for(int i=0;i<uv.Length;i++)uv[i]=reader.ReadSingle();
        int byteLength=reader.ReadInt32();
        byte[] blocks=reader.ReadBytes(byteLength);
        if(blocks.Length!=byteLength)throw new EndOfStreamException("Incomplete R4 window texture");
        var texture=new Texture2D(width,height,TextureFormat.DXT5,true,false);
        own(texture);
        texture.name="R4 cabin window frost";texture.wrapMode=TextureWrapMode.Clamp;
        texture.filterMode=FilterMode.Trilinear;texture.anisoLevel=4;
        var pin=GCHandle.Alloc(blocks,GCHandleType.Pinned);
        try{texture.LoadRawTextureData(pin.AddrOfPinnedObject(),blocks.Length);}
        finally{pin.Free();}
        texture.Apply(false,true);
        material.mainTexture=texture;material.color=Color.white;
    }

    internal MeshData Map(MeshData pane)
    {
        if(uv.Length!=pane.Vertices.Length/3*2)throw new InvalidDataException("R4 window UVs differ from the cabin mesh");
        // The retained lit shader culls backfaces. Give the cabin a second face
        // with its own inward normals, leaving the shared shelter geometry alone.
        int n=pane.Vertices.Length/3;
        int count=pane.Triangles.Length;
        var faces=new int[count*2];
        Array.Copy(pane.Triangles,faces,count);
        for(int i=0;i<count;i+=3){
            faces[count+i]=n+faces[i];
            faces[count+i+1]=n+faces[i+2];
            faces[count+i+2]=n+faces[i+1];
        }
        return new MeshData {
            Name=pane.Name,Node=pane.Node,Material=pane.Material,
            Vertices=pane.Vertices.Concat(pane.Vertices).ToArray(),
            Normals=pane.Normals.Concat(pane.Normals.Select(value=>-value)).ToArray(),
            UV=uv.Concat(uv).ToArray(),Triangles=faces
        };
    }
}
