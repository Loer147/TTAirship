using Il2Cpp;
using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    // Vanilla validates the preview in DoPositionCheck, then skips that method
    // while a click is pending. The ship can move in between those two updates.
    sealed record PlacementAnchor(AirshipAsset Ship,GameObject Root,Collider Surface,
        Vector3 WorldPosition,Quaternion WorldRotation,Vector3 SurfacePosition,Quaternion SurfaceRotation);
    sealed record PendingSlotPlacement(AirshipAsset Ship,GameObject Root,GearPlacePoint Slot,Quaternion RelativeRotation);

    static GameObject? checkingPlacement;
    static RaycastHit? placementHit;
    static PlacementAnchor? placementAnchor;
    static PlacementAnchor? pendingPlacement;
    static PendingSlotPlacement? pendingSlotPlacement;
    static GearPlacePoint? activeSnappedSlot;
    static Quaternion activeSnappedSlotRelRot=Quaternion.identity;
    static GameObject? placementCommitted;
    static bool inNativePositionCheck,adjustedWallInCheck;

    static bool TryGetLiveSnappedSlot(PlayerManager pm,GameObject? root,bool requireDeckSlot,out GearPlacePoint? slot)
    {
        slot=null;
        if(root==null || pm.m_ObjectToPlace!=root || pm.m_ObjectToPlaceDecorationItem!=null)return false;
        var gear=pm.m_ObjectToPlaceGearItem!=null?pm.m_ObjectToPlaceGearItem:root.GetComponent<GearItem>();
        if(gear==null || gear.gameObject!=root)return false;
        var cand=pm.m_LastGearPlacePoint;
        if(cand==null || !cand.gameObject.activeInHierarchy)return false;
        if(activeSnappedSlot!=null && cand==activeSnappedSlot){
            if(requireDeckSlot && DeckOwner(cand.transform)==null)return false;
        }else{
            if((root.transform.position-cand.transform.position).sqrMagnitude>.04f*.04f)return false;
            if(requireDeckSlot && DeckOwner(cand.transform)==null)return false;
        }
        if(!CanSlotAcceptGear(cand,gear))return false;
        var occ=cand.GetPlacedGear();
        if(occ!=null && occ!=gear)return false;
        slot=cand;
        return true;
    }

    static AirshipAsset? PlacementShip => ship!=null && ship.Root!=null && !faulted &&
        scene==GameManager.m_ActiveScene ? ship : null;

    internal static bool IsCabinWindowCollider(Collider? c)
        => c!=null && ship!=null && ship.Owns(c) && c.name.StartsWith("COL_CAB_Window_",StringComparison.Ordinal);

    static partial void CheckHullColliderBlocksWallMount(AirshipAsset owner,Collider c,ref bool blocked);
    static partial void CheckScPlusLiftRestrictionsActive(PlayerManager pm,ref bool active);

    static partial void CheckMountedCabinWall(Collider? surface,ref bool mounted)
    {
        if(surface!=null && ship!=null && IsCabinMountableWallCollider(ship,surface))
            mounted=true;
    }

    internal static bool IsCabinCockpitWindowHit(RaycastHit hit)
    {
        if(hit.collider==null || PlacementShip is not {} owner || owner.Root==null || !owner.Owns(hit.collider))return false;
        R4CabinShape.Prepare(owner.Data);
        return R4CabinShape.HitsWindowPaneTight(owner.Root.transform.InverseTransformPoint(hit.point),.07f);
    }

    internal static bool IsCabinMountableWallCollider(AirshipAsset? owner,Collider? c)
    {
        if(owner==null || owner.Root==null || c==null || c.isTrigger || !owner.Owns(c) || IsCabinWindowCollider(c))
            return false;
        string name=c.name;
        if(name.StartsWith("COL_CAB_Floor_",StringComparison.Ordinal) ||
           name.StartsWith("COL_CAB_Ceiling",StringComparison.Ordinal) ||
           name.StartsWith("COL_EXT_",StringComparison.Ordinal) ||
           name.StartsWith("COL_MOV_",StringComparison.Ordinal) ||
           name.StartsWith("COL_HIT_",StringComparison.Ordinal) ||
           name.StartsWith("COL_EQ_",StringComparison.Ordinal))
            return false;
        bool blocked=false;
        CheckHullColliderBlocksWallMount(owner,c,ref blocked);
        if(blocked)return false;
        return name.StartsWith("COL_CAB_Wall_",StringComparison.Ordinal) ||
               name.StartsWith("COL_CAB_Cockpit_WallAndWindshield",StringComparison.Ordinal) ||
               (name.StartsWith("R14 ",StringComparison.Ordinal) && c.transform.parent==owner.Root.transform);
    }

    internal static bool IsCabinMountableWallHit(RaycastHit hit)
    {
        if(PlacementShip is not {} owner || !IsCabinMountableWallCollider(owner,hit.collider) || hit.normal.sqrMagnitude<=1e-6f)
            return false;
        var hull=owner.Root.transform;
        var n=hit.normal.normalized;
        var localN=hull.InverseTransformDirection(n);
        if(Math.Abs(localN.y)>.48f)return false;
        R4CabinShape.Prepare(owner.Data);
        var localPt=hull.InverseTransformPoint(hit.point);
        if(hit.collider.name.StartsWith("COL_CAB_Cockpit_WallAndWindshield",StringComparison.Ordinal) &&
           R4CabinShape.HitsWindowPaneTight(localPt,.07f))
            return false;
        return R4CabinShape.ContainsCabinCargo(localPt) ||
               R4CabinShape.ContainsCabinCargo(hull.InverseTransformPoint(hit.point+n*.03f));
    }

    static partial void ResetCargoPlacement()
    {
        checkingPlacement=null;
        placementHit=null;
        placementAnchor=null;
        pendingPlacement=null;
        pendingSlotPlacement=null;
        activeSnappedSlot=null;
        activeSnappedSlotRelRot=Quaternion.identity;
        placementCommitted=null;
        inNativePositionCheck=false;
        adjustedWallInCheck=false;
        placementOriginSlot=null;
    }

    static void CargoBeforePositionCheck(PlayerManager __instance)
    {
        placementHit=null;
        placementAnchor=null;
        activeSnappedSlot=null;
        activeSnappedSlotRelRot=Quaternion.identity;
        inNativePositionCheck=true;
        adjustedWallInCheck=false;
        checkingPlacement=PlacementShip!=null ? __instance.m_ObjectToPlace : null;
    }

    static void CargoObservePlacementHit(PlayerManager __instance,RaycastHit __0)
    {
        if(checkingPlacement!=null && __instance.m_ObjectToPlace==checkingPlacement && __0.collider!=null)
            placementHit=__0;
    }

    static bool AlignCustomWallOutward(Transform t,Vector3 localOutward,float yawOffset,Vector3 normal)
    {
        if(Math.Abs(yawOffset)<=.01f || Vector3.Dot(t.rotation*localOutward,normal)>=.7f)return false;
        var localN=Quaternion.Inverse(t.rotation)*normal;
        float curLenSq=localOutward.x*localOutward.x+localOutward.z*localOutward.z;
        float nLenSq=localN.x*localN.x+localN.z*localN.z;
        if(curLenSq>1e-4f && nLenSq>1e-4f){
            float deltaDeg=(Mathf.Atan2(localN.x,localN.z)-Mathf.Atan2(localOutward.x,localOutward.z))*57.29578f;
            t.rotation=t.rotation*Quaternion.Euler(0f,deltaDeg,0f);
            return true;
        }
        t.rotation=t.rotation*Quaternion.Euler(0f,yawOffset,0f);
        return true;
    }

    static bool TryGetWallMountBackDistance(GameObject root,RaycastHit? hit,Vector3 planePoint,Vector3 normal,out float minBack)
    {
        var t=root.transform;
        if(R14Furnishing.TryGetCustomWallMount(root,out _,out _,out var localBounds)){
            var lo=localBounds.min;var hi=localBounds.max;
            minBack=float.PositiveInfinity;
            for(int c=0;c<8;c++){
                var corner=new Vector3((c&1)==0?lo.x:hi.x,(c&2)==0?lo.y:hi.y,(c&4)==0?lo.z:hi.z);
                float d=Vector3.Dot(t.TransformPoint(corner)-planePoint,normal);
                if(d<minBack)minBack=d;
            }
            return float.IsFinite(minBack);
        }
        if(hit is {} vh && vh.collider!=null && root.GetComponent<DecorationItem>() is {} deco &&
           deco.GetBestReferencePoint(vh) is {} refPt && refPt!=null){
            minBack=Vector3.Dot(refPt.position-planePoint,normal);
            if(float.IsFinite(minBack))return true;
        }
        return TryGetRenderOrCargoMinDistanceAlongNormal(root,planePoint,normal,out minBack);
    }

    static bool ApplyWallMountAlignment(GameObject root,RaycastHit? hit,Vector3 planePoint,Vector3 normal,bool allowFloorFallback,bool snapFlush=false)
    {
        var t=root.transform;
        bool changed=false;
        if(R14Furnishing.TryGetCustomWallMount(root,out var localOutward,out float yawOffset,out var localBounds)){
            if(AlignCustomWallOutward(t,localOutward,yawOffset,normal))changed=true;
            var lo=localBounds.min;var hi=localBounds.max;
            float minBack=float.PositiveInfinity;
            for(int c=0;c<8;c++){
                var corner=new Vector3((c&1)==0?lo.x:hi.x,(c&2)==0?lo.y:hi.y,(c&4)==0?lo.z:hi.z);
                float d=Vector3.Dot(t.TransformPoint(corner)-planePoint,normal);
                if(d<minBack)minBack=d;
            }
            if(float.IsFinite(minBack)){
                if(snapFlush){
                    if(minBack<.0015f || (minBack>.0025f && minBack<=2.5f)){
                        t.position+=normal*(.002f-minBack);
                        changed=true;
                    }
                }else if(minBack<.002f){
                    t.position+=normal*(.002f-minBack);
                    changed=true;
                }
            }
            return changed;
        }
        if(!allowFloorFallback && TryGetWallMountBackDistance(root,hit,planePoint,normal,out float wallMinBack)){
            if(snapFlush){
                if(wallMinBack<.0015f || (wallMinBack>.0025f && wallMinBack<=2.5f)){
                    t.position+=normal*(.0018f-wallMinBack);
                    return true;
                }
            }else if(wallMinBack<.002f){
                t.position+=normal*(.002f-wallMinBack);
                return true;
            }
        }
        return false;
    }

    static Vector3 ResolveCabinWallPlanePoint(AirshipAsset owner,GameObject root,RaycastHit hit,Vector3 normal,bool isCustomWall)
    {
        var hull=owner.Root.transform;
        var localPt=hull.InverseTransformPoint(hit.point);
        var localN=hull.InverseTransformDirection(normal);
        if(localN.z<-.75f && localPt.z<-3.52f && hit.collider.name.StartsWith("COL_CAB_Wall_BedroomCross",StringComparison.Ordinal)){
            localPt.z=-3.5567f;
            return hull.TransformPoint(localPt);
        }
        if(Math.Abs(localN.x)>.75f && localPt.y<=2.92f && Math.Abs(localPt.x)>3.75f){
            Bounds? curShipBounds=TryGetWallPlacementShipBounds(owner,root,out var sb0) ? sb0 : null;
            if(R4CabinShape.TryResolveSideWallMountAbsX(Math.Sign(localPt.x),localPt,curShipBounds,out float visAbsX)){
                localPt.x=Math.Sign(localPt.x)*visAbsX;
                return hull.TransformPoint(localPt);
            }
        }
        return hit.point;
    }

    static readonly List<(float MinCorner,float CenterDist)> tiltedMeshScratch=new();

    static bool TryGetRenderOrCargoMinDistanceAlongNormal(GameObject root,Vector3 planePoint,Vector3 normal,out float minBack)
    {
        float alignedMinBack=float.PositiveInfinity;
        float allMinBack=float.PositiveInfinity;
        tiltedMeshScratch.Clear();
        bool any=false;
        void AccumulateBounds(Transform mt,Bounds b)
        {
            var lo=b.min;var hi=b.max;
            float meshMin=float.PositiveInfinity;
            for(int c=0;c<8;c++){
                var corner=new Vector3((c&1)==0?lo.x:hi.x,(c&2)==0?lo.y:hi.y,(c&4)==0?lo.z:hi.z);
                float d=Vector3.Dot(mt.TransformPoint(corner)-planePoint,normal);
                if(d<meshMin)meshMin=d;
            }
            if(!float.IsFinite(meshMin))return;
            any=true;
            if(meshMin<allMinBack)allMinBack=meshMin;
            bool axisAligned=Math.Abs(Vector3.Dot(mt.right.normalized,normal))>=.94f ||
                             Math.Abs(Vector3.Dot(mt.up.normalized,normal))>=.94f ||
                             Math.Abs(Vector3.Dot(mt.forward.normalized,normal))>=.94f;
            if(axisAligned){
                if(meshMin<alignedMinBack)alignedMinBack=meshMin;
            }else{
                float centerDist=Vector3.Dot(mt.TransformPoint(b.center)-planePoint,normal);
                tiltedMeshScratch.Add((meshMin,centerDist));
            }
        }
        foreach(var mf in root.GetComponentsInChildren<MeshFilter>()){
            var mr=mf.GetComponent<MeshRenderer>();
            if(mf.sharedMesh==null || mr==null || !mr.enabled || mr.name.EndsWith("_Shadow",StringComparison.OrdinalIgnoreCase))continue;
            AccumulateBounds(mf.transform,mf.sharedMesh.bounds);
        }
        foreach(var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>()){
            if(smr==null || !smr.enabled || smr.sharedMesh==null || smr.name.EndsWith("_Shadow",StringComparison.OrdinalIgnoreCase))continue;
            var lb=smr.localBounds;
            if(lb.size.sqrMagnitude<=1e-8f)continue;
            AccumulateBounds(smr.rootBone!=null ? smr.rootBone : smr.transform,lb);
        }
        if(any){
            if(float.IsFinite(alignedMinBack)){
                minBack=alignedMinBack;
                foreach(var (mMin,cDist) in tiltedMeshScratch){
                    if(cDist<alignedMinBack+.01f && mMin<minBack)minBack=mMin;
                }
            }else{
                minBack=allMinBack;
            }
            return float.IsFinite(minBack);
        }
        // Fallback to local OBB collider bounds before world AABB so rotated ships stay flush.
        foreach(var c in root.GetComponentsInChildren<Collider>()){
            if(c==null || !c.enabled || !c.gameObject.activeInHierarchy || c.isTrigger)continue;
            if(c.TryCast<BoxCollider>() is {} bc && bc!=null && bc.size.sqrMagnitude>1e-8f)
                AccumulateBounds(bc.transform,new Bounds(bc.center,bc.size));
            else if(c.TryCast<MeshCollider>() is {} mc && mc!=null && mc.sharedMesh!=null)
                AccumulateBounds(mc.transform,mc.sharedMesh.bounds);
        }
        if(any){
            minBack=float.IsFinite(alignedMinBack) ? alignedMinBack : allMinBack;
            return float.IsFinite(minBack);
        }
        minBack=float.PositiveInfinity;
        var wb=CargoBounds(root);
        if(wb.size.sqrMagnitude>0){
            var lo=wb.min;var hi=wb.max;
            for(int c=0;c<8;c++){
                var corner=new Vector3((c&1)==0?lo.x:hi.x,(c&2)==0?lo.y:hi.y,(c&4)==0?lo.z:hi.z);
                float d=Vector3.Dot(corner-planePoint,normal);
                if(d<minBack)minBack=d;
            }
            any=true;
        }
        return any && float.IsFinite(minBack);
    }

    static bool EnsureColliderFrontProudOfWallHit(GameObject root,Vector3 hitPoint,Vector3 normal,float minProud=.0015f)
    {
        float maxFront=float.NegativeInfinity;
        bool any=false;
        foreach(var c in root.GetComponentsInChildren<Collider>()){
            if(c==null || !c.enabled || c.isTrigger)continue;
            if(c.TryCast<BoxCollider>() is {} bc && bc!=null && bc.size.sqrMagnitude>1e-8f){
                var b=new Bounds(bc.center,bc.size);var lo=b.min;var hi=b.max;var ct=bc.transform;
                for(int i=0;i<8;i++){
                    var wp=ct.TransformPoint(new Vector3((i&1)==0?lo.x:hi.x,(i&2)==0?lo.y:hi.y,(i&4)==0?lo.z:hi.z));
                    float d=Vector3.Dot(wp-hitPoint,normal);
                    if(d>maxFront)maxFront=d;
                }
            }else if(c.TryCast<MeshCollider>() is {} mc && mc!=null && mc.sharedMesh!=null){
                var b=mc.sharedMesh.bounds;var lo=b.min;var hi=b.max;var ct=mc.transform;
                for(int i=0;i<8;i++){
                    var wp=ct.TransformPoint(new Vector3((i&1)==0?lo.x:hi.x,(i&2)==0?lo.y:hi.y,(i&4)==0?lo.z:hi.z));
                    float d=Vector3.Dot(wp-hitPoint,normal);
                    if(d>maxFront)maxFront=d;
                }
            }else{
                var b=c.bounds;var lo=b.min;var hi=b.max;
                for(int i=0;i<8;i++){
                    var wp=new Vector3((i&1)==0?lo.x:hi.x,(i&2)==0?lo.y:hi.y,(i&4)==0?lo.z:hi.z);
                    float d=Vector3.Dot(wp-hitPoint,normal);
                    if(d>maxFront)maxFront=d;
                }
            }
            any=true;
        }
        if(any && float.IsFinite(maxFront) && maxFront<minProud){
            root.transform.position+=normal*(minProud-maxFront);
            return true;
        }
        return false;
    }

    static void CargoBeforeGhostedPositionValidation(PlayerManager __instance,RaycastHit __0)
    {
        CargoObservePlacementHit(__instance,__0);
        if(!inNativePositionCheck || adjustedWallInCheck || __0.collider==null)return;
        var root=__instance.m_ObjectToPlace;
        if(root==null || root!=checkingPlacement || (__instance.m_PlaceRules & Il2CppTLD.Placement.PlaceMeshRules.AllowWallPlacement)==0)return;
        if(!PlayerManager.IsWall(__0))return;
        var owner=PlacementShip;
        bool onCabinWall=owner!=null && owner.Root!=null && owner.Owns(__0.collider);
        bool hasCustomWall=R14Furnishing.TryGetCustomWallMount(root,out var preOutward,out float preYaw,out _);
        if(!onCabinWall && !hasCustomWall)return;
        adjustedWallInCheck=true;

        var n=__0.normal.sqrMagnitude>1e-6f ? __0.normal.normalized : Vector3.forward;
        var planePoint=__0.point;
        var t=root.transform;
        bool wallOnly=(__instance.m_PlaceRules & Il2CppTLD.Placement.PlaceMeshRules.AllowFloorPlacement)==0;
        bool stage1SnapFlush=onCabinWall && IsCabinMountableWallHit(__0) && (hasCustomWall || wallOnly);
        // Orient custom wall mount first so its transformed Y/Z span matches how it hangs.
        bool changed=hasCustomWall && AlignCustomWallOutward(t,preOutward,preYaw,n);
        if(onCabinWall && owner?.Root!=null)
            planePoint=ResolveCabinWallPlanePoint(owner,root,__0,n,hasCustomWall);
        if(ApplyWallMountAlignment(root,__0,planePoint,n,allowFloorFallback:false,snapFlush:stage1SnapFlush))changed=true;
        else{
            float push=Vector3.Dot(planePoint-__0.point,n);
            if(push>.001f){
                t.position+=n*push;
                changed=true;
            }
        }
        if(stage1SnapFlush && EnsureColliderFrontProudOfWallHit(root,__0.point,n))changed=true;
        if(changed){
            SyncCarriedPlacementFollowers(__instance,t);
            Physics.SyncTransforms();
        }
    }

    static bool TryGetWallPlacementShipBounds(AirshipAsset owner,GameObject root,out Bounds shipBounds)
    {
        shipBounds=default;
        if(owner.Root==null)return false;
        var toShip=owner.Root.transform.worldToLocalMatrix;
        if(R14Furnishing.TryGetCustomWallMount(root,out _,out _,out var localBounds)){
            var m=toShip*root.transform.localToWorldMatrix;
            var lo=localBounds.min;var hi=localBounds.max;
            bool init=false;
            for(int c=0;c<8;c++){
                var pt=m.MultiplyPoint3x4(new Vector3((c&1)==0?lo.x:hi.x,(c&2)==0?lo.y:hi.y,(c&4)==0?lo.z:hi.z));
                if(!init){shipBounds=new Bounds(pt,Vector3.zero);init=true;}
                else shipBounds.Encapsulate(pt);
            }
            return init;
        }
        bool hasMesh=false;
        Bounds acc=default;
        void EncapsulateShipBounds(Matrix4x4 m,Bounds b)
        {
            var lo=b.min;var hi=b.max;
            for(int c=0;c<8;c++){
                var pt=m.MultiplyPoint3x4(new Vector3((c&1)==0?lo.x:hi.x,(c&2)==0?lo.y:hi.y,(c&4)==0?lo.z:hi.z));
                if(!hasMesh){acc=new Bounds(pt,Vector3.zero);hasMesh=true;}
                else acc.Encapsulate(pt);
            }
        }
        foreach(var mf in root.GetComponentsInChildren<MeshFilter>()){
            var mr=mf.GetComponent<MeshRenderer>();
            if(mf.sharedMesh==null || mr==null || !mr.enabled || mr.name.EndsWith("_Shadow",StringComparison.OrdinalIgnoreCase))continue;
            EncapsulateShipBounds(toShip*mf.transform.localToWorldMatrix,mf.sharedMesh.bounds);
        }
        foreach(var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>()){
            if(smr==null || !smr.enabled || smr.sharedMesh==null || smr.name.EndsWith("_Shadow",StringComparison.OrdinalIgnoreCase))continue;
            var lb=smr.localBounds;
            if(lb.size.sqrMagnitude<=1e-8f)continue;
            var bt=smr.rootBone!=null ? smr.rootBone : smr.transform;
            EncapsulateShipBounds(toShip*bt.localToWorldMatrix,lb);
        }
        if(hasMesh){shipBounds=acc;return true;}
        foreach(var col in root.GetComponentsInChildren<Collider>()){
            if(col==null || !col.enabled || !col.gameObject.activeInHierarchy || col.isTrigger)continue;
            if(col.TryCast<BoxCollider>() is {} bc && bc!=null && bc.size.sqrMagnitude>1e-8f)
                EncapsulateShipBounds(toShip*bc.transform.localToWorldMatrix,new Bounds(bc.center,bc.size));
            else if(col.TryCast<MeshCollider>() is {} mc && mc!=null && mc.sharedMesh!=null)
                EncapsulateShipBounds(toShip*mc.transform.localToWorldMatrix,mc.sharedMesh.bounds);
        }
        if(hasMesh){shipBounds=acc;return true;}
        var wb=CargoBounds(root);
        if(wb.size.sqrMagnitude<=0)return false;
        var wlo=wb.min;var whi=wb.max;
        for(int c=0;c<8;c++){
            var pt=toShip.MultiplyPoint3x4(new Vector3((c&1)==0?wlo.x:whi.x,(c&2)==0?wlo.y:whi.y,(c&4)==0?wlo.z:whi.z));
            if(c==0)shipBounds=new Bounds(pt,Vector3.zero);
            else shipBounds.Encapsulate(pt);
        }
        return true;
    }

    static bool HasWorldOverlapExcludingWall(GameObject root,Collider wall)
    {
        int mask=PlayerManager.GetLayerMaskForPlacementPosition();
        var t=root.transform;
        var worldBounds=CargoBounds(root);
        if(TryGetWallProbe(root,worldBounds,out var obbCenter,out var scaled)){
            var ext=new Vector3(Mathf.Max(.002f,scaled.x-.002f),Mathf.Max(.002f,scaled.y-.002f),Mathf.Max(.002f,scaled.z-.002f));
            foreach(var c in Physics.OverlapBox(obbCenter,ext,t.rotation,mask,QueryTriggerInteraction.Ignore)){
                if(c==null || !c.enabled || c.isTrigger || c==wall || c.transform.IsChildOf(t) ||
                    IsPlayer(c) || IsPlacementCollider(c))continue;
                return true;
            }
            return false;
        }
        if(worldBounds.size.sqrMagnitude<=1e-6f)return false;
        var wExt=new Vector3(Mathf.Max(.002f,worldBounds.extents.x-.002f),
            Mathf.Max(.002f,worldBounds.extents.y-.002f),
            Mathf.Max(.002f,worldBounds.extents.z-.002f));
        foreach(var c in Physics.OverlapBox(worldBounds.center,wExt,Quaternion.identity,mask,QueryTriggerInteraction.Ignore)){
            if(c==null || !c.enabled || c.isTrigger || c==wall || c.transform.IsChildOf(t) ||
                IsPlayer(c) || IsPlacementCollider(c))continue;
            return true;
        }
        return false;
    }

    static bool CanValidatePostNudgeVanilla(PlayerManager pm,GameObject root,RaycastHit? hit,bool overlapsDoor)
    {
        if(overlapsDoor || hit is not {} vh || vh.collider==null || !PlayerManager.IsWall(vh))return false;
        if(pm.ObjectToPlaceOverlapsWithInteractiveProp())return false;
        if(pm.ObjectToPlaceOverlapsWithObjectsThatBlockPlacement(vh)!=null)return false;
        if(pm.HasOverlapsWithWallObjects(vh))return false;
        return !HasWorldOverlapExcludingWall(root,vh.collider);
    }

    static bool BoundsOverlap(Bounds a,Bounds b)
        => a.min.x<=b.max.x && a.max.x>=b.min.x && a.min.y<=b.max.y && a.max.y>=b.min.y && a.min.z<=b.max.z && a.max.z>=b.min.z;

    static bool IsR14WallColliderName(string name)
        => name.Contains("依隔断分色内衬",StringComparison.Ordinal)
        || name.Contains("石墨青横梁漆",StringComparison.Ordinal)
        || name.Contains("磨灰卷边钢",StringComparison.Ordinal)
        || name.Contains("雾灰绿肩部漆钢",StringComparison.Ordinal)
        || name.Contains("窗楣暖灰褐搪漆",StringComparison.Ordinal)
        || name.Contains("住宅花纹壁纸",StringComparison.Ordinal)
        || name.Contains("住宅马赛克",StringComparison.Ordinal)
        || name.Contains("海松绿门漆",StringComparison.Ordinal)
        || name.Contains("浅灰绿卫生搪瓷",StringComparison.Ordinal)
        || name.Contains("左舷整面马赛克",StringComparison.Ordinal)
        || name.Contains("原版住宅壁纸",StringComparison.Ordinal)
        || name.Contains("马赛克砖",StringComparison.Ordinal)
        || name.Contains("住宅壁纸",StringComparison.Ordinal);

    static bool HasCabinWallMountConflict(AirshipAsset owner,GameObject root,RaycastHit vh)
    {
        int mask=PlayerManager.GetLayerMaskForPlacementPosition()|(1<<6)|(1<<vp_Layer.Player)|(1<<vp_Layer.Gear)|(1<<vp_Layer.InteractiveProp)|(1<<vp_Layer.Buildings)|1;
        var t=root.transform;
        var worldBounds=CargoBounds(root);
        bool hasProbe=TryGetWallProbe(root,worldBounds,out var obbCenter,out var scaled);
        Vector3 boxCenter,boxExtents;
        Quaternion boxRot;
        if(hasProbe){
            boxCenter=obbCenter;
            boxExtents=new Vector3(Mathf.Max(.002f,scaled.x-.002f),Mathf.Max(.002f,scaled.y-.002f),Mathf.Max(.002f,scaled.z-.002f));
            boxRot=t.rotation;
        }else{
            if(worldBounds.size.sqrMagnitude<=1e-6f)return false;
            boxCenter=worldBounds.center;
            boxExtents=new Vector3(Mathf.Max(.002f,worldBounds.extents.x-.002f),
                Mathf.Max(.002f,worldBounds.extents.y-.002f),
                Mathf.Max(.002f,worldBounds.extents.z-.002f));
            boxRot=Quaternion.identity;
        }
        var shrunkWorldBounds=new Bounds(worldBounds.center,
            new Vector3(Mathf.Max(.002f,worldBounds.size.x-.024f),
                Mathf.Max(.002f,worldBounds.size.y-.024f),
                Mathf.Max(.002f,worldBounds.size.z-.024f)));
        bool hasShipItemBounds=TryGetWallPlacementShipBounds(owner,root,out var shipItemBounds);
        var shrunkShipBounds=hasShipItemBounds
            ? new Bounds(shipItemBounds.center,
                new Vector3(Mathf.Max(.002f,shipItemBounds.size.x-.024f),
                    Mathf.Max(.002f,shipItemBounds.size.y-.024f),
                    Mathf.Max(.002f,shipItemBounds.size.z-.024f)))
            : default;
        bool OverlapsConflictBounds(Collider col)
            => hasShipItemBounds && TryGetColliderShipBounds(owner,col,out var shipColBounds)
                ? BoundsOverlap(shrunkShipBounds,shipColBounds)
                : BoundsOverlap(shrunkWorldBounds,col.bounds);
        var wn=vh.normal.sqrMagnitude>1e-6f ? vh.normal.normalized : Vector3.forward;
        var localHitNormal=owner.Root.transform.InverseTransformDirection(wn);
        bool sideWallHit=Math.Abs(localHitNormal.x)>.6f;
        bool crossWallHit=Math.Abs(localHitNormal.z)>.6f;
        foreach(var c in Physics.OverlapBox(boxCenter,boxExtents,boxRot,mask,QueryTriggerInteraction.Collide)){
            if(c==null || !c.enabled || c==vh.collider || c.transform.IsChildOf(t) ||
                IsPlacementCollider(c))continue;
            if(IsPlayer(c)){
                if(!c.isTrigger)return true;
                continue;
            }
            if(c.isTrigger){
                if(owner.Owns(c)){
                    bool trigBlocked=false;
                    CheckHullColliderBlocksWallMount(owner,c,ref trigBlocked);
                    if(trigBlocked)return true;
                }
                continue;
            }
            if(!owner.Owns(c))return true;
            if(IsCabinWindowCollider(c))return true;
            bool hullBlocked=false;
            CheckHullColliderBlocksWallMount(owner,c,ref hullBlocked);
            string name=c.name;
            if(hullBlocked || name.StartsWith("COL_MOV_",StringComparison.Ordinal) ||
               name.StartsWith("COL_HIT_",StringComparison.Ordinal) ||
               name.StartsWith("COL_EQ_",StringComparison.Ordinal))
                return true;
            if(name.StartsWith("COL_EXT_",StringComparison.Ordinal))continue;
            if(IsCabinMountableWallCollider(owner,c)){
                if(name.StartsWith("COL_CAB_Wall_BedroomCross",StringComparison.Ordinal) ||
                   name.StartsWith("COL_CAB_Wall_WashDivider",StringComparison.Ordinal) ||
                   name.StartsWith("COL_CAB_Wall_AftEnd",StringComparison.Ordinal)){
                    if(!crossWallHit && OverlapsConflictBounds(c))return true;
                    continue;
                }
                if(name.StartsWith("COL_CAB_Wall_PortWindowBand",StringComparison.Ordinal) ||
                   name.StartsWith("COL_CAB_Wall_StarboardWindowBand",StringComparison.Ordinal) ||
                   name.StartsWith("COL_CAB_Wall_PortShoulder",StringComparison.Ordinal) ||
                   name.StartsWith("COL_CAB_Wall_StarboardShoulder",StringComparison.Ordinal) ||
                   name.StartsWith("COL_CAB_Wall_BedroomLong",StringComparison.Ordinal) ||
                   name.StartsWith("COL_CAB_Cockpit_WallAndWindshield",StringComparison.Ordinal)){
                    if(!sideWallHit && OverlapsConflictBounds(c))return true;
                    continue;
                }
                if(name.StartsWith("R14 ",StringComparison.Ordinal) && c.transform.parent==owner.Root.transform){
                    if(sideWallHit && hasShipItemBounds && shipItemBounds.max.y<=2.90f &&
                       TryGetColliderShipBounds(owner,c,out var r14Side) &&
                       ((localHitNormal.x<0f && r14Side.min.x>3.30f) || (localHitNormal.x>0f && r14Side.max.x<-3.30f)))
                        continue;
                    float maxCoplanar=IsR14WallColliderName(name) ? .22f : .08f;
                    if(ColliderRoomProtrusion(owner,c,vh.point,wn)<=maxCoplanar)continue;
                    if(OverlapsConflictBounds(c))return true;
                    continue;
                }
                if(OverlapsConflictBounds(c))return true;
                continue;
            }
            if(OverlapsConflictBounds(c))return true;
        }
        return false;
    }

    static bool TryGetColliderShipBounds(AirshipAsset owner,Collider c,out Bounds shipBounds)
    {
        shipBounds=default;
        var toShip=owner.Root.transform.worldToLocalMatrix;
        Bounds local;
        Matrix4x4 mat;
        if(c.TryCast<BoxCollider>() is {} bc && bc!=null && bc.size.sqrMagnitude>1e-6f){
            local=new Bounds(bc.center,bc.size);
            mat=toShip*bc.transform.localToWorldMatrix;
        }else if(c.TryCast<MeshCollider>() is {} mc && mc!=null && mc.sharedMesh!=null){
            local=mc.sharedMesh.bounds;
            mat=toShip*mc.transform.localToWorldMatrix;
        }else{
            return false;
        }
        var lo=local.min;var hi=local.max;
        for(int i=0;i<8;i++){
            var pt=mat.MultiplyPoint3x4(new Vector3((i&1)==0?lo.x:hi.x,(i&2)==0?lo.y:hi.y,(i&4)==0?lo.z:hi.z));
            if(i==0)shipBounds=new Bounds(pt,Vector3.zero);
            else shipBounds.Encapsulate(pt);
        }
        return true;
    }

    static float ColliderRoomProtrusion(AirshipAsset owner,Collider c,Vector3 hitPoint,Vector3 worldNormal)
    {
        var hull=owner.Root.transform;
        var toShip=hull.worldToLocalMatrix;
        var localN=hull.InverseTransformDirection(worldNormal);
        if(localN.sqrMagnitude>1e-6f)localN=localN.normalized;
        var localPt=toShip.MultiplyPoint3x4(hitPoint);
        if(c.TryCast<BoxCollider>() is {} bc && bc!=null && bc.size.sqrMagnitude>1e-6f)
            return LocalBoundsMaxDot(new Bounds(bc.center,bc.size),toShip*bc.transform.localToWorldMatrix,localPt,localN);
        if(c.TryCast<MeshCollider>() is {} mc && mc!=null && mc.sharedMesh!=null)
            return LocalBoundsMaxDot(mc.sharedMesh.bounds,toShip*mc.transform.localToWorldMatrix,localPt,localN);
        var cb=c.bounds;
        return Vector3.Dot(cb.center-hitPoint,worldNormal)+
            cb.extents.x*Mathf.Abs(worldNormal.x)+cb.extents.y*Mathf.Abs(worldNormal.y)+cb.extents.z*Mathf.Abs(worldNormal.z);
    }

    static float LocalBoundsMaxDot(Bounds b,Matrix4x4 toShip,Vector3 localPt,Vector3 localN)
    {
        var lo=b.min;var hi=b.max;
        float best=float.NegativeInfinity;
        for(int i=0;i<8;i++){
            var corner=toShip.MultiplyPoint3x4(new Vector3((i&1)==0?lo.x:hi.x,(i&2)==0?lo.y:hi.y,(i&4)==0?lo.z:hi.z));
            float d=Vector3.Dot(corner-localPt,localN);
            if(d>best)best=d;
        }
        return best;
    }

    static bool CanValidateCabinWallMount(PlayerManager pm,AirshipAsset owner,GameObject root,RaycastHit? hit,bool overlapsDoor)
    {
        if(overlapsDoor || hit is not {} vh || vh.collider==null || !IsCabinMountableWallHit(vh) || !PlayerManager.IsWall(vh))
            return false;
        R4CabinShape.Prepare(owner.Data);
        var wn=vh.normal.sqrMagnitude>1e-6f ? vh.normal.normalized : Vector3.forward;
        bool isCustomWall=R14Furnishing.TryGetCustomWallMount(root,out _,out _,out _);
        var wallPlanePt=ResolveCabinWallPlanePoint(owner,root,vh,wn,isCustomWall);
        // Never mark a wall item Valid (green) while floating off the wall plane or buried behind it.
        if(!TryGetWallMountBackDistance(root,vh,wallPlanePt,wn,out float backDist) || backDist<-.015f || backDist>.030f)
            return false;
        if(!TryGetWallPlacementShipBounds(owner,root,out var shipBounds))return false;
        var localHit=owner.Root.transform.InverseTransformPoint(vh.point);
        var localN=owner.Root.transform.InverseTransformDirection(wn);
        if(localHit.y<shipBounds.min.y-.15f || localHit.y>shipBounds.max.y+.15f)return false;
        if(Math.Abs(localN.x)>.6f && (localHit.z<shipBounds.min.z-.15f || localHit.z>shipBounds.max.z+.15f))return false;
        if(Math.Abs(localN.z)>.6f && (localHit.x<shipBounds.min.x-.15f || localHit.x>shipBounds.max.x+.15f))return false;
        if(pm.ObjectToPlaceOverlapsWithInteractiveProp())return false;
        if(!R4CabinShape.ContainsCabinCargo(shipBounds.center))return false;
        if(shipBounds.min.y<R4CabinShape.FloorAt(shipBounds.center)-.015f || shipBounds.max.y>4.72f)return false;
        if(Math.Abs(localN.x)>.6f){
            float signX=localHit.x<0f ? -1f : 1f;
            if(R4CabinShape.OverlapsSideWallSteelRib(signX,shipBounds))return false;
            if(R4CabinShape.OverlapsSideWallWindowOpening(signX,shipBounds))return false;
        }
        return !HasCabinWallMountConflict(owner,root,vh);
    }

    static bool FitsCabinWallMount(AirshipAsset owner,GameObject root,RaycastHit hit)
    {
        if(!IsCabinMountableWallHit(hit))return false;
        var wn=hit.normal.sqrMagnitude>1e-6f ? hit.normal.normalized : Vector3.forward;
        bool isCustomWall=R14Furnishing.TryGetCustomWallMount(root,out _,out _,out _);
        var wallPlanePt=ResolveCabinWallPlanePoint(owner,root,hit,wn,isCustomWall);
        if(!TryGetWallMountBackDistance(root,hit,wallPlanePt,wn,out float bd) || bd<-.02f || bd>.035f)return false;
        if(!TryGetWallPlacementShipBounds(owner,root,out var sb))return false;
        var localHit=owner.Root.transform.InverseTransformPoint(hit.point);
        var localN=owner.Root.transform.InverseTransformDirection(wn);
        if(localHit.y<sb.min.y-.15f || localHit.y>sb.max.y+.15f)return false;
        if(Math.Abs(localN.x)>.6f && (localHit.z<sb.min.z-.15f || localHit.z>sb.max.z+.15f))return false;
        if(Math.Abs(localN.z)>.6f && (localHit.x<sb.min.x-.15f || localHit.x>sb.max.x+.15f))return false;
        return true;
    }

    static bool HasNonWallFloorSupport(AirshipAsset owner,GameObject root,Collider aimedWall)
    {
        var bounds=CargoBounds(root);
        var b=bounds.center;var e=bounds.extents;var item=root.transform;
        var hull=owner.Root.transform;
        var bottom=new Vector3(b.x,bounds.min.y+.09f,b.z);
        for(int i=-1;i<4;i++){
            if(i>=0 && e.x+e.z<=.06f)break;
            var offset=i<0 ? Vector3.zero : new Vector3((i%2==0?-1:1)*e.x*.78f,0,(i<2?-1:1)*e.z*.78f);
            foreach(var hit in Physics.RaycastAll(new Ray(bottom+offset,Vector3.down),.14f,~0,QueryTriggerInteraction.Ignore)){
                var c=hit.collider;
                if(c==null || c==aimedWall || IsCabinMountableWallCollider(owner,c) || IsCabinWindowCollider(c) ||
                   c.name.StartsWith("COL_EXT_",StringComparison.Ordinal))
                    continue;
                if(hull.InverseTransformDirection(hit.normal).y<.55f)continue;
                if(ClassifyCargoSurface(item,c,hit.distance) is {Aboard:true})
                    return true;
            }
        }
        return false;
    }

    static bool FitsDualCabinWallIntent(AirshipAsset owner,GameObject root,RaycastHit hit)
    {
        if(!IsCabinMountableWallHit(hit))return false;
        var wn=hit.normal.sqrMagnitude>1e-6f ? hit.normal.normalized : Vector3.forward;
        if(HasNonWallFloorSupport(owner,root,hit.collider))return false;
        var wallPlanePt=ResolveCabinWallPlanePoint(owner,root,hit,wn,isCustomWall:false);
        if(!TryGetWallMountBackDistance(root,hit,wallPlanePt,wn,out float bd) || bd<-.18f || bd>.60f)return false;
        if(!TryGetWallPlacementShipBounds(owner,root,out var sb))return false;
        var localHit=owner.Root.transform.InverseTransformPoint(hit.point);
        var localN=owner.Root.transform.InverseTransformDirection(wn);
        if(localHit.y<sb.min.y-.20f || localHit.y>sb.max.y+.20f)return false;
        if(Math.Abs(localN.x)>.6f && (localHit.z<sb.min.z-.20f || localHit.z>sb.max.z+.20f))return false;
        if(Math.Abs(localN.z)>.6f && (localHit.x<sb.min.x-.20f || localHit.x>sb.max.x+.20f))return false;
        return true;
    }

    static bool IsShipDecalCollider(AirshipAsset owner,Collider? c)
        => c!=null && (owner.Owns(c) || OwnsExternalMountCollider(c) || DeckOwns(c.transform) ||
            FindOccupyingDeckSlotOwner(c.gameObject,out _)!=null);

    static bool IsDecalTargetOnAirship(PlayerManager pm,AirshipAsset owner,DecalProjectorInstance decal)
    {
        if(owner.Root==null)return false;
        R4CabinShape.Prepare(owner.Data);
        var pos=decal.m_Pos;
        var normal=decal.m_Normal;
        var hull=owner.Root.transform;
        if(R4CabinShape.ContainsCabinCargo(hull.InverseTransformPoint(pos)))return true;
        if(normal.sqrMagnitude>1e-6f){
            var n=normal.normalized;
            if(R4CabinShape.ContainsCabinCargo(hull.InverseTransformPoint(pos+n*.02f)))return true;
        }
        int mask=PlayerManager.GetLayerMaskForPlaceMeshRaycast();
        var cam=GameManager.GetMainCamera();
        if(cam!=null){
            float maxDist=Mathf.Max(pm.m_PlacementDistanceFar,pm.m_PlacementDistance)+.5f;
            if(maxDist<1f)maxDist=10f;
            var ct=cam.transform;
            if(Physics.Raycast(ct.position,ct.forward,out var decalHit,maxDist,mask,QueryTriggerInteraction.Ignore) &&
               IsShipDecalCollider(owner,decalHit.collider))
                return true;
        }
        if(normal.sqrMagnitude>1e-6f){
            var n=normal.normalized;
            if(Physics.Raycast(pos+n*.05f,-n,out var surfaceHit,.12f,mask,QueryTriggerInteraction.Ignore) &&
               IsShipDecalCollider(owner,surfaceHit.collider))
                return true;
        }
        return false;
    }

    static void CargoAfterPositionCheck(PlayerManager __instance,ref MeshLocationCategory __result)
    {
        var root=checkingPlacement;
        var hit=placementHit;
        inNativePositionCheck=false;
        checkingPlacement=null;
        placementHit=null;
        var owner=PlacementShip;
        if(owner==null)return;
        if(__instance.m_ObjectToPlace==null && __instance.m_DecalToPlace is {} decal && decal!=null){
            if(__result<MeshLocationCategory.Invalid && IsDecalTargetOnAirship(__instance,owner,decal)){
                __result=MeshLocationCategory.Invalid;
                __instance.m_MeshLocationCategory=MeshLocationCategory.Invalid;
            }
            return;
        }
        if(root==null || __instance.m_ObjectToPlace!=root)return;
        // Sync current LateUpdate ghost transforms so Collider.bounds matches
        // the newly posed preview before checking floor/face support.
        Physics.SyncTransforms();
        var rules=__instance.m_PlaceRules;
        bool allowFloor=(rules & Il2CppTLD.Placement.PlaceMeshRules.AllowFloorPlacement)!=0;
        bool canWall=(rules & Il2CppTLD.Placement.PlaceMeshRules.AllowWallPlacement)!=0;
        bool wallOnly=canWall && !allowFloor;
        bool isCustomWall=R14Furnishing.TryGetCustomWallMount(root,out _,out _,out _);
        bool aimingCabinWall=canWall && hit is {} awh && awh.collider!=null && owner.Owns(awh.collider) &&
            !IsCabinWindowCollider(awh.collider) && PlayerManager.IsWall(awh) &&
            (wallOnly || isCustomWall || FitsDualCabinWallIntent(owner,root,awh));
        if((wallOnly || isCustomWall || aimingCabinWall) && !IsCabinWindowCollider(hit?.collider)){
            bool stage2Adjusted=false;
            bool snapFlush=false;
            if(hit is {} wh && wh.collider!=null && owner.Owns(wh.collider) &&
                IsCabinMountableWallHit(wh) && PlayerManager.IsWall(wh) && wh.normal.sqrMagnitude>1e-6f){
                var wn=wh.normal.normalized;
                snapFlush=isCustomWall || wallOnly || aimingCabinWall;
                var wallPlanePt=ResolveCabinWallPlanePoint(owner,root,wh,wn,isCustomWall);
                if(ApplyWallMountAlignment(root,wh,wallPlanePt,wn,allowFloorFallback:false,snapFlush:snapFlush))
                    stage2Adjusted=true;
                if(snapFlush && EnsureColliderFrontProudOfWallHit(root,wh.point,wn))
                    stage2Adjusted=true;
            }
            if(stage2Adjusted){
                SyncCarriedPlacementFollowers(__instance,root.transform);
                Physics.SyncTransforms();
            }
            bool isDecor=__instance.m_ObjectToPlaceDecorationItem!=null;
            bool overlapsDoor=isDecor && __instance.DecorationToPlaceOverlapsDoors(true);
            bool scLift=false;
            CheckScPlusLiftRestrictionsActive(__instance,ref scLift);
            if(overlapsDoor){
                __result=MeshLocationCategory.Invalid;
                __instance.m_MeshLocationCategory=MeshLocationCategory.Invalid;
                if(OptionalDockingControlsValidity)SetOptionalDockingNoRoom(true);
            }else if(aimingCabinWall){
                bool validCabinMount=CanValidateCabinWallMount(__instance,owner,root,hit,overlapsDoor);
                if(!validCabinMount){
                    if(!scLift){
                        __result=MeshLocationCategory.Invalid;
                        __instance.m_MeshLocationCategory=MeshLocationCategory.Invalid;
                        if(OptionalDockingControlsValidity)SetOptionalDockingNoRoom(true);
                    }
                }else if(__result>=MeshLocationCategory.Invalid || (OptionalDockingControlsValidity && OptionalDockingNoRoom)){
                    if(OptionalDockingControlsValidity)SetOptionalDockingNoRoom(false);
                    if(__result>=MeshLocationCategory.Invalid){
                        __result=MeshLocationCategory.Valid;
                        __instance.m_MeshLocationCategory=MeshLocationCategory.Valid;
                    }
                }
            }else if(stage2Adjusted){
                if(OptionalDockingControlsValidity){
                    if(OptionalDockingNoRoom && !overlapsDoor && hit is {} dvh && dvh.collider!=null &&
                        PlayerManager.IsWall(dvh) && OptionalPlacementBlockedReason(__instance,root.transform,isDecor)==null){
                        SetOptionalDockingNoRoom(false);
                        if(__result>=MeshLocationCategory.Invalid){
                            __result=MeshLocationCategory.Valid;
                            __instance.m_MeshLocationCategory=MeshLocationCategory.Valid;
                        }
                    }
                }else if(__result>=MeshLocationCategory.Invalid && CanValidatePostNudgeVanilla(__instance,root,hit,overlapsDoor)){
                    __result=MeshLocationCategory.Valid;
                    __instance.m_MeshLocationCategory=MeshLocationCategory.Valid;
                }
            }
        }
        // Last postfix uses the position after PerfectPlacement may have
        // changed it. A raw native hit only counts if it still fits this pose.
        SyncHeldSlotRiders();
        Physics.SyncTransforms();
        if(__instance.m_ObjectToPlaceDecorationItem==null &&
           (__instance.m_ObjectToPlaceGearItem!=null?__instance.m_ObjectToPlaceGearItem:root.GetComponent<GearItem>()) is {} snapGear &&
           snapGear!=null && snapGear.gameObject==root &&
           __instance.m_LastGearPlacePoint is {} cand && cand!=null && cand.gameObject.activeInHierarchy &&
           DeckOwner(cand.transform)!=null && CanSlotAcceptGear(cand,snapGear) &&
           (cand.GetPlacedGear()==null || cand.GetPlacedGear()==snapGear) &&
           (root.transform.position-cand.transform.position).sqrMagnitude<=.04f*.04f){
            activeSnappedSlot=cand;
            activeSnappedSlotRelRot=Quaternion.Inverse(cand.transform.rotation)*root.transform.rotation;
            placementAnchor=null;
            return;
        }
        activeSnappedSlot=null;
        activeSnappedSlotRelRot=Quaternion.identity;
        placementAnchor=FindPlacementAnchor(owner,root,hit,__instance.m_ObjectToPlaceDecorationItem!=null);
    }

    static PlacementAnchor? FindPlacementAnchor(AirshipAsset owner,GameObject root,RaycastHit? hit,bool allowWall)
    {
        var item=root.transform;
        var envelope=R4CabinShape.Envelope;
        envelope.Expand(new Vector3(9,4,5));
        if(!envelope.Contains(owner.Root.transform.InverseTransformPoint(item.position)))return null;

        var bounds=CargoBounds(root);
        // Ignore a hit on a different object after docking adjusted the item.
        // A footprint ray can supply a closer face when the cursor struck
        // farther along the same plane or when a plug-in used a different hit.
        bool wallOnly=allowWall && IsWallOnlyCargo(root);
        CargoContact? observed=null;
        if(hit is {} preview && (FitsPlacementFace(bounds,preview,allowWall) || (allowWall && FitsCabinWallMount(owner,root,preview))))
            observed=ClassifyCargoSurface(item,preview.collider,preview.distance);
        if(allowWall && (observed==null || observed is not {Aboard:true} && wallOnly))
            observed=WallContact(root,bounds)??observed;
        CargoContact? chosen;
        CargoContact? floor=null;
        if(wallOnly){
            chosen=observed is {Aboard:true} ? observed : null;
        }else{
            floor=FloorContact(root,bounds,PlacementFloorGap(owner,bounds,allowWall,.085f));
            bool wallAimed=hit is {} h
                ? Math.Abs(owner.Root.transform.InverseTransformDirection(h.normal).y)<=.50f
                : deckItems.TryGetValue(root.GetInstanceID(),out var prevItem)
                  && prevItem.Surface!=null && IsCabinMountableWallCollider(owner,prevItem.Surface);
            if(allowWall && wallAimed && observed is {Aboard:true})
                chosen=observed;
            else if(floor is {Aboard:true})chosen=floor;
            else if(observed is {Aboard:true})chosen=observed;
            else chosen=floor ?? observed;
        }

        var surface=chosen?.Surface;
        if((surface==null || chosen is not {Aboard:true}) && !IsExternalWorldFloor(floor) &&
            owner.HullSupport!=null && IsInsideEnclosedCabin(owner,root,bounds))
            surface=owner.HullSupport;
        if(surface==null)return null;
        var support=surface.transform;
        return new(owner,root,surface,item.position,item.rotation,support.InverseTransformPoint(item.position),
            Quaternion.Inverse(support.rotation)*item.rotation);
    }

    static bool FitsPlacementFace(Bounds bounds,RaycastHit hit,bool allowWall)
    {
        var n=hit.normal;
        var localN=PlacementShip?.Root is {} hullRoot ? hullRoot.transform.InverseTransformDirection(n) : n;
        if(localN.y<.45f && (!allowWall || Math.Abs(localN.y)>.50f))return false;
        if(n.sqrMagnitude<.9f)return false;
        var half=bounds.extents;
        var d=bounds.center-hit.point;
        float maxGap=allowWall && Math.Abs(localN.y)<=.50f ? .26f : .12f;
        float minGap=allowWall && Math.Abs(localN.y)<=.50f ? -.18f : -.12f;
        float gap=Vector3.Dot(d,n)-(half.x*Math.Abs(n.x)+half.y*Math.Abs(n.y)+half.z*Math.Abs(n.z));
        return gap>=minGap && gap<=maxGap &&
            Math.Abs(d.x)<=half.x+maxGap && Math.Abs(d.y)<=half.y+maxGap && Math.Abs(d.z)<=half.z+maxGap;
    }

    static bool SamePlacementPosition(Transform current,PlacementAnchor anchor)
        => (current.position-anchor.WorldPosition).sqrMagnitude<.004f*.004f;

    static bool MatchesPlacement(PlacementAnchor anchor,AirshipAsset owner,GameObject root)
        => anchor.Ship==owner && anchor.Root==root && anchor.Surface!=null;

    static void CargoBeforePlacementAttempt(PlayerManager __instance,out PlacementAnchor? __state)
    {
        __state=null;
        var owner=PlacementShip;
        var root=__instance.m_ObjectToPlace;
        if(owner==null || root==null || !root.activeInHierarchy || __instance.m_PendingMeshPlacement || __instance.m_PlacedMesh)return;
        if(TryGetLiveSnappedSlot(__instance,root,requireDeckSlot:false,out var slot) && slot!=null){
            placementAnchor=null;
            pendingSlotPlacement=DeckOwner(slot.transform)!=null
                ? new(owner,root,slot,Quaternion.Inverse(slot.transform.rotation)*root.transform.rotation)
                : null;
            return;
        }
        pendingSlotPlacement=null;
        var item=root.transform;
        var anchor=placementAnchor;
        if(anchor==null || !MatchesPlacement(anchor,owner,root) || !SamePlacementPosition(item,anchor)){
            Physics.SyncTransforms();
            anchor=FindPlacementAnchor(owner,root,null,__instance.m_ObjectToPlaceDecorationItem!=null);
        }else{
            // Rotation input can run between the last preview and the click.
            var rotation=anchor.SurfaceRotation*(Quaternion.Inverse(anchor.WorldRotation)*item.rotation);
            anchor=anchor with {SurfaceRotation=rotation};
        }
        if(anchor!=null && ClassifyCargoSurface(item,anchor.Surface,0) is {Aboard:true})
            __state=placementAnchor=anchor;
    }

    static void CargoAfterPlacementAttempt(PlayerManager __instance,PlacementAnchor? __state)
    {
        if(pendingSlotPlacement is {} psp && __instance.m_PendingMeshPlacement && !__instance.m_PlacedMesh &&
           __instance.m_ObjectToPlace==psp.Root && psp.Slot!=null && psp.Slot.gameObject.activeInHierarchy &&
           DeckOwner(psp.Slot.transform)!=null){
            var relRot=Quaternion.Inverse(psp.Slot.transform.rotation)*psp.Root.transform.rotation;
            pendingSlotPlacement=psp with {RelativeRotation=relRot};
            psp.Root.transform.SetPositionAndRotation(psp.Slot.transform.position,psp.Slot.transform.rotation*relRot);
            SyncCarriedPlacementFollowers(__instance,psp.Root.transform);
            Physics.SyncTransforms();
            return;
        }
        if(__state==null || !__instance.m_PendingMeshPlacement || __instance.m_PlacedMesh ||
            __instance.m_ObjectToPlace!=__state.Root)return;
        var item=__state.Root.transform;
        var support=__state.Surface.transform;
        var settled=__state;
        if((item.position-__state.WorldPosition).sqrMagnitude>1e-10f || Quaternion.Angle(item.rotation,__state.WorldRotation)>.001f){
            var envelope=R4CabinShape.Envelope;
            envelope.Expand(new Vector3(9,4,5));
            if(envelope.Contains(__state.Ship.Root.transform.InverseTransformPoint(item.position))){
                settled=__state with {
                    WorldPosition=item.position,
                    WorldRotation=item.rotation,
                    SurfacePosition=support.InverseTransformPoint(item.position),
                    SurfaceRotation=Quaternion.Inverse(support.rotation)*item.rotation
                };
            }
        }
        placementAnchor=settled;
        bool moved=FollowPendingPlacement(settled,__instance);
        if(!moved)SyncCarriedPlacementFollowers(__instance,item);
        Physics.SyncTransforms();
    }

    static partial void CarryPendingPlacement()
    {
        var manager=GameManager.GetPlayerManagerComponent();
        if(manager!=null && manager.m_ObjectToPlace!=null)ClearOptionalPlacementContact();
        var owner=PlacementShip;
        if(owner==null || manager==null)return;
        if(pendingSlotPlacement is {} slotAnchor){
            var root=slotAnchor.Root;
            var slot=slotAnchor.Slot;
            if(root==null || !root.activeInHierarchy || slot==null || !slot.gameObject.activeInHierarchy ||
               !manager.m_PendingMeshPlacement || manager.m_PlacedMesh || manager.m_ObjectToPlace!=root ||
               slotAnchor.Ship!=owner || DeckOwner(slot.transform)==null){
                pendingSlotPlacement=null;
                return;
            }
            root.transform.SetPositionAndRotation(slot.transform.position,slot.transform.rotation*slotAnchor.RelativeRotation);
            SyncCarriedPlacementFollowers(manager,root.transform);
            return;
        }
        if(pendingPlacement is {} anchor){
            var root=anchor.Root;
            if(root==null || !root.activeInHierarchy || !manager.m_PendingMeshPlacement || manager.m_PlacedMesh ||
                manager.m_ObjectToPlace!=root || !MatchesPlacement(anchor,owner,root) ||
                !(ClassifyCargoSurface(root.transform,anchor.Surface,0) is {Aboard:true})){
                pendingPlacement=null;
                return;
            }
            FollowPendingPlacement(anchor,manager);
            placementAnchor=pendingPlacement;
            return;
        }
        if(!manager.m_PendingMeshPlacement && !manager.m_PlacedMesh &&
           activeSnappedSlot is {} liveSnap && manager.m_ObjectToPlace is {} snapRoot &&
           snapRoot!=null && snapRoot.activeInHierarchy &&
           manager.m_LastGearPlacePoint==liveSnap && liveSnap.gameObject.activeInHierarchy &&
           DeckOwner(liveSnap.transform)!=null){
            snapRoot.transform.SetPositionAndRotation(liveSnap.transform.position,liveSnap.transform.rotation*activeSnappedSlotRelRot);
            SyncCarriedPlacementFollowers(manager,snapRoot.transform);
            return;
        }
        if(placementAnchor is not {} preview || manager.m_PendingMeshPlacement || manager.m_PlacedMesh ||
           activeSnappedSlot!=null || TryGetLiveSnappedSlot(manager,preview.Root,requireDeckSlot:false,out _))return;
        var previewRoot=preview.Root;
        if(previewRoot==null || !previewRoot.activeInHierarchy || manager.m_ObjectToPlace!=previewRoot ||
            !MatchesPlacement(preview,owner,previewRoot) || !SamePlacementPosition(previewRoot.transform,preview) ||
            !(ClassifyCargoSurface(previewRoot.transform,preview.Surface,0) is {Aboard:true}))return;
        var item=previewRoot.transform;
        var surfaceRotation=preview.SurfaceRotation*(Quaternion.Inverse(preview.WorldRotation)*item.rotation);
        var updated=preview with {SurfaceRotation=surfaceRotation};
        ApplyPlacementPose(updated,manager,out var worldPos,out var worldRot);
        placementAnchor=updated with {WorldPosition=worldPos,WorldRotation=worldRot};
    }

    static void SyncCarriedPlacementFollowers(PlayerManager? manager,Transform primary)
    {
        if(manager!=null && manager.m_ObjectToPlace==primary.gameObject && manager.m_ObjectToPlaceDecorationItem!=null &&
            manager.m_DecorationItemChain is {Count:>0})
            manager.ApplyObjectPositionToDecorationItemChain();
        FollowOptionalPlacement(primary);
        SyncHeldSlotRiders();
    }

    static bool ApplyPlacementPose(PlacementAnchor anchor,PlayerManager? manager,out Vector3 worldPos,out Quaternion worldRot)
    {
        var item=anchor.Root.transform;
        var support=anchor.Surface.transform;
        var position=support.TransformPoint(anchor.SurfacePosition);
        var rotation=support.rotation*anchor.SurfaceRotation;
        bool moved=(item.position-position).sqrMagnitude>1e-10f || Quaternion.Angle(item.rotation,rotation)>.001f;
        if(moved){
            item.SetPositionAndRotation(position,rotation);
            SyncCarriedPlacementFollowers(manager,item);
        }
        worldPos=item.position;
        worldRot=item.rotation;
        return moved;
    }

    static bool FollowPendingPlacement(PlacementAnchor anchor,PlayerManager? manager=null)
    {
        bool moved=ApplyPlacementPose(anchor,manager??GameManager.GetPlayerManagerComponent(),out var worldPos,out var worldRot);
        pendingPlacement=anchor with {WorldPosition=worldPos,WorldRotation=worldRot};
        return moved;
    }

    static void CargoBeforeNativePlacement(PlayerManager __instance,out PlacementAnchor? __state)
    {
        __state=null;
        var preview=pendingPlacement ?? placementAnchor;
        var owner=PlacementShip;
        var root=__instance.m_ObjectToPlace;
        if(owner==null || root==null)return;
        // An explicit original gear socket has its own exact transform.
        var targetSlot=pendingSlotPlacement is {} psp && psp.Ship==owner && psp.Root==root
            ? psp.Slot
            : (TryGetLiveSnappedSlot(__instance,root,requireDeckSlot:true,out var liveSlot)?liveSlot:null);
        if(targetSlot!=null){
            placementAnchor=pendingPlacement=null;
            if(targetSlot.gameObject.activeInHierarchy && DeckOwner(targetSlot.transform)!=null){
                var rot=pendingSlotPlacement is {} psp2 && psp2.Slot==targetSlot
                    ? targetSlot.transform.rotation*psp2.RelativeRotation
                    : root.transform.rotation;
                root.transform.SetPositionAndRotation(targetSlot.transform.position,rot);
                if(__instance.m_LastGearPlacePoint==null)__instance.m_LastGearPlacePoint=targetSlot;
                SyncCarriedPlacementFollowers(__instance,root.transform);
                Physics.SyncTransforms();
            }
            return;
        }
        if(preview!=null && MatchesPlacement(preview,owner,root) &&
            ClassifyCargoSurface(root.transform,preview.Surface,0) is {Aboard:true}){
            // Use the confirmed, support-relative point even if a later native
            // or optional placement callback rewrote the world-space ghost.
            __state=placementAnchor=preview;
            bool moved=FollowPendingPlacement(preview,__instance);
            if(!moved)SyncCarriedPlacementFollowers(__instance,preview.Root.transform);
            Physics.SyncTransforms();
            return;
        }
        Physics.SyncTransforms();
        __state=FindPlacementAnchor(owner,root,null,__instance.m_ObjectToPlaceDecorationItem!=null);
    }

    static void CargoAfterNativePlacement(PlayerManager __instance,PlacementAnchor? __state)
    {
        if(!__instance.m_PlacedMesh)return;
        if(pendingSlotPlacement!=null || TryGetLiveSnappedSlot(__instance,__instance.m_ObjectToPlace,requireDeckSlot:false,out _))return;
        var root=__instance.m_ObjectToPlace;
        if(root==null)return;
        placementAnchor=__state;
        if(CommitPlacement(root,__state))placementCommitted=root;
    }

    static bool CommitPlacement(GameObject candidate,PlacementAnchor? anchor)
    {
        var owner=PlacementShip;
        if(owner==null || CargoIsStored(candidate))return false;
        var root=R4CargoIdentity.Root(candidate);
        if(root==null || !R4CargoIdentity.TryDescribe(root,false,out var identity))return false;
        var t=root.transform;
        bool anchored=anchor!=null && root==candidate && MatchesPlacement(anchor,owner,root) &&
            ClassifyCargoSurface(t,anchor.Surface,0) is {Aboard:true};
        if(!anchored){
            Physics.SyncTransforms();
            anchor=FindPlacementAnchor(owner,root,null,identity.Kind is "decoration" or "placeable");
        }
        if(anchor==null)return false;
        var contact=ClassifyCargoSurface(t,anchor.Surface,0);
        if(contact==null)return false;

        ResetCargoForPlacement(root);
        if(!contact.Value.Aboard){
            ReleaseAboardEmitters(root);
            return true;
        }

        var support=anchor.Surface.transform;
        var position=support.TransformPoint(anchor.SurfacePosition);
        var rotation=support.rotation*anchor.SurfaceRotation;
        bool moved=(position-t.position).sqrMagnitude>1e-10f || Quaternion.Angle(rotation,t.rotation)>.001f;
        if(moved)t.SetPositionAndRotation(position,rotation);
        bool registered=RegisterCargo(root,contact.Value,allowDetachExternalInterior:true);
        if(moved)Physics.SyncTransforms();
        return registered;
    }

    static void FinishConfirmedPlacement(GameObject candidate)
    {
        if(PlacementShip==null || !deckItems.TryGetValue(candidate.GetInstanceID(),out var item))return;
        if(CargoIsStored(candidate)){
            CargoLifted(candidate);
            return;
        }
        // Native cleanup may move the placed object once more. Reapply the
        // confirmed local pose before the next rendered frame.
        PositionCargo(item);
        item.Freeze();
        Physics.SyncTransforms();
    }
}
