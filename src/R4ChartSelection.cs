using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering;

namespace TTAirship;

internal sealed partial class R4Navigation
{
    const float ChartPixel=ScreenWidth/1024f;
    const float SelectionHeight=40f;
    DrawPoint? selectedPoint,mutedSelectionName;
    Vector2 selectionAnchor,selectionTarget;
    bool selectionOnSheet,selectionHasTarget,selectionDistanceOnly;
    Rect selectionTextBounds,nameInkBounds,metersInkBounds;
    Pin? selectedNamePin,selectedMetersPin;
    Transform? selectionLayer;
    Mesh? selectionLetters;
    readonly SymbolBatch selectionText=new();
    int selectionFontVersion=-1,selectionMeters=int.MinValue;
    string? selectionName;

    Pin? HitPin(float u,float v)
    {
        if(selectedChart==null)return null;
        var bounds=selectedChart.MapRect;
        if(Math.Abs(u-bounds[0])>bounds[2]/2 || Math.Abs(v-bounds[1])>bounds[3]/2)return null;
        if(selectedPoint!=null && selectionOnSheet && selectionLayer?.gameObject.activeSelf==true){
            bool Contains(Pin? line)=>line!=null && Math.Abs(line.U-u)<=line.Width && Math.Abs(line.V-v)<=line.Height;
            if(Contains(selectedNamePin))return selectedNamePin;
            if(Contains(selectedMetersPin))return selectedMetersPin;
        }
        Pin? best=null;
        int bestRank=int.MaxValue;float nearest=float.PositiveInfinity;
        foreach(var pin in pins){
            if(pin.Point==null || pin.Width<=0 || pin.Height<=0)continue;
            if(pin.IsLabel && SamePrintedPlace(pin.Point,mutedSelectionName))continue;
            float dx=(pin.U-u)/pin.Width,dy=(pin.V-v)/pin.Height;
            float d=dx*dx+dy*dy;
            bool hit=pin.VisibleInk!=null?pin.VisibleInk(u,v):
                pin.IsLabel?Math.Abs(dx)<=1 && Math.Abs(dy)<=1:d<=1;
            if(!hit)continue;
            int rank=pin.Point.Airway!=null?0:pin.Count>1?2:1;
            if(rank>bestRank || rank==bestRank && d>=nearest)continue;
            bestRank=rank;nearest=d;best=pin;
        }
        return best;
    }

    internal void SelectPoint(Vector3 world)
    {
        if(selectedChart==null){ClearSelection();return;}
        var hit=board.InverseTransformPoint(world);
        var pin=HitPin((hit.x-ScreenX)/ScreenWidth+.5f,hit.y/ScreenHeight+.5f);
        if(pin?.Point==null || pin.Count!=1){ClearSelection();return;}
        if(pin.Point==selectedPoint)return;
        selectedPoint=pin.Point;
        selectionHasTarget=false;
        RefreshSelection(true);
    }

    internal void ClearSelection()
    {
        selectedPoint=null;selectionHasTarget=selectionOnSheet=false;
        selectedNamePin=selectedMetersPin=null;
        MuteSelectionName(null);
        if(selectionLayer!=null && selectionLayer.gameObject.activeSelf)selectionLayer.gameObject.SetActive(false);
    }

    static bool SamePrintedPlace(DrawPoint? a,DrawPoint? b)=>a!=null && b!=null &&
        (a==b || a.Loc==b.Loc && a.Label==b.Label && Math.Abs(a.X-b.X)<.05f && Math.Abs(a.Y-b.Y)<.05f);

    void MuteSelectionName(DrawPoint? next)
    {
        if(mutedSelectionName==next)return;
        var prior=mutedSelectionName;mutedSelectionName=next;
        if(lettering!=null && printLabels.Any(line=>SamePrintedPlace(line.Point,prior) || SamePrintedPlace(line.Point,next)))
            PaintChartText();
    }

    // A prison courtyard can use the Blackrock page while loading its own
    // scene. Only the endpoint's actual scene owns its distance coordinates.
    static bool SameSelectionScene(string? active,string expected)=>string.Equals(active,expected,StringComparison.OrdinalIgnoreCase) ||
        string.Equals(active,expected+"_SANDBOX",StringComparison.OrdinalIgnoreCase);

    static Vector2 TargetXZ(Zone zone,DrawPoint point,Panel_Map? map)
    {
        if(point.Airway is {} endpoint)return new Vector2(endpoint.Gate.X,endpoint.Gate.Z);
        if(map!=null){
            // The two native routines use different units. The forward result
            // is in 300-unit map coordinates; the inverse takes fractions of radius.
            map.MapPositionToWorldPosition(zone.Key,new Vector2(point.X/300f,point.Y/300f),0,out var native,out _);
            return new Vector2(native.x,native.z);
        }
        // Exact inverse of this chart atlas's native 300-unit projection.
        float rad=-zone.Angle*Mathf.Deg2Rad,c=MathF.Cos(rad),s=MathF.Sin(rad);
        return new Vector2(zone.Center[0]+(c*point.X-s*point.Y)*zone.Radius[0]/300f,
            zone.Center[1]+(s*point.X+c*point.Y)*zone.Radius[1]/300f);
    }

    internal void RefreshSelection(bool chartChanged=false)
    {
        var p=selectedPoint;var zone=selectedChart;
        if(p==null || zone==null)return;
        var r=zone.MapRect;
        var window=new Rect((r[0]-r[2]*.5f)*1024,(r[1]-r[3]*.5f)*640,r[2]*1024,r[3]*640);
        if(chartChanged){
            if(!visible.Contains(p.Layer)){ClearSelection();return;}
            if(!points.Contains(p)){
                // A freshly translated point has a new label but still marks
                // the same destination. Personal names identify user markers.
                var previous=p;
                p=points.Find(next=>next.Loc==previous.Loc && next.Sprite==previous.Sprite &&
                    next.X==previous.X && next.Y==previous.Y && next.Layer==previous.Layer &&
                    next.Personal==previous.Personal && (!next.Personal || next.Label==previous.Label));
                if(p==null){ClearSelection();return;}
                selectedPoint=p;selectionHasTarget=false;
            }
            var at=MapToView(zone,p.X,p.Y);
            selectionAnchor=new Vector2(at.x*1024,at.y*640);
            if(p.Airway!=null){
                // This slot is already printed on the moving sheet. Selection adds only the second line.
                selectionOnSheet=airwayLabels.TryGetValue(p,out selectionTextBounds);
                MuteSelectionName(null);
            }else{
                PositionSelectedPlace(p,at,window);
                MuteSelectionName(selectionOnSheet?p:null);
            }
        }
        if(!selectionOnSheet || chartTextPending || !chartTextDisplay.Ready){
            if(selectionLayer!=null && selectionLayer.gameObject.activeSelf)selectionLayer.gameObject.SetActive(false);
            return;
        }
        int meters=-1;
        if(SameSelectionScene(GameManager.m_ActiveScene,p.Airway?.Scene??(zone==liveZone?scene??zone.Key:zone.Key))){
            if(!selectionHasTarget){
                selectionTarget=TargetXZ(zone,p,InterfaceManager.GetPanel<Panel_Map>());
                selectionHasTarget=float.IsFinite(selectionTarget.x) && float.IsFinite(selectionTarget.y);
            }
            if(selectionHasTarget){
                var hull=board.parent.position;
                float dx=hull.x-selectionTarget.x,dz=hull.z-selectionTarget.y;
                float distance=MathF.Sqrt(dx*dx+dz*dz);
                meters=p.Airway!=null?(int)MathF.Ceiling(distance):(int)MathF.Round(distance,MidpointRounding.AwayFromZero);
            }
        }
        if(!chartChanged && selectionLayer!=null && selectionLayer.gameObject.activeSelf &&
            meters==selectionMeters && selectionFontVersion==chartFontVersion && !fontAtlas.Dirty)return;
        PaintSelection(p.Label,meters,p.Airway!=null);
    }

    void PositionSelectedPlace(DrawPoint p,Vector2 at,Rect window)
    {
        var symbolBounds=new Rect(selectionAnchor.x,selectionAnchor.y-2,0,4);
        if(!p.Text){
            SymbolSize(p,out float halfWidth,out float halfHeight);
            var b=RotatedBounds(at,halfWidth,halfHeight,p.Angle);
            float ex=MathF.Ceiling(b.width/2)+2,ey=MathF.Ceiling(b.height/2)+2;
            symbolBounds=new Rect(selectionAnchor.x-ex,selectionAnchor.y-ey,2*ex,2*ey);
        }
        // For a partially clipped icon the marker renderer also publishes
        // a point on its surviving ink. Only the paper anchor moves.
        var clipped=pins.Find(pin=>pin.Point==p && pin.VisibleInk!=null);
        if(clipped!=null)selectionAnchor=new Vector2(clipped.U*1024,clipped.V*640);
        selectionOnSheet=selectionAnchor.x>=window.xMin && selectionAnchor.x<=window.xMax &&
            selectionAnchor.y>=window.yMin && selectionAnchor.y<=window.yMax;
        if(!selectionOnSheet){
            // An offset name can remain on the sheet when its landmark just left.
            var label=pins.Find(pin=>pin.IsLabel && pin.Point==p);
            if(label!=null){
                selectionAnchor=new Vector2(Mathf.Clamp(label.U*1024,window.xMin,window.xMax),
                    Mathf.Clamp(label.V*640,window.yMin,window.yMax));
                selectionOnSheet=true;
                symbolBounds=new Rect(selectionAnchor.x,selectionAnchor.y-label.Height*640-2,0,label.Height*1280+4);
            }
        }
        if(selectionOnSheet)selectionTextBounds=SelectionLayout(window,p,selectionAnchor,symbolBounds);
    }

    static float SelectionWidth(Rect window,DrawPoint point)=>
        Math.Min(window.width,Math.Clamp(6+point.Label.Sum(c=>c>255?18f:10f),69f,330f));

    Rect SelectionLayout(Rect window,DrawPoint point,Vector2 anchor,Rect symbolBounds)
    {
        float width=SelectionWidth(window,point);
        float half=width*.5f,h=SelectionHeight/2;
        float up=Math.Max(anchor.y,Math.Min(window.yMax,symbolBounds.yMax))+h+3;
        float down=Math.Min(anchor.y,Math.Max(window.yMin,symbolBounds.yMin))-h-3;
        var occupied=new List<Rect>();
        PrintedLine? existing=null;
        foreach(var line in printLabels){
            if(line.Point==null)continue;
            if(SamePrintedPlace(line.Point,point)){existing=line;continue;}
            float x=((line.Center.x-ScreenX)/ScreenWidth+.5f)*1024;
            float y=(line.Center.y/ScreenHeight+.5f)*640;
            occupied.Add(new Rect(x-line.Width/2-2,y-line.Height/2-2,line.Width+4,line.Height+4));
        }
        var icons=new List<Rect>();
        foreach(var pin in pins){
            if(pin.IsLabel)continue;
            icons.Add(new Rect((pin.U-pin.Width)*1024,(pin.V-pin.Height)*640,pin.Width*2048,pin.Height*1280));
        }
        Rect best=default;float bestScore=float.PositiveInfinity;
        bool Consider(float cx,float cy){
            // Keep both lines on the sheet at all zoom levels.
            cx=Mathf.Clamp(cx,window.xMin+half,window.xMax-half);cy=Mathf.Clamp(cy,window.yMin+h,window.yMax-h);
            var box=new Rect(cx-half,cy-h,width,SelectionHeight);
            static float Overlap(Rect a,Rect b)=>Math.Max(0,Math.Min(a.xMax,b.xMax)-Math.Max(a.xMin,b.xMin))*
                Math.Max(0,Math.Min(a.yMax,b.yMax)-Math.Max(a.yMin,b.yMin));
            float score=5000*Overlap(box,symbolBounds);
            foreach(var other in airwayLabels.Values)score+=1000*Overlap(box,other);
            foreach(var (_,ink) in airwaySymbols)score+=1000*Overlap(box,ink);
            foreach(var other in occupied)score+=10*Overlap(box,other);
            foreach(var icon in icons)score+=Overlap(box,icon);
            if(score<bestScore){best=box;bestScore=score;}
            return score==0;
        }
        if(existing is {} name){
            float x=((name.Center.x-ScreenX)/ScreenWidth+.5f)*1024;
            float y=(name.Center.y/ScreenHeight+.5f)*640;
            if(Consider(x,y-10))return best;
        }
        // Among equally clear positions keep the closest one to the landmark.
        foreach(float dx in new[]{0f,-width*.45f,width*.45f}){
            if(Consider(anchor.x+dx,up) || Consider(anchor.x+dx,down))return best;
        }
        if(Consider(anchor.x+half+20,anchor.y))return best;
        Consider(anchor.x-half-20,anchor.y);
        return best;
    }

    void CreateSelectionLayer()
    {
        var layer=Child(chartControls,"选中地点");
        selectionLetters=new Mesh{name="选点文字"};selectionLetters.MarkDynamic();own(selectionLetters);
        layer.gameObject.AddComponent<MeshFilter>().sharedMesh=selectionLetters;
        var renderer=layer.gameObject.AddComponent<MeshRenderer>();renderer.sharedMaterial=typeInk;
        renderer.shadowCastingMode=ShadowCastingMode.Off;renderer.receiveShadows=true;
        selectionLayer=layer;
    }

    void PaintSelection(string name,int meters,bool distanceOnly)
    {
        if(lettering==null || chartTextPending || fontAtlas.Dirty || name.Any(c=>!requestedGlyphs.Contains(c)))PaintChartText();
        if(chartTextPending || !chartTextDisplay.Ready || lettering==null || typeInk==null)return;
        if(selectionLayer==null)CreateSelectionLayer();
        var layer=selectionLayer!;
        var box=selectionTextBounds;float width=box.width;
        layer.localPosition=ScreenPoint((box.xMin+width/2)/1024,(box.yMin+SelectionHeight/2)/640,PointerDepth-.0003f);
        if(selectionName!=name || selectionMeters!=meters || selectionDistanceOnly!=distanceOnly || selectionFontVersion!=chartFontVersion){
            var distance=meters<0?L10n.Pick("其他地区","Other region"):meters.ToString(System.Globalization.CultureInfo.InvariantCulture)+L10n.Pick(" 米"," m");
            selectionText.Clear();
            if(!distanceOnly)AddLine(selectionText,new PrintedLine(name,new Vector3(0,10*ChartPixel,0),18,width-4),glyphs);
            int nameEnd=selectionText.positions.Count;
            nameInkBounds=GlyphBounds(0,nameEnd);
            AddLine(selectionText,new PrintedLine(distance,new Vector3(0,-10*ChartPixel,0),16,width-4),glyphs);
            metersInkBounds=GlyphBounds(nameEnd,selectionText.positions.Count);
            selectionText.Apply(selectionLetters!);
            selectionName=name;selectionMeters=meters;selectionFontVersion=chartFontVersion;
            selectionDistanceOnly=distanceOnly;
        }
        selectedNamePin=PrintedPin(nameInkBounds);selectedMetersPin=PrintedPin(metersInkBounds);
        if(!layer.gameObject.activeSelf)layer.gameObject.SetActive(true);
        Pin? PrintedPin(Rect ink){
            if(ink.width<=0 || ink.height<=0)return null;
            return new Pin((box.xMin+box.width/2+ink.xMin+ink.width/2)/1024,
                (box.yMin+box.height/2+ink.yMin+ink.height/2)/640,ink.width/2048,ink.height/1280,name,1,selectedPoint,true);
        }
    }

    Rect GlyphBounds(int start,int end)
    {
        if(start>=end)return default;
        float left=float.PositiveInfinity,right=float.NegativeInfinity,bottom=float.PositiveInfinity,top=float.NegativeInfinity;
        for(int i=start;i<end;i++){
            var v=selectionText.positions[i];left=Math.Min(left,v.x);right=Math.Max(right,v.x);
            bottom=Math.Min(bottom,v.y);top=Math.Max(top,v.y);
        }
        return new Rect(left/ChartPixel,bottom/ChartPixel,(right-left)/ChartPixel,(top-bottom)/ChartPixel);
    }
}
