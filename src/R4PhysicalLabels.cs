using System.IO.Compression;
using System.Text;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UObject=UnityEngine.Object;

namespace TTAirship;

internal sealed partial class AirshipAsset
{
    internal void RefreshPhysicalLabels()
    {
        bool english=AirshipOptions.English;
        try{materials.Labels.SetEnglish(english);}
        finally{RefreshRoomPlaques(english);}
    }
}

// The two print runs share their UVs, scale marks and mounting hardware.
internal sealed class R4PhysicalLabels
{
    sealed record Ink(int Width,int Height,int Bytes,byte[] Gzip);
    static readonly Lazy<Dictionary<string,Ink>> prints = new(Read);
    readonly Action<UObject> own;
    readonly List<(Material Material, Texture2D Chinese, string Key)> bindings = new();
    readonly Dictionary<string,Texture2D> english = new(StringComparer.Ordinal);
    bool? useEnglish;

    internal R4PhysicalLabels(Action<UObject> own)
    {
        this.own=own;
        useEnglish=AirshipOptions.English;
    }

    static Dictionary<string,Ink> Read()
    {
        using var source=typeof(R4PhysicalLabels).Assembly.GetManifestResourceStream("TTAirship.R4EnglishPrints.bin")
            ?? throw new InvalidDataException("Missing English equipment markings");
        using var reader=new BinaryReader(source,Encoding.UTF8);
        if(Encoding.ASCII.GetString(reader.ReadBytes(8))!="R4ENINK1")throw new InvalidDataException("Invalid equipment markings");
        var sheets=new Dictionary<string,Ink>(StringComparer.Ordinal);
        int count=reader.ReadInt32();
        for(int i=0;i<count;i++)
        {
            var name=Encoding.UTF8.GetString(reader.ReadBytes(reader.ReadInt32()));
            sheets.Add(name,new Ink(reader.ReadInt32(),reader.ReadInt32(),reader.ReadInt32(),reader.ReadBytes(reader.ReadInt32())));
        }
        return sheets;
    }

    internal void Bind(string key,Material material,Texture2D chinese)
    {
        if(!prints.Value.ContainsKey(key))return;
        chinese.hideFlags|=HideFlags.DontUnloadUnusedAsset;
        bindings.Add((material,chinese,key));
        if(useEnglish==true)material.mainTexture=English(key,chinese);
    }

    Texture2D English(string key,Texture2D original)
    {
        if(english.TryGetValue(key,out var existing) && existing!=null)return existing;
        var ink=prints.Value[key];
        using var source=new MemoryStream(ink.Gzip,false);
        using var unzip=new GZipStream(source,CompressionMode.Decompress);
        using var reader=new BinaryReader(unzip);
        var raw=reader.ReadBytes(ink.Bytes);
        if(raw.Length!=ink.Bytes || original.width!=ink.Width || original.height!=ink.Height)
            throw new InvalidDataException("Mismatched English print: "+key);
        var sheet=new Texture2D(ink.Width,ink.Height,TextureFormat.DXT1,true,false);
        try{
            sheet.name=key+" (English)";sheet.hideFlags=HideFlags.DontUnloadUnusedAsset;
            sheet.filterMode=original.filterMode;sheet.wrapMode=original.wrapMode;sheet.anisoLevel=original.anisoLevel;
            sheet.LoadRawTextureData(new Il2CppStructArray<byte>(raw));
            sheet.Apply(false,true);
            own(sheet);
        }catch{UObject.Destroy(sheet);throw;}
        english[key]=sheet;
        return sheet;
    }

    internal void SetEnglish(bool value)
    {
        if(useEnglish==value)return;
        // A material setter can fail after earlier labels already switched.
        // Either language must repaint every binding on the next attempt.
        useEnglish=null;
        foreach(var item in bindings)
            item.Material.mainTexture=value?English(item.Key,item.Chinese):item.Chinese;
        useEnglish=value;
    }
}
