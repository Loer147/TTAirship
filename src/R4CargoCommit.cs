using Il2Cpp;
using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    // Vanilla validates the preview in DoPositionCheck, then skips that method
    // while a click is pending. The ship can move in between those two updates.
    sealed record PlacementAnchor(AirshipAsset Ship,GameObject Root,Collider Surface,
        Vector3 WorldPosition,Quaternion WorldRotation,Vector3 SurfacePosition,Quaternion SurfaceRotation);

    static GameObject? checkingPlacement;
    static RaycastHit? placementHit;
    static PlacementAnchor? placementAnchor;
    static PlacementAnchor? pendingPlacement;
    static GameObject? placementCommitted;

    static AirshipAsset? PlacementShip => ship!=null && ship.Root!=null && !faulted &&
        scene==GameManager.m_ActiveScene ? ship : null;

    static partial void ResetCargoPlacement()
    {
        checkingPlacement=null;
        placementHit=null;
        placementAnchor=null;
        pendingPlacement=null;
        placementCommitted=null;
    }

    static void CargoBeforePositionCheck(PlayerManager __instance)
    {
        placementHit=null;
        placementAnchor=null;
        checkingPlacement=PlacementShip!=null ? __instance.m_ObjectToPlace : null;
    }

    static void CargoObservePlacementHit(PlayerManager __instance,RaycastHit __0)
    {
        if(checkingPlacement!=null && __instance.m_ObjectToPlace==checkingPlacement && __0.collider!=null)
            placementHit=__0;
    }

    static void CargoAfterPositionCheck(PlayerManager __instance)
    {
        var root=checkingPlacement;
        var hit=placementHit;
        checkingPlacement=null;
        placementHit=null;
        var owner=PlacementShip;
        if(owner==null || root==null || __instance.m_ObjectToPlace!=root)return;
        // Sync current LateUpdate ghost transforms so Collider.bounds matches
        // the newly posed preview before checking floor/face support.
        Physics.SyncTransforms();
        // Last postfix uses the position after PerfectPlacement may have
        // changed it. A raw native hit only counts if it still fits this pose.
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
        CargoContact? observed=null;
        if(hit is {} preview && FitsPlacementFace(bounds,preview,allowWall))
            observed=ClassifyCargoSurface(item,preview.collider,preview.distance);
        var floor=FloorContact(root,bounds,PlacementFloorGap(owner,bounds,allowWall,.085f));
        var surface=(floor ?? observed)?.Surface;
        if(surface==null)return null;
        var support=surface.transform;
        return new(owner,root,surface,item.position,item.rotation,support.InverseTransformPoint(item.position),
            Quaternion.Inverse(support.rotation)*item.rotation);
    }

    static bool FitsPlacementFace(Bounds bounds,RaycastHit hit,bool allowWall)
    {
        var n=hit.normal;
        if(n.y<.45f && (!allowWall || Math.Abs(n.y)>.45f))return false;
        if(n.sqrMagnitude<.9f)return false;
        var half=bounds.extents;
        var d=bounds.center-hit.point;
        float gap=Vector3.Dot(d,n)-(half.x*Math.Abs(n.x)+half.y*Math.Abs(n.y)+half.z*Math.Abs(n.z));
        return gap>=-.085f && gap<=.085f &&
            Math.Abs(d.x)<=half.x+.09f && Math.Abs(d.y)<=half.y+.09f && Math.Abs(d.z)<=half.z+.09f;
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
        if(__instance.m_LastGearPlacePoint!=null){placementAnchor=null;return;}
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
        if(manager?.m_ObjectToPlace!=null)ClearOptionalPlacementContact();
        var owner=PlacementShip;
        if(owner==null || manager==null)return;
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
        if(placementAnchor is not {} preview || manager.m_PendingMeshPlacement || manager.m_PlacedMesh || manager.m_LastGearPlacePoint!=null)return;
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
        if(__instance.m_LastGearPlacePoint!=null){placementAnchor=pendingPlacement=null;return;}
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
        if(!contact.Value.Aboard)return true;

        var support=anchor.Surface.transform;
        var position=support.TransformPoint(anchor.SurfacePosition);
        var rotation=support.rotation*anchor.SurfaceRotation;
        bool moved=(position-t.position).sqrMagnitude>1e-10f || Quaternion.Angle(rotation,t.rotation)>.001f;
        if(moved)t.SetPositionAndRotation(position,rotation);
        bool registered=RegisterCargo(root,contact.Value);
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
