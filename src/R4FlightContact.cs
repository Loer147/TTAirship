using UnityEngine;
using UObject=UnityEngine.Object;

namespace TTAirship;

internal static class R4FlightLayers
{
    // Excludes non-solid/helper layers (Water=4, ParticleKiller=13, NoCollidePlayer=15, NPC=16,
    // Gear=17, Corpse=20, Trigger*=10/21/25/30/31, SoundEmitter=22, InteractivePropNoCollidePlayer=24,
    // CharacterControllerCollideOnly=26 invisible pedestrian map walls, NPCBones=27).
    // Climber foot probes in SteamFlight.SurfaceBelow explicitly add (1 << 26).
    internal const int ObstacleMask =
        (1 << 0)  | // Default
        (1 << 3)  | // Legacy solid
        (1 << 6)  | // Decoration
        (1 << 7)  | // Train
        (1 << 8)  | // Ground (terrain & lake/sea ice)
        (1 << 9)  | // TerrainObject (trees, boulders, cliffs)
        (1 << 11) | // Buildings (structures, fishing huts, bridges)
        (1 << 12) | // InteractivePropNoCollideGear
        (1 << 18) | // Container
        (1 << 19) | // InteractiveProp
        (1 << 28);  // GroundNoNavmesh (cliffs, roofs, ice ridges)

    const float EnvMinX=-7.5f, EnvStepX=.25f;
    const float EnvMinZ=-32f, EnvStepZ=.50f;
    const int EnvCols=60, EnvRows=132;
    static float[]? hullMinY;
    static float[]? hullMaxY;
    static AssetData? preparedEnvelope;

    internal static void PrepareHullEnvelope(AssetData data)
    {
        if(ReferenceEquals(preparedEnvelope,data))return;
        int nCells=EnvCols*EnvRows;
        var minY=new float[nCells];
        var maxY=new float[nCells];
        for(int i=0;i<nCells;i++){
            minY[i]=float.PositiveInfinity;
            maxY[i]=float.NegativeInfinity;
        }
        var pivots=new Dictionary<string,Vector3>(StringComparer.Ordinal);
        if(data.Nodes!=null)
            foreach(var n in data.Nodes)
                if(n.Pivot!=null && n.Pivot.Length>=3)
                    pivots[n.Name]=AirshipAsset.V(n.Pivot);

        if(data.Colliders!=null){
            foreach(var c in data.Colliders){
                if(c.Name is not ("COL_EXT_HullSkin" or "COL_EXT_TailFin_Lower" or "COL_EXT_TailFin_Lower_ControlSurface"))continue;
                if(c.Vertices==null || c.Triangles==null)continue;
                pivots.TryGetValue(c.Node,out var pivot);
                var pts=new Vector3[c.Vertices.Length/3];
                for(int j=0;j<pts.Length;j++)
                    pts[j]=pivot+new Vector3(c.Vertices[3*j],c.Vertices[3*j+1],c.Vertices[3*j+2]);

                for(int t=0;t+2<c.Triangles.Length;t+=3){
                    var a=pts[c.Triangles[t]];
                    var b=pts[c.Triangles[t+1]];
                    var d=pts[c.Triangles[t+2]];
                    float det=(b.x-a.x)*(d.z-a.z)-(b.z-a.z)*(d.x-a.x);
                    bool validDet=Mathf.Abs(det)>=1e-8f;
                    float invDet=validDet ? 1f/det : 0f;

                    float triMinX=Mathf.Min(a.x,Mathf.Min(b.x,d.x));
                    float triMaxX=Mathf.Max(a.x,Mathf.Max(b.x,d.x));
                    float triMinZ=Mathf.Min(a.z,Mathf.Min(b.z,d.z));
                    float triMaxZ=Mathf.Max(a.z,Mathf.Max(b.z,d.z));

                    int ix0=Math.Clamp((int)MathF.Floor((triMinX-EnvMinX)/EnvStepX),0,EnvCols-1);
                    int ix1=Math.Clamp((int)MathF.Floor((triMaxX-EnvMinX)/EnvStepX),0,EnvCols-1);
                    int iz0=Math.Clamp((int)MathF.Floor((triMinZ-EnvMinZ)/EnvStepZ),0,EnvRows-1);
                    int iz1=Math.Clamp((int)MathF.Floor((triMaxZ-EnvMinZ)/EnvStepZ),0,EnvRows-1);

                    for(int ix=ix0;ix<=ix1;ix++){
                        float x0=EnvMinX+ix*EnvStepX,x1=x0+EnvStepX;
                        for(int iz=iz0;iz<=iz1;iz++){
                            float z0=EnvMinZ+iz*EnvStepZ,z1=z0+EnvStepZ;
                            int idx=ix*EnvRows+iz;
                            float cMin=minY[idx],cMax=maxY[idx];

                            // Exact min/max Y of triangle over [x0,x1]x[z0,z1]:
                            // 1) triangle vertices inside cell
                            RecordCellVertex(a,x0,x1,z0,z1,ref cMin,ref cMax);
                            RecordCellVertex(b,x0,x1,z0,z1,ref cMin,ref cMax);
                            RecordCellVertex(d,x0,x1,z0,z1,ref cMin,ref cMax);
                            // 2) cell corners inside triangle
                            if(validDet){
                                RecordCellSample(x0,z0,a,b,d,invDet,ref cMin,ref cMax);
                                RecordCellSample(x1,z0,a,b,d,invDet,ref cMin,ref cMax);
                                RecordCellSample(x0,z1,a,b,d,invDet,ref cMin,ref cMax);
                                RecordCellSample(x1,z1,a,b,d,invDet,ref cMin,ref cMax);
                            }
                            // 3) triangle edge intersections with cell borders
                            RecordEdgeCellCuts(a,b,x0,x1,z0,z1,ref cMin,ref cMax);
                            RecordEdgeCellCuts(b,d,x0,x1,z0,z1,ref cMin,ref cMax);
                            RecordEdgeCellCuts(d,a,x0,x1,z0,z1,ref cMin,ref cMax);

                            minY[idx]=cMin;
                            maxY[idx]=cMax;
                        }
                    }
                }
            }
        }
        hullMinY=minY;
        hullMaxY=maxY;
        preparedEnvelope=data;
    }

    static void RecordCellVertex(Vector3 v,float x0,float x1,float z0,float z1,ref float minY,ref float maxY)
    {
        if(v.x<x0-1e-5f || v.x>x1+1e-5f || v.z<z0-1e-5f || v.z>z1+1e-5f)return;
        if(v.y<minY)minY=v.y;
        if(v.y>maxY)maxY=v.y;
    }

    static void RecordCellSample(float cx,float cz,Vector3 a,Vector3 b,Vector3 d,float invDet,ref float minY,ref float maxY)
    {
        float px=cx-a.x,pz=cz-a.z;
        float u=(px*(d.z-a.z)-pz*(d.x-a.x))*invDet;
        if(u<-1e-5f || u>1f+1e-5f)return;
        float v=((b.x-a.x)*pz-(b.z-a.z)*px)*invDet;
        if(v<-1e-5f || u+v>1f+1e-5f)return;
        float y=a.y+u*(b.y-a.y)+v*(d.y-a.y);
        if(y<minY)minY=y;
        if(y>maxY)maxY=y;
    }

    static void RecordEdgeCellCuts(Vector3 p,Vector3 q,float x0,float x1,float z0,float z1,ref float minY,ref float maxY)
    {
        float dx=q.x-p.x,dz=q.z-p.z,dy=q.y-p.y;
        if(Mathf.Abs(dx)>1e-7f){
            float invDx=1f/dx;
            CheckEdgeCutX(p,dy,dz,x0,invDx,z0,z1,ref minY,ref maxY);
            CheckEdgeCutX(p,dy,dz,x1,invDx,z0,z1,ref minY,ref maxY);
        }
        if(Mathf.Abs(dz)>1e-7f){
            float invDz=1f/dz;
            CheckEdgeCutZ(p,dy,dx,z0,invDz,x0,x1,ref minY,ref maxY);
            CheckEdgeCutZ(p,dy,dx,z1,invDz,x0,x1,ref minY,ref maxY);
        }
    }

    static void CheckEdgeCutX(Vector3 p,float dy,float dz,float xLine,float invDx,float z0,float z1,ref float minY,ref float maxY)
    {
        float t=(xLine-p.x)*invDx;
        if(t<=0f || t>=1f)return;
        float z=p.z+t*dz;
        if(z<z0-1e-5f || z>z1+1e-5f)return;
        float y=p.y+t*dy;
        if(y<minY)minY=y;
        if(y>maxY)maxY=y;
    }

    static void CheckEdgeCutZ(Vector3 p,float dy,float dx,float zLine,float invDz,float x0,float x1,ref float minY,ref float maxY)
    {
        float t=(zLine-p.z)*invDz;
        if(t<=0f || t>=1f)return;
        float x=p.x+t*dx;
        if(x<x0-1e-5f || x>x1+1e-5f)return;
        float y=p.y+t*dy;
        if(y<minY)minY=y;
        if(y>maxY)maxY=y;
    }

    internal static bool TryGetFuselageBottomRefY(Vector3 local,out float refY)
    {
        var minY=hullMinY;
        var maxY=hullMaxY;
        if(minY==null || maxY==null){
            refY=0f;
            return false;
        }
        int ix=(int)MathF.Floor((local.x-EnvMinX)/EnvStepX);
        int iz=(int)MathF.Floor((local.z-EnvMinZ)/EnvStepZ);
        if((uint)ix>=EnvCols || (uint)iz>=EnvRows){
            refY=0f;
            return false;
        }
        int idx=ix*EnvRows+iz;
        float colMinY=minY[idx],colMaxY=maxY[idx];
        if(colMinY>colMaxY || local.y<colMinY-.45f || local.y>colMinY+.65f || colMaxY<local.y+.85f){
            refY=0f;
            return false;
        }
        refY=local.y+.50f;
        return true;
    }
}

public sealed partial class Mod
{
    static readonly R4Impact hullImpact=new();
    static readonly Func<Vector3,Vector3,Quaternion,bool> impactQuery=InspectFlightBox,leafQuery=InspectFlightLeaf;
    static Vector3 impactOrigin,impactLinearVelocity,impactAngularVelocity;
    static Vector3 rejectedCentre,rejectedExtents,stepTranslation;
    static Vector3 stepStart;
    static Quaternion stepRotation;
    static float stepAngularPad;
    static int lastBoxCount;
    static BoxCollider? penetrationProbe;
    static Vector3 probeSize;
    static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Collider>? detailHits;
    readonly record struct Surface(Vector3 Point,Vector3 Normal,float Depth,int Triangle=-1);
    static readonly Dictionary<(int,int),bool> supportFaces=new();
    static readonly Func<Vector3,Vector3,Quaternion,bool> supportBranch=ClearSupportBranch,supportLeaf=ClearSupportLeaf;
    static Collider? supportOwner;
    static int supportTriangle;
    static int checkedShapeId,separatingHeightfield;
    static bool checkedTerrain,checkedCapsule,checkedConcaveMesh,checkedNonConvex;
    static readonly (Vector3 End, Vector3 Dir, int Axis)[] boxEdgeRays={
        // 4 X-edges
        (new(-1,-1,-1),new(1,0,0),0),(new(-1,1,-1),new(1,0,0),0),(new(-1,-1,1),new(1,0,0),0),(new(-1,1,1),new(1,0,0),0),
        // 4 Y-edges
        (new(-1,-1,-1),new(0,1,0),1),(new(1,-1,-1),new(0,1,0),1),(new(-1,-1,1),new(0,1,0),1),(new(1,-1,1),new(0,1,0),1),
        // 4 Z-edges
        (new(-1,-1,-1),new(0,0,1),2),(new(1,-1,-1),new(0,0,1),2),(new(-1,1,-1),new(0,0,1),2),(new(1,1,-1),new(0,0,1),2),
    };
    static readonly Vector3[] faceProbeSigns={
        new(0,0,0),
        new(-1,-1,-1),new(1,-1,-1),new(-1,1,-1),new(1,1,-1),
        new(-1,-1,1),new(1,-1,1),new(-1,1,1),new(1,1,1),
        new(0,-1,-1),new(0,1,-1),new(0,-1,1),new(0,1,1),
        new(-1,0,-1),new(1,0,-1),new(-1,0,1),new(1,0,1),
        new(-1,-1,0),new(1,-1,0),new(-1,1,0),new(1,1,0)
    };
    internal static float CollisionLampLevel=>hullImpact.LampLevel;

    static void ResetFlightImpact()
    {
        ResetImpactShake();
        hullImpact.Reset();
        if(penetrationProbe!=null)UObject.Destroy(penetrationProbe.gameObject);
        penetrationProbe=null;
        probeSize=default;
    }

    static void PrepareImpact(Vector3 origin,Quaternion rotation,HorizontalVelocity horizontal,float up,float yaw,float pitchRate)
    {
        checkedShapeId=0;
        checkedTerrain=checkedCapsule=checkedConcaveMesh=checkedNonConvex=false;
        var right=rotation*Vector3.right;
        var forward=Vector3.Cross(right,Vector3.up).normalized;
        impactOrigin=origin;
        impactLinearVelocity=forward*horizontal.Forward+right*horizontal.Right+Vector3.up*up;
        impactAngularVelocity=(Vector3.up*yaw-right*pitchRate)*Mathf.Deg2Rad;
    }

    static bool InspectFlightBox(Vector3 centre,Vector3 extents,Quaternion rotation)
    {
        if(ClearBox(centre,extents,rotation))return true;
        if(separatingHeightfield!=0 && lastBoxCount<overlaps.Length){
            bool other=false;
            for(int i=0;i<lastBoxCount;i++){
                var collider=overlaps[i];
                if(ExternalFlightObstacle(collider) && collider.GetInstanceID()!=separatingHeightfield){other=true;break;}
            }
            if(!other)return true;
        }
        rejectedCentre=centre;
        rejectedExtents=extents;
        return false;
    }

    static bool CheckFlightContact(Vector3 position,Quaternion rotation,Vector3 delta,float pad)
    {
        stepTranslation=delta;
        stepAngularPad=pad;
        separatingHeightfield=0;
        stepStart=position-delta;stepRotation=rotation;
        supportFaces.Clear();
        return ship!.ClearFlightPose(position,rotation,delta,pad,impactQuery,leafQuery);
    }

    static bool InspectFlightLeaf(Vector3 mid,Vector3 ext,Quaternion q)
    {
        var candidates=overlaps;
        int count=lastBoxCount;
        if(count==overlaps.Length){
            candidates=Physics.OverlapBox(rejectedCentre,rejectedExtents,q,AirshipAsset.ObstacleMask,QueryTriggerInteraction.Ignore);
            count=candidates.Length;
        }
        var start=mid-stepTranslation*.5f;
        var end=mid+stepTranslation*.5f;
        var centreVelocity=impactLinearVelocity+Vector3.Cross(impactAngularVelocity,mid-impactOrigin);
        bool quiet=centreVelocity.magnitude+impactAngularVelocity.magnitude*ext.magnitude<.55f;
        bool clear=true;
        for(int i=0;i<count;i++){
            var obstacle=candidates[i];
            if(!ExternalFlightObstacle(obstacle))continue;
            if(separatingHeightfield!=0 && obstacle.GetInstanceID()==separatingHeightfield)continue;
            // Rotation still uses its conservative swept bound. AdvanceTrack can
            // retry a pure translation at the old rotation to leave a contact.
            if(stepAngularPad<=1e-7f && CanSeparate(obstacle,start,end,ext,q))continue;
            clear=false;
            int id=obstacle.GetInstanceID();
            if(quiet){hullImpact.RefreshQuietContact(id);continue;}
            // The instance that blocked translation often starts this frame at
            // distance zero. Ignore the synthetic -cast-direction normal there.
            var inward=stepTranslation.sqrMagnitude>1e-12f ? stepTranslation.normalized : centreVelocity.normalized;
            bool found=CastContact(obstacle,start,ext,q,inward,stepTranslation.magnitude,out var s) ||
                Penetration(obstacle,end,ext,q,out s);
            if(found)ObserveSurface(id,s);
            // The ground and a vertical face can belong to the same mesh. A
            // lateral witness alone cannot measure the downward strike.
            if(centreVelocity.y<-.55f && (!found || s.Normal.y<.45f) &&
               (FaceRay(obstacle,mid,rejectedExtents,q,Vector3.up,out var floor) ||
                BackedCast(obstacle,mid,rejectedExtents,q,Vector3.down,out floor))){
                ObserveSurface(id,floor);found=true;
            }
            if(!found && (FaceRay(obstacle,mid,rejectedExtents,q,-inward,out s) ||
                BackedCast(obstacle,mid,rejectedExtents,q,inward,out s) ||
                Penetration(obstacle,mid,rejectedExtents,q,out s)))ObserveSurface(id,s);
        }
        return clear;
    }

    static Vector3 SupportReference(Vector3 cellCenter)
    {
        var local=Quaternion.Inverse(stepRotation)*(cellCenter-stepStart);
        float refY=R4FlightLayers.TryGetFuselageBottomRefY(local,out var lifted) ? lifted : local.y;
        return stepStart+stepRotation*new Vector3(local.x,refY,local.z);
    }

    static void ObserveSurface(int id,Surface surface)
    {
        var velocity=R4Impact.VelocityAt(N(impactLinearVelocity),N(impactAngularVelocity),N(surface.Point-impactOrigin));
        hullImpact.Observe(id,N(surface.Point),N(surface.Normal),velocity,impactLinearVelocity.y);
    }

    static bool CanSeparate(Collider obstacle,Vector3 start,Vector3 end,Vector3 ext,Quaternion q)
    {
        var delta=stepTranslation;
        if(delta.sqrMagnitude<=0)return false;
        var direction=delta.normalized;
        // Unity's normalized getter zeros extremely slow, but valid, takeoff
        // steps. A vertical push starts from rest after the old save is loaded.
        if(direction.sqrMagnitude<.9f)direction=delta/delta.magnitude;
        int id=obstacle.GetInstanceID();
        if(checkedShapeId!=id){
            checkedShapeId=id;
            var kind=obstacle.GetIl2CppType().Name;
            checkedCapsule=kind=="CapsuleCollider";
            checkedConcaveMesh=kind=="MeshCollider" && obstacle.TryCast<MeshCollider>() is { convex:false };
            checkedTerrain=kind=="TerrainCollider" &&
                Vector3.Dot(obstacle.transform.TransformVector(Vector3.up).normalized,Vector3.up)>.99999f;
            checkedNonConvex=checkedConcaveMesh || checkedTerrain;
        }
        if(checkedCapsule)return ClearCapsuleTranslation(obstacle,start,end,ext,q,direction,delta.magnitude);
        if(delta.y>0 && delta.x==0 && delta.z==0 && checkedTerrain &&
           IsBelowOrTouchingUprightTerrain(obstacle,(start+end)*.5f,rejectedExtents,q)){
            // In an upright heightfield the solid column ends at a single
            // height. A vertical lift can only reduce its occupied length;
            // separate caves, bridges and props still receive their own tests.
            separatingHeightfield=obstacle.GetInstanceID();
            return true;
        }
        var hullRef=SupportReference(start);
        bool penetrates=Penetration(obstacle,start,ext,q,out var before);
        if(!penetrates && !OverlapsObstacle(obstacle,start,ext,q) && !OverlapsObstacle(obstacle,end,ext,q)){
            float distance=delta.magnitude;
            if(!CastContact(obstacle,start,ext,q,direction,distance,out _,true) &&
               !CastContact(obstacle,end,ext,q,-direction,distance,out _,true))
                return true;
        }
        bool verifiedSpire=false;
        Surface spireBefore=default;
        if(checkedNonConvex && penetrates){
            // On a non-convex multi-sheet mesh, Penetration can return either a downward back-face MTD
            // from an ice sheet OR a smaller MTD to a lower floor hiding a deeper upper ledge.
            if(FaceRay(obstacle,start,ext,q,-direction,out var opposing) &&
               Vector3.Dot(direction,opposing.Normal)<-.0001f)return false;
            if(Vector3.Dot(direction,before.Normal)<=.0001f){
                var flipBefore=-before.Normal;
                bool verifiedSheet=FaceRay(obstacle,start,ext,q,flipBefore,out var sheetFront) &&
                    Vector3.Dot(direction,sheetFront.Normal)>.0001f &&
                    Mathf.Abs(Vector3.Dot(sheetFront.Point-before.Point,sheetFront.Normal))<=.04f &&
                    TrailingSupport(start,hullRef,sheetFront);
                if(!verifiedSheet && !ExitingBuriedSurface(obstacle,start,end,ext,q,out _)){
                    if(TryCastLowerSupport(obstacle,start,ext,q,direction,hullRef,out spireBefore))
                        verifiedSpire=true;
                    else
                        return false;
                }
                penetrates=false;
            }else if(FaceRay(obstacle,start,ext,q,direction,out var deepestFront) &&
                     (deepestFront.Depth>before.Depth+.0001f ||
                      !TrailingSupport(start,hullRef,deepestFront))){
                before=deepestFront;
                penetrates=false;
            }
        }
        if(!penetrates){
            bool touching=verifiedSpire;
            if(verifiedSpire)before=spireBefore;
            else touching=FaceRay(obstacle,start,ext,q,direction,out before) &&
                (before.Depth<=.0001f || OverlapsObstacle(obstacle,start,ext,q)) &&
                TrailingSupport(start,hullRef,before);
            if(!touching && OverlapsObstacle(obstacle,start,ext,q) &&
               Penetration(obstacle,start,ext+Vector3.one*.003f,q,out var graze) &&
               Vector3.Dot(direction,graze.Normal)>.0001f &&
               TrailingSupport(start,hullRef,graze) &&
               !CastContact(obstacle,start,ext,q,direction,delta.magnitude,out _,false) &&
               !(checkedNonConvex && BackedCast(obstacle,start,ext,q,direction,out var grazeOpp) &&
                 Vector3.Dot(direction,grazeOpp.Normal)<-.05f && Within(grazeOpp.Point,start,ext,q,.002f))){
                before=graze with { Depth=0f };
                touching=true;
            }
            if(!touching && TryCastLowerSupport(obstacle,start,ext,q,direction,hullRef,out before))
                touching=true;
            if(!touching && !ExitingBuriedSurface(obstacle,start,end,ext,q,out before))return false;
        }
        if(Vector3.Dot(direction,before.Normal)<=.0001f)return false;
        bool endBlocked=Penetration(obstacle,end,ext,q,out var after) &&
            (Vector3.Dot(direction,after.Normal)<-.0001f || after.Depth>before.Depth+.0001f);
        if(checkedNonConvex){
            if(FaceRay(obstacle,end,ext,q,-direction,out var endOpposing) &&
               Vector3.Dot(direction,endOpposing.Normal)<-.0001f)return false;
            if(checkedConcaveMesh && BackedCast(obstacle,end,ext,q,direction,out var endOppCast) &&
               Vector3.Dot(direction,endOppCast.Normal)<-.05f && Within(endOppCast.Point,end,ext,q,.002f))return false;
            if(FaceRay(obstacle,end,ext,q,before.Normal,out var endFront) &&
               (Vector3.Dot(direction,endFront.Normal)<=.0001f || endFront.Depth>before.Depth+.0001f))return false;
            if(endBlocked){
                var flipped=-after.Normal;
                bool coplanarBackface=Vector3.Dot(direction,flipped)>.0001f &&
                    Vector3.Dot(flipped,before.Normal)>=.8f &&
                    Mathf.Abs(Vector3.Dot(after.Point-before.Point,before.Normal))<=.03f &&
                    Vector3.Dot(end-after.Point,flipped)>=RadiusOn(ext,q,flipped)-before.Depth-.0001f &&
                    !(BackedCast(obstacle,end,ext,q,flipped,out var endCeil) &&
                      Vector3.Dot(flipped,endCeil.Normal)<-.05f && Within(endCeil.Point,end,ext,q,.002f));
                if(!coplanarBackface)return false;
            }
        }else if(endBlocked)return false;
        // A complex mesh can contain a floor AND a ceiling under one collider ID.
        // Certify the strips newly covered by this translation independently of
        // the old overlap. Never exempt the entire collider or neighbouring cells.
        var local=Quaternion.Inverse(q)*delta;
        var low=-ext;
        var high=ext;
        for(int axis=0;axis<3;axis++){
            float travel=local[axis];
            if(travel==0)continue;
            var stripLow=low;var stripHigh=high;
            if(travel>0){stripLow[axis]=ext[axis];stripHigh[axis]=high[axis]=ext[axis]+travel;}
            else{stripHigh[axis]=-ext[axis];stripLow[axis]=low[axis]=-ext[axis]+travel;}
            var strip=start+q*((stripLow+stripHigh)*.5f);
            var half=(stripHigh-stripLow)*.5f;
            // Preserve microscopic moves when subtracting two float extents
            // rounds the slab to zero. The end-depth check still bounds motion.
            half[axis]=Mathf.Max(.00001f,Mathf.Abs(travel)*.5f);
            if(!OverlapsObstacle(obstacle,strip,half,q))continue;
            if(FaceRay(obstacle,strip,half,q,-direction,out var leading) &&
               Vector3.Dot(direction,leading.Normal)<-.0001f)return false;
            if(!checkedNonConvex){
                if(Penetration(obstacle,strip,half,q,out var convexPen) &&
                   Vector3.Dot(direction,convexPen.Normal)<-.0001f)return false;
                if((FaceRay(obstacle,strip,half,q,direction,out var cSide) ||
                    FaceRay(obstacle,strip,half,q,before.Normal,out cSide)) &&
                   Vector3.Dot(direction,cSide.Normal)<=.0001f)return false;
                continue;
            }
            bool rayHit=FaceRay(obstacle,strip,half,q,before.Normal,out var side) ||
                        FaceRay(obstacle,strip,half,q,direction,out side);
            if(checkedConcaveMesh && BackedCast(obstacle,strip,half,q,direction,out var stripOppCast) &&
               Vector3.Dot(direction,stripOppCast.Normal)<-.05f && Within(stripOppCast.Point,strip,half,q,.002f))return false;
            if(Penetration(obstacle,strip,half,q,out var stripPen)){
                if(!rayHit){
                    side=stripPen;
                    if(Vector3.Dot(direction,side.Normal)<=0f && !TryFlipBackface(obstacle,direction,before,start,ext,strip,half,q,ref side))return false;
                }else{
                    // Also guard against a narrow protrusion/ceiling between sample rays caught by ComputePenetration.
                    bool agreesFront=Vector3.Dot(direction,stripPen.Normal)>.0001f &&
                        ((Vector3.Dot(stripPen.Normal,side.Normal)>=.8f &&
                          Mathf.Abs(Vector3.Dot(stripPen.Point-side.Point,before.Normal))<=.002f) ||
                         (FaceRay(obstacle,strip,half,q,stripPen.Normal,out var penFace) &&
                          Mathf.Abs(Vector3.Dot(penFace.Point-stripPen.Point,penFace.Normal))<=.03f &&
                          PiercedAtStart(obstacle,start,ext,q,penFace)));
                    if(!agreesFront){
                        var candidate=stripPen;
                        if(Vector3.Dot(direction,stripPen.Normal)>0f || !TryFlipBackface(obstacle,direction,before,start,ext,strip,half,q,ref candidate))return false;
                    }
                }
            }else if(!rayHit)return false;
            if(Vector3.Dot(direction,side.Normal)<=.0001f)return false;
            bool coplanar=Vector3.Dot(side.Normal,before.Normal)>=.8f &&
                Mathf.Abs(Vector3.Dot(side.Point-before.Point,before.Normal))<=.0001f;
            if(!coplanar){
                bool sameSupport=side.Triangle>=0 && OriginalTriangle(obstacle,side.Triangle);
                bool existingLowerSupport=!sameSupport && PiercedAtStart(obstacle,start,ext,q,side);
                if(!sameSupport && !existingLowerSupport)return false;
            }
        }
        return true;
    }

    static bool TrailingSupport(Vector3 start,Vector3 hullRef,Surface face)=>
        Vector3.Dot(start-face.Point,face.Normal)>=-.001f ||
        Vector3.Dot(hullRef-face.Point,face.Normal)>=-.001f;

    static bool PiercedAtStart(Collider obstacle,Vector3 start,Vector3 ext,Quaternion q,Surface face)=>
        Vector3.Dot(face.Point-start,face.Normal)<RadiusOn(ext,q,face.Normal)-.0005f &&
        Vector3.Dot(start-face.Point,face.Normal)>=-.001f &&
        (face.Triangle>=0
            ? FaceRay(obstacle,start,ext,q,face.Normal,out _,face.Triangle)
            : checkedTerrain && FaceRay(obstacle,start,ext,q,face.Normal,out var startTerrain) &&
              Vector3.Dot(start-startTerrain.Point,startTerrain.Normal)>=-.001f);

    static bool TryFlipBackface(Collider obstacle,Vector3 direction,Surface before,Vector3 start,Vector3 ext,
        Vector3 strip,Vector3 half,Quaternion q,ref Surface side)
    {
        var frontNormal=-side.Normal;
        if(Vector3.Dot(direction,frontNormal)<=.0001f)return false;
        if(Vector3.Dot(frontNormal,before.Normal)<.8f ||
           Mathf.Abs(Vector3.Dot(side.Point-before.Point,before.Normal))>.03f)
            return false;
        if(!(FaceRay(obstacle,strip,half,q,frontNormal,out var frontFace) ||
             FaceRay(obstacle,start,ext,q,frontNormal,out frontFace)) ||
           Mathf.Abs(Vector3.Dot(frontFace.Point-side.Point,frontFace.Normal))>.03f)
            return false;
        if(obstacle.Raycast(new Ray(frontFace.Point-frontNormal*.04f,frontNormal),out var upCeil,.08f) &&
           Vector3.Dot(frontNormal,upCeil.normal)<-.05f)return false;
        if(BackedCast(obstacle,strip,half,q,frontNormal,out var stripCeil) &&
           Vector3.Dot(frontNormal,stripCeil.Normal)<-.05f && Within(stripCeil.Point,strip,half,q,.002f))return false;
        side=side with { Normal=frontNormal, Triangle=frontFace.Triangle };
        return true;
    }

    static bool TryCastLowerSupport(Collider obstacle,Vector3 start,Vector3 ext,Quaternion q,Vector3 direction,Vector3 hullRef,out Surface support)
    {
        support=default;
        float reach=RadiusOn(ext,q,direction);
        float castDist=2f*reach+.025f;
        var origin=start+direction*(2f*reach+.02f);
        if(!CastContact(obstacle,origin,ext,q,-direction,castDist,out var hit,false))return false;
        if(Vector3.Dot(direction,hit.Normal)<=.05f || !Within(hit.Point,start,ext,q,.003f))return false;
        if(checkedNonConvex && BackedCast(obstacle,start,ext,q,direction,out var opp) &&
           Vector3.Dot(direction,opp.Normal)<-.05f && Within(opp.Point,start,ext,q,.002f))return false;
        float depth=Mathf.Max(0f,RadiusOn(ext,q,hit.Normal)-Vector3.Dot(start-hit.Point,hit.Normal));
        var candidate=hit with { Depth=depth };
        if(!TrailingSupport(start,hullRef,candidate))return false;
        support=candidate;
        return true;
    }

    static bool IsBelowOrTouchingUprightTerrain(Collider obstacle,Vector3 mid,Vector3 ext,Quaternion q)
    {
        if(FaceRay(obstacle,mid,ext,q,Vector3.up,out var terrain) && terrain.Normal.y>.01f)return true;
        if(BackedCast(obstacle,mid,ext,q,Vector3.down,out var castTerrain) && castTerrain.Normal.y>.01f)return true;
        // If a lower keel or tilted ladder leaf sits deeper below a sloped upright
        // heightfield surface, probe across box corners and edge midpoints so upslope
        // corners still certify pure +Y separation when mid sits over downslope terrain.
        float reach=RadiusOn(ext,q,Vector3.up)+.08f;
        for(int i=0;i<faceProbeSigns.Length;i++){
            var sample=mid+q*Vector3.Scale(faceProbeSigns[i],ext);
            var from=new Vector3(sample.x,mid.y+reach+24f,sample.z);
            if(obstacle.Raycast(new Ray(from,Vector3.down),out var hit,2*reach+24.2f) &&
               hit.normal.y>.01f && (hit.point.y>=sample.y-.08f || hit.point.y>=mid.y-reach))
                return true;
        }
        return OverlapsObstacle(obstacle,mid,ext,q);
    }

    static bool ClearCapsuleTranslation(Collider obstacle,Vector3 start,Vector3 end,Vector3 ext,Quaternion q,Vector3 direction,float distance)
    {
        // A box translated against one capsule has a convex collision volume.
        // Moving towards the separating plane of an existing penetration can
        // only reduce it. Normals along the rounded cap need not be coplanar.
        if(Penetration(obstacle,start,ext,q,out var touch))
            return Vector3.Dot(direction,touch.Normal)>=0;
        if(OverlapsObstacle(obstacle,start,ext,q)){
            // At exact contact PhysX may have no MTD. Enlarge only the normal
            // probe and check that the actual box does not enter at the end.
            return Penetration(obstacle,start,ext+Vector3.one*.001f,q,out touch) &&
                Vector3.Dot(direction,touch.Normal)>=0 && !Penetration(obstacle,end,ext,q,out _);
        }
        // The conservative diagonal sweep envelope can contain an obstacle
        // that the translating leaf never reaches. Check the continuous path,
        // including an intervening thin trunk with both endpoints clear.
        return !OverlapsObstacle(obstacle,end,ext,q) && !CastContact(obstacle,start,ext,q,direction,distance,out _,true);
    }

    static bool ExitingBuriedSurface(Collider obstacle,Vector3 start,Vector3 end,Vector3 ext,Quaternion rotation,out Surface surface)
    {
        surface=default;
        // A lower cell of an already embedded hull can lie entirely below a
        // one-sided face. Its first contact on the way UP is then from the back.
        // For a mesh, a different part of the old hull must still supply positive
        // evidence that this is the same already-penetrated support triangle.
        if(stepTranslation.y<=0 || stepTranslation.x!=0 || stepTranslation.z!=0)return false;
        var mid=(start+end)*.5f;
        var hullRef=SupportReference(mid);
        if(FaceRay(obstacle,mid,ext+Vector3.up*(stepTranslation.y*.5f),rotation,Vector3.down,out var ceiling) &&
           ceiling.Normal.y<-.05f)return false;
        if(!FaceRay(obstacle,mid,rejectedExtents,rotation,Vector3.up,out surface) &&
           !ProbedSupportAbove(obstacle,mid,ext,rotation,hullRef,out surface))return false;
        if(surface.Normal.y<.2f || Vector3.Dot(hullRef-surface.Point,surface.Normal)<=0)return false;
        // An arbitrary mesh may also contain a bridge or another floor.
        // Require this very triangle to intersect the hull at its old pose.
        if(surface.Triangle<0 || !OriginalTriangle(obstacle,surface.Triangle))return false;
        float oldDepth=RadiusOn(ext,rotation,surface.Normal)-Vector3.Dot(start-surface.Point,surface.Normal);
        surface=surface with { Depth=Mathf.Max(0,oldDepth) };
        return true;
    }

    static bool ProbedSupportAbove(Collider obstacle,Vector3 mid,Vector3 ext,Quaternion rotation,Vector3 hullRef,out Surface surface)
    {
        surface=default;
        float topY=hullRef.y+.25f;
        if(topY<=mid.y)return false;
        float height=topY-mid.y;
        float halfY=height*.5f;
        float spanX=RadiusOn(ext,rotation,Vector3.right);
        float spanZ=RadiusOn(ext,rotation,Vector3.forward);
        return FaceRay(obstacle,new Vector3(mid.x,mid.y+halfY,mid.z),
            new Vector3(spanX,Mathf.Max(RadiusOn(ext,rotation,Vector3.up),halfY),spanZ),Quaternion.identity,Vector3.up,out surface);
    }

    static bool OriginalTriangle(Collider obstacle,int triangle)
    {
        var key=(obstacle.GetInstanceID(),triangle);
        if(supportFaces.TryGetValue(key,out bool proven))return proven;
        supportOwner=obstacle;supportTriangle=triangle;
        proven=!ship!.ClearFlightPose(stepStart,stepRotation,Vector3.zero,0,supportBranch,supportLeaf);
        supportOwner=null;
        supportFaces.Add(key,proven);
        return proven;
    }

    static bool ClearSupportBranch(Vector3 centre,Vector3 ext,Quaternion q)=>!OverlapsObstacle(supportOwner!,centre,ext,q);
    static bool ClearSupportLeaf(Vector3 centre,Vector3 ext,Quaternion q)=>
        !FaceRay(supportOwner!,centre,ext,q,Vector3.up,out var face,supportTriangle);

    static bool OverlapsObstacle(Collider obstacle,Vector3 centre,Vector3 ext,Quaternion rotation)
    {
        var hits=detailHits??=new(48);
        int count=Physics.OverlapBoxNonAlloc(centre,ext,hits,rotation,AirshipAsset.ObstacleMask,QueryTriggerInteraction.Ignore);
        if(count==hits.Length){hits=Physics.OverlapBox(centre,ext,rotation,AirshipAsset.ObstacleMask,QueryTriggerInteraction.Ignore);count=hits.Length;}
        for(int i=0;i<count;i++)if(hits[i]==obstacle)return true;
        return false;
    }

    static float RadiusOn(Vector3 ext,Quaternion q,Vector3 axis)
    {
        var n=Quaternion.Inverse(q)*axis;
        return Mathf.Abs(n.x)*ext.x+Mathf.Abs(n.y)*ext.y+Mathf.Abs(n.z)*ext.z;
    }

    static bool Penetration(Collider obstacle,Vector3 centre,Vector3 ext,Quaternion rotation,out Surface surface)
    {
        if(penetrationProbe==null){
            var query=new GameObject("TTAirship_ImpactShape");
            query.layer=2;
            query.transform.SetParent(ship!.Root.transform,false);
            query.transform.localPosition=Vector3.down*1000;
            penetrationProbe=query.AddComponent<BoxCollider>();
            penetrationProbe.isTrigger=true;
            penetrationProbe.excludeLayers=~0;
        }
        var box=penetrationProbe!;
        var size=ext*2;
        if((size-probeSize).sqrMagnitude>1e-12f){box.size=size;probeSize=size;}
        var t=obstacle.transform;
        // Unity takes explicit poses for this query. The helper never moves to
        // the contacted surface or participates in flight, triggers or picking.
        if(Physics.ComputePenetration(box,centre,rotation,obstacle,t.position,t.rotation,out var n,out var depth) &&
           n.sqrMagnitude>.9f && depth>=0){
            surface=new(centre-n*(RadiusOn(ext,rotation,n)-depth),n,depth);
            return true;
        }
        surface=default;return false;
    }

    static bool FaceRay(Collider obstacle,Vector3 centre,Vector3 ext,Quaternion q,Vector3 outward,out Surface surface,int requiredTriangle=-1)
    {
        surface=default;
        if(outward.sqrMagnitude<.9f)return false;
        float reach=RadiusOn(ext,q,outward)+.004f;
        bool scanAll=requiredTriangle<0 && checkedNonConvex;
        bool found=false;
        float bestDepth=-1f;
        // A centre ray misses the outermost terrain triangles on a ridge.
        // Project all eight box corners and twelve edge midpoints onto the starting plane.
        for(int i=0;i<faceProbeSigns.Length;i++){
            var off=q*Vector3.Scale(faceProbeSigns[i],ext);
            var rayOrigin=centre+off+outward*(reach-Vector3.Dot(off,outward));
            float remaining=2*reach;
            for(int hop=0;hop<4 && remaining>1e-4f;hop++){
                if(!obstacle.Raycast(new Ray(rayOrigin,-outward),out var hit,remaining))break;
                float advance=hit.distance+.0005f;
                rayOrigin-=outward*advance;
                remaining-=advance;
                if(Vector3.Dot(hit.normal,outward)<=.001f || !Within(hit.point,centre,ext,q,requiredTriangle>=0?.00001f:.003f) ||
                   (requiredTriangle>=0 && hit.triangleIndex!=requiredTriangle))continue;
                float depth=Mathf.Max(0,RadiusOn(ext,q,hit.normal)-Vector3.Dot(centre-hit.point,hit.normal));
                if(!scanAll){surface=new(hit.point,hit.normal,depth,hit.triangleIndex);return true;}
                if(!found || depth>bestDepth){bestDepth=depth;surface=new(hit.point,hit.normal,depth,hit.triangleIndex);found=true;}
            }
        }
        // For tilted thin OBBs intersecting non-convex zero-thickness sheets, vertical probes between {-1,0,+1} can step over
        // the intersection line; shooting along OBB edges finds every edge-piercing triangle with zero spacing blind spots.
        if(checkedNonConvex){
            for(int i=0;i<boxEdgeRays.Length;i++){
                var e=boxEdgeRays[i];
                var axisDir=q*e.Dir;
                float proj=Vector3.Dot(axisDir,outward);
                if(Mathf.Abs(proj)<=1e-4f)continue;
                float edgeLen=2f*ext[e.Axis];
                if(edgeLen<=1e-5f)continue;
                var startSign=proj>0f ? e.End+e.Dir*2f : e.End;
                var rayDir=proj>0f ? -axisDir : axisDir;
                var rayOrigin=centre+q*Vector3.Scale(startSign,ext)-rayDir*.001f;
                float remaining=edgeLen+.002f;
                for(int hop=0;hop<4 && remaining>1e-4f;hop++){
                    if(!obstacle.Raycast(new Ray(rayOrigin,rayDir),out var hit,remaining))break;
                    float advance=hit.distance+.0005f;
                    rayOrigin+=rayDir*advance;
                    remaining-=advance;
                    if(Vector3.Dot(hit.normal,outward)<=.001f || !Within(hit.point,centre,ext,q,requiredTriangle>=0?.00001f:.003f) ||
                       (requiredTriangle>=0 && hit.triangleIndex!=requiredTriangle))continue;
                    float depth=Mathf.Max(0,RadiusOn(ext,q,hit.normal)-Vector3.Dot(centre-hit.point,hit.normal));
                    if(!scanAll){surface=new(hit.point,hit.normal,depth,hit.triangleIndex);return true;}
                    if(!found || depth>bestDepth){bestDepth=depth;surface=new(hit.point,hit.normal,depth,hit.triangleIndex);found=true;}
                }
            }
        }
        return found;
    }

    static bool CastContact(Collider obstacle,Vector3 start,Vector3 ext,Quaternion q,Vector3 dir,float distance,out Surface surface,bool anyHit=false)
    {
        surface=default;
        if(distance<=0 || dir.sqrMagnitude<.9f)return false;
        var hits=lookHits;
        int count=Physics.BoxCastNonAlloc(start,ext,dir,hits,q,distance,AirshipAsset.ObstacleMask,QueryTriggerInteraction.Ignore);
        if(count==hits.Length){hits=Physics.BoxCastAll(start,ext,dir,q,distance,AirshipAsset.ObstacleMask,QueryTriggerInteraction.Ignore);count=hits.Length;}
        for(int i=0;i<count;i++){
            var hit=hits[i];
            if(hit.collider!=obstacle || (!anyHit && (hit.distance<=0 || Vector3.Dot(dir,hit.normal)>=-.0001f)))continue;
            surface=new(hit.point,hit.normal,0);return true;
        }
        return false;
    }

    static bool BackedCast(Collider obstacle,Vector3 mid,Vector3 ext,Quaternion q,Vector3 dir,out Surface surface)
    {
        surface=default;
        if(dir.sqrMagnitude<.9f)return false;
        float reach=2*RadiusOn(ext,q,dir)+.12f;
        var origin=mid-dir*reach;
        float remaining=reach+.02f;
        for(int hop=0;hop<4 && remaining>1e-4f;hop++){
            var hits=lookHits;
            int count=Physics.BoxCastNonAlloc(origin,ext,dir,hits,q,remaining,AirshipAsset.ObstacleMask,QueryTriggerInteraction.Ignore);
            if(count==hits.Length){hits=Physics.BoxCastAll(origin,ext,dir,q,remaining,AirshipAsset.ObstacleMask,QueryTriggerInteraction.Ignore);count=hits.Length;}
            bool foundHit=false;
            float bestDist=float.PositiveInfinity;
            RaycastHit best=default;
            for(int i=0;i<count;i++){
                var hit=hits[i];
                if(hit.collider!=obstacle || hit.distance<=0f)continue;
                if(hit.distance<bestDist){bestDist=hit.distance;best=hit;foundHit=true;}
            }
            if(!foundHit)return false;
            if(Vector3.Dot(dir,best.normal)<-.0001f && Within(best.point,mid,ext,q,.025f)){
                surface=new(best.point,best.normal,0);
                return true;
            }
            float step=bestDist+.001f;
            origin+=dir*step;
            remaining-=step;
        }
        return false;
    }

    static bool Within(Vector3 point,Vector3 centre,Vector3 ext,Quaternion rotation,float margin)
    {
        var p=Quaternion.Inverse(rotation)*(point-centre);
        return Mathf.Abs(p.x)<=ext.x+margin && Mathf.Abs(p.y)<=ext.y+margin && Mathf.Abs(p.z)<=ext.z+margin;
    }

    static void ApplyFlightContact(float actualDescent)
    {
        var impact=hullImpact.FinishFrame(actualDescent);
        if(impact.InwardSpeed<=0f)return;
        float before=plant.Integrity;
        plant.Integrity=Math.Max(0f,before-impact.Damage);
        if(plant.Integrity<before)MelonLoader.MelonLogger.Msg($"飞艇撞击：法向 {impact.InwardSpeed:F2} m/s，位置 ({impact.Point.X:F2}, {impact.Point.Y:F2}, {impact.Point.Z:F2})，机械完整度 -{before-plant.Integrity:F2}，剩余 {plant.Integrity:F2}%。");
        audio?.Impact(U(impact.Point),impact.InwardSpeed);
        StartImpactShake(U(impact.Normal),impact.InwardSpeed);
    }
}
