using Il2Cpp;
using UnityEngine;
using static TTAirship.AirshipAsset;

namespace TTAirship;

// Older records carry only a pose. Once the original has been found the
// native item data and all its containers travel in the same ship record.
internal sealed class R4CargoPose
{
    public bool OriginalMount {get;set;}
    public R4CargoKey Key {get;set;}=new();
    public float[] Position {get;set;}=Array.Empty<float>();
    public float[] Rotation {get;set;}=Array.Empty<float>();
    public float[] LastWorld {get;set;}=Array.Empty<float>();
    public float[] LastRotation {get;set;}=Array.Empty<float>();
    public R4CargoKey? SupportKey {get;set;}
    public float[]? SupportPosition {get;set;}
    public R4CargoPayload? Payload {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool PreferNative {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool WallMounted {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? NativeRegion {get;set;}
    internal R4CargoPayload.RetryBudget Retry=new();
    internal bool LegacySupportOffsetApplied;

    internal bool Valid=>Key!=null && Position is {Length:3} && Rotation is {Length:4}
        && LastWorld is {Length:3} && LastRotation is {Length:4}
        && Position.All(float.IsFinite) && Rotation.All(float.IsFinite)
        && LastWorld.All(float.IsFinite) && LastRotation.All(float.IsFinite);
}

public sealed partial class Mod
{
    sealed class DeckItem
    {
        internal readonly GameObject Root;
        internal readonly R4CargoPose Pose;
        internal Vector3 LocalPosition;
        internal Quaternion LocalRotation;
        internal Vector3 LastPosition;
        internal Quaternion LastOrientation;
        internal Rigidbody? Frozen;
        internal bool Held;
        internal int SupportId;
        internal Collider? Surface;
        internal GameObject? SupportRoot;
        internal bool CurrentPayload;

        internal DeckItem(GameObject root,R4CargoPose pose)
        {
            Root=root;Pose=pose;
            LocalPosition=V(pose.Position);LocalRotation=CargoRotation(pose.Rotation);
            LastPosition=root.transform.position;LastOrientation=root.transform.rotation;
        }
        internal void Freeze()
        {
            var rb=Root.GetComponent<Rigidbody>();
            if(rb!=null && !rb.isKinematic)Frozen=rb;
            FreezeCargoRigidbody(Root,rb);
        }
        internal void ReleasePhysicsOnly()
        {
            if(Frozen!=null && Frozen.isKinematic)Utils.SetIsKinematic(Frozen,false);
            Frozen=null;
        }
        internal void Release()
        {
            ReleasePhysicsOnly();
            if(Root!=null)ReleaseAboardEmitters(Root);
        }
        internal void RememberPose()
        {
            var t=Root.transform;var hull=ship!.Root.transform;
            LocalPosition=hull.InverseTransformPoint(t.position);LocalRotation=Quaternion.Inverse(hull.rotation)*t.rotation;
            Pose.Position=A(LocalPosition);Pose.Rotation=CargoArray(LocalRotation);
            LastPosition=t.position;LastOrientation=t.rotation;
        }
    }

    static readonly Dictionary<int,DeckItem> deckItems=new();
    static readonly HashSet<int> changedSupports=new(),checkStandingItems=new();
    static readonly HashSet<string> retiredFactoryKettleIds=new(StringComparer.Ordinal);
    static readonly Dictionary<int,(GameObject Root,float Speed,float Checked)> looseProps=new();
    static float supportAuditAt;
    static readonly List<R4CargoPose> missingCargo=new();
    static readonly HashSet<R4CargoPose> deferredNativeCargo=new();
    static readonly Dictionary<int,(GameObject Root,float Until)> settlingCargo=new();
    static float cargoRetryAt,deckScanAt,deckScanUntil;
    static bool hydratingCargo;
    internal static bool hydratingCabinCuringPose;

    static Quaternion CargoRotation(float[] q)=>new(q[0],q[1],q[2],q[3]);
    static float[] CargoArray(Quaternion q)=>new[]{q.x,q.y,q.z,q.w};

    static DeckItem? DeckOwner(Transform? t)
    {
        if(deckItems.Count==0)return null;
        for(;t!=null;t=t.parent)
            if(deckItems.TryGetValue(t.gameObject.GetInstanceID(),out var item))return item;
        return null;
    }
    static bool DeckOwns(Transform? t)=>DeckOwner(t)!=null;
    internal static bool IsRegisteredDeckCargo(GameObject root)=>root!=null && deckItems.ContainsKey(root.GetInstanceID());

    // Use real solid support, including existing furniture tops. A wall or terrain
    // between the sample and the hull wins the same ray, so shore gear stays ashore.
    readonly record struct CargoContact(Collider Surface,DeckItem? Parent,bool Aboard,float Distance);
    static bool UnavailableSupport(DeckItem owner,GameObject root)
    {
        int remaining=deckItems.Count;
        while(remaining-->0){
            if(owner.Root==null || owner.Root==root || owner.Held || !owner.Root.activeInHierarchy || CargoInPlayerUse(owner.Root))return true;
            if(owner.SupportId==0)return false;
            if(!deckItems.TryGetValue(owner.SupportId,out var next))return true;
            owner=next;
        }
        return true;
    }
    static CargoContact? DeckContact(Transform item,Vector3 origin,Vector3 direction,float distance)
    {
        CargoContact? nearest=null;
        foreach(var hit in Physics.RaycastAll(new Ray(origin,direction),distance,~0,QueryTriggerInteraction.Ignore)){
            if(nearest.HasValue && hit.distance>=nearest.Value.Distance)continue;
            var contact=ClassifyCargoSurface(item,hit.collider,hit.distance);
            if(contact.HasValue)nearest=contact;
        }
        return nearest;
    }

    static CargoContact? ClassifyCargoSurface(Transform item,Collider? collider,float distance)
    {
        if(collider==null || !collider.enabled || collider.isTrigger || !collider.gameObject.activeInHierarchy
            || collider.transform==item || collider.transform.IsChildOf(item) || IsPlayer(collider) || IsPlacementCollider(collider))return null;
        if(ship!.Owns(collider) || OwnsExternalMountCollider(collider))return new(collider,null,true,distance);
        var owner=DeckOwner(collider.transform);
        if(owner!=null){
            if(UnavailableSupport(owner,item.gameObject) || !R4CargoIdentity.TryDescribe(owner.Root,false,out _))return null;
            return new(collider,owner,true,distance);
        }
        var root=R4CargoIdentity.Root(collider.gameObject);
        return root!=null && CargoInPlayerUse(root)?null:new(collider,null,false,distance);
    }

    static Bounds CargoBounds(GameObject root)
    {
        Bounds bounds=default;
        bool bounded=false;
        foreach(var c in root.GetComponentsInChildren<Collider>()){
            if(c==null || !c.enabled || !c.gameObject.activeInHierarchy || c.isTrigger)continue;
            if(!bounded){bounds=c.bounds;bounded=true;}else bounds.Encapsulate(c.bounds);
        }
        if(!bounded){
            foreach(var r in root.GetComponentsInChildren<Renderer>()){
                if(r==null || !r.enabled || !r.gameObject.activeInHierarchy || r.TryCast<ParticleSystemRenderer>()!=null || r.bounds.size.sqrMagnitude<=0)continue;
                if(!bounded){bounds=r.bounds;bounded=true;}else bounds.Encapsulate(r.bounds);
            }
        }
        return bounded?bounds:new Bounds(root.transform.position,Vector3.zero);
    }

    static CargoContact? FloorContact(GameObject root,Bounds bounds,float gap)
    {
        var b=bounds.center;var e=bounds.extents;var item=root.transform;
        var bottom=new Vector3(b.x,bounds.min.y+.09f,b.z);
        var best=DeckContact(item,bottom,Vector3.down,.09f+gap);
        for(int i=0;i<4 && e.x+e.z>.06f;i++){
            var footprint=new Vector3((i%2==0?-1:1)*e.x*.78f,0,(i<2?-1:1)*e.z*.78f);
            var other=DeckContact(item,bottom+footprint,Vector3.down,.09f+gap);
            if(other.HasValue && (!best.HasValue || other.Value.Distance<best.Value.Distance))best=other;
        }
        return best;
    }

    static bool IsInsideEnclosedCabin(AirshipAsset owner,GameObject root,Bounds? knownBounds=null)
    {
        if(owner?.Root==null || root==null || !root.activeInHierarchy || CargoIsStored(root))return false;
        var hull=owner.Root.transform;
        if(R4CabinShape.ContainsCabinCargo(hull.InverseTransformPoint(root.transform.position)))return true;
        var b=knownBounds ?? CargoBounds(root);
        return b.size.sqrMagnitude>0 && R4CabinShape.ContainsCabinCargo(hull.InverseTransformPoint(b.center));
    }

    static float PlacementFloorGap(AirshipAsset owner,Bounds bounds,bool furniture,float normalGap)
    {
        // Some native furniture uses a body collider above the visible feet.
        // Allow that gap inside the cabin without enlarging loose gear probes.
        return furniture && R4CabinShape.ContainsCabinCargo(owner.Root.transform.InverseTransformPoint(bounds.center))
            ? Math.Max(normalGap,.22f) : normalGap;
    }

    static bool IsWallOnlyCargo(GameObject root)
    {
        if(root==null)return false;
        if(R14Furnishing.TryGetCustomWallMount(root,out _,out _,out _))return true;
        var deco=root.GetComponent<DecorationItem>();
        return deco!=null &&
            (deco.m_PlacementRules & Il2CppTLD.Placement.PlaceMeshRules.AllowWallPlacement)!=0 &&
            (deco.m_PlacementRules & Il2CppTLD.Placement.PlaceMeshRules.AllowFloorPlacement)==0;
    }

    internal static bool TryGetWallProbe(GameObject root,Bounds worldBounds,out Vector3 center,out Vector3 scaledExtents)
    {
        var t=root.transform;
        var s=t.lossyScale;
        if(R14Furnishing.TryGetCustomWallMount(root,out _,out _,out var customLocal)){
            center=t.TransformPoint(customLocal.center);
            var e=customLocal.extents;
            scaledExtents=new(Math.Abs(e.x*s.x),Math.Abs(e.y*s.y),Math.Abs(e.z*s.z));
            return true;
        }
        var toLocal=t.worldToLocalMatrix;
        bool hasLocal=false;
        Bounds local=default;
        void EncapsulateLocalBounds(Matrix4x4 m,Bounds mb)
        {
            var lo=mb.min;var hi=mb.max;
            for(int c=0;c<8;c++){
                var pt=m.MultiplyPoint3x4(new Vector3((c&1)==0?lo.x:hi.x,(c&2)==0?lo.y:hi.y,(c&4)==0?lo.z:hi.z));
                if(!hasLocal){local=new Bounds(pt,Vector3.zero);hasLocal=true;}
                else local.Encapsulate(pt);
            }
        }
        foreach(var mf in root.GetComponentsInChildren<MeshFilter>()){
            var mr=mf.GetComponent<MeshRenderer>();
            if(mf.sharedMesh==null || mr==null || !mr.enabled || mr.name.EndsWith("_Shadow",StringComparison.OrdinalIgnoreCase))continue;
            EncapsulateLocalBounds(toLocal*mf.transform.localToWorldMatrix,mf.sharedMesh.bounds);
        }
        foreach(var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>()){
            if(smr==null || !smr.enabled || smr.sharedMesh==null || smr.name.EndsWith("_Shadow",StringComparison.OrdinalIgnoreCase))continue;
            var lb=smr.localBounds;
            if(lb.size.sqrMagnitude<=1e-8f)continue;
            var bt=smr.rootBone!=null ? smr.rootBone : smr.transform;
            EncapsulateLocalBounds(toLocal*bt.localToWorldMatrix,lb);
        }
        if(!hasLocal){
            foreach(var col in root.GetComponentsInChildren<Collider>()){
                if(col==null || !col.enabled || !col.gameObject.activeInHierarchy || col.isTrigger)continue;
                if(col.TryCast<BoxCollider>() is {} bc && bc!=null && bc.size.sqrMagnitude>1e-8f)
                    EncapsulateLocalBounds(toLocal*bc.transform.localToWorldMatrix,new Bounds(bc.center,bc.size));
                else if(col.TryCast<MeshCollider>() is {} mc && mc!=null && mc.sharedMesh!=null)
                    EncapsulateLocalBounds(toLocal*mc.transform.localToWorldMatrix,mc.sharedMesh.bounds);
            }
        }
        if(hasLocal){
            center=t.TransformPoint(local.center);
            var e=local.extents;
            scaledExtents=new(Math.Abs(e.x*s.x),Math.Abs(e.y*s.y),Math.Abs(e.z*s.z));
            return true;
        }
        center=worldBounds.center;
        scaledExtents=Vector3.zero;
        return false;
    }

    static CargoContact? WallContact(GameObject root,Bounds bounds)
    {
        var item=root.transform;
        bool hasLocal=TryGetWallProbe(root,bounds,out var b,out var localExtents);
        var e=bounds.extents;
        CargoContact? best=null;
        float bestGap=float.PositiveInfinity;
        var probes=new[]{(item.forward,localExtents.z),(item.right,localExtents.x),(item.up,localExtents.y)};
        foreach(var (axis,localHalf) in probes){
            if(Math.Abs(axis.y)>.85f)continue;
            float reach=hasLocal ? localHalf : Math.Abs(axis.x)*e.x+Math.Abs(axis.y)*e.y+Math.Abs(axis.z)*e.z;
            for(int s=-1;s<=1;s+=2){
                var face=DeckContact(item,b,axis*s,reach+.26f);
                if(face is not {Aboard:true} c)continue;
                float gap=c.Distance-reach;
                bool hull=c.Parent==null;
                bool bestHull=best is {Parent:null};
                if(!best.HasValue || (hull && !bestHull) || (hull==bestHull && gap<bestGap)){
                    best=c;bestGap=gap;
                }
            }
        }
        return best;
    }

    static bool IsExternalWorldFloor(CargoContact? contact)
        => contact is {Aboard:false} ext && R4CargoIdentity.Root(ext.Surface.gameObject)==null;

    static bool CanWallMountCargo(GameObject root)
    {
        if(R14Furnishing.TryGetCustomWallMount(root,out _,out _,out _))return true;
        var decor=root.GetComponent<DecorationItem>();
        return decor!=null && (decor.m_PlacementRules & Il2CppTLD.Placement.PlaceMeshRules.AllowWallPlacement)!=0;
    }

    static CargoContact? SupportedCargo(GameObject root,bool allowWall,float floorGap=.11f,bool allowCabinFallback=false,bool preferWall=false,bool? isFurnitureOverride=null)
    {
        bool isFurniture=isFurnitureOverride ?? allowWall;
        allowWall&=CanWallMountCargo(root);
        var item=root.transform;var t=ship!.Root.transform;
        var envelope=R4CabinShape.Envelope;envelope.Expand(new Vector3(9,4,5));
        if(!envelope.Contains(t.InverseTransformPoint(item.position)))return null;
        var bounds=CargoBounds(root);var b=bounds.center;
        bool inCabin=R4CabinShape.ContainsCabinCargo(t.InverseTransformPoint(b))
            || R4CabinShape.ContainsCabinCargo(t.InverseTransformPoint(item.position));
        if(allowWall && (preferWall || IsWallOnlyCargo(root))){
            // Decorations can mount on walls. Use their local thin axis and never
            // bind wall-only items onto a floor cabinet directly beneath them.
            if(inCabin && WallContact(root,bounds) is {Aboard:true} wallOnlyHit)return wallOnlyHit;
            if(allowCabinFallback && ship!.HullSupport!=null && IsInsideEnclosedCabin(ship!,root,bounds))
                return new(ship!.HullSupport,null,true,0);
            return null;
        }
        var floor=FloorContact(root,bounds,PlacementFloorGap(ship!,bounds,isFurniture,floorGap));
        if(floor is {Aboard:true})return floor;
        if(allowWall && inCabin){
            var wall=WallContact(root,bounds);
            if(wall is {Aboard:true})return wall;
        }
        if(!IsExternalWorldFloor(floor) && allowCabinFallback && ship!.HullSupport!=null && IsInsideEnclosedCabin(ship!,root,bounds))
            return new(ship!.HullSupport,null,true,0);
        return null;
    }

    static R4CargoPose CargoPose(GameObject root,R4CargoKey key)
    {
        var t=ship!.Root.transform;var item=root.transform;
        return new(){Key=key,Position=A(t.InverseTransformPoint(item.position)),
            Rotation=CargoArray(Quaternion.Inverse(t.rotation)*item.rotation),
            LastWorld=A(item.position),LastRotation=CargoArray(item.rotation)};
    }

    static bool BindSupported(GameObject root,bool forceSettle=false,bool allowDetachExternalInterior=false)
    {
        if(CargoInPlayerUse(root) || IsExternallyManagedCargo(root) || (!allowDetachExternalInterior && R4CargoIdentity.IsUnderExternalMasterInterior(root.transform)) ||
           !R4CargoIdentity.TryDescribe(root,false,out var info))return false;
        var rb=root.GetComponent<Rigidbody>();
        if(!forceSettle && rb!=null && !rb.isKinematic && !rb.IsSleeping() &&
            (rb.linearVelocity.sqrMagnitude>.035f*.035f || rb.angularVelocity.sqrMagnitude>.12f*.12f))return false;
        float floorGap=rb!=null && !rb.isKinematic && !IsInsideEnclosedCabin(ship!,root) ? .015f : .11f;
        var contact=SupportedCargo(root,info.Kind is "decoration" or "placeable",floorGap,allowCabinFallback:true);
        return contact.HasValue && RegisterCargo(root,contact.Value,allowDetachExternalInterior);
    }

    static void DetachExternalCargoHierarchy(GameObject root)
    {
        if(ship?.Root==null || root==null)return;
        var parent=root.transform.parent;
        if(parent!=null && DeckOwner(parent)==null && !parent.IsChildOf(ship.Root.transform) &&
           (parent.name!="DesignPlaceables" || R4CargoIdentity.IsUnderExternalMasterInterior(parent)))
            root.transform.SetParent(null,true);
        if(!string.IsNullOrEmpty(root.scene.name) && !string.IsNullOrEmpty(ship.Root.scene.name) &&
           root.scene.name!=ship.Root.scene.name && root.transform.parent==null)
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root,ship.Root.scene);
    }

    static bool RegisterCargo(GameObject root,CargoContact contact,bool allowDetachExternalInterior=false)
    {
        if(IsGearInDeckSlot(root))return false;
        if(!allowDetachExternalInterior && R4CargoIdentity.IsUnderExternalMasterInterior(root.transform))return false;
        if(!R4CargoIdentity.TryDescribe(root,false,out _))return false;
        var prevParent=root.transform.parent;
        var prevScene=root.scene;
        DetachExternalCargoHierarchy(root);
        R4CargoKey key=null!;
        bool described=false;
        try{
            described=R4CargoIdentity.TryDescribe(root,true,out key);
        }finally{
            if(!described){
                if(prevParent!=null && root.transform.parent!=prevParent)root.transform.SetParent(prevParent,true);
                if(!string.IsNullOrEmpty(prevScene.name) && root.scene.name!=prevScene.name && root.transform.parent==null)
                    UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root,prevScene);
            }
        }
        if(!described)return false;
        RecoverAuthoredPath(key);
        ForgetSavedCargo(root);
        AssignSupport(AttachCargo(root,CargoPose(root,key)),contact);
        return true;
    }

    static DeckItem AttachCargo(GameObject root,R4CargoPose pose)
    {
        // A freshly restored Placeable (or detached SI clone) can live under an
        // external parent or persistent placement category. Move its scene lifetime
        // with the hull so ordinary transitions unload the cabinet and its contents.
        DetachExternalCargoHierarchy(root);
        int id=root.GetInstanceID();
        if(deckItems.Remove(id,out var old))old.ReleasePhysicsOnly();
        var item=new DeckItem(root,pose);
        deckItems[id]=item;
        if(localShoreDecorations.Remove(CargoToken(pose.Key)))RememberCargoClaim(pose.Key);
        item.Freeze();
        if(ship!=null)AdaptAboardEmitters(root,IsInsideEnclosedCabin(ship,root));
        pendingShadowPurge=true;
        if(!deferShadowPurge)FlushShadowPurge();
        return item;
    }

    static bool deferShadowPurge,pendingShadowPurge;
    static void FlushShadowPurge()
    {
        if(!pendingShadowPurge)return;
        pendingShadowPurge=false;
        NotifyCargoRestoredForShadows();
    }

    static void AssignSupport(DeckItem item,CargoContact contact)
    {
        item.Surface=contact.Surface;
        item.SupportRoot=contact.Parent?.Root;
        item.SupportId=item.SupportRoot!=null?item.SupportRoot.GetInstanceID():0;
        item.Pose.SupportKey=contact.Parent?.Pose.Key;
        item.Pose.SupportPosition=contact.Parent?.Pose.Position;
        bool mountedWall=false;
        CheckMountedCabinWall(contact.Surface,ref mountedWall);
        item.Pose.WallMounted=mountedWall;
        if(ship!=null && item.Root!=null)AdaptAboardEmitters(item.Root,IsInsideEnclosedCabin(ship,item.Root));
    }

    static void ForgetSavedCargo(GameObject root)
    {
        if(missingCargo.Count==0 || !R4CargoIdentity.TryReadKeyForRemoval(root,out var key))return;
        var t=root.transform;
        missingCargo.RemoveAll(s=>R4CargoIdentity.Matches(s.Key,key,V(s.LastWorld),CargoRotation(s.LastRotation),t.position,t.rotation)
            || key.Id.Length>0 && s.Key.Kind==key.Kind && s.Key.Id==key.Id);
    }

    static void CargoPlaced(GameObject candidate,bool allowDetachExternalInterior=false)
    {
        if(hydratingCargo || ship==null || scene!=GameManager.m_ActiveScene)return;
        var root=R4CargoIdentity.Root(candidate);
        if(root==null)return;
        if(faulted){
            if(deckItems.TryGetValue(root.GetInstanceID(),out var frozen)){
                if(SupportedCargo(root,frozen.Pose.Key.Kind is "decoration" or "placeable") is {Aboard:true})
                    {frozen.Held=false;frozen.RememberPose();frozen.Freeze();}
                else CargoLifted(root);
            }
            return;
        }
        bool handedOffToSlot=false;
        TryHandOffDeckSlotPlacement(root,ref handedOffToSlot);
        if(handedOffToSlot)return;
        int id=ResetCargoForPlacement(root);
        if(BindSupported(root,forceSettle:false,allowDetachExternalInterior:allowDetachExternalInterior))return;
        ReleaseConfirmedShoreClaim(root);
        if(NearCargoDeck(root)){
            settlingCargo[id]=(root,Time.unscaledTime+4);
            bool inCabin=IsInsideEnclosedCabin(ship,root);
            if(inCabin || FloorContact(root,CargoBounds(root),2.5f) is {Aboard:true})
                AdaptAboardEmitters(root,inCabin);
            else
                ReleaseAboardEmitters(root);
        }else{
            ReleaseAboardEmitters(root);
        }
    }

    static bool NearCargoDeck(GameObject root)
    {
        if(root==null || !root.activeInHierarchy || ship==null)return false;
        var bounds=R4CabinShape.Envelope;bounds.Expand(new Vector3(10,9,8));
        return bounds.Contains(ship.Root.transform.InverseTransformPoint(root.transform.position));
    }

    static int ResetCargoForPlacement(GameObject root)
    {
        int id=root.GetInstanceID();
        looseProps.Remove(id);
        ForgetSavedCargo(root);
        if(deckItems.Remove(id,out var old)){ReleaseCargoClaim(old.Pose.Key);old.ReleasePhysicsOnly();changedSupports.Add(id);NotifyExternalSupportChanged();}
        settlingCargo.Remove(id);
        return id;
    }
    static void CargoLifted(GameObject candidate)
    {
        if(hydratingCargo)return;
        var root=R4CargoIdentity.Root(candidate);
        if(root==null)return;
        ReleaseOwnedSlotGearToDeck(root);
        ReleaseWarmingByRoot(root);
        int id=root.GetInstanceID();settlingCargo.Remove(id);looseProps.Remove(id);
        if(deckItems.Remove(id,out var item)){
            ReleaseCargoClaim(item.Pose.Key);
            // Inventory, containers and the player's hand now own this body's state.
            if(root.activeInHierarchy && !CargoInPlayerUse(root) && R4CargoIdentity.TryDescribe(root,false,out _))item.Release();
            changedSupports.Add(id);
            NotifyExternalSupportChanged();
        }
        ReleaseAboardEmitters(root);
        ForgetSavedCargo(root);
    }
    static void CargoPlacementStarted(GameObject candidate)
    {
        var root=R4CargoIdentity.Root(candidate);
        if(root==null)return;
        int id=root.GetInstanceID();settlingCargo.Remove(id);looseProps.Remove(id);
        // Vanilla has already disabled physics for the placement/inspection.
        // Remember which body we froze without overwriting that native decision.
        if(deckItems.TryGetValue(id,out var item))item.Held=true;
    }
    static void CargoPlacementCancelled(GameObject candidate)
    {
        var root=R4CargoIdentity.Root(candidate);
        if(ship==null || root==null || !deckItems.TryGetValue(root.GetInstanceID(),out var item) || !item.Held)return;
        item.Held=false;item.Freeze();PositionCargo(item);
        if(item.SupportId!=0)checkStandingItems.Add(root.GetInstanceID());
        Physics.SyncTransforms();
    }

    static void CargoBreakdownFinished(GameObject root)
    {
        if(ship==null || faulted || scene!=GameManager.m_ActiveScene || root==null)return;
        int id=root.GetInstanceID();
        if(!deckItems.ContainsKey(id))return;
        if(!root.activeInHierarchy || !R4CargoIdentity.TryDescribe(root,false,out _))CargoLifted(root);
        else changedSupports.Add(id);
        UpdateChangedSupports();
    }

    static void PositionCargo(DeckItem item)
    {
        var shipTransform=ship!.Root.transform;
        var p=shipTransform.TransformPoint(item.LocalPosition);var q=shipTransform.rotation*item.LocalRotation;
        item.Root.transform.SetPositionAndRotation(p,q);
        CarrySlotContents(item);
        item.LastPosition=p;item.LastOrientation=q;
    }
    static void CarryDeckItems()
    {
        PruneNestedDeckItems();
        foreach(var item in deckItems.Values){
            if(item.Root==null || item.Held || !item.Root.activeInHierarchy)continue;
            if(!DeckOwns(item.Root.transform.parent))PositionCargo(item);
        }
        foreach(var item in deckItems.Values){
            if(item.Root==null || item.Held || !item.Root.activeInHierarchy)continue;
            // A registered stove can itself be a Transform child of another piece of furniture.
            if(DeckOwns(item.Root.transform.parent))CarrySlotContents(item);
            item.LastPosition=item.Root.transform.position;item.LastOrientation=item.Root.transform.rotation;
        }
        CarryWarmingDummyPots();
        CarryPendingPlacement();
        CarryExternalMounts();
    }

    internal static void FreezeCargoRigidbody(GameObject? root,Rigidbody? rb)
    {
        if(rb!=null){
            if(!rb.isKinematic)Utils.SetIsKinematic(rb,true);
            if(rb.collisionDetectionMode!=CollisionDetectionMode.Discrete)rb.collisionDetectionMode=CollisionDetectionMode.Discrete;
            if(rb.interpolation!=RigidbodyInterpolation.None)rb.interpolation=RigidbodyInterpolation.None;
        }
        if(root!=null && root.GetComponent<StoneItem>() is {} stone && stone!=null && stone.IsThrown())
            stone.SetThrown(false);
    }

    static void HandOffNestedStanding(DeckItem item)
    {
        if(item.Root!=null)FreezeCargoRigidbody(item.Root,item.Root.GetComponent<Rigidbody>());
        item.Frozen=null;
        if(item.Root!=null)ForgetStanding(item.Root.GetInstanceID(),item);
    }

    static R4CargoPose[] SnapshotCargo()=>CaptureCargoManifest(false);
    static R4CargoPose[] SnapshotFaultCargo()=>CaptureCargoManifest(true);
    static R4CargoPose[] CaptureCargoManifest(bool frozen)
    {
        CleanupWarmingDummyPots();
        if(!frozen && ship!=null && scene==GameManager.m_ActiveScene)UpdateChangedSupports(preserveUnloaded:true);
        var result=new List<R4CargoPose>(missingCargo);
        var nestedRoots=deckItems.Values.Where(i=>i.Root!=null).SelectMany(i=>NestedCargoGear(i.Root))
            .Select(g=>g.gameObject.GetInstanceID()).ToHashSet();
        foreach(var item in deckItems.Values.ToArray()){
            if(item.Root!=null && (nestedRoots.Contains(item.Root.GetInstanceID()) || IsLiveDummyPotObject(item.Root) || IsDummyPotCargoKey(item.Pose.Key))){
                // A previously loose pot or ingredient can enter a native slot
                // after placement. The parent now positions and serializes it.
                HandOffNestedStanding(item);continue;
            }
            bool inUse=item.Held || (item.Root!=null && CargoInPlayerUse(item.Root));
            if(frozen && (item.Root==null || inUse || CargoIsStored(item.Root))){
                if(item.Root!=null)CargoLifted(item.Root);
                else ReleaseCargoClaim(item.Pose.Key);
                continue;
            }
            if(!frozen && inUse && (item.Pose.Payload==null || item.Pose.PreferNative)){
                // Held/in-use cargo without an authoritative ship payload remains unmasked
                // in the native scene save; omit it here to avoid conflicting duplicates.
                ReleaseCargoClaim(item.Pose.Key);
                continue;
            }
            // Leave the last known pose intact if the native scene has already unloaded.
            bool live=item.Root!=null && item.Root.activeInHierarchy && !inUse;
            if(live && scene==GameManager.m_ActiveScene){
                item.CurrentPayload=false;
                try{
                    item.Pose.Payload=R4CargoPayload.Capture(item.Root!,item.Pose.Key);
                    if(item.Pose.Payload.ScPlus is {} sc && (sc.State&32)==0){
                        item.Pose.Key.ScName=sc.Name;
                        item.Pose.Key.ScNativeScene=sc.NativeScene;
                        item.Pose.Key.ScOrigin=sc.OriginalPosition;
                    }else if(item.Pose.Payload.ScPlus!=null){
                        // SCPlus Surplus is a legitimately duplicated item. It
                        // has no claim on the original scenery at this address.
                        var k=item.Pose.Key;k.ScName=k.ScNativeScene=k.BakedPath=k.BakedRegion=k.AssetScene=null;k.ScOrigin=null;
                        authoredKeys.Remove(CargoToken(k));
                    }
                    item.CurrentPayload=true;
                    item.Pose.PreferNative=false;
                    RememberCargoClaim(item.Pose.Key);
                }catch(Exception ex){
                    // Keep the last valid payload for objects vanilla cannot natively save
                    // (e.g. non-baked decorations without Placeable/GearItem). Otherwise
                    // leave this live object in the native save because its snapshot may be stale.
                    bool unsaveableNative=item.Pose.Payload!=null && item.Pose.Key.Kind=="decoration" &&
                        string.IsNullOrEmpty(item.Pose.Key.BakedPath) &&
                        item.Root!.GetComponent<Il2CppTLD.Placement.Placeable>()==null &&
                        item.Root!.GetComponent<GearItem>()==null &&
                        item.Root!.GetComponent<Il2CppTLD.Gameplay.DropppedDecorationStorageCustomSpawnedItem>()==null;
                    item.Pose.PreferNative=!unsaveableNative;
                    ReportCargoProblem(item.Pose.Key,ex);
                }
            }
            item.Pose.LastWorld=A(live?item.Root!.transform.position:item.LastPosition);
            item.Pose.LastRotation=CargoArray(live?item.Root!.transform.rotation:item.LastOrientation);
            result.Add(item.Pose);
        }
        var sockets=new HashSet<string>();
        void CollectNested(R4CargoPayload payload){
            foreach(var part in payload.Parts){
                if(part.Attached is {} attached){sockets.Add(CargoToken(attached.Key));CollectNested(attached.Item);}
                if(part.Decorations!=null)foreach(var decor in part.Decorations){
                    if(!string.IsNullOrEmpty(decor.Key.Id))sockets.Add(CargoToken(decor.Key));
                    CollectNested(decor.Item);
                }
            }
        }
        foreach(var row in result)if(row.Payload!=null && !row.PreferNative)CollectNested(row.Payload);
        AppendWarmingDummyManifest(result,frozen);
        return result.Where(i=>!sockets.Contains(CargoToken(i.Key))).ToArray();
    }

    internal static bool AreStackedPlaceableClones(R4CargoPose? a,R4CargoPose? b)
    {
        if(a==null || b==null || ReferenceEquals(a,b) || !a.Valid || !b.Valid)return false;
        if(a.Key.InteriorId!=0 || b.Key.InteriorId!=0 || a.Key.Kind!="placeable" || b.Key.Kind!="placeable")return false;
        if(string.IsNullOrEmpty(a.Key.Name) || a.Key.Name!=b.Key.Name)return false;
        if(a.Payload==null || b.Payload==null || a.PreferNative || b.PreferNative || a.NativeRegion!=null || b.NativeRegion!=null)return false;
        if((a.Payload.ScPlus==null)!=(b.Payload.ScPlus==null))return false;
        if(a.Payload.ScPlus!=null && a.Payload.ScPlus.Name!=b.Payload.ScPlus!.Name)return false;
        string addrA=R4CargoPayload.EffectivePlaceableAddress(a.Payload),addrB=R4CargoPayload.EffectivePlaceableAddress(b.Payload);
        if(!string.Equals(addrA,addrB,StringComparison.Ordinal))return false;
        if((V(a.Position)-V(b.Position)).sqrMagnitude>.005f*.005f)return false;
        if(Quaternion.Angle(CargoRotation(a.Rotation),CargoRotation(b.Rotation))>.5f)return false;
        return a.Payload.Scale is {Length:3} && b.Payload.Scale is {Length:3} &&
            (V(a.Payload.Scale)-V(b.Payload.Scale)).sqrMagnitude<=.005f*.005f;
    }

    internal static List<R4CargoPose> DeduplicateStackedPlaceableRows(IList<R4CargoPose> source,
        Func<R4CargoPayload?,bool> hasContents,Func<R4CargoPayload?,bool> hasPhoto,out List<R4CargoPose> dropped)
    {
        dropped=new();
        var rows=source.Where(x=>x!=null && x.Valid).ToList();
        int RowPriority(R4CargoPose r)=>r.Payload==null?0:1+(hasContents(r.Payload)?4:0)+(hasPhoto(r.Payload)?2:0);
        var seenIds=new Dictionary<string,int>(StringComparer.Ordinal);
        for(int i=0;i<rows.Count;i++){
            var r=rows[i];
            var id=r.Key.Id;
            if(string.IsNullOrEmpty(id) || r.Key.InteriorId!=0 || r.Key.Kind!="placeable" || r.PreferNative || r.NativeRegion!=null)continue;
            string token=r.Key.Kind+"/"+id;
            if(seenIds.TryGetValue(token,out int prevIdx)){
                if(RowPriority(rows[i])>RowPriority(rows[prevIdx])){
                    dropped.Add(rows[prevIdx]);
                    rows[prevIdx]=rows[i];
                }else{
                    dropped.Add(rows[i]);
                }
                rows.RemoveAt(i--);
            }else{
                seenIds[token]=i;
            }
        }
        var visited=new bool[rows.Count];
        var keep=Enumerable.Repeat(true,rows.Count).ToArray();
        var remap=new Dictionary<string,(R4CargoKey Key,float[] Position)>(StringComparer.Ordinal);
        for(int i=0;i<rows.Count;i++){
            if(visited[i])continue;
            var seed=rows[i];
            if(seed.Key.InteriorId!=0 || seed.Key.Kind!="placeable" || seed.Payload==null || seed.PreferNative || seed.NativeRegion!=null)continue;
            var cluster=new List<int>{i};
            visited[i]=true;
            for(int j=i+1;j<rows.Count;j++){
                if(!visited[j] && AreStackedPlaceableClones(seed,rows[j])){
                    visited[j]=true;
                    cluster.Add(j);
                }
            }
            if(cluster.Count<2)continue;
            int firstKeep=-1;
            foreach(int idx in cluster){
                bool full=hasContents(rows[idx].Payload);
                keep[idx]=full;
                if(full && firstKeep<0)firstKeep=idx;
            }
            if(firstKeep<0){
                foreach(int idx in cluster){
                    bool photo=hasPhoto(rows[idx].Payload);
                    keep[idx]=photo;
                    if(photo && firstKeep<0)firstKeep=idx;
                }
                if(firstKeep<0){
                    firstKeep=cluster[0];
                    keep[firstKeep]=true;
                }
            }
            var keeper=rows[firstKeep];
            foreach(int idx in cluster){
                if(keep[idx])continue;
                dropped.Add(rows[idx]);
                if(!string.IsNullOrEmpty(rows[idx].Key.Id))
                    remap[rows[idx].Key.Id]=(keeper.Key,keeper.Position);
            }
        }
        var kept=new List<R4CargoPose>(rows.Count);
        for(int i=0;i<rows.Count;i++)if(keep[i])kept.Add(rows[i]);
        if(remap.Count>0){
            foreach(var row in kept){
                if(row.SupportKey is {Kind:"placeable"} sup && !string.IsNullOrEmpty(sup.Id) && remap.TryGetValue(sup.Id,out var target)){
                    row.SupportKey=target.Key.Copy();
                    row.SupportPosition=target.Position.ToArray();
                }
            }
        }
        return kept;
    }

    static void RetireLeakedPlaceableClone(GameObject root)
    {
        if(root.GetComponent<Il2CppTLD.Placement.Placeable>() is {} p && p!=null){
            Il2CppTLD.Placement.PlaceableManager.Remove(p);
            p.m_Invalidated=true;
        }
        root.SetActive(false);
        UnityEngine.Object.Destroy(root);
    }

    static void DeduplicateStackedPlaceableCargo(SavedShip state)
    {
        if(state.Cargo==null || state.Cargo.Length<2)return;
        var kept=DeduplicateStackedPlaceableRows(state.Cargo,R4CargoPayload.HasStoredCargoContents,R4CargoPayload.HasCustomPhoto,out var dropped);
        if(dropped.Count==0)return;
        state.Cargo=kept.ToArray();
        var keptTokens=new HashSet<string>(kept.Select(k=>CargoToken(k.Key)),StringComparer.Ordinal);
        foreach(var row in dropped){
            if(keptTokens.Contains(CargoToken(row.Key)))continue;
            ReleaseCargoClaim(row.Key);
            if(row.Key.Kind=="placeable" && !string.IsNullOrEmpty(row.Key.Id) &&
               R4CargoIdentity.RegisteredFurniture(row.Key.Id) is {} regP && regP!=null &&
               regP.gameObject is {} liveGhost && liveGhost!=null &&
               !deckItems.ContainsKey(liveGhost.GetInstanceID()) && !CargoIsStored(liveGhost) &&
               !CargoInPlayerUse(liveGhost) && !R4CargoPayload.LiveObjectHasStoredContents(liveGhost))
                RetireLeakedPlaceableClone(liveGhost);
        }
        MelonLoader.MelonLogger.Msg($"[TTAirship] 已自动清理 {dropped.Count} 件原地重叠的空复制家具。");
    }

    internal const int RetiredKettleInteriorId=4;
    static readonly Vector3 retiredKettleFactoryPos=new(3.4700000f,1.2575954f,3.8400002f);
    static readonly Quaternion retiredKettleFactoryRot=Quaternion.Euler(0f,-162f,0f);

    internal static bool IsUntouchedFactoryKettle(R4CargoPose? row)
    {
        if(row==null || !row.Valid || row.Key.InteriorId!=RetiredKettleInteriorId || !row.OriginalMount)return false;
        if((V(row.Position)-retiredKettleFactoryPos).sqrMagnitude>.035f*.035f)return false;
        if(Quaternion.Angle(CargoRotation(row.Rotation),retiredKettleFactoryRot)>3f)return false;
        if(row.Payload?.Parts!=null){
            foreach(var part in row.Payload.Parts){
                if(part.Attached!=null || part.Decorations is {Count:>0} || part.Kind is "container" or "cure" or "fire")
                    return false;
            }
        }
        return true;
    }

    static void RetireUntouchedFactoryKettleCargo(SavedShip state)
    {
        if(state.Cargo==null || state.Cargo.Length==0)return;
        var kept=new List<R4CargoPose>(state.Cargo.Length);
        int retired=0;
        foreach(var row in state.Cargo){
            bool canRetireInActiveScene=string.IsNullOrEmpty(row.NativeRegion) || row.NativeRegion==scene;
            if(!canRetireInActiveScene || !IsUntouchedFactoryKettle(row)){
                kept.Add(row);
                continue;
            }
            retired++;
            ReleaseCargoClaim(row.Key);
            if(!string.IsNullOrEmpty(row.Key.Id)){
                retiredFactoryKettleIds.Add(row.Key.Id);
                var reg=R4CargoIdentity.RegisteredFurniture(row.Key.Id);
                var live=R4CargoIdentity.TryFindSaved(row.Key) ?? (reg!=null?reg.gameObject:null);
                if(live!=null && !deckItems.ContainsKey(live.GetInstanceID()) && !CargoIsStored(live) && !CargoInPlayerUse(live))
                    RetireLeakedPlaceableClone(live);
            }
        }
        if(retired==0)return;
        state.Cargo=kept.ToArray();
        MelonLoader.MelonLogger.Msg("[TTAirship] 已自动移除炉灶默认装饰水壶，腾出炉眼位置。");
    }

    internal static string SynthesizeCatalogPlaceableBody(R4CargoKey key,R4CargoPayload payload,float[]? worldPos=null,float[]? worldRot=null)
    {
        var pos=worldPos is {Length:3}?V(worldPos):Vector3.zero;
        var rot=worldRot is {Length:4}?CargoRotation(worldRot):Quaternion.identity;
        var scale=payload.Scale is {Length:3}?V(payload.Scale):Vector3.one;
        var data=new Il2CppTLD.Placement.PlaceableSaveData{
            m_Name=key.Name,
            m_Addressable=new(payload.Address),
            m_Position=pos,
            m_Rotation=rot,
            m_Scale=scale,
            m_ActiveSelf=payload.Active
        };
        return Utils.SerializeObject(data);
    }

    internal static void UpgradeLegacyCatalogPlaceables(SavedShip? state,HashSet<string>? upgradedIds=null)
    {
        if(state?.Cargo==null || state.Cargo.Length==0)return;
        void UpgradeEntry(R4CargoKey key,R4CargoPayload? payload,float[]? worldPos,float[]? worldRot,bool topLevel,R4CargoPose? pose){
            if(R14Furnishing.UsesCatalogPlaceable(key.InteriorId)){
                key.ScName=key.ScNativeScene=null;
                key.ScOrigin=null;
                if(payload!=null)payload.ScPlus=null;
                if(string.IsNullOrEmpty(key.Name))
                    key.Name=key.InteriorId==1?"INTERACTIVE_StoveMetalA":"CONTAINER_KitchenCabinetBSink";
                if(key.Kind=="decoration"){
                    if(string.IsNullOrEmpty(key.Id))key.Id=Guid.NewGuid().ToString("D");
                    (upgradedIds??=new(StringComparer.Ordinal)).Add(key.Id);
                    key.Kind="placeable";
                }
                if(payload!=null){
                    payload.Address=R14Catalog.Address(key.InteriorId);
                    if(string.IsNullOrEmpty(payload.Body))
                        payload.Body=SynthesizeCatalogPlaceableBody(key,payload,worldPos,worldRot);
                    else{
                        try{
                            var bodyData=Utils.DeserializeObject<Il2CppTLD.Placement.PlaceableSaveData>(payload.Body);
                            if(bodyData!=null){
                                bodyData.m_Addressable=new(payload.Address);
                                if(!string.IsNullOrEmpty(key.Name))bodyData.m_Name=key.Name;
                                payload.Body=Utils.SerializeObject(bodyData);
                            }
                        }catch{}
                    }
                    if(topLevel && pose!=null && pose.PreferNative){
                        pose.PreferNative=false;
                        pose.NativeRegion=null;
                    }
                }
            }
            if(payload?.Parts==null)return;
            foreach(var part in payload.Parts){
                if(part.Attached is {} att)
                    UpgradeEntry(att.Key,att.Item,worldPos,worldRot,false,null);
                if(part.Decorations!=null)foreach(var dec in part.Decorations)
                    UpgradeEntry(dec.Key,dec.Item,worldPos,worldRot,false,null);
            }
        }
        foreach(var row in state.Cargo){
            if(row?.Valid!=true)continue;
            UpgradeEntry(row.Key,row.Payload,row.LastWorld,row.LastRotation,true,row);
        }
        foreach(var row in state.Cargo){
            if(row?.Valid!=true || row.SupportKey is not {Kind:"decoration"} sk)continue;
            if(R14Furnishing.UsesCatalogPlaceable(sk.InteriorId) ||
               (upgradedIds!=null && !string.IsNullOrEmpty(sk.Id) && upgradedIds.Contains(sk.Id)))
                sk.Kind="placeable";
        }
        if(upgradedIds is {Count:>0})UpgradeLegacyCatalogLedger(upgradedIds);
    }

    internal static void EvictStrayScGhostForRestore(R4CargoKey key)
    {
        bool evicted=false;
        EvictStrayScGhost(key.Id,ref evicted);
    }

    internal static void SuspendObjectGuidForReplace(ObjectGuid comp,string id)
        => SuspendReplacedObjectGuid(comp,id);

    internal static void CleanupReplacedObject(GameObject old)
        => FinalizeReplacedFurniture(old);

    internal static bool IsDummyPotCargoKey(R4CargoKey? key)
        => key!=null && key.Kind=="gear" && !string.IsNullOrEmpty(key.Name) &&
           key.Name.StartsWith("GEAR_CookingPotDummy",StringComparison.OrdinalIgnoreCase);

    internal static bool IsLiveDummyPotObject(GameObject? root)
        => root!=null && root.GetComponent<CookingPotItem>() is {} pot && pot!=null && pot.IsDummyPot();

    internal static bool IsForeignDeckParent(Transform? parent,Transform? allowedOwner)
    {
        if(parent==null)return false;
        if(allowedOwner!=null && (parent==allowedOwner || parent.IsChildOf(allowedOwner)))return false;
        return DeckOwns(parent);
    }

    internal static void DropDummyDeckTracking(GameObject? dummyRoot)
    {
        if(dummyRoot==null)return;
        ReleaseWarmingByRoot(dummyRoot);
        DropDummySlotTracking(dummyRoot);
        int id=dummyRoot.GetInstanceID();
        settlingCargo.Remove(id);
        looseProps.Remove(id);
        checkStandingItems.Remove(id);
        ForgetSavedCargo(dummyRoot);
        if(deckItems.Remove(id,out var old)){
            old.Frozen=null;
            ReleaseCargoClaim(old.Pose.Key);
            changedSupports.Add(id);
        }
    }

    static void CollectClaimedPayloadIds(R4CargoPayload? payload,HashSet<string> claimedIds)
    {
        if(payload?.Parts==null)return;
        foreach(var part in payload.Parts){
            if(part.Attached is {} att){
                if(!string.IsNullOrEmpty(att.Key?.Id))claimedIds.Add(att.Key.Id);
                CollectClaimedPayloadIds(att.Item,claimedIds);
            }
            if(part.Decorations!=null){
                foreach(var dec in part.Decorations){
                    if(!string.IsNullOrEmpty(dec.Key?.Id))claimedIds.Add(dec.Key.Id);
                    CollectClaimedPayloadIds(dec.Item,claimedIds);
                }
            }
        }
    }

    static void RetireLiveDummyPotGhost(string? id)
    {
        if(string.IsNullOrEmpty(id))return;
        var live=Il2CppTLD.PDID.PdidTable.GetGameObject(id);
        if(live==null)return;
        var pot=live.GetComponent<CookingPotItem>();
        if(pot==null || (!pot.IsDummyPot() && live.GetComponent<GearItem>()?.m_DisableSerialization!=true))return;
        var food=pot.m_GearItemBeingCooked;
        pot.m_GearItemBeingCooked=null;
        if(food!=null && food.gameObject!=null && food.transform.IsChildOf(live.transform))
            food.transform.SetParent(null,true);
        DropDummyDeckTracking(live);
        live.SetActive(false);
        if(live.GetComponent<GearItem>() is {} gi && gi!=null)GearManager.DestroyGearObject(gi);
        else UnityEngine.Object.Destroy(live);
    }

    internal static void NormalizeLegacyDummyPotCargo(SavedShip? state)
    {
        if(state?.Cargo==null || state.Cargo.Length==0)return;
        bool anyDummy=false;
        for(int i=0;i<state.Cargo.Length;i++){
            if(state.Cargo[i]!=null && IsDummyPotCargoKey(state.Cargo[i].Key)){anyDummy=true;break;}
        }
        if(!anyDummy)return;

        var claimedIds=new HashSet<string>(StringComparer.Ordinal);
        foreach(var row in state.Cargo){
            if(row==null || IsDummyPotCargoKey(row.Key))continue;
            if(!string.IsNullOrEmpty(row.Key?.Id))claimedIds.Add(row.Key.Id);
            CollectClaimedPayloadIds(row.Payload,claimedIds);
        }

        var cleaned=new List<R4CargoPose>(state.Cargo.Length);
        foreach(var row in state.Cargo){
            if(row==null)continue;
            if(!IsDummyPotCargoKey(row.Key)){
                cleaned.Add(row);
                continue;
            }
            RetireLiveDummyPotGhost(row.Key.Id);
            ReleaseCargoClaim(row.Key);
            var attached=row.Payload?.Parts?.FirstOrDefault(p=>p.Kind=="cooking" && p.Attached!=null)?.Attached;
            if(attached?.Key!=null && attached.Item!=null &&
               (string.IsNullOrEmpty(attached.Key.Id) || claimedIds.Add(attached.Key.Id))){
                attached.Item.Active=true;
                row.Key=attached.Key;
                row.Payload=attached.Item;
                cleaned.Add(row);
            }
        }
        state.Cargo=cleaned.ToArray();
    }

    static readonly Dictionary<int,(float FactoryTopDeltaY,float OwnHeightDeltaY)> previewSurfaceDeltas=new()
    {
        [9]=(.0150f,.1150f),
        [28]=(.0220f,.1220f),
        [99]=(.1187f,.1187f),
        [119]=(-.0050f,.0200f),
        [146]=(.0720f,.1220f),
        [147]=(.0720f,.1220f),
    };
    static readonly Dictionary<int,(int SupportId,Vector3 PreviewBottom)> previewSurfaceResting=new()
    {
        [10]=(9,new(4.1000f,2.5394f,3.1800f)),
        [11]=(9,new(4.0800f,2.5387f,2.3600f)),
        [17]=(9,new(4.1000f,2.5334f,2.7800f)),
        [18]=(9,new(4.1000f,2.5415f,2.7800f)),
        [29]=(28,new(-4.1050f,2.5420f,3.9100f)),
        [113]=(99,new(1.4700f,1.6693f,-12.4250f)),
        [114]=(99,new(1.4670f,1.7128f,-12.4250f)),
        [120]=(119,new(-.4600f,3.0954f,-12.4850f)),
        [121]=(119,new(-.4600f,3.1045f,-12.4850f)),
        [122]=(119,new(-.0200f,3.0838f,-12.4850f)),
        [123]=(119,new(-.0230f,3.1071f,-12.4850f)),
        [152]=(146,new(-4.1050f,2.5920f,9.7200f)),
        [153]=(147,new(4.1050f,2.5920f,10.8000f)),
    };

    internal static void UpgradeLegacyVanillaSupportOffsets(SavedShip? state)
    {
        if(state?.Cargo==null || state.Cargo.Length==0)return;
        var byKeyId=new Dictionary<string,R4CargoPose>(StringComparer.Ordinal);
        var upgradedSurfaces=new Dictionary<string,(int InteriorId,string NewName,float OldBottomY,bool Untouched)>(StringComparer.Ordinal);
        var untouchedSurfaceIds=new HashSet<int>();
        var previewSurfaces=new Dictionary<string,(int InteriorId,float FactoryTopDeltaY,float OwnHeightDeltaY,bool Untouched)>(StringComparer.Ordinal);
        var untouchedPreviewSurfaceIds=new HashSet<int>();
        foreach(var row in state.Cargo){
            if(row?.Valid!=true)continue;
            if(!string.IsNullOrEmpty(row.Key.Id) && !byKeyId.ContainsKey(row.Key.Id))
                byKeyId[row.Key.Id]=row;
            if(row.Payload==null || row.PreferNative || string.IsNullOrEmpty(row.Key.Id))continue;
            if(previewSurfaceDeltas.TryGetValue(row.Key.InteriorId,out var prevDelta) &&
               R14Furnishing.IsLegacyPreviewItem(row.Key,row.Payload)){
                bool prevUntouched=R14Furnishing.IsUntouchedLegacyPreviewItem(row);
                previewSurfaces[row.Key.Id]=(row.Key.InteriorId,prevDelta.FactoryTopDeltaY,prevDelta.OwnHeightDeltaY,prevUntouched);
                if(prevUntouched)untouchedPreviewSurfaceIds.Add(row.Key.InteriorId);
                continue;
            }
            if(!R14Furnishing.IsLegacyCustomCatalog(row.Key,row.Payload))continue;
            var layout=R14Interior.Get(row.Key.InteriorId);
            var newName=R14Furnishing.TryGetPrefabName(layout.Address);
            if(newName.Length==0)continue;
            if(!R14VanillaMigration.TryGet(row.Key.InteriorId,out var surfMig) || surfMig==null)continue;
            var surfPos=V(row.Position);
            var surfRot=CargoRotation(row.Rotation);
            var surfScale=row.Payload.Scale is {Length:3} ? V(row.Payload.Scale) : Vector3.one;
            float surfOldBottomY=(surfPos+surfRot*Vector3.Scale(surfScale,surfMig.OldFootOffset)).y;
            bool surfUntouched=R14Furnishing.IsUntouchedLegacyCustomCatalog(row,surfMig);
            upgradedSurfaces[row.Key.Id]=(row.Key.InteriorId,newName,surfOldBottomY,surfUntouched);
            if(surfUntouched)untouchedSurfaceIds.Add(row.Key.InteriorId);
        }
        if(upgradedSurfaces.Count==0 && previewSurfaces.Count==0)return;

        foreach(var row in state.Cargo){
            if(row?.Valid!=true || row.LegacySupportOffsetApplied)continue;
            if(R14VanillaMigration.TryGet(row.Key.InteriorId,out var selfMig) && selfMig!=null &&
               R14Furnishing.IsUntouchedLegacyCustomCatalog(row,selfMig))
                continue;
            if(R14Furnishing.IsUntouchedLegacyPreviewItem(row))
                continue;

            var curPos=V(row.Position);
            var curRot=CargoRotation(row.Rotation);
            var comparePos=curPos;
            var restOffset=Vector3.zero;
            bool restIsNative=false,hasRestOffset=false;
            if(row.Key.InteriorId>0 && R14Interior.HasLayout(row.Key.InteriorId)){
                var restLayout=R14Interior.Get(row.Key.InteriorId);
                restIsNative=restLayout.Native;
                Vector3? savedScale=row.Payload?.Scale is {Length:3} ? V(row.Payload.Scale) : null;
                if(restLayout.Native && R14Furnishing.TryGetNativeFactoryOffset(restLayout,savedScale,out var off)){
                    restOffset=off;
                    hasRestOffset=true;
                    comparePos=curPos+curRot*restOffset;
                }
            }

            if(previewSurfaces.Count>0 && !previewSurfaces.ContainsKey(row.Key.Id??"")){
                var prevAncestors=new List<(int InteriorId,float FactoryTopDeltaY,float OwnHeightDeltaY,bool Untouched,bool Direct)>();
                var prevVisited=new HashSet<string>(StringComparer.Ordinal);
                var sup=row.SupportKey;
                for(int hop=0;hop<8 && sup!=null && !string.IsNullOrEmpty(sup.Id) && prevVisited.Add(sup.Id);hop++){
                    if(previewSurfaces.TryGetValue(sup.Id,out var ps))
                        prevAncestors.Add((ps.InteriorId,ps.FactoryTopDeltaY,ps.OwnHeightDeltaY,ps.Untouched,hop==0));
                    sup=byKeyId.TryGetValue(sup.Id,out var parentRow) ? parentRow.SupportKey : null;
                }
                if(row.OriginalMount && previewSurfaceResting.TryGetValue(row.Key.InteriorId,out var pr) &&
                   untouchedPreviewSurfaceIds.Contains(pr.SupportId) &&
                   (!restIsNative || hasRestOffset) &&
                   Vector3.Distance(comparePos,pr.PreviewBottom)<.18f){
                    var targetBottom=V(R14Interior.Get(row.Key.InteriorId).Position);
                    row.Position=A(targetBottom-curRot*restOffset);
                    row.LegacySupportOffsetApplied=true;
                    if(prevAncestors.Count>0 && prevAncestors[0].Direct && row.SupportKey!=null)
                        row.SupportKey.Name=R14Interior.Get(prevAncestors[0].InteriorId).Name;
                    continue;
                }
                if(prevAncestors.Count>0){
                    float revertDy=0f;
                    foreach(var (_,factoryDy,ownDy,untouched,_) in prevAncestors){
                        revertDy-=untouched ? factoryDy : ownDy;
                        if(untouched)break;
                    }
                    if(MathF.Abs(revertDy)>1e-4f){
                        row.Position[1]+=revertDy;
                        row.LegacySupportOffsetApplied=true;
                    }
                    if(prevAncestors[0].Direct && row.SupportKey!=null)
                        row.SupportKey.Name=R14Interior.Get(prevAncestors[0].InteriorId).Name;
                    continue;
                }
            }
            if(upgradedSurfaces.Count==0)continue;

            var ancestors=new List<(int InteriorId,string NewName,float OldBottomY,bool Untouched,bool Direct)>();
            var visited=new HashSet<string>(StringComparer.Ordinal);
            var curSupport=row.SupportKey;
            for(int hop=0;hop<8 && curSupport!=null && !string.IsNullOrEmpty(curSupport.Id) && visited.Add(curSupport.Id);hop++){
                if(upgradedSurfaces.TryGetValue(curSupport.Id,out var surf))
                    ancestors.Add((surf.InteriorId,surf.NewName,surf.OldBottomY,surf.Untouched,hop==0));
                curSupport=byKeyId.TryGetValue(curSupport.Id,out var parentRow) ? parentRow.SupportKey : null;
            }

            if(row.OriginalMount && row.Key.InteriorId>0 &&
               R14VanillaMigration.TryGetRestingSync(row.Key.InteriorId,out var sync) && sync!=null &&
               untouchedSurfaceIds.Contains(sync.SupportId) &&
               Vector3.Distance(comparePos,sync.OldPos)<.045f){
                var delta=sync.NewPos-sync.OldPos;
                row.Position=A(curPos+delta);
                row.LegacySupportOffsetApplied=true;
                if(row.SupportKey!=null && ancestors.Count>0 && ancestors[0].Direct && ancestors[0].NewName.Length>0)
                    row.SupportKey.Name=ancestors[0].NewName;
                continue;
            }

            if(ancestors.Count==0)continue;
            float resolvedDy=0f;
            foreach(var (surfaceId,_,surfOldBottomY,surfUntouched,_) in ancestors){
                if(surfUntouched){
                    if(R14VanillaMigration.TryResolveSurfaceDeltaY(surfaceId,comparePos.y,out float dy)){
                        resolvedDy+=dy;
                        break;
                    }
                }else if(R14VanillaMigration.TryGet(surfaceId,out var surfMig) && surfMig!=null){
                    if(surfaceId==169){
                        float relY=comparePos.y-(surfOldBottomY-surfMig.OldPos.y);
                        if(R14VanillaMigration.TryResolveSurfaceDeltaY(169,relY,out float dy))
                            resolvedDy+=dy;
                    }else if(R14VanillaMigration.TryResolveSurfaceDeltaY(surfaceId,comparePos.y,out float dy)){
                        float ownDy=dy-(R14Interior.Get(surfaceId).Position[1]-surfMig.OldPos.y);
                        if(MathF.Abs(ownDy)>1e-4f)resolvedDy+=ownDy;
                    }
                }
            }
            if(MathF.Abs(resolvedDy)>1e-4f){
                row.Position[1]+=resolvedDy;
                row.LegacySupportOffsetApplied=true;
            }
            if(row.SupportKey!=null && ancestors[0].Direct && ancestors[0].NewName.Length>0)
                row.SupportKey.Name=ancestors[0].NewName;
        }
    }

    static void LoadCargo(SavedShip state,string? previousShipRegion=null)
    {
        legacyRecovery=null;
        NormalizeLegacyDummyPotCargo(state);
        UpgradeLegacyCatalogPlaceables(state);
        UpgradeLegacyVanillaSupportOffsets(state);
        RetireUntouchedFactoryKettleCargo(state);
        DeduplicateStackedPlaceableCargo(state);
        missingCargo.AddRange((state.Cargo??Array.Empty<R4CargoPose>()).Where(x=>x!=null&&x.Valid));
        foreach(var row in missingCargo)row.Retry=new();
        // From here, even a partially rebuilt deck can account for every saved row.
        cargoRestorePending=false;
        deckScanUntil=Time.unscaledTime+8;
        deckScanAt=0;cargoRetryAt=0;
        bool outerShadowDefer=deferShadowPurge;
        deferShadowPurge=true;
        try{
            FitPendingInterior(wholeCabin:true);
            RestoreExternalMounts(state,previousShipRegion);
            Physics.SyncTransforms();
            if(signalDescent==null)TickCargo();
            else if(missingCargo.Count>0)FindSavedCargo();
        }finally{
            deferShadowPurge=outerShadowDefer;
            if(!outerShadowDefer)FlushShadowPurge();
        }
        // An existing native instance can win a saved identity. Its staged twin never entered the scene.
        if(ship!=null){
            foreach(var unused in ship.PreparedFurniture.Values)if(unused!=null)UnityEngine.Object.Destroy(unused);
            ship.PreparedFurniture.Clear();
        }
    }

    static void FindSavedCargo()
    {
        bool outerShadowDefer=deferShadowPurge;
        deferShadowPurge=true;
        try{
        bool restored=false;
        for(int i=missingCargo.Count-1;i>=0;i--){
            var pose=missingCargo[i];
            if(pose.Retry.Paused || pose.NativeRegion!=null && (pose.NativeRegion!=scene || deferredNativeCargo.Contains(pose)))continue;
            try{
                var previous=V(pose.LastWorld);var rotation=CargoRotation(pose.LastRotation);
                bool migratedSc=false;
                bool Matches(GameObject go){
                    if(!R4CargoIdentity.TryDescribe(go,false,out var key))return false;
                    var child=go.transform;
                    if(R4CargoIdentity.Matches(pose.Key,key,previous,rotation,child.position,child.rotation))return true;
                    var hull=ship!.Root.transform;
                    return DeckOwns(child.parent) && R4CargoIdentity.Matches(pose.Key,key,hull.TransformPoint(V(pose.Position)),
                        hull.rotation*CargoRotation(pose.Rotation),child.position,child.rotation);
                }
                GameObject? match=R4CargoIdentity.TryFindSaved(pose.Key);
                if(pose.Payload!=null && !pose.PreferNative){
                    var hull=ship!.Root.transform;
                    hydratingCargo=true;
                    R4CabinShape.Prepare(ship.Data);
                    bool prevCuringPose=hydratingCabinCuringPose;
                    hydratingCabinCuringPose=pose.Key.Kind=="gear" && R4CabinShape.ContainsCabinCargo(V(pose.Position));
                    try{
                        R14Furnishing.UpgradeFittedPose(pose);
                        var position=hull.TransformPoint(V(pose.Position));
                        var facing=hull.rotation*CargoRotation(pose.Rotation);
                        match??=FindAuthoredCargo(pose.Key);
                        if(match!=null && CargoInPlayerUse(match))continue;
                        var previousKey=pose.Key;
                        match=R4CargoPayload.RestoreDeckItem(pose,match,position,facing);
                        if(match==null || pose.Key!=previousKey){
                            ReleaseCargoClaim(previousKey);
                            if(match==null){missingCargo.RemoveAt(i);continue;}
                            pose.Position=A(hull.InverseTransformPoint(match.transform.position));
                            pose.Rotation=CargoArray(Quaternion.Inverse(hull.rotation)*match.transform.rotation);
                            RememberCargoClaim(pose.Key);
                        }
                    }finally{hydratingCabinCuringPose=prevCuringPose;hydratingCargo=false;}
                }else if(match!=null && !Matches(match)){
                    ReleaseCargoClaim(pose.Key,match);missingCargo.RemoveAt(i);continue;
                }
                if(match==null && (pose.Payload==null || pose.PreferNative)){
                    foreach(var c in Physics.OverlapSphere(previous,.8f,~0,QueryTriggerInteraction.Collide)){
                        if(c==null || ship!.Owns(c))continue;
                        var root=R4CargoIdentity.Root(c.gameObject);
                        if(root==null || !Matches(root))continue;
                        if(match==null || root.GetInstanceID()<match.GetInstanceID())match=root;
                    }
                    if(match==null && pose.Key.Kind=="decoration"){
                        match=FindLegacyScAt(pose.Key.Name,previous,rotation);
                        migratedSc=match!=null;
                    }
                    if(match==null)match=FindAuthoredCargo(pose.Key);
                    if(match==null && Time.unscaledTime>=deckScanUntil){
                        hydratingCargo=true;
                        try{
                            if(R4LegacyCargo.OwnedElsewhere(pose.Key)){
                                ReleaseCargoClaim(pose.Key);missingCargo.RemoveAt(i);continue;
                            }
                            legacyRecovery??=new R4LegacyCargo(voyageSlot,scene,loadingExistingSlot);
                            if(pose.NativeRegion!=null && !legacyRecovery.HasNativeRecordAt(pose)){
                                // A deferred original may already have been taken on a visit on foot.
                                // Its historical payload alone does not prove that another copy belongs aboard.
                                deferredNativeCargo.Add(pose);continue;
                            }
                            var outcome=legacyRecovery.Recover(pose,ship!.Root.transform,out match);
                            if(pose.Payload!=null && !pose.PreferNative)pose.NativeRegion=null;
                            if(outcome==R4LegacyCargo.Result.Removed){
                                ReleaseCargoClaim(pose.Key);missingCargo.RemoveAt(i);continue;
                            }
                        }finally{hydratingCargo=false;}
                    }
                }
                if(match==null || CargoInPlayerUse(match) || R4CargoIdentity.IsUnderExternalMasterInterior(match.transform))continue;
                pose.NativeRegion=null;
                if(migratedSc || !deckItems.ContainsKey(match.GetInstanceID())){
                    // Old decorations could have no ID at all. Resolve them using
                    // their saved pose before assigning an ID for the first time.
                    if(pose.Key.Id.Length==0 || migratedSc){
                        if(!R4CargoIdentity.TryDescribe(match,true,out var numbered))continue;
                        foreach(var dependant in missingCargo.Concat(deckItems.Values.Select(item=>item.Pose))){
                            var key=dependant.SupportKey;
                            if(key!=null && key.Id==pose.Key.Id && key.Name==pose.Key.Name && key.Kind==pose.Key.Kind &&
                                (key.Id.Length!=0 || dependant.SupportPosition is {Length:3} at && (V(at)-V(pose.Position)).sqrMagnitude<.035f*.035f))
                                dependant.SupportKey=numbered;
                        }
                        pose.Key=numbered;
                    }
                    AttachCargo(match,pose);
                    restored=true;
                }
                missingCargo.RemoveAt(i);
            }catch(Exception ex){pose.Retry.Failed(ex);ReportCargoProblem(pose.Key,ex);}
        }
        if(restored){
            // Parent and child may have been loaded in either order. Match at the
            // native saved pose first, then position parents before their children.
            static int Depth(Transform t){int n=0;for(var p=t.parent;p!=null;p=p.parent)n++;return n;}
            foreach(var item in deckItems.Values.Where(d=>d.Root!=null&&!d.Held&&d.Root.activeInHierarchy)
                .OrderBy(d=>Depth(d.Root.transform)))PositionCargo(item);
            Physics.SyncTransforms();
            foreach(var item in deckItems.Values.Where(d=>d.Root!=null&&!d.Held&&d.Surface==null))RestoreSupport(item);
            TryAttachUntouchedFactoryPotToStove();
        }
        if(missingCargo.Count==0)legacyRecovery=null;
        }finally{
            deferShadowPurge=outerShadowDefer;
            if(!outerShadowDefer)FlushShadowPurge();
        }
    }

    static partial void NotifyCargoRestoredForShadows();

    static void RestoreSupport(DeckItem item)
    {
        var key=item.Pose.SupportKey;
        if(key!=null){
            bool Matches(R4CargoPose pose)=>pose.Key.Kind==key.Kind && pose.Key.Id==key.Id &&
                (key.Id.Length!=0 || pose.Key.Name==key.Name && item.Pose.SupportPosition is {Length:3} pos &&
                (V(pose.Position)-V(pos)).sqrMagnitude<=.035f*.035f);
            foreach(var other in deckItems.Values){
                if(other==item || other.Root==null || other.Held || !Matches(other.Pose))continue;
                item.SupportId=other.Root.GetInstanceID();item.SupportRoot=other.Root;
                // A pitched hull changes the world-axis bounding box of a
                // resting prop. The saved native support still identifies it.
                item.Surface=other.Root.GetComponentsInChildren<Collider>().FirstOrDefault(c=>c!=null && c.enabled && !c.isTrigger);
                break;
            }
            if(item.SupportRoot==null && missingCargo.Any(Matches))return;
        }
        bool missingSavedParent=key!=null && item.SupportRoot==null;
        var contact=SupportedCargo(item.Root,item.Pose.Key.Kind is "decoration" or "placeable",
            allowCabinFallback:!missingSavedParent,preferWall:item.Pose.WallMounted);
        if(contact is {Aboard:true} && (item.SupportRoot==null || contact.Value.Parent?.Root==item.SupportRoot))
            AssignSupport(item,contact.Value);
        else if(!missingSavedParent && item.Surface==null && ship!=null && (item.Pose.OriginalMount || IsInsideEnclosedCabin(ship,item.Root)))
            item.Surface=ship.HullSupport;
    }

    static void ForgetStanding(int id,DeckItem item)
    {
        ReleaseCargoClaim(item.Pose.Key);
        item.Release();deckItems.Remove(id);changedSupports.Add(id);
    }

    static void RecheckStanding(int id,DeckItem item)
    {
        var root=item.Root;
        if(root==null){ForgetStanding(id,item);return;}
        if(item.Held || CargoInPlayerUse(root))return;
        if(!root.activeInHierarchy){ForgetStanding(id,item);return;}
        // A real transform child is moved (or stowed) by the original parent.
        // A mug merely resting on a cabinet has no such parent.
        if(item.SupportRoot!=null && root.transform.IsChildOf(item.SupportRoot.transform)){
            if(!deckItems.TryGetValue(item.SupportId,out var parent)){ForgetStanding(id,item);return;}
            if(parent.Held)return;
            item.RememberPose();item.Pose.SupportPosition=parent.Pose.Position;
            changedSupports.Add(id);return;
        }
        bool wallMounted=false;
        CheckMountedCabinWall(item.Surface,ref wallMounted);
        if(IsWallOnlyCargo(root) || wallMounted){
            var previousWall=wallMounted ? item.Surface : null;
            var wallSupport=SupportedCargo(root,true,.015f,allowCabinFallback:true,preferWall:wallMounted);
            if(wallSupport is {Aboard:true}){
                if((root.transform.position-item.LastPosition).sqrMagnitude>.000001f ||
                    Quaternion.Angle(root.transform.rotation,item.LastOrientation)>.05f){
                    item.RememberPose();changedSupports.Add(id);
                }
                var contact=wallSupport.Value;
                if(previousWall!=null && contact.Surface==ship?.HullSupport)
                    contact=new(previousWall,null,true,0);
                AssignSupport(item,contact);
                item.Freeze();
                return;
            }
        }
        bool isFurniture=item.Pose.Key.Kind is "decoration" or "placeable";
        var original=SupportedCargo(root,false,.015f,isFurnitureOverride:isFurniture);
        if(original.HasValue){
            // Vanilla breakdown may already have lowered this surface object.
            if((root.transform.position-item.LastPosition).sqrMagnitude>.000001f ||
                Quaternion.Angle(root.transform.rotation,item.LastOrientation)>.05f){
                item.RememberPose();changedSupports.Add(id);
            }
            AssignSupport(item,original.Value);return;
        }
        // The nearest solid under the footprint is the first surface it can reach.
        var landing=FloorContact(root,CargoBounds(root),R4CabinShape.Envelope.size.y+2);
        if(landing.HasValue){
            float drop=Math.Max(0,landing.Value.Distance-.09f);
            root.transform.position+=Vector3.down*drop;
            Physics.SyncTransforms();
            if(landing.Value.Aboard){
                item.RememberPose();AssignSupport(item,landing.Value);changedSupports.Add(id);return;
            }
        }
        if(ship?.HullSupport!=null && IsInsideEnclosedCabin(ship,root)){
            item.RememberPose();AssignSupport(item,new(ship.HullSupport,null,true,0));
            item.Freeze();changedSupports.Add(id);return;
        }
        ForgetStanding(id,item);
        if(landing.HasValue)return;
        var body=root.GetComponent<Rigidbody>();
        if(body!=null && !body.isKinematic && body.useGravity)settlingCargo[id]=(root,Time.unscaledTime+4);
        else looseProps[id]=(root,0,Time.time);
    }

    static void UpdateChangedSupports(bool preserveUnloaded=false)
    {
        if(changedSupports.Count==0 && checkStandingItems.Count==0)return;
        Physics.SyncTransforms();
        int passes=deckItems.Count+1;
        List<int>? inactive=null;
        while(passes-->0 && (changedSupports.Count!=0 || checkStandingItems.Count!=0)){
            foreach(var entry in deckItems){
                if(entry.Value.SupportId!=0 && changedSupports.Contains(entry.Value.SupportId))checkStandingItems.Add(entry.Key);
            }
            changedSupports.Clear();
            var affected=checkStandingItems.ToArray();checkStandingItems.Clear();
            foreach(var id in affected){
                if(!deckItems.TryGetValue(id,out var item))continue;
                if(preserveUnloaded && (item.Root==null || !item.Root.activeInHierarchy)){
                    (inactive??=new()).Add(id);continue;
                }
                RecheckStanding(id,item);
            }
        }
        if(inactive!=null)checkStandingItems.UnionWith(inactive);
        NotifyExternalSupportChanged();
    }

    static void CheckLostSupports(float now)
    {
        if(deckItems.Count==0 || now<supportAuditAt)return;
        supportAuditAt=now+.35f;
        foreach(var entry in deckItems){
            var item=entry.Value;
            if(item.Root==null){checkStandingItems.Add(entry.Key);continue;}
            if(item.Held)continue;
            if(!item.Root.activeInHierarchy){checkStandingItems.Add(entry.Key);continue;}
            if(item.SupportId!=0 && (!deckItems.TryGetValue(item.SupportId,out var parent) ||
                parent.Root==null || (!parent.Held && !parent.Root.activeInHierarchy))){
                checkStandingItems.Add(entry.Key);continue;
            }
            // A just-restored stack may acquire its native cabinet over several
            // frames. Its stable native identity is resolved on each load batch.
            if(item.Surface==null && item.SupportId!=0 && item.SupportRoot!=null && item.Root.transform.IsChildOf(item.SupportRoot.transform))continue;
            if((item.Surface==null || !item.Surface.enabled || !item.Surface.gameObject.activeInHierarchy) && now>deckScanUntil &&
                !(item.SupportId!=0 && deckItems.TryGetValue(item.SupportId,out var preview) && preview.Held))
                checkStandingItems.Add(entry.Key);
        }
    }

    // A native kinematic decoration has no gravity of its own. Only props
    // actually dislodged over an opening need this fallback outside the hull.
    static void FallLooseProps(float now)
    {
        if(looseProps.Count==0)return;
        foreach(var entry in looseProps.ToArray()){
            int id=entry.Key;var (root,speed,checkedAt)=entry.Value;
            if(root==null || CargoInPlayerUse(root) || !R4CargoIdentity.TryDescribe(root,false,out _)){looseProps.Remove(id);continue;}
            float dt=Math.Clamp(now-checkedAt,0,.12f);
            if(dt<=0)continue;
            float step=(speed+.5f*9.81f*dt)*dt;
            var hit=FloorContact(root,CargoBounds(root),step);
            root.transform.position+=Vector3.down*(hit.HasValue?Math.Max(0,hit.Value.Distance-.09f):step);
            Physics.SyncTransforms();
            if(hit.HasValue){looseProps.Remove(id);if(hit.Value.Aboard)CargoPlaced(root);}
            else looseProps[id]=(root,speed+9.81f*dt,now);
        }
    }

    // Previously placed objects have no companion record. Discover them only
    // while hydrating the native scene and only if physically supported aboard.
    static void FindLegacyCargo()
    {
        var t=ship!.Root.transform;
        var box=R4CabinShape.Envelope;box.Expand(new Vector3(8,2,3));
        var roots=new Dictionary<int,GameObject>();
        foreach(var c in Physics.OverlapBox(t.TransformPoint(box.center),box.extents,t.rotation,~0,QueryTriggerInteraction.Collide)){
            if(c==null || ship.Owns(c) || IsPlayer(c) || IsPlacementCollider(c) || c.transform.IsChildOf(t))continue;
            var root=R4CargoIdentity.Root(c.gameObject);
            if(root==null || R4CargoIdentity.IsUnderExternalMasterInterior(root.transform))continue;
            int id=root.GetInstanceID();
            if(!deckItems.ContainsKey(id) && !settlingCargo.ContainsKey(id))roots[id]=root;
        }
        bool outerShadowDefer=deferShadowPurge;
        deferShadowPurge=true;
        try{
            foreach(var root in roots.Values.OrderBy(go=>go.transform.position.y)){
                if(R14Furnishing.LayoutId(root)==RetiredKettleInteriorId &&
                   retiredFactoryKettleIds.Contains(R4CargoIdentity.NativeId(root)) &&
                   !CargoIsStored(root) && !CargoInPlayerUse(root)){
                    RetireLeakedPlaceableClone(root);
                    continue;
                }
                if(!TryRetireLeakedNativePlaceableClone(root))BindSupported(root);
            }
        }finally{
            deferShadowPurge=outerShadowDefer;
            if(!outerShadowDefer)FlushShadowPurge();
        }
    }

    static bool TryRetireLeakedNativePlaceableClone(GameObject root)
    {
        if(ship?.Root==null || root==null || !root.activeInHierarchy || deckItems.ContainsKey(root.GetInstanceID()) ||
           CargoIsStored(root) || CargoInPlayerUse(root))return false;
        var cand=root.GetComponent<Il2CppTLD.Placement.Placeable>();
        if(cand==null || cand.m_Invalidated || string.IsNullOrEmpty(cand.m_Guid) || R14Furnishing.LayoutId(root)!=0)return false;
        string guid=cand.m_Guid;
        if(deckItems.Values.Any(d=>d.Pose.Key.Kind=="placeable" && d.Pose.Key.Id==guid) ||
           missingCargo.Any(m=>m.Key.Kind=="placeable" && m.Key.Id==guid))return false;
        if(R4CargoPayload.LiveObjectHasStoredContents(root))return false;

        string candName=root.name;
        if(candName.EndsWith("(Clone)",StringComparison.Ordinal))candName=candName[..^7].TrimEnd();
        if(candName.Length==0)return false;
        string candAddr=cand.m_Addressable?.AssetGUID??"";
        var ct=root.transform;
        Vector3 candPos=ct.position,candScale=ct.localScale;
        Quaternion candRot=ct.rotation;

        DeckItem? keeperItem=null;
        R4CargoKey? keeperKey=null;
        foreach(var item in deckItems.Values){
            if(item.Root==null || item.Root==root || item.Held || item.Pose.Key.InteriorId!=0 ||
               item.Pose.Key.Kind!="placeable" || item.Pose.Key.Name!=candName)continue;
            string addr=R4CargoPayload.EffectivePlaceableAddress(item.Pose.Payload);
            if(addr.Length==0)addr=item.Root.GetComponent<Il2CppTLD.Placement.Placeable>()?.m_Addressable?.AssetGUID??"";
            if(candAddr.Length>0 && addr.Length>0 && !string.Equals(candAddr,addr,StringComparison.Ordinal))continue;
            var kt=item.Root.transform;
            if((candPos-kt.position).sqrMagnitude<=.015f*.015f && Quaternion.Angle(candRot,kt.rotation)<=1f &&
               (candScale-kt.localScale).sqrMagnitude<=.005f*.005f){
                keeperItem=item;keeperKey=item.Pose.Key;break;
            }
        }
        if(keeperKey==null){
            var hull=ship.Root.transform;
            foreach(var pose in missingCargo){
                if(!pose.Valid || pose.Key.InteriorId!=0 || pose.Key.Kind!="placeable" || pose.Key.Name!=candName)continue;
                string addr=R4CargoPayload.EffectivePlaceableAddress(pose.Payload);
                if(candAddr.Length>0 && addr.Length>0 && !string.Equals(candAddr,addr,StringComparison.Ordinal))continue;
                if(pose.Payload?.Scale is {Length:3} s && (candScale-V(s)).sqrMagnitude>.005f*.005f)continue;
                Vector3 expPos=hull.TransformPoint(V(pose.Position)),lastPos=V(pose.LastWorld);
                Quaternion expRot=hull.rotation*CargoRotation(pose.Rotation),lastRot=CargoRotation(pose.LastRotation);
                bool matchesExpected=(candPos-expPos).sqrMagnitude<=.015f*.015f && Quaternion.Angle(candRot,expRot)<=1f;
                bool matchesLast=(candPos-lastPos).sqrMagnitude<=.015f*.015f && Quaternion.Angle(candRot,lastRot)<=1f;
                if(matchesExpected || matchesLast){keeperKey=pose.Key;break;}
            }
        }
        if(keeperKey==null)return false;

        foreach(var item in deckItems.Values){
            if(item.Pose.SupportKey is {Kind:"placeable"} sk && sk.Id==guid){
                item.Pose.SupportKey=keeperKey.Copy();
                if(keeperItem!=null){
                    item.SupportRoot=keeperItem.Root;item.SupportId=keeperItem.Root.GetInstanceID();
                    item.Pose.SupportPosition=keeperItem.Pose.Position;
                    checkStandingItems.Add(item.Root.GetInstanceID());
                }
            }else if(item.SupportRoot==root && keeperItem!=null){
                item.SupportRoot=keeperItem.Root;item.SupportId=keeperItem.Root.GetInstanceID();
                item.Pose.SupportKey=keeperKey.Copy();item.Pose.SupportPosition=keeperItem.Pose.Position;
                checkStandingItems.Add(item.Root.GetInstanceID());
            }
        }
        foreach(var pose in missingCargo)
            if(pose.SupportKey is {Kind:"placeable"} sk && sk.Id==guid)pose.SupportKey=keeperKey.Copy();

        RetireLeakedPlaceableClone(root);
        MelonLoader.MelonLogger.Msg($"[TTAirship] 已自动清理场景残留的空复制家具 {candName}。");
        return true;
    }

    static bool InDeployedPlatformVolume(Vector3 localPos,float platformOuterX)
        => platformOuterX<-4.45f
           && localPos.x>=Mathf.Max(-5.90f,platformOuterX-.12f) && localPos.x<=-4.25f
           && localPos.y>=-.30f && localPos.y<=2.20f
           && localPos.z>=13.45f && localPos.z<=15.05f;

    internal static void CarrySettlingCargo(Vector3 oldShipPos,Quaternion oldShipRot,Vector3 nextShipPos,Quaternion nextShipRot)
    {
        CarryExternalSettlingPreview(oldShipPos,oldShipRot,nextShipPos,nextShipRot);
        if(settlingCargo.Count==0 || ship?.Root==null)return;
        var invOld=Quaternion.Inverse(oldShipRot);
        var rotDelta=nextShipRot*invOld;
        float platformOuterX=ship.PlatformOuterX;
        bool CanCarry(Vector3 localPos)
            => R4CabinShape.ContainsCabinCargo(localPos) || InDeployedPlatformVolume(localPos,platformOuterX);
        foreach(var entry in settlingCargo.Values){
            var root=entry.Root;
            if(root==null || !root.activeInHierarchy || CargoIsStored(root) || CargoInPlayerUse(root) || IsRegisteredDeckCargo(root))continue;
            var t=root.transform;
            var localPos=invOld*(t.position-oldShipPos);
            if(!CanCarry(localPos)){
                var b=CargoBounds(root);
                if(b.size.sqrMagnitude<=0 || !CanCarry(invOld*(b.center-oldShipPos)))continue;
            }
            t.SetPositionAndRotation(nextShipPos+nextShipRot*localPos,rotDelta*t.rotation);
        }
    }

    static void TickCargo()
    {
        FitPendingInterior();
        CleanupWarmingDummyPots();
        float now=Time.unscaledTime;
        if((missingCargo.Count!=0 || R4CargoPayload.HasWaitingBins) && now>=cargoRetryAt){
            hydratingCargo=true;
            try{R4CargoPayload.RetryBins();}
            finally{hydratingCargo=false;}
            if(missingCargo.Count!=0)FindSavedCargo();
            cargoRetryAt=now+2;
        }
        if(deckScanUntil>0 && now>=deckScanAt && now<=deckScanUntil){FindLegacyCargo();deckScanAt=now+2;}
        CheckLostSupports(now);UpdateChangedSupports();TickExternalMounts();FallLooseProps(Time.time);
        if(settlingCargo.Count==0)return;
        foreach(var entry in settlingCargo.ToArray()){
            var (root,until)=entry.Value;
            if(root==null || !root.activeInHierarchy || CargoIsStored(root) || CargoInPlayerUse(root)){
                if(root!=null && !IsRegisteredDeckCargo(root))ReleaseAboardEmitters(root);
                settlingCargo.Remove(entry.Key);continue;
            }
            if(BindSupported(root,forceSettle:false)){
                settlingCargo.Remove(entry.Key);continue;
            }
            if(now>until){
                if(ship!=null && IsInsideEnclosedCabin(ship,root))BindSupported(root,forceSettle:true);
                settlingCargo.Remove(entry.Key);
                if(root!=null && !IsRegisteredDeckCargo(root))ReleaseAboardEmitters(root);
            }
        }
    }
    static void ClearCargo()
    {
        legacyRecovery=null;
        R4CargoPayload.ClearWaitingBins();
        StartInterior(Array.Empty<int>());
        ResetOptionalCargoGroups();
        ResetCargoPlacement();
        ResetCargoSafehouse();
        foreach(var item in deckItems.Values)if(!item.Held)item.Release();
        ReleaseAllAboardEmitters();
        deckItems.Clear();missingCargo.Clear();deferredNativeCargo.Clear();settlingCargo.Clear();deckScanUntil=0;
        looseProps.Clear();changedSupports.Clear();checkStandingItems.Clear();supportAuditAt=0;
        deferShadowPurge=pendingShadowPurge=false;
        flightColliderCache.Clear();
        retiredFactoryKettleIds.Clear();
        ClearCargoSlotHooks();
        ResetExternalMounts();
    }
    internal static bool IsExternallyManagedCargo(GameObject root){bool managed=false;CheckExternallyManagedCargo(root,ref managed);return managed;}
    static partial void CheckExternallyManagedCargo(GameObject root,ref bool managed);
    static bool OwnsExternalMountCollider(Collider c){bool owned=false;CheckExternalMountCollider(c,ref owned);return owned;}
    static partial void CheckExternalMountCollider(Collider c,ref bool owned);
    static partial void CarryExternalMounts();
    static partial void CarryExternalSettlingPreview(Vector3 oldShipPos,Quaternion oldShipRot,Vector3 nextShipPos,Quaternion nextShipRot);
    static partial void NotifyExternalSupportChanged();
    static partial void RestoreExternalMounts(SavedShip state,string? previousShipRegion);
    static partial void TickExternalMounts();
    static partial void ResetExternalMounts();
    static partial void ResetCargoPlacement();
    static partial void ResetCargoSafehouse();
    static partial void CarryPendingPlacement();
    static partial void TryAttachUntouchedFactoryPotToStove();
    static partial void PruneNestedDeckItems();
    static partial void CheckFastGearInDeckSlot(GameObject candidate,ref bool handled,ref bool inSlot);
    static partial void CheckMountedCabinWall(Collider? surface,ref bool mounted);
    static partial void ReleaseOwnedSlotGearToDeck(GameObject furnitureRoot);
    static partial void ClearCargoSlotHooks();
    static partial void CarryWarmingDummyPots();
    static partial void CleanupWarmingDummyPots();
    static partial void ReleaseWarmingByRoot(GameObject root);
    static partial void DropDummySlotTracking(GameObject root);
    static partial void CheckWarmingTracked(GameObject root,ref bool tracked);
    static partial void TryHandOffDeckSlotPlacement(GameObject root,ref bool handedOff);
    static partial void AppendWarmingDummyManifest(List<R4CargoPose> result,bool frozen);
    static partial void CollectWarmingSaveRoots(HashSet<int> visited,List<GameObject> output);
    static partial void CheckHeldWarmingForTravel(ref bool anyHeld);
    static partial void UpgradeLegacyCatalogLedger(HashSet<string>? upgradedIds);
    static partial void EvictStrayScGhost(string id,ref bool evicted);
    static partial void SuspendReplacedObjectGuid(ObjectGuid comp,string id);
    static partial void FinalizeReplacedFurniture(GameObject old);
    static partial void ResolveCargoDisplayName(R4CargoKey key,GameObject? root,ref string? label);
    static partial void AdaptAboardEmitters(GameObject? root,bool insideEnclosedCabin);
    static partial void ReleaseAboardEmitters(GameObject? root);
    static partial void ReleaseAllAboardEmitters();
}
