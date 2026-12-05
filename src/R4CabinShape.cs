using UnityEngine;

namespace TTAirship;

// All dimensions use the installed R4 root's metre coordinates. This volume
// follows the walkable cabin and windshield, independently of the flight hull,
// door position, native scene name, and whether the player is holding a ladder.
internal static class R4CabinShape
{
    const float Aft=-12.6454f, Nose=25.305f, Roof=4.769f, Cockpit=15.4688f;
    const float CoreHalfWidth=4.2765f;
    const int YBands=10,ZBands=40;
    static AssetData? prepared;
    static Face[][] shell=Array.Empty<Face[]>(),panes=Array.Empty<Face[]>();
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
        internal bool Intersects(Vector3 p,out float wall)
        {
            var y=p.y-a.y;var z=p.z-a.z;
            var u=uy*y+uz*z;var v=vy*y+vz*z;
            if(u<-.00003f || v<-.00003f || u+v>1.00003f){wall=0;return false;}
            wall=a.x+u*dxB+v*dxC;
            return p.x<0 ? wall<=0 : wall>=0;
        }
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
        panes=BuildIndex(data.Meshes.Where(m=>m.Material=="原窗洞单层镶玻璃"),pivots);
        prepared=data;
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

}
