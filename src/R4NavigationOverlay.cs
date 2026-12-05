using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;

namespace TTAirship;

internal sealed partial class R4Navigation
{
    enum Layer { Other, Resource, Structure, Corpse, Cache, Spray }
    sealed record StaticPlace(string Loc,string Sprite,float X,float Y,string Kind,string? Name,int IconType,float? Angle);
    sealed record ObjectAtlas(int Width,int Height,Dictionary<string,int[]> Sprites,Dictionary<string,StaticPlace[]> Regions);
    sealed record DrawPoint(string Loc,string Sprite,string Label,float X,float Y,Layer Layer,bool Text,bool Personal,
        float Angle,float AreaX=0,float AreaY=0,bool Big=false,R4AirRoutes.Endpoint? Airway=null);
    sealed record Pin(float U,float V,float Width,float Height,string Label,int Count,DrawPoint? Point=null,bool IsLabel=false,
        Func<float,float,bool>? VisibleInk=null);
    static readonly (string Key,string Label,string English,Layer Layer)[] filterRows={
        ("resource","资源","Resources",Layer.Resource),("structure","建筑","Structures",Layer.Structure),
        ("corpse","尸体","Corpses",Layer.Corpse),("cache","石堆储物箱","Rock Caches",Layer.Cache),
        ("spray","喷漆标记","Spray Markers",Layer.Spray)};
    readonly HashSet<Layer> visible=new(Enum.GetValues<Layer>());
    readonly Dictionary<Layer,Transform> ticks=new();
    readonly List<Pin> pins=new();
    readonly Dictionary<string,string> placeNames=new(StringComparer.Ordinal);
    readonly List<DrawPoint> points=new();
    ObjectAtlas symbolIndex=null!;
    Zone? selectedChart;
    Transform chartControls=null!,chartFace=null!,legend=null!;
    readonly List<Collider> chartKeys=new();
    Material chartInk=null!;
    Texture2D chartPaper=null!;
    Mesh symbols=null!,leaders=null!;
    Vector2 focus=new(.5f,.5f), zoomAnchor=new(.5f,.5f);
    const float DefaultZoom=1.25f;
    float zoom=DefaultZoom;
    float nextSnapshot,nextFullSnapshot;
    bool markersDirty=true;
    IntPtr markerListPointer;
    int markerVersion=-1;

    internal int FilterMask
    {
        get {
            int mask=0;
            for(int i=0;i<filterRows.Length;i++)if(visible.Contains(filterRows[i].Layer))mask|=1<<i;
            return mask;
        }
        set {
            if(FilterMask==(value&31))return;
            for(int i=0;i<filterRows.Length;i++){
                var layer=filterRows[i].Layer;
                bool show=(value&(1<<i))!=0;
                if(show)visible.Add(layer);else visible.Remove(layer);
                ticks[layer].gameObject.SetActive(show);
            }
            DrawMap();
        }
    }

    static Vector3 PixelPoint(float x,float y,float depth)=>ScreenPoint(x/1024f,1-y/640f,depth);

    void BuildMapLayers(Action<Collider,string> register)
    {
        chartControls=Child(board,"航图图例与选区");
        chartPaper=Texture("全幅地形图",1536,1536);
        chartInk=Print("航图墨迹",chartPaper);
        var r=charts.Value.Zones.Values.First().MapRect;
        chartFace=Face("地区图幅",ScreenWidth*r[2],ScreenHeight*r[3],chartInk);
        chartFace.SetParent(chartControls,false);
        chartFace.localPosition=ScreenPoint(r[0],r[1],TerrainDepth);
        Pick(chartFace,"map.surface",ScreenWidth*r[2],ScreenHeight*r[3],register);

        legend=Child(chartControls,"图例插页");
        var card=Texture("分类图例",256,256,TextureFormat.RGBA32);
        PaintCockpitLettering(card,"legend-card");
        const float px=ScreenWidth/1024;
        const int cardLeft=9,cardTop=45;
        var legendInk=Ink("图例印字",Color.white,3002);
        legendInk.mainTexture=card;
        var sheet=Face("图例印字",256*px,256*px,legendInk);
        sheet.SetParent(legend,false);
        sheet.localPosition=PixelPoint(cardLeft+128,cardTop+128,LegendDepth);
        var selectionInk=Ink("图例勾选",new Color(.11f,.20f,.09f),3003);
        for(int lang=0;lang<2;lang++){
            filterTargets[lang]=Child(legend,lang==0?"中文":"English").gameObject;
            filterTargets[lang].SetActive(lang==(chartEnglish?1:0));
        }
        for(int i=0;i<filterRows.Length;i++){
            var row=filterRows[i];
            float y=cardTop+18+i*33;
            for(int lang=0;lang<2;lang++){
                float rowWidth=lang==0?32+21*row.Label.Length+5:charts.Value.EnglishLegendWidths[i];
                var button=Child(filterTargets[lang].transform,row.Key);
                button.localPosition=PixelPoint(cardLeft+rowWidth*.5f,y,LegendDepth-.0008f);
                Pick(button,"map.filter."+row.Key,rowWidth*px,29*px,register);
            }
            var tick=Geometry(legend,"勾选 · "+row.Label,
                new[]{new Vector3(-10*px,0,0),new Vector3(-6*px,3*px,0),new Vector3(-1*px,-2*px,0),
                    new Vector3(9*px,10*px,0),new Vector3(12*px,7*px,0),new Vector3(-1*px,-9*px,0)},
                new[]{0,1,2,0,2,5,2,3,4,2,4,5},Array.Empty<Vector2>(),selectionInk);
            tick.localScale=new Vector3(.65f,.65f,1);
            tick.localPosition=PixelPoint(cardLeft+16,y,LegendDepth-.0004f);
            ticks.Add(row.Layer,tick);
        }
        legend.gameObject.SetActive(false);
        BuildSymbolMesh();
        chartControls.gameObject.SetActive(false);
    }

    void BuildSymbolMesh()
    {
        using var raw=typeof(R4Navigation).Assembly.GetManifestResourceStream("TTAirship.R4NavigationObjects.bin")
            ??throw new InvalidDataException("Missing native map symbol pack.");
        using var reader=new BinaryReader(raw,Encoding.UTF8,true);
        if(Encoding.ASCII.GetString(reader.ReadBytes(8))!="R4MAPOBJ")throw new InvalidDataException("Invalid native map symbol pack.");
        symbolIndex=JsonSerializer.Deserialize<ObjectAtlas>(reader.ReadBytes(reader.ReadInt32()))!;
        using var zip=new GZipStream(raw,CompressionMode.Decompress);
        using var bytes=new MemoryStream();zip.CopyTo(bytes);
        FitSymbolsToInk(symbolIndex,bytes.GetBuffer());
        var texture=new Texture2D(symbolIndex.Width,symbolIndex.Height,TextureFormat.RGBA32,true,false){
            name="原版航图图标",wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Trilinear,anisoLevel=4};
        own(texture);
        // Copy into the full native allocation and regenerate lower mips on Apply.
        int fullBytes=0;
        for(int mip=0;mip<texture.mipmapCount;mip++)fullBytes+=4*Math.Max(1,symbolIndex.Width>>mip)*Math.Max(1,symbolIndex.Height>>mip);
        var pixels=new byte[fullBytes];
        Buffer.BlockCopy(bytes.GetBuffer(),0,pixels,0,checked((int)bytes.Length));
        // The native UI tints white silhouettes through vertex colour. On a
        // lit surface pigment belongs in the albedo; keep coloured spray icons.
        foreach(var (sprite,rect) in symbolIndex.Sprites){
            if(sprite.Contains("SprayPaint",StringComparison.OrdinalIgnoreCase))continue;
            for(int y=0;y<rect[3];y++){
                int offset=((symbolIndex.Height-1-rect[1]-y)*symbolIndex.Width+rect[0])*4;
                for(int x=0;x<rect[2];x++,offset+=4){
                    pixels[offset]=(byte)(pixels[offset]*47/255);
                    pixels[offset+1]=(byte)(pixels[offset+1]*42/255);
                    pixels[offset+2]=(byte)(pixels[offset+2]*33/255);
                }
            }
        }
        InstallAirwayInk(symbolIndex,bytes.GetBuffer(),pixels);
        CacheSymbolInk(symbolIndex,pixels);
        texture.LoadRawTextureData(new Il2CppStructArray<byte>(pixels));texture.Apply(true,true);
        var ink=Ink("原版地图符号",Color.white,3000);
        ink.mainTexture=texture;
        symbols=new Mesh{name="本页符号"};symbols.MarkDynamic();own(symbols);
        var layer=Child(chartControls,"地图图元");
        layer.gameObject.AddComponent<MeshFilter>().sharedMesh=symbols;
        var renderer=layer.gameObject.AddComponent<MeshRenderer>();
        renderer.sharedMaterial=ink;renderer.shadowCastingMode=ShadowCastingMode.Off;renderer.receiveShadows=true;
        leaders=new Mesh{name="地名引线"};leaders.MarkDynamic();own(leaders);
        var lines=Child(chartControls,"地名引线");
        lines.gameObject.AddComponent<MeshFilter>().sharedMesh=leaders;
        var lineRenderer=lines.gameObject.AddComponent<MeshRenderer>();
        lineRenderer.sharedMaterial=Finish("地名细墨线",new Color(.22f,.20f,.16f),0,.04f);
        lineRenderer.shadowCastingMode=ShadowCastingMode.Off;
    }

    void OpenChart(string key)
    {
        ClearSelection();
        charts.Value.Zones.TryGetValue(key,out selectedChart);
        if(liveZone?.Key==key)selectedChart=liveZone;
        chartControls.gameObject.SetActive(selectedChart!=null);
        foreach(var item in chartKeys)item.enabled=selectedChart!=null;
        legend.gameObject.SetActive(false);
        points.Clear();pins.Clear();labelAnchors.Clear();symbols.Clear();
        printLabels.Clear();
        if(selectedChart==null)return;
        if(selectedChart==liveZone){
            chartInk.mainTexture=liveTerrain!=null?liveTerrain:Texture2D.whiteTexture;
            chartInk.color=liveTerrain!=null?Color.white:new Color32(185,177,153,255);
        }else{
            charts.Value.Paint(chartPaper,key+".chart",false);
            chartInk.mainTexture=chartPaper;chartInk.color=Color.white;
        }
        ResetChartView();
        markerListPointer=IntPtr.Zero;markerVersion=-1;markersDirty=true;nextSnapshot=0;
    }

    void ResetChartView()
    {
        if(selectedChart==null)return;
        focus=new Vector2(.5f,.5f);
        var actor=GameManager.GetPlayerTransform();
        var map=InterfaceManager.GetPanel<Panel_Map>();
        if(current?.Key==selectedChart.Key && actor!=null && map!=null){
            var pos=map.WorldPositionToMapPosition(selectedChart.Key,actor.position);
            focus=new Vector2(.5f+pos.x/selectedChart.WidgetSize[0],.5f+pos.y/selectedChart.WidgetSize[1]);
        }
        zoomAnchor=new Vector2(.5f,.5f);zoom=DefaultZoom;
        var span=Span();
        float insetX=Math.Min(.015f,(1-span.x)*.2f),insetY=Math.Min(.015f,(1-span.y)*.2f);
        focus=new Vector2(Mathf.Clamp(focus.x,span.x/2+insetX,1-span.x/2-insetX),
            Mathf.Clamp(focus.y,span.y/2+insetY,1-span.y/2-insetY));
        UpdateChartView();
    }

    Vector2 Span()=>Span(zoom);

    Vector2 Span(float magnification)
    {
        var r=selectedChart!.MapRect;
        float aspect=ScreenWidth*r[2]*selectedChart.WidgetSize[1]/(ScreenHeight*r[3]*selectedChart.WidgetSize[0]);
        // Full extent is a separate detent. At 1x the chart fills the wide
        // plotting surface and can be slid vertically without distorting it.
        return magnification==0?new Vector2(Math.Max(1f,aspect),Math.Max(1f,1f/aspect)):
            new Vector2(Math.Min(1f,aspect)/magnification,Math.Min(1f,1f/aspect)/magnification);
    }

    void UpdateChartView()
    {
        var scale=Span();focus=Constrain(focus,scale);
        var offset=focus-scale*.5f;
        chartInk.mainTextureScale=scale;chartInk.mainTextureOffset=offset;
        PositionArrow();
        DrawMap();
    }

    static Vector2 Constrain(Vector2 value,Vector2 span)
    {
        float x=Math.Min(.5f,span.x*.5f),y=Math.Min(.5f,span.y*.5f);
        return new Vector2(Mathf.Clamp(value.x,x,1-x),Mathf.Clamp(value.y,y,1-y));
    }

    internal bool CanPan=>selectedChart!=null && zoom>0;

    internal Vector2 Pan(Vector2 delta)
    {
        if(selectedChart==null || zoom==0 || (delta.x==0 && delta.y==0))return default;
        var r=selectedChart.MapRect;var span=Span();
        var target=Constrain(new Vector2(focus.x-delta.x*span.x/(r[2]*ScreenWidth),
            focus.y-delta.y*span.y/(r[3]*ScreenHeight)),span);
        if(target.x==focus.x && target.y==focus.y)return default;
        var moved=new Vector2((focus.x-target.x)*r[2]*ScreenWidth/span.x,
            (focus.y-target.y)*r[3]*ScreenHeight/span.y);
        focus=target;UpdateChartView();
        return moved;
    }

    Vector2 SheetFraction(Vector2 local)
    {
        var r=selectedChart!.MapRect;
        return new Vector2(.5f+((local.x-ScreenX)/ScreenWidth+.5f-r[0])/r[2],
            .5f+(local.y/ScreenHeight+.5f-r[1])/r[3]);
    }

    void Zoom(int direction,Vector2 anchor)
    {
        if(selectedChart==null || direction==0)return;
        float target=direction>0
            ? zoom switch{0=>1,1=>DefaultZoom,DefaultZoom=>2,_=>4}
            : zoom switch{4=>2,2=>DefaultZoom,DefaultZoom=>1,_=>0};
        if(target==zoom)return;
        var before=Span();zoom=target;var after=Span();
        focus.x+=(Mathf.Clamp(anchor.x,0,1)-.5f)*(before.x-after.x);
        focus.y+=(Mathf.Clamp(anchor.y,0,1)-.5f)*(before.y-after.y);
        UpdateChartView();
    }

    bool SelectMapControl(string action)
    {
        if(selectedChart==null)return false;
        if(action.StartsWith("map.filter.",StringComparison.Ordinal)){
            foreach(var row in filterRows){
                if(action.Substring(11)!=row.Key)continue;
                if(!visible.Remove(row.Layer))visible.Add(row.Layer);
                ticks[row.Layer].gameObject.SetActive(visible.Contains(row.Layer));DrawMap();break;
            }
            return true;
        }
        if(action=="map.surface")return true;
        if(action=="map.legend")legend.gameObject.SetActive(!legend.gameObject.activeSelf);
        else if(action=="map.zoom.in")Zoom(1,zoomAnchor);
        else if(action=="map.zoom.out")Zoom(-1,zoomAnchor);
        else return false;
        return true;
    }

    Vector2 MapToView(Zone z,float x,float y)
    {
        var r=z.MapRect;
        var span=Span();
        return new Vector2(r[0]+r[2]*(.5f+x/z.WidgetSize[0]-focus.x)/span.x,
            r[1]+r[3]*(.5f+y/z.WidgetSize[1]-focus.y)/span.y);
    }

    internal string? Hint(string id,Vector3 world)
    {
        if(id=="map.world")return L10n.Pick("世界地图","World map");
        if(id=="map.region")return L10n.Pick("地区地图","Regional map");
        if(id=="map.page.core")return L10n.Pick("大熊岛","Great Bear Island");
        if(id=="map.page.far")return L10n.Pick("遥远领地","Far Territory");
        if(id.StartsWith("map.page.",StringComparison.Ordinal))return charts.Value.Zones.TryGetValue(id.Substring(9),out var zone)
            ?L10n.Pick(zone.Label,zone.EnglishLabel):L10n.Pick("地区详图","Regional map");
        if(selectedChart==null)return null;
        if(id=="map.zoom.in")return L10n.Pick("放大","Zoom in");
        if(id=="map.zoom.out")return L10n.Pick("缩小","Zoom out");
        if(id=="map.legend")return L10n.Pick("图例","Legend");
        foreach(var row in filterRows){
            if(id=="map.filter."+row.Key)return L10n.Pick(row.Label,row.English);
        }
        if(id!="map.surface")return null;
        var hit=board.InverseTransformPoint(world);
        float u=(hit.x-ScreenX)/ScreenWidth+.5f,v=hit.y/ScreenHeight+.5f;
        zoomAnchor=SheetFraction(new Vector2(hit.x,hit.y));
        var best=HitPin(u,v);
        return best==null?L10n.Pick("航图","Navigation chart"):best.Count>1?$"{best.Label} ×{best.Count}":best.Label;
    }
}
