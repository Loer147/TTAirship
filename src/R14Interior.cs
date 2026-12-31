using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using static TTAirship.AirshipAsset;

namespace TTAirship;

internal static class R14Interior
{
    internal sealed record Piece(string Name,bool Door,bool Solid,string[] Parts);
    internal sealed record Compartment(float[] Pivot,string[] Parts);
    internal sealed record Item(int Id,string Name,string Source,string Address,string Donor,bool Native,bool Wall,
        float[] Position,float Yaw,float[] Size,string[] Parts,string[] Extra,Compartment[]? Compartments=null,
        bool KeepNativeScale=false)
    {
        internal string DisplayLabel()
        {
            int separator=Name.IndexOf(" · ",StringComparison.Ordinal);
            string label=separator<0?Name:Name[(separator+3)..];
            int suffix=label.LastIndexOf('.');
            if(suffix>0 && int.TryParse(label.AsSpan(suffix+1),out _))label=label[..suffix];
            if(AirshipOptions.English)return R14FurnitureNames.English(Id,label);
            return label switch {
                "stove"=>"炉灶", "kitchen_sink"=>"厨房水槽", "pot"=>"锅", "tin"=>"铁罐",
                "tools"=>"工具", "paper"=>"纸张", "toolbox_small"=>"小工具箱", "CONTAINER_Fridge"=>"冰箱",
                "syrup"=>"糖浆", "lantern"=>"煤油灯", "dresser"=>"抽屉柜", "tv"=>"电视机", "radio"=>"收音机",
                "nightstand"=>"床头柜", "bed_king"=>"双人床", "wardrobe"=>"衣柜",
                "kettle"=>"水壶", "bread_board"=>"砧板", "wood_spoon"=>"木勺", "meal_bowl"=>"餐碗",
                "wall_shelf"=>"壁架", "mug"=>"马克杯", "porcelain_bowl"=>"瓷碗", "serve_plate"=>"餐盘",
                "jug"=>"陶壶", "basket"=>"篮子", "towelrack"=>"毛巾杆", "towel"=>"毛巾",
                "desk_lamp" or "lamp"=>"台灯", "stool"=>"凳子", "books"=>"书籍", "book_closed_b" or "book"=>"书",
                "rug_g" or "rug_p"=>"地毯", "table_square"=>"方桌", "chair"=>"餐椅", "blue_cup"=>"蓝杯",
                "meal_plate"=>"瓷盘", "meal_cup"=>"餐杯", "couch"=>"沙发", "armchair"=>"扶手椅",
                "coffee_table"=>"茶几", "flowers"=>"插花", "picture"=>"挂画", "photo"=>"照片",
                _=>label
            };
        }
    }
    internal sealed record Finish(string? Image,float[] Color,bool Cutout);
    internal sealed record Mount(float[] Position,float[] Up,float[] Normal);
    internal sealed record Pack(Item[] Items,Piece[] Fixed,Dictionary<string,MeshData> Meshes,
        Dictionary<string,Finish> Materials,Dictionary<string,byte[]> Images,Dictionary<string,int[]> Removed,
        float[] Pin,Dictionary<string,Mount> Switch);
    internal static readonly Lazy<Pack> Art=new(()=>{
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("TTAirship.R14Interior.json.gz")
            ??throw new InvalidDataException("Missing R14 interior");
        using var gzip=new GZipStream(stream,CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Pack>(gzip)??throw new InvalidDataException("Empty R14 interior");
    });
    static readonly Dictionary<string,Mesh> geometry=new();
    static readonly Dictionary<string,Material> finishes=new();
    static readonly Dictionary<string,Texture2D> textures=new();
    internal static Item Get(int id)=>Art.Value.Items[id-1];
    internal static bool HasLayout(int id)=>id>0 && id<=Art.Value.Items.Length &&
        Get(id) is {Position.Length:3} item && item.Id==id;
    internal const int FactoryStoveId=1;
    internal const int FactoryPotId=3;
    internal const int RetiredFactoryKettleId=4;
    internal static bool IsRetiredFactoryItem(int id)=>id==RetiredFactoryKettleId;
    internal static int[] NewShipItems(int starterTools)
    {
        return Art.Value.Items.Where(item=>!IsRetiredFactoryItem(item.Id) && item.Source switch {
            "gear_woodworkingtools"=>(starterTools&1)!=0,
            "gear_hammer"=>(starterTools&2)!=0,
            "gear_hacksaw"=>(starterTools&4)!=0,
            "gear_prybar"=>(starterTools&8)!=0,
            _=>true
        }).Select(item=>item.Id).ToArray();
    }
    static Mesh Geometry(string key)
    {
        if(geometry.TryGetValue(key,out var live)&&live!=null)return live;
        return geometry[key]=BuildMesh(key,Art.Value.Meshes[key]);
    }
    internal static Mesh BuildMesh(string key,MeshData part)
    {
        var mesh=new Mesh{name="R14 "+key,hideFlags=HideFlags.DontUnloadUnusedAsset,
            indexFormat=part.Vertices.Length/3>65535?IndexFormat.UInt32:IndexFormat.UInt16};
        mesh.vertices=Vectors3(part.Vertices);mesh.normals=Vectors3(part.Normals);
        var uv=new Vector2[part.UV.Length/2];
        for(int i=0;i<uv.Length;i++)uv[i]=new(part.UV[i*2],part.UV[i*2+1]);
        mesh.uv=new Il2CppStructArray<Vector2>(uv);
        mesh.triangles=new Il2CppStructArray<int>(part.Triangles);mesh.RecalculateBounds();
        return mesh;
    }
    static Il2CppStructArray<Vector3> Vectors3(float[] data)
    {
        var v=new Vector3[data.Length/3];
        for(int i=0;i<v.Length;i++)v[i]=new(data[3*i],data[3*i+1],data[3*i+2]);
        return new(v);
    }
    static Material Surface(string key)
    {
        if(finishes.TryGetValue(key,out var previous)&&previous!=null)return previous;
        var spec=Art.Value.Materials[key];
        var cutout=spec.Cutout
            ?(Shader.Find("Shader Forge/TLD_StandardCutout")
                ??Shader.Find("_LongDark/Self-Illumin/DiffuseCutout")
                ??Shader.Find("Legacy Shaders/Transparent/Cutout/Diffuse"))
            :null;
        var shader=cutout??Shader.Find("Standard");
        var m=new Material(shader){name=key,hideFlags=HideFlags.DontUnloadUnusedAsset,
            color=new Color(spec.Color[0],spec.Color[1],spec.Color[2],spec.Color[3])};
        if(spec.Image is {} image){
            if(!textures.TryGetValue(image,out var tex)||tex==null){
                tex=new Texture2D(2,2,TextureFormat.RGBA32,true){name="R14 "+image,hideFlags=HideFlags.DontUnloadUnusedAsset};
                if(!ImageConversion.LoadImage(tex,new Il2CppStructArray<byte>(Art.Value.Images[image]),true))
                    throw new InvalidDataException("Unreadable R14 image "+image);
                textures[image]=tex;
            }
            m.mainTexture=tex;
        }
        if(m.HasProperty("_Glossiness"))m.SetFloat("_Glossiness",.22f);
        if(spec.Cutout){
            if(m.HasProperty("_Cutoff"))m.SetFloat("_Cutoff",.45f);
            if(m.HasProperty("_DetailStrength"))m.SetFloat("_DetailStrength",0f);
            m.SetOverrideTag("RenderType","TransparentCutout");
            m.renderQueue=(int)UnityEngine.Rendering.RenderQueue.AlphaTest;
            if(cutout==null){
                m.SetFloat("_Mode",1);
                m.EnableKeyword("_ALPHATEST_ON");
            }
        }
        return finishes[key]=m;
    }
    internal static void FitParts(Transform parent,IEnumerable<string> parts,bool solid,Action<Collider>? own=null,R4Materials? hullFinishes=null,GameObject? collisionRoot=null)
    {
        foreach(var id in parts){
            var part=Art.Value.Meshes[id];
            var go=new GameObject("R14 "+part.Material);
            go.transform.SetParent(parent,false);
            var mesh=Geometry(id);
            go.AddComponent<MeshFilter>().sharedMesh=mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial=hullFinishes?.Find(part.Material)??Surface(part.Material);
            if(solid){
                var collider=(collisionRoot??go).AddComponent<MeshCollider>();collider.sharedMesh=mesh;own?.Invoke(collider);
            }
        }
    }
    internal static void FitStructure(Transform root,Transform door,Action<Collider> register,R4Materials hullFinishes)
    {
        foreach(var p in Art.Value.Fixed)FitParts(p.Door?door:root,p.Parts,
            p.Solid || p.Name.StartsWith("门套 · ",StringComparison.Ordinal) || p.Name=="卫浴 · 镜后原版住宅壁纸",
            register,hullFinishes);
    }
    internal static void PrepareHull(AssetData data)=>R14Hull.Fit(data,Art.Value,R4CabinFixtures.OmittedFaces);
}
