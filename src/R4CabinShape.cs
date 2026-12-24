using UnityEngine;

namespace TTAirship;

// All dimensions use the installed R4 root's metre coordinates. This volume
// follows the walkable cabin and windshield, independently of the flight hull,
// door position, native scene name, and whether the player is holding a ladder.
internal static class R4CabinShape
{
    const float Aft=-12.6454f, Nose=25.305f, Roof=4.769f, Cockpit=15.4688f;
    internal const float CockpitSideWallEnd=17.10f;
    const float CoreHalfWidth=4.2765f;
    const int YBands=10,ZBands=40;
    static AssetData? prepared;
    static Face[][] shell=Array.Empty<Face[]>(),panes=Array.Empty<Face[]>(),sideVisuals=Array.Empty<Face[]>(),linerVisuals=Array.Empty<Face[]>();
    static (Vector3 A,Vector3 B,Vector3 C)[] paneTris=Array.Empty<(Vector3,Vector3,Vector3)>();

    readonly record struct SideWallRib(float FlangeAbsX,float FlangeZLo,float FlangeZHi,float WebZLo,float WebZHi,float YMin);
    static readonly SideWallRib[] SideWallRibs={
        new(4.100f,-8.555f,-8.342f,-8.556f,-8.341f,.55f),
        new(4.121f,-3.255f,-3.116f,-3.294f,-3.062f,.05f),
        new(4.121f, 1.846f, 1.986f, 1.808f, 2.024f,.05f),
        new(4.121f, 7.135f, 7.275f, 7.097f, 7.313f,.05f),
        new(4.128f,15.399f,15.539f,15.399f,15.539f,.05f),
    };
    readonly record struct SideWindowRect(float YLo,float YHi,float ZLo,float ZHi);
    static readonly SideWindowRect[] SideWindows={
        new(1.3956f,2.1761f, 7.5530f,12.1819f),
        new(1.3955f,2.1254f, 2.2553f, 6.8572f),
        new(.5021f, 2.5256f,-3.0648f, 1.5993f),
        new(1.7894f,2.5167f,-8.2972f,-3.7268f),
    };
    internal static Bounds Envelope {get;}=new(new Vector3(0,(Roof-.008f)*.5f,(Nose+Aft)*.5f),
        new Vector3(11.09f,Roof+.008f,Nose-Aft));

    // A wall triangle is projected onto the Y/Z plane. Its three barycentric
    // coordinates locate the true side wall X, including the faceted windshield.
    readonly struct Face
    {
        readonly Vector3 a;
        readonly float uy,uz,vy,vz,dxB,dxC;
        internal Face(Vector3 a,Vector3 b,Vector3 c,float det)
        {
            this.a=a;
            uy=(c.z-a.z)/det;uz=(a.y-c.y)/det;
            vy=(a.z-b.z)/det;vz=(b.y-a.y)/det;
            dxB=b.x-a.x;dxC=c.x-a.x;
        }
        internal bool IntersectsRaw(Vector3 p,out float wall)
        {
            var y=p.y-a.y;var z=p.z-a.z;
            var u=uy*y+uz*z;var v=vy*y+vz*z;
            if(u<-.00003f || v<-.00003f || u+v>1.00003f){wall=0;return false;}
            wall=a.x+u*dxB+v*dxC;
            return true;
        }
        internal bool Intersects(Vector3 p,out float wall)
            => IntersectsRaw(p,out wall) && (p.x<0 ? wall<=0 : wall>=0);
    }
    internal static void Prepare(AssetData data)
    {
        if(ReferenceEquals(prepared,data))return;
        var pivots=data.Nodes.ToDictionary(n=>n.Name,n=>AirshipAsset.V(n.Pivot),StringComparer.Ordinal);
        var walls=data.Colliders.Where(c=>c.Name is "COL_CAB_Cockpit_WallAndWindshield" or "COL_CAB_Wall_PortShoulder"
                or "COL_CAB_Wall_StarboardShoulder" or "COL_CAB_Wall_PortWindowBand" or "COL_CAB_Wall_StarboardWindowBand"
                || c.Name.StartsWith("COL_CAB_Window_",StringComparison.Ordinal));
        shell=BuildIndex(walls,pivots);
        // The simplified windshield collider is set back from the visible
        // curved panes. Within each visible pane its rendered surface wins.
        var glassMeshes=data.Meshes.Where(m=>m.Material=="原窗洞单层镶玻璃").ToArray();
        panes=BuildIndex(glassMeshes,pivots);
        paneTris=BuildGlassTriangles(glassMeshes,pivots);
        sideVisuals=BuildSideVisualIndex(IsSideWallVisualPiece);
        linerVisuals=BuildSideVisualIndex(IsFlatSideWallLinerPiece);
        R4FlightLayers.PrepareHullEnvelope(data);
        prepared=data;
    }
    static bool IsSideWallVisualPiece(string name)
        => name.Contains("依隔断分色内衬",StringComparison.Ordinal)
        || name.Contains("石墨青横梁漆",StringComparison.Ordinal)
        || name.Contains("磨灰卷边钢",StringComparison.Ordinal)
        || name.Contains("左舷整面马赛克",StringComparison.Ordinal)
        || name=="窗楣 · 卧室左舷"
        || name=="R8 · 卧室床头原艇铆接弯梁";
    static bool IsFlatSideWallLinerPiece(string name)
        => name.Contains("依隔断分色内衬",StringComparison.Ordinal)
        || name.Contains("左舷整面马赛克",StringComparison.Ordinal);
    static Face[][] BuildSideVisualIndex(Func<string,bool> predicate)
    {
        var temp=new List<Face>[YBands*ZBands];
        var art=R14Interior.Art.Value;
        foreach(var piece in art.Fixed){
            if(piece.Door || !predicate(piece.Name))continue;
            foreach(var partId in piece.Parts){
                if(!art.Meshes.TryGetValue(partId,out var c))continue;
                var points=new Vector3[c.Vertices.Length/3];
                for(int j=0;j<points.Length;j++)
                    points[j]=new Vector3(c.Vertices[3*j],c.Vertices[3*j+1],c.Vertices[3*j+2]);
                for(int j=0;j<c.Triangles.Length;j+=3){
                    var a=points[c.Triangles[j]];var b=points[c.Triangles[j+1]];var d=points[c.Triangles[j+2]];
                    float maxZ=Math.Max(a.z,Math.Max(b.z,d.z));
                    if(maxZ>20.6f)continue;
                    float minAbsX=maxZ>16.2f ? 3.80f : 4.06f;
                    if(Math.Abs(a.x)<minAbsX || Math.Abs(b.x)<minAbsX || Math.Abs(d.x)<minAbsX)continue;
                    var normal=Vector3.Cross(b-a,d-a);
                    float normSq=normal.sqrMagnitude;
                    if(normSq<1e-12f || Math.Abs(normal.x)/Mathf.Sqrt(normSq)<.75f)continue;
                    float det=(b.y-a.y)*(d.z-a.z)-(b.z-a.z)*(d.y-a.y);
                    if(Math.Abs(det)<1e-8f)continue;
                    var face=new Face(a,b,d,det);
                    int ymin=YBin(Math.Min(a.y,Math.Min(b.y,d.y))),ymax=YBin(Math.Max(a.y,Math.Max(b.y,d.y)));
                    int zmin=ZBin(Math.Min(a.z,Math.Min(b.z,d.z))),zmax=ZBin(Math.Max(a.z,Math.Max(b.z,d.z)));
                    for(int y=ymin;y<=ymax;y++)
                        for(int z=zmin;z<=zmax;z++)(temp[y*ZBands+z]??=new()).Add(face);
                }
            }
        }
        var ready=new Face[temp.Length][];
        for(int i=0;i<temp.Length;i++)ready[i]=temp[i]?.ToArray()??Array.Empty<Face>();
        return ready;
    }
    static Face[][] BuildIndex(IEnumerable<MeshData> meshes,Dictionary<string,Vector3> pivots)
    {
        var temp=new List<Face>[YBands*ZBands];
        foreach(var c in meshes){
            pivots.TryGetValue(c.Node,out var pivot);
            var points=new Vector3[c.Vertices.Length/3];
            for(int j=0;j<points.Length;j++)
                points[j]=pivot+new Vector3(c.Vertices[3*j],c.Vertices[3*j+1],c.Vertices[3*j+2]);
            for(int j=0;j<c.Triangles.Length;j+=3){
                var a=points[c.Triangles[j]];var b=points[c.Triangles[j+1]];var d=points[c.Triangles[j+2]];
                float det=(b.y-a.y)*(d.z-a.z)-(b.z-a.z)*(d.y-a.y);
                if(Math.Abs(det)<1e-8f)continue;
                var face=new Face(a,b,d,det);
                int ymin=YBin(Math.Min(a.y,Math.Min(b.y,d.y))),ymax=YBin(Math.Max(a.y,Math.Max(b.y,d.y)));
                int zmin=ZBin(Math.Min(a.z,Math.Min(b.z,d.z))),zmax=ZBin(Math.Max(a.z,Math.Max(b.z,d.z)));
                for(int y=ymin;y<=ymax;y++)
                    for(int z=zmin;z<=zmax;z++)(temp[y*ZBands+z]??=new()).Add(face);
            }
        }
        var ready=new Face[temp.Length][];
        for(int i=0;i<temp.Length;i++)ready[i]=temp[i]?.ToArray()??Array.Empty<Face>();
        return ready;
    }
    static int YBin(float y)=>Math.Clamp((int)(y*YBands/Roof),0,YBands-1);
    static int ZBin(float z)=>Math.Clamp((int)((z-Aft)*ZBands/(Nose-Aft)),0,ZBands-1);

    internal static float FloorAt(Vector3 p)=>Floor(p);
    static float Floor(Vector3 p)
    {
        bool stair=p.x>=-3.96f && p.x<=-2.3375f;
        if(p.z<=-8.5566f)return 1.237f;
        if(p.z<=-3.3454f){
            if(stair && p.z< -7.8421f)return .563f+(-7.8421f-p.z)*.944f;
            return .562f;
        }
        return stair && p.z< -2.6308f ? (-2.6308f-p.z)*.786f : 0;
    }
    internal static bool Contains(Vector3 p)
    {
        if(p.z<Aft || p.z>Nose || p.y>Roof || p.y<-.008f || Math.Abs(p.x)>5.545f || p.y<Floor(p)-.008f)
            return false;
        // All walking aisles, seats and boiler platforms lie in this continuous
        // middle volume. Bedroom and washroom doors only divide interior rooms.
        if(p.z<=Cockpit && Math.Abs(p.x)<=CoreHalfWidth)return true;
        // The outer door leaf slides away; crossing the fixed doorway plane
        // transitions between the exposed platform and the weatherproof cabin.
        if(p.x< -CoreHalfWidth && p.x>=-4.413f && p.z>=13.453f && p.z<=15.037f && p.y<=2.291f)return true;
        if(shell.Length==0)return false;
        // The front collision wall starts 7 mm above the independently authored
        // deck. A foot resting on that common seam is still over the cabin floor.
        p.y=Math.Clamp(p.y,.0078f,Roof-.0005f);
        int cell=YBin(p.y)*ZBands+ZBin(p.z);
        bool hitsPane=false;
        foreach(var face in panes[cell]){
            if(!face.Intersects(p,out var x))continue;
            if(p.x<0 ? x<=p.x+.001f : x>=p.x-.001f)return true;
            hitsPane=true;
        }
        if(hitsPane)return false;
        foreach(var face in shell[cell])
            if(face.Intersects(p,out var x) && (p.x<0 ? x<=p.x+.001f : x>=p.x-.001f))return true;
        return false;
    }

    internal static bool ContainsCabinCargo(Vector3 p)
    {
        if(p.z<Aft-.04f || p.z>Nose+.03f || p.y>Roof+.04f || p.y<-.04f || Math.Abs(p.x)>5.58f || p.y<Floor(p)-.04f)
            return false;
        if(Contains(p))return true;
        if(p.z<=Cockpit && p.x<0f && p.z>=13.40f && p.z<=15.08f && p.y<=2.32f)
            return p.x>=-4.413f;
        if(shell.Length==0)return false;
        var sample=new Vector3(p.x,Math.Clamp(p.y,.0078f,Roof-.0005f),Math.Clamp(p.z,Aft+.001f,Nose-.001f));
        int cell=YBin(sample.y)*ZBands+ZBin(sample.z);
        bool hitsPane=false;
        foreach(var face in panes[cell]){
            if(!face.Intersects(sample,out var x))continue;
            if(sample.x<0 ? x<=sample.x+.085f : x>=sample.x-.085f)return true;
            hitsPane=true;
        }
        if(hitsPane)return false;
        foreach(var face in shell[cell])
            if(face.Intersects(sample,out var x) && (sample.x<0 ? x<=sample.x+.085f : x>=sample.x-.085f))return true;
        return false;
    }

    static (Vector3 A,Vector3 B,Vector3 C)[] BuildGlassTriangles(IEnumerable<MeshData> meshes,Dictionary<string,Vector3> pivots)
    {
        var list=new List<(Vector3,Vector3,Vector3)>();
        foreach(var m in meshes){
            Vector3 pivot=default;
            if(!string.IsNullOrEmpty(m.Node))pivots.TryGetValue(m.Node,out pivot);
            var pts=new Vector3[m.Vertices.Length/3];
            for(int j=0;j<pts.Length;j++)
                pts[j]=pivot+new Vector3(m.Vertices[3*j],m.Vertices[3*j+1],m.Vertices[3*j+2]);
            for(int j=0;j+2<m.Triangles.Length;j+=3)
                list.Add((pts[m.Triangles[j]],pts[m.Triangles[j+1]],pts[m.Triangles[j+2]]));
        }
        return list.ToArray();
    }

    static float PointToTriangleDistSq(Vector3 p,Vector3 a,Vector3 b,Vector3 c)
    {
        var ab=b-a;var ac=c-a;var ap=p-a;
        float d1=Vector3.Dot(ab,ap),d2=Vector3.Dot(ac,ap);
        if(d1<=0f && d2<=0f)return ap.sqrMagnitude;
        var bp=p-b;float d3=Vector3.Dot(ab,bp),d4=Vector3.Dot(ac,bp);
        if(d3>=0f && d4<=d3)return bp.sqrMagnitude;
        float vc=d1*d4-d3*d2;
        if(vc<=0f && d1>=0f && d3<=0f){float v=d1/(d1-d3);return (p-(a+ab*v)).sqrMagnitude;}
        var cp=p-c;float d5=Vector3.Dot(ab,cp),d6=Vector3.Dot(ac,cp);
        if(d6>=0f && d5<=d6)return cp.sqrMagnitude;
        float vb=d5*d2-d1*d6;
        if(vb<=0f && d2>=0f && d6<=0f){float w=d2/(d2-d6);return (p-(a+ac*w)).sqrMagnitude;}
        float va=d3*d6-d5*d4;
        if(va<=0f && (d4-d3)>=0f && (d5-d6)>=0f){float w=(d4-d3)/((d4-d3)+(d5-d6));return (p-(b+(c-b)*w)).sqrMagnitude;}
        float denom=1f/(va+vb+vc);
        return (p-(a+ab*(vb*denom)+ac*(vc*denom))).sqrMagnitude;
    }

    internal static bool HitsWindowPane(Vector3 p)
        => HitsWindowPaneTight(p,.18f);

    internal static bool HitsWindowPaneTight(Vector3 p,float maxDist)
    {
        if(paneTris.Length==0 || p.z<Aft || p.z>Nose+.25f)return false;
        float maxDistSq=maxDist*maxDist;
        for(int i=0;i<paneTris.Length;i++){
            var t=paneTris[i];
            if(PointToTriangleDistSq(p,t.A,t.B,t.C)<=maxDistSq)return true;
        }
        return false;
    }

    internal static bool OverlapsSideWallSteelRib(float signX,Bounds shipBounds)
    {
        float outerAbsX=signX>0 ? shipBounds.max.x : -shipBounds.min.x;
        foreach(var rib in SideWallRibs){
            if(outerAbsX>rib.FlangeAbsX+.012f &&
               shipBounds.max.y>rib.YMin+.02f && shipBounds.min.y<2.64f &&
               shipBounds.max.z>rib.WebZLo+.012f && shipBounds.min.z<rib.WebZHi-.012f)
                return true;
        }
        return false;
    }

    internal static bool OverlapsSideWallWindowOpening(float signX,Bounds shipBounds)
    {
        float outerAbsX=signX>0 ? shipBounds.max.x : -shipBounds.min.x;
        if(outerAbsX>4.20f){
            foreach(var w in SideWindows){
                if(shipBounds.max.y>w.YLo+.02f && shipBounds.min.y<w.YHi-.02f &&
                   shipBounds.max.z>w.ZLo+.02f && shipBounds.min.z<w.ZHi-.02f)
                    return true;
            }
        }
        if(shipBounds.max.z>16.95f && shipBounds.max.y>.84f){
            float yLo=Math.Min(shipBounds.min.y+.03f,shipBounds.center.y);
            float yHi=Math.Max(shipBounds.max.y-.03f,shipBounds.center.y);
            float zLo=Math.Max(16.95f,Math.Min(shipBounds.min.z+.03f,shipBounds.max.z-.03f));
            float zHi=Math.Max(zLo,shipBounds.max.z-.03f);
            for(int iy=0;iy<=4;iy++){
                float sy=yLo+(yHi-yLo)*iy*.25f;
                for(int iz=0;iz<=4;iz++){
                    float sz=zLo+(zHi-zLo)*iz*.25f;
                    var sample=new Vector3(signX*outerAbsX,sy,sz);
                    if(HitsWindowPaneTight(sample,.055f))
                        return true;
                    if(panes.Length>0 && sy>=.0078f && sy<=Roof-.0005f && sz>=Aft && sz<=Nose){
                        int cell=YBin(sy)*ZBands+ZBin(sz);
                        foreach(var face in panes[cell]){
                            if(face.Intersects(sample,out var wx) && outerAbsX>=Math.Abs(wx)-.055f)
                                return true;
                        }
                    }
                }
            }
        }
        return false;
    }

    internal static bool TryResolveSideWallMountAbsX(float signX,Vector3 localAim,Bounds? shipBounds,out float targetAbsX)
    {
        targetAbsX=0f;
        if(linerVisuals.Length==0 || Math.Abs(signX)<1e-4f || localAim.z<Aft || localAim.z>20.6f || HitsWindowPaneTight(localAim,.07f))
            return false;
        // Narrow plaques aimed directly onto a vertical steel beam can mount flush on its inner flange.
        foreach(var rib in SideWallRibs){
            if(localAim.y>=rib.YMin && localAim.y<=2.86f &&
               localAim.z>=rib.FlangeZLo-.015f && localAim.z<=rib.FlangeZHi+.015f){
                if(shipBounds is {} sb && sb.min.z>=rib.WebZLo-.045f && sb.max.z<=rib.WebZHi+.045f){
                    targetAbsX=rib.FlangeAbsX;
                    return true;
                }
                break;
            }
        }
        float aimYMax=Math.Max(.0078f,localAim.y<2.65f ? Math.Min(localAim.y+.025f,2.65f) : Math.Min(localAim.y+.025f,Roof-.0005f));
        float aimYLo=Math.Clamp(localAim.y-.025f,.0078f,aimYMax);
        float aimYHi=Math.Clamp(aimYMax,aimYLo,Roof-.0005f);
        float aimZLo=Math.Clamp(localAim.z-.025f,Aft+.001f,20.59f);
        float aimZHi=Math.Clamp(localAim.z+.025f,aimZLo,20.59f);
        float sx=signX<0 ? -3.70f : 3.70f;
        float aimedAbsX=float.PositiveInfinity;
        for(int iy=0;iy<=2;iy++){
            float sy=aimYLo+(aimYHi-aimYLo)*iy*.5f;
            for(int iz=0;iz<=2;iz++){
                float sz=aimZLo+(aimZHi-aimZLo)*iz*.5f;
                var sample=new Vector3(sx,sy,sz);
                int cell=YBin(sy)*ZBands+ZBin(sz);
                foreach(var face in linerVisuals[cell]){
                    if(!face.Intersects(sample,out var wx))continue;
                    float ax=Math.Abs(wx);
                    if(ax>=3.80f && ax<=4.42f && ax<aimedAbsX)aimedAbsX=ax;
                }
            }
        }
        float hitAbsX=Math.Abs(localAim.x);
        if(!float.IsFinite(aimedAbsX) || aimedAbsX<hitAbsX-.035f || aimedAbsX>hitAbsX+.020f)
            return false;
        targetAbsX=aimedAbsX;
        return true;
    }

    internal static float InnerSideWallAbsX(Vector3 p,float fallbackAbsX)
        => Math.Abs(p.x)<1e-4f || p.z>CockpitSideWallEnd
            ? fallbackAbsX
            : InnerSideWallAbsX(p.x<0?-1f:1f,p.y-.06f,p.y+.06f,p.z-.06f,p.z+.06f,fallbackAbsX);

    internal static float InnerSideWallAbsX(float signX,float yMin,float yMax,float zMin,float zMax,float fallbackAbsX)
    {
        if(sideVisuals.Length==0 || Math.Abs(signX)<1e-4f || zMin>CockpitSideWallEnd)return fallbackAbsX;
        const float inset=.02f;
        float yMid=(yMin+yMax)*.5f,zMid=(zMin+zMax)*.5f;
        float yLo=yMax-yMin>2*inset ? yMin+inset : yMid;
        float yHi=yMax-yMin>2*inset ? yMax-inset : yMid;
        float zLo=zMax-zMin>2*inset ? zMin+inset : zMid;
        float zHi=zMax-zMin>2*inset ? zMax-inset : zMid;
        yLo=Math.Clamp(yLo,.0078f,Roof-.0005f);
        yHi=Math.Clamp(yHi,.0078f,Roof-.0005f);
        zLo=Math.Clamp(zLo,Aft+.001f,CockpitSideWallEnd-.001f);
        zHi=Math.Clamp(zHi,Aft+.001f,CockpitSideWallEnd-.001f);
        float sx=signX<0 ? -4.27f : 4.27f;
        int ny=Math.Clamp((int)Math.Ceiling((yHi-yLo)/.12f),2,12);
        int nz=Math.Clamp((int)Math.Ceiling((zHi-zLo)/.06f),2,36);
        float best=fallbackAbsX;
        bool found=false;
        for(int iy=0;iy<=ny;iy++){
            float sy=yLo+(yHi-yLo)*iy/ny;
            for(int iz=0;iz<=nz;iz++){
                float sz=zLo+(zHi-zLo)*iz/nz;
                var sample=new Vector3(sx,sy,sz);
                int cell=YBin(sy)*ZBands+ZBin(sz);
                foreach(var face in sideVisuals[cell]){
                    if(!face.Intersects(sample,out var wx))continue;
                    float ax=Math.Abs(wx);
                    if(ax<best){best=ax;found=true;}
                }
            }
        }
        float minClamp=Math.Min(4.06f,fallbackAbsX);
        return found ? Math.Clamp(best,minClamp,fallbackAbsX) : fallbackAbsX;
    }

}
