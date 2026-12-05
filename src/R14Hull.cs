using System.Numerics;

namespace TTAirship;

internal static class R14Hull
{
    static Vector3 V(float[] a)=>new(a[0],a[1],a[2]);
    static float[] A(Vector3 p)=>new[]{p.X,p.Y,p.Z};
    internal static void Fit(AssetData data,R14Interior.Pack art,Func<string,int[]> omittedFaces)
    {
        var kept=new List<MeshData>();
        foreach(var m in data.Meshes){
            if(!art.Removed.TryGetValue(m.Name,out var faces)){kept.Add(m);continue;}
            var omit=faces.ToHashSet();
            // The R14 baseline excluded original lamp faces. Their original indices
            // must also be removed before changing the triangle list.
            omit.UnionWith(omittedFaces(m.Name));
            m.Triangles=m.Triangles.Where((_,i)=>!omit.Contains(i/3)).ToArray();
            if(m.Triangles.Length>0){m.Name="R14 retained / "+m.Name;kept.Add(m);}
        }
        data.Meshes=kept.ToArray();
        var motion=data.ExtraMotions.Single(x=>x.Input=="bathroom.door");
        var nodes=data.Nodes.ToDictionary(n=>n.Name);
        nodes[motion.Node].Pivot=art.Pin;
        for(int i=0;i<motion.Keys.Length;i++){
            float half=motion.Times[i]*MathF.PI/4;
            motion.Keys[i]=new[]{art.Pin[0],art.Pin[1],art.Pin[2],0,MathF.Sin(half),0,MathF.Cos(half)};
        }
        float[][] Corners(Vector3 lo,Vector3 hi)=>new[]{
            A(lo),A(new(hi.X,lo.Y,lo.Z)),A(new(hi.X,hi.Y,lo.Z)),A(new(lo.X,hi.Y,lo.Z)),
            A(new(lo.X,lo.Y,hi.Z)),A(new(hi.X,lo.Y,hi.Z)),A(hi),A(new(lo.X,hi.Y,hi.Z))};
        void DoorBox(string name,IEnumerable<R14Interior.Piece> pieces,float margin){
            var c=data.Colliders.Single(c=>c.Name==name);
            var points=pieces.SelectMany(p=>p.Parts).SelectMany(k=>art.Meshes[k].Vertices.Chunk(3)).Select(V).ToArray();
            var lo=points.Aggregate(Vector3.Min)-Vector3.One*margin;
            var hi=points.Aggregate(Vector3.Max)+Vector3.One*margin;
            nodes[c.Node].Pivot=art.Pin;
            var corners=Corners(lo,hi);c.Boxes=new[]{corners};c.Vertices=corners.SelectMany(p=>p).ToArray();
        }
        DoorBox("COL_MOV_WashroomDoor",art.Fixed.Where(p=>p.Door && p.Name.Contains("卫浴搪瓷门 · 浅灰绿")),0);
        DoorBox("COL_HIT_WashroomDoor_Handle",art.Fixed.Where(p=>p.Door && p.Name.Contains("双侧联动执手")),.018f);
        data.Colliders=data.Colliders.Where(c=>c.Name is not ("COL_CAB_Wall_WashDoorway" or
            "COL_CAB_Wall_WashReturnA" or "COL_CAB_Wall_WashReturnB" or "COL_CAB_Wall_WashSideEnd")).ToArray();
        var divider=data.Colliders.Single(c=>c.Name=="COL_CAB_Wall_WashDivider");
        float stop=-2.15f-nodes[divider.Node].Pivot[0];
        for(int i=0;i<divider.Vertices.Length;i+=3)divider.Vertices[i]=Math.Max(stop,divider.Vertices[i]);
    }
}
