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
        // Align the saloon-facing side of the bedroom bulkhead collider with the visible panel (-3.4622 m).
        var bedroomCross=data.Colliders.Single(c=>c.Name=="COL_CAB_Wall_BedroomCross");
        float crossPivotZ=nodes[bedroomCross.Node].Pivot[2];
        for(int i=2;i<bedroomCross.Vertices.Length;i+=3)
            if(crossPivotZ+bedroomCross.Vertices[i]>-3.50f)bedroomCross.Vertices[i]=-3.4620f-crossPivotZ;

        // Align the aft bulkhead collider with the visible mosaic/enamel wall (-12.666..-12.676 m).
        if(data.Colliders.FirstOrDefault(c=>c.Name=="COL_CAB_Wall_AftEnd") is {} aftEnd){
            float aftPivotZ=nodes[aftEnd.Node].Pivot[2];
            for(int i=2;i<aftEnd.Vertices.Length;i+=3)
                if(aftPivotZ+aftEnd.Vertices[i]<=-12.60f)aftEnd.Vertices[i]=-12.6755f-aftPivotZ;
        }

        // Align the opaque forward cockpit side-wall band (Z 15.62..17.10) with the visible liner panels,
        // closing the ~9 cm recessed gap so mounted posters sit flush and stay clickable.
        AlignCockpitSideWallColliders(data,art,nodes);

        // Fit simplified boiler colliders tightly to the visible FT24 plinth, square firebox corners, and cylinder/dome drum.
        FitBoilerColliders(data,nodes);
    }

    static void AlignCockpitSideWallColliders(AssetData data,R14Interior.Pack art,Dictionary<string,NodeData> nodes)
    {
        var cockpit=data.Colliders.FirstOrDefault(c=>c.Name=="COL_CAB_Cockpit_WallAndWindshield");
        if(cockpit==null)return;
        var linerTris=new List<(Vector3 A,Vector3 B,Vector3 C)>();
        foreach(var piece in art.Fixed){
            if(piece.Door)continue;
            if(!piece.Name.Contains("左舷依隔断分色内衬",StringComparison.Ordinal) &&
               !piece.Name.Contains("右舷依隔断分色内衬",StringComparison.Ordinal))continue;
            foreach(var partId in piece.Parts){
                if(!art.Meshes.TryGetValue(partId,out var mesh))continue;
                var mv=mesh.Vertices;var idx=mesh.Triangles;
                for(int j=0;j+2<idx.Length;j+=3){
                    int i0=idx[j]*3,i1=idx[j+1]*3,i2=idx[j+2]*3;
                    var a=new Vector3(mv[i0],mv[i0+1],mv[i0+2]);
                    var b=new Vector3(mv[i1],mv[i1+1],mv[i1+2]);
                    var c=new Vector3(mv[i2],mv[i2+1],mv[i2+2]);
                    if(MathF.Max(a.Z,MathF.Max(b.Z,c.Z))<15.50f || MathF.Min(a.Z,MathF.Min(b.Z,c.Z))>17.55f)continue;
                    if(MathF.Max(MathF.Abs(a.X),MathF.Max(MathF.Abs(b.X),MathF.Abs(c.X)))<3.80f)continue;
                    linerTris.Add((a,b,c));
                }
            }
        }
        if(linerTris.Count==0)return;
        var pv=V(nodes[cockpit.Node].Pivot);
        var verts=cockpit.Vertices.ToList();
        var tris=cockpit.Triangles.ToList();
        float SampleLinerX(float signX,float y,float z,float fallbackAbsX){
            float queryY=Math.Clamp(y,.02f,2.80f);
            float visAbsX=float.PositiveInfinity;
            foreach(var (a,b,c) in linerTris){
                float det=(b.Y-a.Y)*(c.Z-a.Z)-(b.Z-a.Z)*(c.Y-a.Y);
                if(MathF.Abs(det)<1e-8f)continue;
                float u=((c.Z-a.Z)*(queryY-a.Y)+(a.Y-c.Y)*(z-a.Z))/det;
                float w=((a.Z-b.Z)*(queryY-a.Y)+(b.Y-a.Y)*(z-a.Z))/det;
                if(u<-1e-4f || w<-1e-4f || u+w>1.0001f)continue;
                float wx=a.X+u*(b.X-a.X)+w*(c.X-a.X);
                if(signX*wx<=0f)continue;
                float ax=MathF.Abs(wx);
                if(ax>=3.80f && ax<=4.35f && ax<visAbsX)visAbsX=ax;
            }
            return float.IsFinite(visAbsX) && visAbsX>fallbackAbsX+.0005f && visAbsX<=4.30f ? visAbsX-.0005f : fallbackAbsX;
        }
        bool IsRear(int idx){
            float x=pv.X+verts[idx*3],y=pv.Y+verts[idx*3+1],z=pv.Z+verts[idx*3+2];
            return MathF.Abs(x)>=4.20f && z>=15.44f && z<=15.50f && y>=0f && y<=2.50f;
        }
        bool IsFront(int idx){
            float x=pv.X+verts[idx*3],y=pv.Y+verts[idx*3+1],z=pv.Z+verts[idx*3+2];
            return MathF.Abs(x)>=3.90f && z>=16.90f && z<=17.60f && y>=0f && y<=2.50f;
        }
        int AddWorld(Vector3 wp){
            int id=verts.Count/3;
            verts.Add(wp.X-pv.X);verts.Add(wp.Y-pv.Y);verts.Add(wp.Z-pv.Z);
            return id;
        }
        Vector3 GetWorld(int idx)=>new(pv.X+verts[idx*3],pv.Y+verts[idx*3+1],pv.Z+verts[idx*3+2]);
        static (int A,int B) EdgeKey(int a,int b)=>a<b?(a,b):(b,a);
        var edgeCounts=new Dictionary<(int A,int B),int>();
        for(int t=0;t+2<tris.Count;t+=3){
            int i0=tris[t],i1=tris[t+1],i2=tris[t+2];
            foreach(var e in new[]{EdgeKey(i0,i1),EdgeKey(i1,i2),EdgeKey(i2,i0)})
                edgeCounts[e]=edgeCounts.TryGetValue(e,out int cnt)?cnt+1:1;
        }
        bool IsBoundary(int a,int b)=>edgeCounts.TryGetValue(EdgeKey(a,b),out int cnt) && cnt==1;
        const int slices=4;
        var edgeCache=new Dictionary<(int A,int B),int[]>();
        int[] SplitEdge(int a,int b){
            var key=EdgeKey(a,b);
            if(edgeCache.TryGetValue(key,out var cached))return a<b?cached:cached.Reverse().ToArray();
            var wa=GetWorld(a);var wb=GetWorld(b);
            var arr=new int[slices+1];
            arr[0]=a;arr[slices]=b;
            for(int s=1;s<slices;s++){
                float t=s/(float)slices;
                var wp=Vector3.Lerp(wa,wb,t);
                float signX=wp.X<0f?-1f:1f;
                wp.X=signX*SampleLinerX(signX,wp.Y,wp.Z,MathF.Abs(wp.X));
                arr[s]=AddWorld(wp);
            }
            edgeCache[key]=a<b?arr:arr.Reverse().ToArray();
            return arr;
        }
        bool HasSplit(int a,int b)=>edgeCache.ContainsKey(EdgeKey(a,b));
        int[] GetSplit(int a,int b){
            var arr=edgeCache[EdgeKey(a,b)];
            return a<b?arr:arr.Reverse().ToArray();
        }
        // Pass 1: register interior spanning Rear<->Front edges from vertical side-wall triangles only,
        // never touching outer mesh boundary edges (e.g. floor seams).
        var sillTris=new List<(int I0,int I1,int I2)>();
        for(int t=0;t+2<tris.Count;t+=3){
            int i0=tris[t],i1=tris[t+1],i2=tris[t+2];
            int rc=(IsRear(i0)?1:0)+(IsRear(i1)?1:0)+(IsRear(i2)?1:0);
            int fc=(IsFront(i0)?1:0)+(IsFront(i1)?1:0)+(IsFront(i2)?1:0);
            if(rc+fc!=3 || rc<1 || fc<1)continue;
            var n=Vector3.Cross(GetWorld(i1)-GetWorld(i0),GetWorld(i2)-GetWorld(i0));
            float len=n.Length();
            if(len<1e-6f)continue;
            n/=len;
            if(MathF.Abs(n.X)>=.85f){
                foreach(var (u,v) in new[]{(i0,i1),(i1,i2),(i2,i0)})
                    if(IsRear(u)!=IsRear(v) && !IsBoundary(u,v))
                        SplitEdge(u,v);
            }else if(MathF.Abs(n.Y)>=.85f){
                sillTris.Add((i0,i1,i2));
            }
        }
        // Keep horizontal window-sill ledge triangles strictly monotone and un-folded (inboard of outer wall edge).
        foreach(var (i0,i1,i2) in sillTris){
            int rearV=IsRear(i0)?i0:(IsRear(i1)?i1:i2);
            int f0=rearV==i0?i1:i0;
            int f1=rearV==i2?i1:i2;
            bool f0Inner=MathF.Abs(GetWorld(f0).X)<MathF.Abs(GetWorld(f1).X);
            int innerF=f0Inner?f0:f1,outerF=f0Inner?f1:f0;
            if(!HasSplit(rearV,innerF) || !HasSplit(rearV,outerF))continue;
            var eIn=GetSplit(rearV,innerF);
            var eOut=GetSplit(rearV,outerF);
            for(int s=1;s<slices;s++){
                var wi=GetWorld(eIn[s]);
                var wo=GetWorld(eOut[s]);
                float signX=wi.X<0f?-1f:1f;
                float targetAbs=MathF.Min(MathF.Abs(wi.X),MathF.Abs(wo.X)-.004f*(s/(float)slices));
                verts[eIn[s]*3]=signX*targetAbs-pv.X;
            }
        }
        // Pass 2: conformally subdivide EVERY triangle incident to any split edge (zero T-junction cracks).
        var outTris=new List<int>(tris.Count+480);
        for(int t=0;t+2<tris.Count;t+=3){
            int i0=tris[t],i1=tris[t+1],i2=tris[t+2];
            bool e01=HasSplit(i0,i1),e12=HasSplit(i1,i2),e20=HasSplit(i2,i0);
            int cnt=(e01?1:0)+(e12?1:0)+(e20?1:0);
            if(cnt==0){
                outTris.Add(i0);outTris.Add(i1);outTris.Add(i2);
            }else if(cnt==1){
                int apex,b,c;
                if(e12){apex=i0;b=i1;c=i2;}
                else if(e20){apex=i1;b=i2;c=i0;}
                else{apex=i2;b=i0;c=i1;}
                var bc=GetSplit(b,c);
                for(int s=0;s<slices;s++){
                    outTris.Add(apex);outTris.Add(bc[s]);outTris.Add(bc[s+1]);
                }
            }else if(cnt==2){
                int apex,b,c;
                if(!e12){apex=i0;b=i1;c=i2;}
                else if(!e20){apex=i1;b=i2;c=i0;}
                else{apex=i2;b=i0;c=i1;}
                var ab=GetSplit(apex,b);
                var ac=GetSplit(apex,c);
                outTris.Add(apex);outTris.Add(ab[1]);outTris.Add(ac[1]);
                for(int s=1;s<slices;s++){
                    outTris.Add(ab[s]);outTris.Add(ab[s+1]);outTris.Add(ac[s+1]);
                    outTris.Add(ab[s]);outTris.Add(ac[s+1]);outTris.Add(ac[s]);
                }
            }else{
                throw new InvalidOperationException("Unexpected cockpit triangle with 3 split edges");
            }
        }
        cockpit.Vertices=verts.ToArray();
        cockpit.Triangles=outTris.ToArray();
    }

    static void FitBoilerColliders(AssetData data,Dictionary<string,NodeData> nodes)
    {
        float[][] Corners(Vector3 lo,Vector3 hi)=>new[]{
            A(lo),A(new(hi.X,lo.Y,lo.Z)),A(new(hi.X,hi.Y,lo.Z)),A(new(lo.X,hi.Y,lo.Z)),
            A(new(lo.X,lo.Y,hi.Z)),A(new(hi.X,lo.Y,hi.Z)),A(hi),A(new(lo.X,hi.Y,hi.Z))};
        void SetBox(string colliderName,Vector3 worldMin,Vector3 worldMax){
            var c=data.Colliders.FirstOrDefault(x=>x.Name==colliderName);
            if(c==null)return;
            var pv=V(nodes[c.Node].Pivot);
            var corners=Corners(worldMin-pv,worldMax-pv);
            c.Boxes=new[]{corners};
            c.Vertices=corners.SelectMany(p=>p).ToArray();
        }
        SetBox("COL_EQ_BoilerPlinth",new(-1.6040f,-.0208f,10.8750f),new(1.6040f,.1460f,13.7915f));
        SetBox("COL_EQ_FireboxRear",new(-1.3542f,.1146f,10.9375f),new(1.3542f,1.1880f,13.2500f));
        SetBox("COL_EQ_FireboxCheekLeft",new(.4417f,.1146f,13.2500f),new(1.3542f,1.1880f,13.7292f));
        SetBox("COL_EQ_FireboxCheekRight",new(-1.3542f,.1146f,13.2500f),new(-.4417f,1.1880f,13.7292f));

        var drum=data.Colliders.FirstOrDefault(x=>x.Name=="COL_EQ_BoilerDrum");
        if(drum==null)return;
        var drumPivot=V(nodes[drum.Node].Pivot);
        const int sides=20;
        const float cz=12.33335f;
        (float r,float y)[] rings={
            (.50f,2.736f),
            (.85f,2.700f),
            (1.15f,2.625f),
            (1.35f,2.525f),
            (1.400f,2.375f),
            (1.400f,1.188f)
        };
        var verts=new List<float>((2+rings.Length*sides)*3);
        void AddV(float wx,float wy,float wz){
            verts.Add(wx-drumPivot.X);verts.Add(wy-drumPivot.Y);verts.Add(wz-drumPivot.Z);
        }
        AddV(0f,2.748f,cz); // index 0: top center
        foreach(var (r,y) in rings){
            for(int k=0;k<sides;k++){
                float theta=k*(2f*MathF.PI/sides);
                AddV(r*MathF.Cos(theta),y,cz+r*MathF.Sin(theta));
            }
        }
        int botIdx=1+rings.Length*sides;
        AddV(0f,1.188f,cz); // bottom center

        var tris=new List<int>(sides*(2+(rings.Length-1)*2)*3);
        void Tri(int i0,int i1,int i2){tris.Add(i0);tris.Add(i1);tris.Add(i2);}
        for(int k=0;k<sides;k++){
            int next=(k+1)%sides;
            // Unity left-handed outward winding: CW when viewed from outside (+Y top fan)
            Tri(0,1+next,1+k);
        }
        for(int ri=0;ri<rings.Length-1;ri++){
            int uBase=1+ri*sides;
            int lBase=uBase+sides;
            for(int k=0;k<sides;k++){
                int next=(k+1)%sides;
                Tri(uBase+k,uBase+next,lBase+k);
                Tri(uBase+next,lBase+next,lBase+k);
            }
        }
        int lastBase=1+(rings.Length-1)*sides;
        for(int k=0;k<sides;k++){
            int next=(k+1)%sides;
            Tri(botIdx,lastBase+k,lastBase+next);
        }
        drum.Boxes=Array.Empty<float[][]>();
        drum.Shape="convex";
        drum.Vertices=verts.ToArray();
        drum.Triangles=tris.ToArray();
    }
}
