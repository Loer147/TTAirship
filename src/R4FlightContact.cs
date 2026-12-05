using UnityEngine;
using UObject=UnityEngine.Object;

namespace TTAirship;

public sealed partial class Mod
{
    static readonly R4Impact hullImpact=new();
    static readonly Func<Vector3,Vector3,Quaternion,bool> impactQuery=InspectFlightBox,leafQuery=InspectFlightLeaf;
    static Vector3 impactOrigin,impactLinearVelocity,impactAngularVelocity;
    static Vector3 rejectedExtents,stepTranslation;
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
    static bool checkedTerrain,checkedCapsule;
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
                if(External(collider) && collider.GetInstanceID()!=separatingHeightfield){other=true;break;}
            }
            if(!other)return true;
        }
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
            candidates=Physics.OverlapBox(mid,rejectedExtents,q,AirshipAsset.ObstacleMask,QueryTriggerInteraction.Ignore);
            count=candidates.Length;
        }
        var start=mid-stepTranslation*.5f;
        var end=mid+stepTranslation*.5f;
        var centreVelocity=impactLinearVelocity+Vector3.Cross(impactAngularVelocity,mid-impactOrigin);
        bool quiet=centreVelocity.magnitude+impactAngularVelocity.magnitude*ext.magnitude<.55f;
        bool clear=true;
        for(int i=0;i<count;i++){
            var obstacle=candidates[i];
            if(!External(obstacle))continue;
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
            checkedTerrain=kind=="TerrainCollider" &&
                Vector3.Dot(obstacle.transform.TransformVector(Vector3.up).normalized,Vector3.up)>.99999f;
        }
        if(checkedCapsule)return ClearCapsuleTranslation(obstacle,start,end,ext,q,direction,delta.magnitude);
        if(delta.y>0 && delta.x==0 && delta.z==0 && checkedTerrain &&
           FaceRay(obstacle,(start+end)*.5f,rejectedExtents,q,Vector3.up,out var terrain) && terrain.Normal.y>.01f){
            // In an upright heightfield the solid column ends at a single
            // height. A vertical lift can only reduce its occupied length;
            // separate caves, bridges and props still receive their own tests.
            separatingHeightfield=obstacle.GetInstanceID();
            return true;
        }
        bool penetrates=Penetration(obstacle,start,ext,q,out var before);
        if(!penetrates){
            bool touching=FaceRay(obstacle,start,ext,q,direction,out before) &&
                (before.Depth<=.0001f || OverlapsObstacle(obstacle,start,ext,q)) &&
                (Vector3.Dot(start-before.Point,before.Normal)>=-.001f || Vector3.Dot(impactOrigin-before.Point,before.Normal)>=-.001f);
            if(!touching && !ExitingBuriedSurface(obstacle,start,end,ext,q,out before))return false;
        }
        if(Vector3.Dot(direction,before.Normal)<=.0001f)return false;
        if(Penetration(obstacle,end,ext,q,out var after) &&
           (Vector3.Dot(direction,after.Normal)<-.0001f || after.Depth>before.Depth+.0001f))return false;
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
            if(!FaceRay(obstacle,strip,half,q,before.Normal,out var side) &&
               !Penetration(obstacle,strip,half,q,out side))return false;
            if(Vector3.Dot(direction,side.Normal)<=0 || Vector3.Dot(side.Normal,before.Normal)<.8f)return false;
            // Parallel sheets in the same mesh can have identical normals.
            // A strip that met a different plane needs its own original contact.
            if(Mathf.Abs(Vector3.Dot(side.Point-before.Point,before.Normal))>.0001f &&
               !(side.Triangle>=0 && direction.y>.99999f && OriginalTriangle(obstacle,side.Triangle)))return false;
        }
        return true;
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
        if(!FaceRay(obstacle,(start+end)*.5f,rejectedExtents,rotation,Vector3.up,out surface) ||
            surface.Normal.y<.2f || Vector3.Dot(impactOrigin-surface.Point,surface.Normal)<=0)return false;
        // An arbitrary mesh may also contain a bridge or another floor.
        // Require this very triangle to intersect the hull at its old pose.
        if(surface.Triangle<0 || !OriginalTriangle(obstacle,surface.Triangle))return false;
        float oldDepth=RadiusOn(ext,rotation,surface.Normal)-Vector3.Dot(start-surface.Point,surface.Normal);
        surface=surface with { Depth=Mathf.Max(0,oldDepth) };
        return true;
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
        float reach=RadiusOn(ext,q,outward)+.08f;
        // A centre ray misses the outermost terrain triangles on a ridge.
        // Project all eight box corners onto the starting plane as well.
        for(int i=-1;i<8;i++){
            var off=i<0 ? Vector3.zero : q*new Vector3((i&1)==0?-ext.x:ext.x,(i&2)==0?-ext.y:ext.y,(i&4)==0?-ext.z:ext.z);
            var from=centre+off+outward*(reach-Vector3.Dot(off,outward));
            if(!obstacle.Raycast(new Ray(from,-outward),out var hit,2*reach) ||
               Vector3.Dot(hit.normal,outward)<=.001f || !Within(hit.point,centre,ext,q,requiredTriangle>=0?.00001f:.003f) ||
               (requiredTriangle>=0 && hit.triangleIndex!=requiredTriangle))continue;
            float depth=RadiusOn(ext,q,hit.normal)-Vector3.Dot(centre-hit.point,hit.normal);
            surface=new(hit.point,hit.normal,Mathf.Max(0,depth),hit.triangleIndex);return true;
        }
        return false;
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
        float reach=2*RadiusOn(ext,q,dir)+.12f;
        return CastContact(obstacle,mid-dir*reach,ext,q,dir,reach+.02f,out surface) && Within(surface.Point,mid,ext,q,.025f);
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
