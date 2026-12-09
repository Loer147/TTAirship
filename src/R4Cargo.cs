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
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? NativeRegion {get;set;}
    internal R4CargoPayload.RetryBudget Retry=new();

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
            if(rb!=null && !rb.isKinematic){rb.isKinematic=true;Frozen=rb;}
        }
        internal void Release()
        {
            if(Frozen!=null && Frozen.isKinematic)Frozen.isKinematic=false;
            Frozen=null;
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
    static readonly Dictionary<int,(GameObject Root,float Speed,float Checked)> looseProps=new();
    static float supportAuditAt;
    static readonly List<R4CargoPose> missingCargo=new();
    static readonly HashSet<R4CargoPose> deferredNativeCargo=new();
    static readonly Dictionary<int,(GameObject Root,float Until)> settlingCargo=new();
    static float cargoRetryAt,deckScanAt,deckScanUntil;
    static bool hydratingCargo;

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
        if(ship!.Owns(collider))return new(collider,null,true,distance);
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
                if(r==null || !r.enabled || !r.gameObject.activeInHierarchy || r.bounds.size.sqrMagnitude<=0)continue;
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

    static float PlacementFloorGap(AirshipAsset owner,Bounds bounds,bool furniture,float normalGap)
    {
        // Some native furniture uses a body collider above the visible feet.
        // Allow that gap inside the cabin without enlarging loose gear probes.
        return furniture && R4CabinShape.Contains(owner.Root.transform.InverseTransformPoint(bounds.center))
            ? Math.Max(normalGap,.22f) : normalGap;
    }

    static CargoContact? SupportedCargo(GameObject root,bool allowWall,float floorGap=.11f)
    {
        var item=root.transform;var t=ship!.Root.transform;
        var envelope=R4CabinShape.Envelope;envelope.Expand(new Vector3(9,4,5));
        if(!envelope.Contains(t.InverseTransformPoint(item.position)))return null;
        var bounds=CargoBounds(root);var b=bounds.center;var e=bounds.extents;
        var floor=FloorContact(root,bounds,PlacementFloorGap(ship!,bounds,allowWall,floorGap));
        if(floor is {Aboard:true})return floor;
        if(!allowWall || !R4CabinShape.Contains(t.InverseTransformPoint(b)))return null;
        // Decorations can mount on walls. Use their local thin axis (not a world
        // AABB face, which can be far from a rotated picture).
        foreach(var axis in new[]{item.forward,item.right,item.up}){
            if(Math.Abs(axis.y)>.8f)continue;
            float reach=Math.Abs(axis.x)*e.x+Math.Abs(axis.y)*e.y+Math.Abs(axis.z)*e.z;
            var face=DeckContact(item,b,axis,reach+.075f);
            if(face is {Aboard:true})return face;
            face=DeckContact(item,b,-axis,reach+.075f);
            if(face is {Aboard:true})return face;
        }
        return null;
    }

    static R4CargoPose CargoPose(GameObject root,R4CargoKey key)
    {
        var t=ship!.Root.transform;var item=root.transform;
        return new(){Key=key,Position=A(t.InverseTransformPoint(item.position)),
            Rotation=CargoArray(Quaternion.Inverse(t.rotation)*item.rotation),
            LastWorld=A(item.position),LastRotation=CargoArray(item.rotation)};
    }

    static bool BindSupported(GameObject root)
    {
        if(CargoInPlayerUse(root) || !R4CargoIdentity.TryDescribe(root,false,out var info))return false;
        var rb=root.GetComponent<Rigidbody>();
        if(rb!=null && !rb.isKinematic && !rb.IsSleeping() &&
            (rb.linearVelocity.sqrMagnitude>.035f*.035f || rb.angularVelocity.sqrMagnitude>.12f*.12f))return false;
        float floorGap=rb!=null && !rb.isKinematic ? .015f : .11f;
        var contact=SupportedCargo(root,info.Kind is "decoration" or "placeable",floorGap);
        return contact.HasValue && RegisterCargo(root,contact.Value);
    }

    static bool RegisterCargo(GameObject root,CargoContact contact)
    {
        if(IsGearInDeckSlot(root) || !R4CargoIdentity.TryDescribe(root,true,out var key))return false;
        RecoverAuthoredPath(key);
        ForgetSavedCargo(root);
        AssignSupport(AttachCargo(root,CargoPose(root,key)),contact);
        return true;
    }

    static DeckItem AttachCargo(GameObject root,R4CargoPose pose)
    {
        // A freshly restored Placeable can live under the persistent placement
        // category. Put its scene lifetime with the hull so an ordinary walk
        // through a door unloads the actual cabinet and its child contents.
        if(root.scene.name=="DontDestroyOnLoad" && ship!=null && ship.Root.scene.name!="DontDestroyOnLoad"){
            var parent=root.transform.parent;
            if(parent==null || DeckOwner(parent)==null){
                root.transform.SetParent(null,true);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root,ship.Root.scene);
            }
        }
        int id=root.GetInstanceID();
        if(deckItems.Remove(id,out var old))old.Release();
        var item=new DeckItem(root,pose);
        deckItems[id]=item;
        if(localShoreDecorations.Remove(CargoToken(pose.Key)))RememberCargoClaim(pose.Key);
        item.Freeze();
        return item;
    }

    static void AssignSupport(DeckItem item,CargoContact contact)
    {
        item.Surface=contact.Surface;
        item.SupportRoot=contact.Parent?.Root;
        item.SupportId=item.SupportRoot!=null?item.SupportRoot.GetInstanceID():0;
        item.Pose.SupportKey=contact.Parent?.Pose.Key;
        item.Pose.SupportPosition=contact.Parent?.Pose.Position;
    }

    static void ForgetSavedCargo(GameObject root)
    {
        if(missingCargo.Count==0 || !R4CargoIdentity.TryReadKeyForRemoval(root,out var key))return;
        var t=root.transform;
        missingCargo.RemoveAll(s=>R4CargoIdentity.Matches(s.Key,key,V(s.LastWorld),CargoRotation(s.LastRotation),t.position,t.rotation)
            || key.Id.Length>0 && s.Key.Kind==key.Kind && s.Key.Id==key.Id);
    }

    static void CargoPlaced(GameObject candidate)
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
        int id=ResetCargoForPlacement(root);
        if(BindSupported(root))return;
        ReleaseConfirmedShoreClaim(root);
        if(NearCargoDeck(root))
            settlingCargo[id]=(root,Time.unscaledTime+4);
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
        if(deckItems.Remove(id,out var old)){ReleaseCargoClaim(old.Pose.Key);old.Release();changedSupports.Add(id);}
        settlingCargo.Remove(id);
        return id;
    }
    static void CargoLifted(GameObject candidate)
    {
        if(hydratingCargo)return;
        var root=R4CargoIdentity.Root(candidate);
        if(root==null)return;
        int id=root.GetInstanceID();settlingCargo.Remove(id);looseProps.Remove(id);
        if(deckItems.Remove(id,out var item)){
            ReleaseCargoClaim(item.Pose.Key);
            // Inventory, containers and the player's hand now own this body's state.
            if(root.activeInHierarchy && !CargoInPlayerUse(root) && R4CargoIdentity.TryDescribe(root,false,out _))item.Release();
            changedSupports.Add(id);
        }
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
        CarryPendingPlacement();
    }

    static R4CargoPose[] SnapshotCargo()=>CaptureCargoManifest(false);
    static R4CargoPose[] SnapshotFaultCargo()=>CaptureCargoManifest(true);
    static R4CargoPose[] CaptureCargoManifest(bool frozen)
    {
        if(!frozen && ship!=null && scene==GameManager.m_ActiveScene)UpdateChangedSupports(preserveUnloaded:true);
        var result=new List<R4CargoPose>(missingCargo);
        var nestedRoots=deckItems.Values.Where(i=>i.Root!=null).SelectMany(i=>NestedCargoGear(i.Root))
            .Select(g=>g.gameObject.GetInstanceID()).ToHashSet();
        foreach(var item in deckItems.Values.ToArray()){
            if(item.Root!=null && nestedRoots.Contains(item.Root.GetInstanceID())){
                // A previously loose pot or ingredient can enter a native slot
                // after placement. The parent now positions and serializes it.
                ForgetStanding(item.Root.GetInstanceID(),item);continue;
            }
            if(frozen && (item.Root==null || item.Held || CargoInPlayerUse(item.Root) || CargoIsStored(item.Root))){
                if(item.Root!=null)CargoLifted(item.Root);
                else ReleaseCargoClaim(item.Pose.Key);
                continue;
            }
            // Leave the last known pose intact if the native scene has already unloaded.
            bool live=item.Root!=null && item.Root.activeInHierarchy && !item.Held;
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
                    // Leave this live object in the native save. Its previous snapshot may be stale.
                    item.Pose.PreferNative=true;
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
                if(part.Decorations!=null)foreach(var decor in part.Decorations)CollectNested(decor.Item);
            }
        }
        foreach(var row in result)if(row.Payload!=null)CollectNested(row.Payload);
        return result.Where(i=>!sockets.Contains(CargoToken(i.Key))).ToArray();
    }

    static void LoadCargo(SavedShip state)
    {
        legacyRecovery=null;
        missingCargo.AddRange((state.Cargo??Array.Empty<R4CargoPose>()).Where(x=>x!=null&&x.Valid));
        foreach(var row in missingCargo)row.Retry=new();
        // From here, even a partially rebuilt deck can account for every saved row.
        cargoRestorePending=false;
        deckScanUntil=Time.unscaledTime+8;
        deckScanAt=0;cargoRetryAt=0;
        FitPendingInterior(wholeCabin:true);
        if(signalDescent==null)TickCargo();
        else if(missingCargo.Count>0)FindSavedCargo();
        // An existing native instance can win a saved identity. Its staged twin never entered the scene.
        if(ship!=null){
            foreach(var unused in ship.PreparedFurniture.Values)if(unused!=null)UnityEngine.Object.Destroy(unused);
            ship.PreparedFurniture.Clear();
        }
    }

    static void FindSavedCargo()
    {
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
                    }finally{hydratingCargo=false;}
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
                if(match==null || CargoInPlayerUse(match))continue;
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
        }
        if(missingCargo.Count==0)legacyRecovery=null;
    }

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
        var contact=SupportedCargo(item.Root,item.Pose.Key.Kind is "decoration" or "placeable");
        if(contact is {Aboard:true} && (item.SupportRoot==null || contact.Value.Parent?.Root==item.SupportRoot))
            AssignSupport(item,contact.Value);
        else if(item.Surface==null && item.Pose.OriginalMount && ship!=null)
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
        var original=SupportedCargo(root,item.Pose.Key.Kind is "decoration" or "placeable",.015f);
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
            if(root==null)continue;
            int id=root.GetInstanceID();
            if(!deckItems.ContainsKey(id) && !settlingCargo.ContainsKey(id))roots[id]=root;
        }
        foreach(var root in roots.Values.OrderBy(go=>go.transform.position.y))
            BindSupported(root);
    }

    static void TickCargo()
    {
        FitPendingInterior();
        float now=Time.unscaledTime;
        if((missingCargo.Count!=0 || R4CargoPayload.HasWaitingBins) && now>=cargoRetryAt){
            hydratingCargo=true;
            try{R4CargoPayload.RetryBins();}
            finally{hydratingCargo=false;}
            if(missingCargo.Count!=0)FindSavedCargo();
            cargoRetryAt=now+2;
        }
        if(deckScanUntil>0 && now>=deckScanAt && now<=deckScanUntil){FindLegacyCargo();deckScanAt=now+2;}
        CheckLostSupports(now);UpdateChangedSupports();FallLooseProps(Time.time);
        if(settlingCargo.Count==0)return;
        foreach(var entry in settlingCargo.ToArray()){
            var (root,until)=entry.Value;
            if(root==null || now>until || !root.activeInHierarchy || BindSupported(root))settlingCargo.Remove(entry.Key);
        }
    }
    static void ClearCargo()
    {
        legacyRecovery=null;
        R4CargoPayload.ClearWaitingBins();
        StartInterior(Array.Empty<int>());
        ResetOptionalCargoGroups();
        ResetCargoPlacement();
        foreach(var item in deckItems.Values)if(!item.Held)item.Release();
        deckItems.Clear();missingCargo.Clear();deferredNativeCargo.Clear();settlingCargo.Clear();deckScanUntil=0;
        looseProps.Clear();changedSupports.Clear();checkStandingItems.Clear();supportAuditAt=0;
    }
    static partial void ResetCargoPlacement();
    static partial void CarryPendingPlacement();
}
