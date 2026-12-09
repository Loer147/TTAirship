using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using UObject=UnityEngine.Object;

namespace TTAirship;

internal sealed partial class R4Navigation
{
    // Axes are fitted to the two original HW03P graphite-green port fascia triangles.
    static readonly Vector3 Center=new(-1.884f,1.317f,18.741f);
    static readonly Vector3 Normal=new(.21258f,.74820f,-.62849f);
    static readonly Vector3 Top=new(-.146f,.404f,.431f);
    const float ScreenWidth=.865f, ScreenHeight=ScreenWidth*640/1024, ScreenX=.075f;
    const float ScreenDepth=-.007f;
    const float TerrainDepth=ScreenDepth-.0004f;
    const float LeaderDepth=ScreenDepth-.0008f,SymbolDepth=ScreenDepth-.0012f,TextDepth=ScreenDepth-.0016f;
    const float PointerDepth=ScreenDepth-.0020f,LegendDepth=ScreenDepth-.0028f;
    readonly Transform board,arrow;
    readonly Texture2D screen;
    readonly Material pageInk;
    readonly Action<UObject> own;
    readonly Dictionary<string,GameObject> hitGroups=new(StringComparer.Ordinal);
    string? page,scene;
    Zone? current;
    bool followCurrent=true;
    Vector3? playerOnChart;
    Quaternion playerHeading;
    float due;

    sealed record Page(string Key,int Width,int Height,int Offset,int Bytes);
    sealed record Zone(string Key,bool Far,float[] MapRect,int[] WidgetSize,float[] Center,float[] Radius,float Angle,
        string Label="",string EnglishLabel="");
    sealed record Hit(string Key,float[] Rect);
    sealed record Manifest(Page[] Pages,Zone[] Zones,Dictionary<string,Hit[]> Worlds,
        Dictionary<string,string[]> PlaceNames,int[] EnglishLegendWidths);
    sealed class Atlas
    {
        const string Resource="TTAirship.R4Navigation.bin";
        internal readonly Dictionary<string,Page> Pages;
        internal readonly Dictionary<string,Zone> Zones;
        internal readonly Dictionary<string,Hit[]> Worlds;
        internal readonly Dictionary<string,string[]> PlaceNames;
        internal readonly int[] EnglishLegendWidths;
        readonly long payload;
        static Stream Open()=>typeof(R4Navigation).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidDataException("Missing R4 cockpit atlas.");
        internal Atlas()
        {
            using var reader=new BinaryReader(Open());
            if(Encoding.ASCII.GetString(reader.ReadBytes(8))!="R4ATLAS1")throw new InvalidDataException("Invalid R4 atlas header.");
            var spec=JsonSerializer.Deserialize<Manifest>(reader.ReadBytes(reader.ReadInt32()))!;
            payload=reader.BaseStream.Position;
            Pages=spec.Pages.ToDictionary(p=>p.Key,StringComparer.Ordinal);
            Zones=spec.Zones.ToDictionary(p=>p.Key,StringComparer.OrdinalIgnoreCase);
            Worlds=spec.Worlds;
            PlaceNames=spec.PlaceNames;
            EnglishLegendWidths=spec.EnglishLegendWidths;
        }
        internal void Paint(Texture2D texture,string key,bool final)
        {
            var p=Pages[key];
            using var reader=new BinaryReader(Open());
            reader.BaseStream.Position=payload+p.Offset;
            using var bytes=new MemoryStream(reader.ReadBytes(p.Bytes),false);
            using var gzip=new GZipStream(bytes,CompressionMode.Decompress);
            using var pixels=new MemoryStream();
            gzip.CopyTo(pixels);
            texture.LoadRawTextureData(new Il2CppStructArray<byte>(pixels.ToArray()));
            texture.Apply(false,final);
        }
    }
    static readonly Lazy<Atlas> charts=new(()=>new Atlas());

    internal R4Navigation(Transform shipRoot,Action<UObject> own,Action<Collider,string> register,
        R4Refinished artKit)
    {
        this.own=resource=>{
            if(resource!=null){
                resource.hideFlags|=HideFlags.DontUnloadUnusedAsset;
                own(resource);
            }
        };
        board=Child(shipRoot,"航图台");
        board.localPosition=Center;
        board.localRotation=Quaternion.LookRotation(-Normal,Top);
        Transform Hardware(string name,string part,Vector3 offset){
            var drawing=artKit.Add(board,name,part);
            drawing.shadowCastingMode=ShadowCastingMode.Off;
            drawing.transform.localPosition=offset;
            return drawing.transform;
        }
        Hardware("铸座","chart casting",new Vector3(0,0,-.004f));
        Hardware("航图圆弧黄铜压边","chart bezel",new Vector3(ScreenX,0,0));
        screen=Texture("活动航图",1024,640);
        pageInk=Print("活动图纸",screen);
        var face=Face("地图",ScreenWidth,ScreenHeight,pageInk);
        face.localPosition=new Vector3(ScreenX,0,ScreenDepth);
        // World-map whitespace and the regional header are also clickable.
        // Put the backing trigger behind every control printed on the paper.
        var paperBack=Child(board,"整张图纸");
        paperBack.localPosition=new Vector3(ScreenX,0,ScreenDepth+.0025f);
        Pick(paperBack,"map.board",ScreenWidth,ScreenHeight,register);
        foreach(var (key,id,y) in new[]{("world-key","map.world",.201f),("region-key","map.region",.106f),
            ("legend-key","map.legend",-.010f),("plus-key","map.zoom.in",-.105f),("minus-key","map.zoom.out",-.200f)}){
            Hardware(id+" · 底座","chart key mount",new Vector3(-.436f,y,-.017f));
            Hardware(id+" · 键帽","chart key cap",new Vector3(-.436f,y,-.027f));
            var tex=Texture(key,256,128,TextureFormat.RGBA32);
            PaintCockpitLettering(tex,key);
            var lettering=Ink(id+" · 印字",Color.white,3000);
            lettering.mainTexture=tex;
            var keyFace=Face(id,.122f,.067f,lettering);
            keyFace.localPosition=new Vector3(-.436f,y,-.029f);
            var keyCollider=Pick(keyFace,id,.135f,.083f,register);
            if(id is "map.legend" or "map.zoom.in" or "map.zoom.out")
                chartKeys.Add(keyCollider);
        }
        foreach(var (key,specs) in charts.Value.Worlds){
            var group=Child(board,"图内选区 · "+key);
            foreach(var h in specs){
                var r=h.Rect;
                var target=Child(group,h.Key);
                target.localPosition=ScreenPoint(r[0],r[1],TextDepth);
                Pick(target,"map.page."+h.Key,ScreenWidth*r[2],ScreenHeight*r[3],register);
            }
            group.gameObject.SetActive(false);
            hitGroups.Add(key,group.gameObject);
        }
        arrow=Child(board,"人物位置与朝向");
        var edging=Finish("定位针 · 描边",new Color(.97f,.94f,.82f),0,.25f);
        var red=Finish("定位针 · 红漆",new Color(.70f,.055f,.025f),.08f,.29f);
        Pointer(arrow,1f,edging);
        Pointer(arrow,.72f,red).localPosition=Vector3.back*.0004f;
        arrow.gameObject.SetActive(false);
        BuildMapLayers(register);
        Tick();
    }

    static Transform Child(Transform parent,string name)
    {
        var t=new GameObject(name).transform;
        t.SetParent(parent,false);
        return t;
    }

    static Vector3 ScreenPoint(float u,float v,float depth)=>
        new(ScreenX+(u-.5f)*ScreenWidth,(v-.5f)*ScreenHeight,depth);

    Collider Pick(Transform t,string id,float w,float h,Action<Collider,string> register)
    {
        var box=t.gameObject.AddComponent<BoxCollider>();
        box.isTrigger=true;box.size=new Vector3(w,h,.004f);
        chartPicks.Add(new ChartPick(box,id,board.InverseTransformPoint(t.position),w*.5f,h*.5f));
        register(box,id);
        return box;
    }

    Material Finish(string name,Color color,float metal,float gloss)
    {
        var material=new Material(Shader.Find("Legacy Shaders/VertexLit")??Shader.Find("Standard")){name=name,color=color};
        float spec=.06f+metal*.6f;
        if(material.HasProperty("_SpecColor"))material.SetColor("_SpecColor",new Color(spec,spec*.94f,spec*.83f));
        if(material.HasProperty("_Shininess"))material.SetFloat("_Shininess",gloss);
        own(material);
        return material;
    }

    Material Print(string name,Texture2D texture)
    {
        var mat=new Material(Shader.Find("Legacy Shaders/Diffuse")??Shader.Find("Standard")){
            name=name,color=Color.white,mainTexture=texture};
        own(mat);
        return mat;
    }

    Material Ink(string name,Color pigment,int queue)
    {
        var shader=Shader.Find("Legacy Shaders/Transparent/Diffuse")
            ??Shader.Find("Legacy Shaders/Transparent/VertexLit")??Shader.Find("Sprites/Default");
        var material=new Material(shader){name=name,color=pigment,renderQueue=queue};
        own(material);
        return material;
    }

    Texture2D Texture(string name,int w,int h,TextureFormat format=TextureFormat.DXT1)
    {
        var tex=new Texture2D(w,h,format,true,false){name=name,anisoLevel=8,
            filterMode=FilterMode.Trilinear,wrapMode=TextureWrapMode.Clamp};
        own(tex);return tex;
    }

    Transform Geometry(Transform parent,string name,Vector3[] points,int[] faces,Vector2[] uv,Material mat,Vector3[]? normals=null)
    {
        var mesh=new Mesh{name=name};
        own(mesh);
        mesh.vertices=new Il2CppStructArray<Vector3>(points);
        mesh.triangles=new Il2CppStructArray<int>(faces);
        if(uv.Length!=0)mesh.uv=new Il2CppStructArray<Vector2>(uv);
        if(normals==null)mesh.RecalculateNormals();else mesh.normals=new Il2CppStructArray<Vector3>(normals);
        mesh.RecalculateBounds();mesh.UploadMeshData(true);
        var t=Child(parent,name);
        t.gameObject.AddComponent<MeshFilter>().sharedMesh=mesh;
        var renderer=t.gameObject.AddComponent<MeshRenderer>();
        renderer.sharedMaterial=mat;renderer.shadowCastingMode=ShadowCastingMode.Off;
        return t;
    }

    Transform Face(string name,float width,float height,Material mat)
    {
        float x=width*.5f,y=height*.5f;
        return Geometry(board,name,new[]{new Vector3(-x,-y,0),new Vector3(x,-y,0),new Vector3(x,y,0),new Vector3(-x,y,0)},
            new[]{0,2,1,0,3,2},new[]{new Vector2(0,0),new Vector2(1,0),new Vector2(1,1),new Vector2(0,1)},mat);
    }

    Transform Pointer(Transform parent,float scale,Material mat)
    {
        float r=.015f*scale;
        return Geometry(parent,mat.name,new[]{new Vector3(0,r,0),new Vector3(-r*.72f,-r*.82f,0),
            new Vector3(0,-r*.40f,0),new Vector3(r*.72f,-r*.82f,0)},new[]{0,2,1,0,3,2},
            Array.Empty<Vector2>(),mat);
    }

    internal void Select(string action)
    {
        if(SelectMapControl(action))return;
        if(action=="map.world"){
            followCurrent=false;
            var far=page!=null && charts.Value.Zones.TryGetValue(page,out var z) ? z.Far : current?.Far==true;
            Show(far?"far":"core");
        }else if(action=="map.region"){
            followCurrent=true;
            Show(current?.Key??"core");
            ResetChartView();
        }else if(action.StartsWith("map.page.",StringComparison.Ordinal)){
            var key=action.Substring(9);
            if(page==null || !charts.Value.Worlds.TryGetValue(PageInLanguage(page),out var hits) || !hits.Any(h=>h.Key==key))return;
            followCurrent=false;
            Show(key);
        }else return;
        due=0;
    }

    void Show(string key)
    {
        if(page==key)return;
        PaintPage(key);
        page=key;
        playerOnChart=null;
        arrow.gameObject.SetActive(false);
        OpenChart(key);
    }

    void PaintPage(string key)
    {
        if(liveZone?.Key==key){
            pageInk.mainTexture=Texture2D.whiteTexture;pageInk.color=new Color32(185,177,153,255);
        }else{
            charts.Value.Paint(screen,PageInLanguage(key),false);
            pageInk.mainTexture=screen;pageInk.color=Color.white;
        }
        foreach(var (id,group) in hitGroups)group.SetActive(id==PageInLanguage(key));
    }

    Zone? FindZone(string? name)
    {
        if(string.IsNullOrEmpty(name))return null;
        const string sandbox="_SANDBOX";
        if(name.EndsWith(sandbox,StringComparison.OrdinalIgnoreCase))name=name[..^sandbox.Length];
        if(name.Equals("BlackrockPrisonSurvivalZone",StringComparison.OrdinalIgnoreCase))name="BlackrockRegion";
        return charts.Value.Zones.GetValueOrDefault(name);
    }

    internal void Tick(bool seated=false)
    {
        float now=Time.unscaledTime;
        if(now<due)return;
        due=now+.16f;
        var active=GameManager.m_ActiveScene;
        var map=InterfaceManager.GetPanel<Panel_Map>();
        if(scene!=active || current==null){
            if(scene!=active){
                ClearSelection();
                markersDirty=true;
                nextSnapshot=0;
            }
            scene=active;
            var native=map?.GetMapNameOfCurrentScene();
            current=FindZone(active)??FindZone(native);
            if(current==null && !string.IsNullOrEmpty(active)){
                var parent=InterfaceManager.GetRegionForScene(native??active);
                current=FindZone(parent);
                if(current==null && !string.IsNullOrEmpty(parent))current=FindZone(map?.GetMapNameOfScene(parent));
            }
            current??=FindLiveZone(map,active,native);
        }
        FinishLiveChart();
        if(followCurrent)Show(current?.Key??"core");
        var actor=GameManager.GetPlayerTransform();
        if(selectedChart!=null && actor!=null && (board.position-actor.position).sqrMagnitude<144f)
            RefreshMarkers(map);
        RefreshSelection();
        if(current==null || page!=current.Key || actor==null || GameManager.GetWeatherComponent()?.IsIndoorScene()!=false){
            playerOnChart=null;
            if(arrow.gameObject.activeSelf)arrow.gameObject.SetActive(false);
            return;
        }
        // These are native read-only zone projections. No native map is opened,
        // explored, panned, reset or paused to obtain a chart or an arrow.
        var heading=seated ? board.parent.rotation : actor.rotation;
        Vector3 pos;
        Quaternion rotation;
        if(map!=null){
            pos=map.WorldPositionToMapPosition(current.Key,actor.position);
            rotation=map.WorldRotationToMapRotation(current.Key,heading);
        }else{
            // The native UI can be streamed out. Use its serialized zone specification
            // and 300-unit reference half width while the map panel doesn't exist.
            var delta=actor.position;
            var survey=Quaternion.AngleAxis(current.Angle,Vector3.forward);
            pos=survey*new Vector3((delta.x-current.Center[0])*300/current.Radius[0],
                (delta.z-current.Center[1])*300/current.Radius[1],0);
            rotation=Quaternion.AngleAxis(current.Angle-heading.eulerAngles.y,Vector3.forward);
        }
        playerOnChart=pos;playerHeading=rotation;PositionArrow();
    }

    void PositionArrow()
    {
        if(selectedChart==null || !playerOnChart.HasValue)return;
        var pos=playerOnChart.Value;var r=selectedChart.MapRect;
        var uv=MapToView(selectedChart,pos.x,pos.y);
        float u=uv.x,v=uv.y;
        bool onSheet=Mathf.Abs(u-r[0])<=r[2]*.5f-.009f && Mathf.Abs(v-r[1])<=r[3]*.5f-.015f;
        if(arrow.gameObject.activeSelf!=onSheet)arrow.gameObject.SetActive(onSheet);
        if(!onSheet)return;
        arrow.localPosition=ScreenPoint(u,v,PointerDepth);
        arrow.localRotation=playerHeading;
    }
}
