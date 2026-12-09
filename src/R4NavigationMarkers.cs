extern alias Il2Cpp;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using NativeRows=Il2Cpp::Il2CppSystem.Collections.Generic.List<Il2Cpp.MapElementSaveData>;

namespace TTAirship;

internal sealed partial class R4Navigation
{
    readonly Dictionary<string,List<DrawPoint>> observed=new(StringComparer.OrdinalIgnoreCase);
    string? airwaySceneOnPage;
    int airwayRevision=-1;
    readonly record struct MapLabel(DrawPoint Point,float X,float Y,float Width,float Height);
    readonly List<MapLabel> labelAnchors=new();
    readonly List<(DrawPoint Point,Rect Ink)> airwaySymbols=new();
    readonly Dictionary<DrawPoint,Rect> airwayLabels=new();
    readonly List<(MapLabel Label,Rect Box,bool Yield)> visibleNames=new();
    readonly SymbolBatch symbolBatch=new();
    readonly SymbolBatch leaderBatch=new();

    static void FitSymbolsToInk(ObjectAtlas atlas,byte[] rgba)
    {
        // HD atlas sprites are padded: a 128-pixel cattail occupies only ~82 pixels
        // vertically, and the car is only ~35 pixels tall. Size by the visible ink.
        foreach(var rect in atlas.Sprites.Values){
            int left=rect[2],top=rect[3],right=-1,bottom=-1;
            for(int y=0;y<rect[3];y++){
                int row=((atlas.Height-1-(rect[1]+y))*atlas.Width+rect[0])*4;
                for(int x=0;x<rect[2];x++){
                    if(rgba[row+4*x+3]<48)continue;
                    left=Math.Min(left,x);right=Math.Max(right,x);top=Math.Min(top,y);bottom=Math.Max(bottom,y);
                }
            }
            if(right<left || bottom<top)continue;
            left=Math.Max(0,left-1);top=Math.Max(0,top-1);right=Math.Min(rect[2]-1,right+1);bottom=Math.Min(rect[3]-1,bottom+1);
            rect[0]+=left;rect[1]+=top;rect[2]=right-left+1;rect[3]=bottom-top+1;
        }
    }

    static Layer StaticLayer(string kind)=>kind switch {
        "resource"=>Layer.Resource,"structure"=>Layer.Structure,"corpse"=>Layer.Corpse,
        "cache"=>Layer.Cache,"spray"=>Layer.Spray,_=>Layer.Other
    };

    string DisplayName(string key,string? custom,Layer layer)
    {
        if(!string.IsNullOrWhiteSpace(custom))return custom;
        if(!string.IsNullOrEmpty(key)){
            if(placeNames.TryGetValue(key,out var cached))return cached;
            var name=PlaceName(key);
            if(!string.IsNullOrWhiteSpace(name) && name!=key)return placeNames[key]=name;
            if(!key.Contains('_'))return key;
        }
        return layer switch {Layer.Cache=>L10n.Pick("石堆储物箱","Rock cache"),Layer.Spray=>L10n.Pick("喷漆标记","Spray marker"),
            Layer.Corpse=>L10n.Pick("尸体","Corpse"),Layer.Structure=>L10n.Pick("建筑","Structure"),
            Layer.Resource=>L10n.Pick("资源","Resource"),_=>L10n.Pick("地图标记","Map marker")};
    }

    void RefreshMarkers(Panel_Map? map)
    {
        var zone=selectedChart;
        if(zone==null)return;
        var routeScene=zone==liveZone?scene??zone.Key:AirwayScene(zone.Key,scene);
        if(airwaySceneOnPage!=routeScene || airwayRevision!=R4AirRoutes.Revision){
            airwaySceneOnPage=routeScene;airwayRevision=R4AirRoutes.Revision;markersDirty=true;
        }
        if((fontAtlas.Dirty || chartTextPending) && chartTextDisplay.Ready){PaintChartText();if(!chartTextPending)RefreshSelection(true);}
        float now=Time.unscaledTime;
        if(!markersDirty && now<nextSnapshot)return;
        nextSnapshot=now+.8f;
        NativeRows? list=null;
        var regions=map?.m_MapElementData;
        if(regions!=null)regions.TryGetValue(zone.Key,out list);
        var address=list?.Pointer??IntPtr.Zero;
        int version=list?._version??-1;
        if(!markersDirty && address==markerListPointer && version==markerVersion && now<nextFullSnapshot)return;
        markerListPointer=address;markerVersion=version;nextFullSnapshot=now+6;

        if(map!=null && regions!=null){
            var raw=new List<DrawPoint>(list?.Count??0);
            if(list!=null){
                var seen=new HashSet<IntPtr>();
                for(int i=0,n=list.Count;i<n;i++)ReadNative(map,list[i],seen,raw);
            }
            observed[zone.Key]=raw;
        }
        var merged=new List<DrawPoint>();
        if(observed.TryGetValue(zone.Key,out var live))merged.AddRange(live);
        var byIdentity=merged.ToLookup(p=>(p.Loc,p.Sprite));
        if(symbolIndex.Regions.TryGetValue(zone.Key,out var fixedPlaces)){
            foreach(var row in fixedPlaces){
                if(row.Kind=="hidden")continue;
                if(byIdentity[(row.Loc,row.Sprite)].Any(p=>MathF.Abs(p.X-row.X)<.05f && MathF.Abs(p.Y-row.Y)<.05f))continue;
                var group=StaticLayer(row.Kind);
                merged.Add(new DrawPoint(row.Loc,row.Sprite,DisplayName(row.Loc,row.Name,group),
                    row.X,row.Y,group,row.Sprite.Length==0,false,row.Angle??float.NaN));
            }
        }
        AddAirways(zone,routeScene,merged);
        if(markersDirty || !points.SequenceEqual(merged)){
            points.Clear();points.AddRange(merged);LayoutNames(zone);DrawMap();
        }
        markersDirty=false;
    }

    void ReadNative(Panel_Map map,MapElementSaveData? row,HashSet<IntPtr> seen,List<DrawPoint> result)
    {
        if(row==null || !seen.Add(row.Pointer) || Panel_Map.IsLegacyUserMarker(row))return;
        if(Panel_Map.IsCluster(row)){
            var members=(row.TryCast<ClusterCell>()??row.m_ClusterCell)?.m_Elements;
            if(members!=null && members.Count>0){
                for(int i=0,n=members.Count;i<n;i++)ReadNative(map,members[i],seen,result);
                return;
            }
        }
        var xy=row.m_PositionOnMap;
        if(!float.IsFinite(xy.x) || !float.IsFinite(xy.y))return;
        string loc=row.m_LocationNameLocID??"",sprite=row.m_SpriteName??"",custom=row.m_CustomName??"";
        // Native Panel_Map.LoadMapElementsForScene puts empty sprites in its independent text pool.
        var group=Layer.Other;
        if(sprite.Length!=0){
            if(Panel_Map.IsRockCache(row))group=Layer.Cache;
            else if(Panel_Map.IsSprayPaint(row))group=Layer.Spray;
            else if(loc.Length!=0 && map.IsStructure(loc))group=Layer.Structure;
            else if(loc.Length!=0 && map.IsCorpse(loc))group=Layer.Corpse;
            else group=Layer.Resource;
        }
        var area=row.m_IsArea?row.m_AreaSizeOnMap:Vector2.zero;
        result.Add(new DrawPoint(loc,sprite,DisplayName(loc,custom,group),xy.x,xy.y,group,
            sprite.Length==0,custom.Length!=0,row.m_DirectionalAngle,area.x,area.y,row.m_BigSprite));
    }

    readonly record struct ClipVertex(float X,float Y,float U,float V);

    // Keep only the alpha of each cropped sprite. Once a chart is destroyed
    // its sprite rectangles and the corresponding masks can be collected.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<int[],byte[]> symbolInk=new();
    static void CacheSymbolInk(ObjectAtlas atlas,byte[] pixels)
    {
        foreach(var rect in atlas.Sprites.Values){
            int w=rect[2],h=rect[3];
            var alpha=new byte[w*h];
            for(int y=0;y<h;y++){
                int row=((atlas.Height-rect[1]-h+y)*atlas.Width+rect[0])*4+3;
                for(int x=0;x<w;x++)alpha[y*w+x]=pixels[row+x*4];
            }
            symbolInk.Add(rect,alpha);
        }
    }

    static Pin? ClippedSymbolPin(DrawPoint point,Vector2 center,float w,float h,int[] rect,Rect bounds,int count)
    {
        if(bounds.width<=0 || bounds.height<=0 || !symbolInk.TryGetValue(rect,out var alpha))return null;
        int rw=rect[2],rh=rect[3];
        float theta=float.IsFinite(point.Angle)?point.Angle*MathF.PI/180:0;
        float cs=MathF.Cos(theta),sn=MathF.Sin(theta);
        float cx=center.x*1024,cy=center.y*640;
        bool OnInk(float x,float y){
            if(x<bounds.xMin || x>bounds.xMax || y<bounds.yMin || y>bounds.yMax)return false;
            float dx=x-cx,dy=y-cy;
            float s=(dx*cs+dy*sn)/(2*w)+.5f,t=(-dx*sn+dy*cs)/(2*h)+.5f;
            if(s<0 || s>1 || t<0 || t>1)return false;
            // Bilinear coverage at the same UV as the clipped, rotated quad.
            float tx=Math.Clamp(s*rw-.5f,0,rw-1),ty=Math.Clamp(t*rh-.5f,0,rh-1);
            int ix=(int)tx,iy=(int)ty,jx=Math.Min(ix+1,rw-1),jy=Math.Min(iy+1,rh-1);
            float fx=tx-ix,fy=ty-iy;
            float a=alpha[iy*rw+ix]*(1-fx)+alpha[iy*rw+jx]*fx;
            float b=alpha[jy*rw+ix]*(1-fx)+alpha[jy*rw+jx]*fx;
            return a*(1-fy)+b*fy>=16;
        }
        float midX=bounds.xMin+bounds.width*.5f,midY=bounds.yMin+bounds.height*.5f;
        float anchorX=midX,anchorY=midY;
        if(!OnInk(midX,midY)){
            // Most partially visible icons are a few chart pixels wide. For
            // stretched area sprites sample at most half a projected texel.
            float step=Math.Max(1,Math.Min(w/rw,h/rh));
            int cols=Math.Max(1,(int)MathF.Ceiling(bounds.width/step)),rows=Math.Max(1,(int)MathF.Ceiling(bounds.height/step));
            float closest=float.PositiveInfinity;
            for(int y=0;y<rows;y++)for(int x=0;x<cols;x++){
                float px=bounds.xMin+(x+.5f)*bounds.width/cols,py=bounds.yMin+(y+.5f)*bounds.height/rows;
                float dx=px-midX,dy=py-midY,d=dx*dx+dy*dy;
                if(d>=closest || !OnInk(px,py))continue;
                closest=d;anchorX=px;anchorY=py;
            }
            if(!float.IsFinite(closest))return null;
        }
        return new Pin(anchorX/1024,anchorY/640,
            Math.Max(bounds.xMax-anchorX,anchorX-bounds.xMin)/1024,Math.Max(bounds.yMax-anchorY,anchorY-bounds.yMin)/640,
            point.Label,count,point,VisibleInk:(u,v)=>OnInk(u*1024,v*640));
    }

    // Each edge interpolates texture coordinates with the position. Rotated transition
    // arrows and cropped areas therefore still point in the native map direction.
    static List<ClipVertex> Clip(List<ClipVertex> input,bool xAxis,float limit,bool lower)
    {
        var output=new List<ClipVertex>(input.Count+1);
        if(input.Count==0)return output;
        var prev=input[^1];
        float last=(xAxis?prev.X:prev.Y)-limit;
        foreach(var point in input){
            float here=(xAxis?point.X:point.Y)-limit;
            if((here>=0)!=(last>=0)){
                float t=last/(last-here);
                output.Add(new ClipVertex(prev.X+t*(point.X-prev.X),prev.Y+t*(point.Y-prev.Y),
                    prev.U+t*(point.U-prev.U),prev.V+t*(point.V-prev.V)));
            }
            if(lower?here>=0:here<=0)output.Add(point);
            prev=point;last=here;
        }
        return output;
    }

    sealed class SymbolBatch
    {
        internal readonly List<Vector3> positions=new();
        internal readonly List<Vector2> uv=new();
        internal readonly List<int> triangles=new();
        internal void Clear(){positions.Clear();uv.Clear();triangles.Clear();}
        internal void Leader(float x,float y,Rect label,Rect window)
        {
            float tx=Mathf.Clamp(x,label.xMin,label.xMax),ty=Mathf.Clamp(y,label.yMin,label.yMax);
            const float halfWidth=.65f;
            if(Math.Max(x,tx)<window.xMin-halfWidth || Math.Min(x,tx)>window.xMax+halfWidth ||
                Math.Max(y,ty)<window.yMin-halfWidth || Math.Min(y,ty)>window.yMax+halfWidth)return;
            float dx=tx-x,dy=ty-y,length=MathF.Sqrt(dx*dx+dy*dy);
            if(length<17f)return;
            float nx=-dy/length*halfWidth,ny=dx/length*halfWidth;
            ClipVertex Vertex(float px,float py)=>new(px,py,0,0);
            var vertices=new List<ClipVertex>{Vertex(x+nx,y+ny),Vertex(tx+nx,ty+ny),
                Vertex(tx-nx,ty-ny),Vertex(x-nx,y-ny)};
            if(vertices.Any(v=>v.X<window.xMin || v.X>window.xMax || v.Y<window.yMin || v.Y>window.yMax))
                vertices=Clip(Clip(Clip(Clip(vertices,true,window.xMin,true),true,window.xMax,false),
                    false,window.yMin,true),false,window.yMax,false);
            int first=positions.Count;
            foreach(var v in vertices)positions.Add(ScreenPoint(v.X/1024,v.Y/640,LeaderDepth));
            for(int i=1;i+1<vertices.Count;i++){triangles.Add(first);triangles.Add(first+i);triangles.Add(first+i+1);}
        }
        internal bool Add(Vector2 center,float w,float h,float angle,int[] rect,ObjectAtlas atlas,
            float left,float right,float bottom,float top,out Rect? clippedBounds)
        {
            clippedBounds=null;
            float cx=center.x*1024,cy=center.y*640;
            float theta=float.IsFinite(angle)?angle*MathF.PI/180:0;
            float cs=MathF.Cos(theta),sn=MathF.Sin(theta);
            ClipVertex Project(float x,float y,float u,float v)=>
                new((cx+x*cs-y*sn)/1024,(cy+x*sn+y*cs)/640,u,v);
            float x0=(float)rect[0]/atlas.Width,x1=(float)(rect[0]+rect[2])/atlas.Width;
            float y0=1f-(float)(rect[1]+rect[3])/atlas.Height,y1=1f-(float)rect[1]/atlas.Height;
            int start=positions.Count;
            var a=Project(-w,-h,x0,y0);var b=Project(w,-h,x1,y0);var c=Project(w,h,x1,y1);var d=Project(-w,h,x0,y1);
            bool Fits(ClipVertex p)=>p.X>=left && p.X<=right && p.Y>=bottom && p.Y<=top;
            void Append(ClipVertex p){
                positions.Add(ScreenPoint(p.X,p.Y,SymbolDepth));uv.Add(new Vector2(p.U,p.V));
            }
            if(Fits(a) && Fits(b) && Fits(c) && Fits(d)){Append(a);Append(b);Append(c);Append(d);}
            else{
                var clipped=Clip(Clip(Clip(Clip(new List<ClipVertex>{a,b,c,d},true,left,true),true,right,false),false,bottom,true),false,top,false);
                if(clipped.Count<3)return false;
                float minX=right,maxX=left,minY=top,maxY=bottom;
                foreach(var p in clipped){
                    Append(p);minX=Math.Min(minX,p.X);maxX=Math.Max(maxX,p.X);
                    minY=Math.Min(minY,p.Y);maxY=Math.Max(maxY,p.Y);
                }
                clippedBounds=new Rect(minX*1024,minY*640,(maxX-minX)*1024,(maxY-minY)*640);
            }
            for(int i=start+1;i+1<positions.Count;i++){triangles.Add(start);triangles.Add(i+1);triangles.Add(i);}
            return true;
        }
        internal void Apply(Mesh mesh)
        {
            mesh.Clear();
            if(positions.Count==0)return;
            mesh.vertices=new Il2CppStructArray<Vector3>(positions.ToArray());
            if(uv.Count>0)mesh.uv=new Il2CppStructArray<Vector2>(uv.ToArray());
            mesh.triangles=new Il2CppStructArray<int>(triangles.ToArray());
            var normals=new Vector3[positions.Count];Array.Fill(normals,Vector3.back);
            mesh.normals=new Il2CppStructArray<Vector3>(normals);mesh.RecalculateBounds();
        }
    }

    void DrawMap()
    {
        var z=selectedChart;
        if(z==null)return;
        var r=z.MapRect;
        var span=Span();
        float left=r[0]-r[2]/2,right=r[0]+r[2]/2,bottom=r[1]-r[3]/2,top=r[1]+r[3]/2;
        var batch=symbolBatch;batch.Clear();leaderBatch.Clear();
        var groups=new Dictionary<(string,string,int,int),(int Count,int Pin)>();
        var window=new Rect(left*1024,bottom*640,r[2]*1024,r[3]*640);
        pins.Clear();airwaySymbols.Clear();airwayLabels.Clear();
        foreach(var p in points){
            if(p.Text || !visible.Contains(p.Layer))continue;
            var at=MapToView(z,p.X,p.Y);
            bool group=zoom<4 && !p.Personal && p.Layer==Layer.Resource;
            (string,string,int,int) cell=default;
            int count=1;
            if(group){
                int col=(int)MathF.Floor((.5f+p.X/z.WidgetSize[0])*window.width/(12*span.x));
                int row=(int)MathF.Floor((.5f+p.Y/z.WidgetSize[1])*window.height/(12*span.y));
                cell=(p.Sprite,p.Label,col,row);
                if(groups.TryGetValue(cell,out var previous)){
                    count=previous.Count+1;
                    if(previous.Pin>=0){
                        pins[previous.Pin]=pins[previous.Pin] with{Count=count};
                        groups[cell]=(count,previous.Pin);
                        continue;
                    }
                }
                groups[cell]=(count,-1);
            }
            var rect=SymbolSize(p,out float w,out float h);
            if(p.AreaX>0 && p.AreaY>0){
                w=Math.Max(w,.5f*p.AreaX/z.WidgetSize[0]*window.width/span.x);
                h=Math.Max(h,.5f*p.AreaY/z.WidgetSize[1]*window.height/span.y);
            }
            if(at.x+(w+h)/1024<left || at.x-(w+h)/1024>right ||
                at.y+(w+h)/640<bottom || at.y-(w+h)/640>top)continue;
            if(!batch.Add(at,w,h,p.Angle,rect,symbolIndex,left,right,bottom,top,out var crop))continue;
            var pin=crop is {} clipped?ClippedSymbolPin(p,at,w,h,rect,clipped,count):
                new Pin(at.x,at.y,(w+3)/1024,(h+3)/640,p.Label,count,p);
            if(pin==null)continue;
            if(group)groups[cell]=(count,pins.Count);
            pins.Add(pin);
            if(p.Airway!=null)airwaySymbols.Add((p,crop??RotatedBounds(at,w,h,p.Angle)));
        }
        batch.Apply(symbols);
        printLabels.Clear();
        if(z==liveZone){
            var title=string.IsNullOrEmpty(liveTitleKey)?z.Key:DisplayName(liveTitleKey,null,Layer.Other);
            printLabels.Add(new PrintedLine(title,PixelPoint(165,20,TextDepth),24,310));
        }
        printLabels.Add(new PrintedLine(zoom==0?L10n.Pick("全幅","Full map"):zoom.ToString("0.##",System.Globalization.CultureInfo.InvariantCulture)+"×",
            PixelPoint(974,18,LeaderDepth),23,80));
        var low=ScreenPoint(left,bottom,0);var high=ScreenPoint(right,top,0);
        var textClip=new Rect(low.x,low.y,high.x-low.x,high.y-low.y);
        foreach(var (point,ink) in airwaySymbols){
            var box=AirwayNameSlot(point,ink,window);
            airwayLabels.Add(point,box);
            printLabels.Add(new PrintedLine(point.Label,ScreenPoint((box.xMin+box.width/2)/1024,
                (box.yMin+box.height/2+10)/640,TextDepth),18,box.width-4,textClip,point));
        }
        float inkScale=Math.Min(1.3f,Span(1).x/span.x);
        visibleNames.Clear();
        var fixedInk=new List<Rect>(airwayLabels.Values);
        foreach(var (_,ink) in airwaySymbols)fixedInk.Add(ink);
        foreach(var label in labelAnchors){
            var p=label.Point;
            if(!visible.Contains(p.Layer))continue;
            var uv=MapToView(z,label.X,label.Y);
            float w=label.Width*inkScale,h=label.Height*inkScale;
            var box=new Rect(uv.x*1024-w/2,uv.y*640-h/2,w,h);
            bool yield=airwayLabels.Values.Any(slot=>slot.Overlaps(box));
            visibleNames.Add((label,box,yield));
            if(!yield && box.Overlaps(window))fixedInk.Add(box);
        }
        var nearbyIcons=visibleNames.Exists(entry=>entry.Yield)?pins.Select(pin=>
            new Rect((pin.U-pin.Width)*1024,(pin.V-pin.Height)*640,pin.Width*2048,pin.Height*1280)).ToList():null;
        foreach(var (label,original,yield) in visibleNames){
            var box=original;
            float w=box.width,h=box.height;
            if(yield){
                box=FindLabelSlot(box.xMin+w/2,box.yMin+h/2,w-4,h-4,window,fixedInk,nearbyIcons!)??original;
                fixedInk.Add(box);
            }
            var p=label.Point;
            var origin=MapToView(z,p.X,p.Y);
            leaderBatch.Leader(origin.x*1024,origin.y*640,box,window);
            if(!box.Overlaps(window))continue;
            printLabels.Add(new PrintedLine(p.Label,ScreenPoint((box.xMin+w/2)/1024,(box.yMin+h/2)/640,TextDepth),
                h-2*inkScale,w-2*inkScale,textClip,p));
            float x0=Math.Max(box.xMin,window.xMin),x1=Math.Min(box.xMax,window.xMax);
            float y0=Math.Max(box.yMin,window.yMin),y1=Math.Min(box.yMax,window.yMax);
            pins.Add(new Pin((x0+x1)/(2*1024),(y0+y1)/(2*640),(x1-x0)/(2*1024),(y1-y0)/(2*640),p.Label,1,p,true));
        }
        leaderBatch.Apply(leaders);PaintChartText();RefreshSelection(true);
    }

    Rect AirwayNameSlot(DrawPoint point,Rect ink,Rect window)
    {
        float width=SelectionWidth(window,point);
        float x=Mathf.Clamp(ink.xMin+ink.width/2-width/2,window.xMin,window.xMax-width);
        float below=ink.yMin-3-SelectionHeight;
        // Ordinary landmarks never move an exit's destination away from the arrow.
        // When two exits are close, keep both labels on the same vertical as their own exit.
        for(float y=below;y>=window.yMin;y-=SelectionHeight+3){
            var box=new Rect(x,y,width,SelectionHeight);
            if(!airwayLabels.Values.Any(b=>b.Overlaps(box)) && !airwaySymbols.Any(s=>s.Ink.Overlaps(box)))return box;
        }
        float above=Math.Min(ink.yMax+3,window.yMax-SelectionHeight);
        for(float y=above;y<=window.yMax-SelectionHeight;y+=SelectionHeight+3){
            var box=new Rect(x,y,width,SelectionHeight);
            if(!airwayLabels.Values.Any(b=>b.Overlaps(box)) && !airwaySymbols.Any(s=>s.Ink.Overlaps(box)))return box;
        }
        return new Rect(x,below>=window.yMin?below:above,width,SelectionHeight);
    }

    static Rect RotatedBounds(Vector2 at,float halfWidth,float halfHeight,float angle)
    {
        float rad=float.IsFinite(angle)?angle*Mathf.Deg2Rad:0;
        float s=Math.Abs(MathF.Sin(rad)),c=Math.Abs(MathF.Cos(rad));
        float w=halfWidth*c+halfHeight*s,h=halfWidth*s+halfHeight*c;
        return new Rect(at.x*1024-w,at.y*640-h,2*w,2*h);
    }

    int[] SymbolSize(DrawPoint p,out float w,out float h)
    {
        if(!symbolIndex.Sprites.TryGetValue(p.Sprite,out var rect))rect=symbolIndex.Sprites["icoMap_Generic"];
        float size=p.Airway!=null?30:p.Personal || p.Layer is Layer.Cache or Layer.Spray?23:p.Big?26:p.Layer==Layer.Resource?15:21;
        w=size*.5f*rect[2]/Math.Max(rect[2],rect[3]);h=size*.5f*rect[3]/Math.Max(rect[2],rect[3]);
        return rect;
    }

    void LayoutNames(Zone z)
    {
        // Place the names on the entire survey once, including temporarily hidden
        // landmarks. Window movement never runs placement or changes the chosen side.
        labelAnchors.Clear();
        var span=Span(1);float width=z.MapRect[2]*1024/span.x,height=z.MapRect[3]*640/span.y;
        var occupied=new List<Rect>();var icons=new List<Rect>();
        foreach(var p in points.Where(p=>!p.Text)){
            SymbolSize(p,out float w,out float h);
            w=Math.Min(w,14)+1;h=Math.Min(h,14)+1;
            icons.Add(new Rect((.5f+p.X/z.WidgetSize[0])*width-w,(.5f+p.Y/z.WidgetSize[1])*height-h,2*w,2*h));
        }
        foreach(var p in points.Where(p=>p.Text || p.Personal).Distinct().OrderBy(p=>p.Personal)
            .ThenBy(p=>p.X).ThenBy(p=>p.Y).ThenBy(p=>p.Label,StringComparer.Ordinal)){
            float x=(.5f+p.X/z.WidgetSize[0])*width,y=(.5f+p.Y/z.WidgetSize[1])*height;
            float size=p.Personal?18:17,lineWidth=Math.Min(width-6,Math.Max(12,size*p.Label.Sum(c=>c>255?1f:.56f)));
            var box=FindLabelSlot(x,y+(p.Text?0:17),lineWidth,size,new Rect(0,0,width,height),occupied,icons);
            if(!box.HasValue)continue;
            var b=box.Value;occupied.Add(b);
            labelAnchors.Add(new MapLabel(p,((b.xMin+b.width*.5f)/width-.5f)*z.WidgetSize[0],
                ((b.yMin+b.height*.5f)/height-.5f)*z.WidgetSize[1],b.width,b.height));
        }
    }

    static Rect? FindLabelSlot(float x,float y,float width,float height,Rect paper,List<Rect> occupied,List<Rect> icons)
    {
        Rect? best=null;float minimum=float.PositiveInfinity;
        foreach(var offset in labelOffsets){
            var box=new Rect(x+offset.x-width/2-2,y+offset.y-height/2-2,width+4,height+4);
            if(box.xMin<paper.xMin || box.xMax>paper.xMax || box.yMin<paper.yMin || box.yMax>paper.yMax ||
                occupied.Any(old=>old.Overlaps(box)))continue;
            float overlap=0;
            foreach(var icon in icons){
                if(!box.Overlaps(icon))continue;
                overlap+=(Math.Min(box.xMax,icon.xMax)-Math.Max(box.xMin,icon.xMin))*
                    (Math.Min(box.yMax,icon.yMax)-Math.Max(box.yMin,icon.yMin));
                if(overlap>=minimum)break;
            }
            if(overlap==0)return box;
            if(overlap<minimum){best=box;minimum=overlap;}
        }
        return best;
    }

    static readonly Vector2[] labelOffsets=(from y in Enumerable.Range(-4,9)
        from x in Enumerable.Range(-4,9)
        orderby x*x+y*y,Math.Abs(x),-y
        select new Vector2(x*13,y*13)).ToArray();
}
