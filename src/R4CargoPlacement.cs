using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Gameplay;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;
using static TTAirship.AirshipAsset;

namespace TTAirship;

public sealed partial class Mod
{
    static void InstallCargoPlacement(HarmonyLib.Harmony h)
    {
        void Hook(Type type,string method,string? before,string? after,params Type[] args)
        {
            var original=AccessTools.Method(type,method,args)??throw new MissingMethodException(type.FullName,method);
            h.Patch(original,prefix:before==null?null:new HarmonyMethod(typeof(Mod),before),
                postfix:after==null?null:new HarmonyMethod(typeof(Mod),after){priority=HarmonyLib.Priority.Last});
        }
        Hook(typeof(PlayerManager),"StartPlaceMesh",nameof(CanEnterMeshPlacement),nameof(CargoMeshStarted),typeof(GameObject),typeof(float),typeof(PlaceMeshFlags),typeof(PlaceMeshRules));
        Hook(typeof(PlayerManager),"DoPositionCheck",nameof(CargoBeforePositionCheck),nameof(CargoAfterPositionCheck));
        Hook(typeof(PlayerManager),"CalculateGhostedMeshValidPosition",nameof(CargoBeforeGhostedPositionValidation),null,typeof(RaycastHit));
        Hook(typeof(PlayerManager),"IsHitPointOutOfBounds",nameof(CargoObservePlacementHit),null,typeof(RaycastHit));
        Hook(typeof(PlayerManager),"AttemptToPlaceMesh",nameof(CargoBeforePlacementAttempt),nameof(CargoAfterPlacementAttempt));
        Hook(typeof(PlayerManager),"PlaceMeshInWorld",nameof(CargoBeforeNativePlacement),nameof(CargoAfterNativePlacement));
        Hook(typeof(PlayerManager),"ExitMeshPlacement",nameof(CargoBeforeMeshExit),nameof(CargoAfterMeshExit));
        Hook(typeof(PlayerManager),"EnterInspectGearMode",null,nameof(CargoInspectStarted),typeof(GearItem),typeof(Container),typeof(IceFishingHole),typeof(Harvestable),typeof(CookingPotItem));
        Hook(typeof(PlayerManager),"ExitInspectGearMode",nameof(CargoBeforeInspectExit),nameof(CargoAfterInspectExit),typeof(bool));
        var dropAndPlace=AccessTools.Method(typeof(GearPlacePoint),"DropAndPlaceItem",new[]{typeof(GearItem)})
            ??throw new MissingMethodException(typeof(GearPlacePoint).FullName,"DropAndPlaceItem");
        h.Patch(dropAndPlace,prefix:new HarmonyMethod(typeof(Mod),nameof(CargoBeforePlacePointDrop)),
            postfix:new HarmonyMethod(typeof(Mod),nameof(CargoAfterPlacePointDrop)){priority=HarmonyLib.Priority.Last},
            finalizer:new HarmonyMethod(typeof(Mod),nameof(CargoEndPlacePointDrop)));
        Hook(typeof(GearPlacePoint),"ItemPlaced",null,nameof(CargoAfterPlacePointItemPlaced),typeof(GearItem),typeof(GearItem));
        Hook(typeof(GearPlacePoint),"PlaceGear",null,nameof(CargoAfterPlacePointPlaceGear),typeof(GearItem),typeof(bool));
        Hook(typeof(CookingPotItem),"StartCooking",null,nameof(CargoAfterCookingStarted),typeof(GearItem));
        Hook(typeof(GearItem),"Drop",null,nameof(CargoGearDropped),typeof(int),typeof(bool),typeof(bool),typeof(bool));
        Hook(typeof(PlayerManager),"Drop",null,nameof(CargoHandDropped),typeof(GameObject),typeof(bool));
        Hook(typeof(PlayerManager),"DropRigidBody",null,nameof(CargoHandDropped),typeof(GameObject),typeof(bool));
        var releaseThrown=AccessTools.Method(typeof(PlayerManager),"ReleaseThrownObject",Type.EmptyTypes)
            ??throw new MissingMethodException(typeof(PlayerManager).FullName,"ReleaseThrownObject");
        h.Patch(releaseThrown,prefix:new HarmonyMethod(typeof(Mod),nameof(CargoBeforeThrow)),
            postfix:new HarmonyMethod(typeof(Mod),nameof(CargoAfterThrow)){priority=HarmonyLib.Priority.Last},
            finalizer:new HarmonyMethod(typeof(Mod),nameof(CargoEndThrow)));
        Hook(typeof(PlayerManager),"ReleaseFromHands",null,nameof(CargoAfterReleaseFromHands),typeof(GameObject));
        Hook(typeof(PlayerManager),"FinishInstantiateItemAtLocation",null,nameof(CargoAfterInstantiateAtLocation),typeof(GearItem),typeof(int),typeof(Vector3),typeof(bool));
        Hook(typeof(Inventory),"SpawnNewDroppedDecorationStorage",null,nameof(CargoDecorationBoxDropped),typeof(Transform),typeof(string).MakeByRefType());
        Hook(typeof(Inventory),"AddGear",nameof(CargoBeforeTransfer),nameof(CargoGearInInventory),typeof(GearItem),typeof(bool));
        Hook(typeof(Inventory),"AddDecoration",nameof(CargoBeforeTransfer),nameof(CargoDecorInInventory),typeof(DecorationItem),typeof(PlayerManager.InventoryInstantiateFlags));
        Hook(typeof(Container),"AddGear",nameof(CargoBeforeTransfer),nameof(CargoGearInContainer),typeof(GearItem));
        Hook(typeof(Container),"AddDecorationItem",nameof(CargoBeforeTransfer),nameof(CargoDecorInContainer),typeof(DecorationItem));
        Hook(typeof(PlayerManager),"set_m_ItemInHands",null,nameof(CargoInHands),typeof(GearItem));
        Hook(typeof(BreakDown),"DoBreakDown",nameof(CargoBeforeBreakdown),nameof(CargoAfterBreakdown),typeof(bool));
        var perfect=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a=>a.GetName().Name=="PerfectPlacement");
        if(perfect!=null)InstallOptionalCargoGroups(h,perfect);
    }

    static bool CargoInPlayerUse(GameObject root)
        =>OptionalCargoHeld(root) || CargoInNativeUse(root);

    internal static bool IsPlacementCollider(Collider? c)
    {
        if(c==null)return false;
        if(IsHeldSlotRiderCollider(c))return true;
        var ct=c.transform;
        if(optionalCargo.Count!=0){
            for(var p=ct;p!=null;p=p.parent){
                if(optionalCargo.ContainsKey(p.gameObject.GetInstanceID()))return true;
            }
        }
        var pm=GameManager.GetPlayerManagerComponent();
        if(pm!=null){
            if(pm.m_ProxyCollisionVolume==c)return true;
            if(pm.m_ObjectToPlace is {} ghost && ghost!=null){
                var gt=ghost.transform;
                if(ct==gt || ct.IsChildOf(gt))return true;
                if(pm.m_DecorationItemChain is {} chain){
                    for(int i=0;i<chain.Count;i++){
                        if(chain[i]?.Item is {} child && child!=null && (ct==child.transform || ct.IsChildOf(child.transform)))return true;
                    }
                }
            }
        }
        var name=c.gameObject.name;
        if(name=="PerfectPlacementProbe" || name=="PerfectPlacementFurnitureProbe" || name=="PerfectPlacementVisualShape" || name=="TraderMoving_Preview")
            return true;
        bool extPreview=false;
        CheckExternalPlacementCollider(c,ref extPreview);
        return extPreview;
    }
    static partial void CheckExternalPlacementCollider(Collider c,ref bool isPreview);

    static bool CargoInNativeUse(GameObject root)
    {
        var manager=GameManager.GetPlayerManagerComponent();
        if(manager==null || root==null)return false;
        var hand=manager.m_ItemInHands;
        if(hand!=null && hand.gameObject==root)return true;
        if(manager.m_InspectModeActive){
            var inspected=manager.GearItemBeingInspected();
            if(inspected!=null && inspected.gameObject==root)return true;
        }
        if(manager.m_ObjectToPlace==null)return false;
        if(manager.m_ObjectToPlace==root)return true;
        var chain=manager.m_DecorationItemChain;
        if(chain!=null){
            for(int i=0;i<chain.Count;i++){
                var child=chain[i].Item;
                if(child!=null && child.gameObject==root)return true;
            }
        }
        return false;
    }

    static GameObject[] CargoMeshObjects(PlayerManager manager)
    {
        var root=manager.m_ObjectToPlace;
        if(root==null || ship==null && authoredKeys.Count==0 && !retiredCargo.ContainsKey(scene))return Array.Empty<GameObject>();
        if(manager.m_ObjectToPlaceGearItem==null && manager.m_ObjectToPlaceDecorationItem==null &&
           R4CargoIdentity.Root(root)==null && !warmingDummyPots.ContainsKey(root.GetInstanceID()))
            return Array.Empty<GameObject>();
        var chain=manager.m_DecorationItemChain;
        if(manager.m_ObjectToPlaceDecorationItem==null || chain==null || chain.Count==0)return new[]{root};
        var roots=new List<GameObject>{root};
        for(int i=0;i<chain.Count;i++){
            var child=chain[i].Item;
            if(child!=null && child.gameObject!=root)roots.Add(child.gameObject);
        }
        return roots.ToArray();
    }

    static int placePointDropDepth;
    static (GameObject Root,GearPlacePoint Slot,Quaternion RelativeRotation)? placementOriginSlot,inspectOriginSlot;
    static void ClearPlacementOriginSlots(){placementOriginSlot=null;inspectOriginSlot=null;}

    static void CargoMeshStarted(PlayerManager __instance,bool __result)
    {
        if(!__result)return;
        ResetCargoPlacement();
        var roots=CargoMeshObjects(__instance);
        CaptureHeldSlotRiders(roots);
        if(__instance.m_ObjectToPlaceDecorationItem!=null && __instance.m_ObjectToPlaceGearItem==null)
            __instance.m_LastGearPlacePoint=null;
        if(__instance.m_ObjectToPlace is {} primary &&
           FindOccupyingDeckSlotOwner(primary,out var origSlot)!=null && origSlot!=null){
            placementOriginSlot=(primary,origSlot,Quaternion.Inverse(origSlot.transform.rotation)*primary.transform.rotation);
        }
        foreach(var root in roots){
            if(warmingDummyPots.TryGetValue(root.GetInstanceID(),out var wEntry))wEntry.Held=true;
            CargoPlacementStarted(root);
        }
        StartOptionalFurnitureRiders(__instance.m_ObjectToPlace);
        if((__instance.m_PlaceFlags&PlaceMeshFlags.DestroyOnCancel)==0 && PlacementShip is {} owner &&
           __instance.m_ObjectToPlace is {} primaryRoot && primaryRoot!=null &&
           FindPlacementAnchor(owner,primaryRoot,null,__instance.m_ObjectToPlaceDecorationItem!=null) is {} seeded &&
           ClassifyCargoSurface(primaryRoot.transform,seeded.Surface,0) is {Aboard:true})
            placementAnchor=seeded;
    }

    sealed record CargoMeshExit(GameObject[] Roots,bool Placed,bool DestroyOnCancel,GearPlacePoint? TargetPlacePoint,GearItem? TargetGear,CookingPotItem? DummyPot,GearItem? DummyFood);

    static void CargoBeforeMeshExit(PlayerManager __instance,out CargoMeshExit? __state)
    {
        __state=null;
        var roots=CargoMeshObjects(__instance);
        if(roots.Length==0)return;
        bool placed=__instance.m_PlacedMesh;
        bool destroyOnCancel=(__instance.m_PlaceFlags&PlaceMeshFlags.DestroyOnCancel)!=0;
        if(!placed && !destroyOnCancel && ship?.Root!=null){
            var primary=roots[0];
            if(placementOriginSlot is {} orig && orig.Root==primary && orig.Slot!=null &&
               orig.Slot.gameObject.activeInHierarchy && DeckOwner(orig.Slot.transform)!=null &&
               (orig.Slot.GetPlacedGear() is not {} beforePlaced || beforePlaced==null || beforePlaced.gameObject==primary)){
                primary.transform.SetPositionAndRotation(orig.Slot.transform.position,orig.Slot.transform.rotation*orig.RelativeRotation);
                if(primary.GetComponent<GearItem>() is {} cancelGear)cancelGear.ToggleColliders(true);
                if(primary.GetComponent<CookingPotItem>() is {} pot)pot.RestoreCachedFire();
                if(__instance.m_LastGearPlacePoint==null)__instance.m_LastGearPlacePoint=orig.Slot;
                Physics.SyncTransforms();
            }else if(warmingDummyPots.TryGetValue(primary.GetInstanceID(),out var wEntry) && IsWarmingEntryValid(wEntry)){
                var hull=ship.Root.transform;
                primary.transform.SetPositionAndRotation(hull.TransformPoint(wEntry.LocalPosition),hull.rotation*wEntry.LocalRotation);
                if(primary.GetComponent<GearItem>() is {} cancelGear)cancelGear.ToggleColliders(true);
                wEntry.Dummy.RestoreCachedFire();
                Physics.SyncTransforms();
            }
        }
        var targetSlot=placed
            ? (pendingSlotPlacement?.Root==roots[0]
                ? pendingSlotPlacement.Slot
                : (TryGetLiveSnappedSlot(__instance,roots[0],requireDeckSlot:false,out var liveExitSlot)?liveExitSlot:null))
            : null;
        var targetGear=targetSlot!=null
            ? (__instance.m_ObjectToPlaceGearItem!=null ? __instance.m_ObjectToPlaceGearItem : roots[0].GetComponent<GearItem>())
            : null;
        var dummyPot=roots[0].GetComponent<CookingPotItem>();
        if(dummyPot!=null && !dummyPot.IsDummyPot())dummyPot=null;
        var dummyFood=dummyPot?.m_GearItemBeingCooked;
        __state=new(roots,placed,destroyOnCancel,targetSlot,targetGear,dummyPot,dummyFood);
    }

    static void TrackConvertedWarmingDrop(Vector3 around,GameObject dummyGo,GearItem? dummyFood)
    {
        if(ship?.Root==null)return;
        if(dummyFood!=null){
            if(dummyFood.gameObject.activeInHierarchy && !dummyFood.IsMarkedForNextUpdateDestroy() &&
               !CargoIsStored(dummyFood.gameObject) && !CargoInPlayerUse(dummyFood.gameObject)){
                if(FindOccupyingDeckSlotOwner(dummyFood.gameObject,out _) is {} slotOwner)
                    HandOffToDeckSlot(dummyFood.gameObject,slotOwner);
                else
                    CargoWorldPlacement(dummyFood.gameObject);
                return;
            }
            ReleaseConfirmedShoreClaim(dummyFood.gameObject);
        }
        var seen=new HashSet<int>();
        void TryRegisterCooked(GearItem? gi){
            if(gi==null || gi.gameObject==dummyGo || !seen.Add(gi.gameObject.GetInstanceID()))return;
            if(!gi.gameObject.activeInHierarchy || gi.m_DisableSerialization || gi.IsMarkedForNextUpdateDestroy() ||
               CargoIsStored(gi.gameObject) || CargoInPlayerUse(gi.gameObject) || IsRegisteredDeckCargo(gi.gameObject) ||
               FindOccupyingDeckSlotOwner(gi.gameObject,out _)!=null)return;
            if((gi.transform.position-around).sqrMagnitude<=.28f*.28f)CargoWorldPlacement(gi.gameObject);
        }
        foreach(var c in Physics.OverlapSphere(around,.28f,1<<vp_Layer.Gear,QueryTriggerInteraction.Ignore)){
            if(c!=null)TryRegisterCooked(c.GetComponentInParent<GearItem>());
        }
        if(GearManager.m_Gear is {Count:>0} list){
            for(int i=list.Count-1;i>=Math.Max(0,list.Count-8);i--)TryRegisterCooked(list[i]);
        }
    }

    static void CargoAfterMeshExit(PlayerManager __instance,CargoMeshExit? __state)
    {
        if(__state==null || (__instance.m_ObjectToPlace!=null && __instance.m_ObjectToPlace==__state.Roots[0]))return;
        for(int i=0;i<__state.Roots.Length;i++){
            var item=__state.Roots[i];
            if(item==null)continue;
            if(__state.Placed){
                if(i==0 && placementOriginSlot is {} prevOrig && prevOrig.Root==item && prevOrig.Slot!=null &&
                   prevOrig.Slot!=__state.TargetPlacePoint && prevOrig.Slot.GetPlacedGear() is {} oldGear &&
                   oldGear!=null && oldGear.gameObject==item){
                    oldGear.SetPlacePoint(null);
                    bool prevHydrating=hydratingCargo;
                    hydratingCargo=true;
                    try{prevOrig.Slot.ItemPlaced(oldGear,null);}
                    finally{hydratingCargo=prevHydrating;}
                    if(__state.TargetPlacePoint is {} dstSlot && dstSlot!=null &&
                       dstSlot.gameObject.activeInHierarchy && dstSlot.GetPlacedGear()==oldGear){
                        oldGear.SetPlacePoint(dstSlot);
                        dstSlot.UpdateAttachedFire(null,oldGear);
                    }
                }
                if(i==0 && __state.TargetPlacePoint is {} slot && slot!=null && __state.TargetGear is {} gear &&
                   gear!=null && gear.gameObject==item && !CargoIsStored(item)){
                    var slotOwner=DeckOwner(slot.transform);
                    if(ship!=null && (slotOwner!=null || IsInsideEnclosedCabin(ship,slot.gameObject)) && slot.gameObject.activeInHierarchy){
                        if(FindOccupyingDeckSlotOwner(item,out var oldSlot)!=null && oldSlot!=null &&
                           oldSlot!=slot && oldSlot.GetPlacedGear()==gear){
                            gear.SetPlacePoint(null);
                            bool prevHydrating=hydratingCargo;
                            hydratingCargo=true;
                            try{oldSlot.ItemPlaced(gear,null);}
                            finally{hydratingCargo=prevHydrating;}
                        }
                        if((slot.GetPlacedGear()==null || slot.GetPlacedGear()==gear) && CanSlotAcceptGear(slot,gear) &&
                           (gear.transform.position-slot.transform.position).sqrMagnitude<=.25f*.25f){
                            EnsureSlotGearAttachedAndReady(slot,gear,gear.transform.rotation);
                            Physics.SyncTransforms();
                        }
                    }
                    if(FindOccupyingDeckSlotOwner(item,out var occSlot) is {} confirmedOwner){
                        HandOffToDeckSlot(item,confirmedOwner);
                        if(occSlot!=null && occSlot.GetPlacedGear() is {} actualOcc && actualOcc!=null && actualOcc.gameObject!=item)
                            HandOffToDeckSlot(actualOcc.gameObject,confirmedOwner);
                        ReleaseConfirmedShoreClaim(item);
                        continue;
                    }
                }
                if(i==0 && __state.DummyPot is {} dPot && dPot!=null){
                    if(!CargoIsStored(item) && dPot.m_GearItemBeingCooked is {} dFood && dFood!=null){
                        if(!TryTrackWarmingDummyPot(dPot,dFood))
                            ReleaseConfirmedShoreClaim(dFood.gameObject);
                    }else{
                        RemoveWarmingDummyPot(item.GetInstanceID(),releaseClaim:true);
                        ReleaseAboardEmitters(item);
                        TrackConvertedWarmingDrop(item.transform.position,item,__state.DummyFood);
                    }
                    continue;
                }
                if(item==placementCommitted)FinishConfirmedPlacement(item);
                else if(!CommitPlacement(item,i==0?pendingPlacement??placementAnchor:null))
                    CargoConfirmedMeshWorldPlacement(item);
                ReleaseConfirmedShoreClaim(item);
            }else if(i==0 && __state.DestroyOnCancel){
                RemoveWarmingDummyPot(item.GetInstanceID(),releaseClaim:true);
                CargoLifted(item);
            }else{
                if(i==0 && !CargoIsStored(item) && !CargoInPlayerUse(item) &&
                   placementOriginSlot is {} orig && orig.Root==item && orig.Slot!=null &&
                   orig.Slot.gameObject.activeInHierarchy && DeckOwner(orig.Slot.transform) is {} origOwner &&
                   item.GetComponent<GearItem>() is {} origGear && origGear!=null &&
                   (orig.Slot.GetPlacedGear() is not {} cancelPlaced || cancelPlaced==null || cancelPlaced.gameObject==item)){
                    EnsureSlotGearAttachedAndReady(orig.Slot,origGear,orig.Slot.transform.rotation*orig.RelativeRotation);
                    HandOffToDeckSlot(item,origOwner);
                    Physics.SyncTransforms();
                    continue;
                }
                if(i==0 && __state.DummyPot is {} cancelDummy && cancelDummy!=null){
                    if(!CargoIsStored(item) && cancelDummy.m_GearItemBeingCooked is {} cancelFood && cancelFood!=null &&
                       warmingDummyPots.TryGetValue(item.GetInstanceID(),out var wEntry) && ship?.Root!=null){
                        wEntry.Held=false;
                        var hull=ship.Root.transform;
                        item.transform.SetPositionAndRotation(hull.TransformPoint(wEntry.LocalPosition),hull.rotation*wEntry.LocalRotation);
                        if(!cancelFood.transform.IsChildOf(item.transform))
                            cancelFood.transform.SetPositionAndRotation(item.transform.position,item.transform.rotation);
                        Physics.SyncTransforms();
                    }else{
                        RemoveWarmingDummyPot(item.GetInstanceID(),releaseClaim:true);
                        ReleaseAboardEmitters(item);
                        TrackConvertedWarmingDrop(item.transform.position,item,__state.DummyFood);
                    }
                    continue;
                }
                CargoRestoreOrLift(item);
            }
        }
        SettlePendingOptionalCargo(__state.Roots[0],__state.Placed);
        FinishHeldSlotRiders();
        ResetCargoPlacement();
        FinishOrphanedOptionalCargo(__state.Placed);
    }

    static void CargoInspectStarted(PlayerManager __instance,GearItem __0)
    {
        if(ship==null || !__instance.m_InspectModeActive)return;
        var inspected=__instance.GearItemBeingInspected();
        if(inspected==null)return;
        if(inspected.GetComponent<Rigidbody>() is {} rb && rb!=null && rb.isKinematic && rb.interpolation!=RigidbodyInterpolation.None)
            rb.interpolation=RigidbodyInterpolation.None;
        inspectOriginSlot=null;
        if(FindOccupyingDeckSlotOwner(inspected.gameObject,out var origSlot)!=null && origSlot!=null){
            var restoreRot=__instance.m_RestoreWorldRotation;
            var origRot=Quaternion.Dot(restoreRot,restoreRot)>1e-6f ? restoreRot : inspected.transform.rotation;
            inspectOriginSlot=(inspected.gameObject,origSlot,Quaternion.Inverse(origSlot.transform.rotation)*origRot);
        }
        CargoPlacementStarted(inspected.gameObject);
    }

    static void CargoBeforeInspectExit(PlayerManager __instance,out GameObject? __state)
    {
        var gear=ship!=null && __instance.m_InspectModeActive?__instance.GearItemBeingInspected():null;
        __state=gear!=null?gear.gameObject:null;
        if(gear==null || CargoIsStored(gear.gameObject) || __instance.m_CachedParent!=null)return;
        if(inspectOriginSlot is {} orig && orig.Root==gear.gameObject && orig.Slot!=null &&
           orig.Slot.gameObject.activeInHierarchy && DeckOwner(orig.Slot.transform)!=null){
            if(orig.Slot.GetPlacedGear() is {} hostGear && hostGear!=null &&
               hostGear.m_CookingPotItem is {} hostPot && hostPot!=null &&
               hostPot.m_GearItemBeingCooked is {} hostFood && hostFood!=null &&
               hostFood.gameObject==gear.gameObject){
                __instance.m_RestoreWorldPosition=hostGear.transform.position;
                __instance.m_RestoreWorldRotation=hostGear.transform.rotation;
            }else if(orig.Slot.GetPlacedGear() is not {} inspPlaced || inspPlaced==null || inspPlaced.gameObject==gear.gameObject){
                __instance.m_RestoreWorldPosition=orig.Slot.transform.position;
                __instance.m_RestoreWorldRotation=orig.Slot.transform.rotation*orig.RelativeRotation;
            }
            return;
        }
        if(warmingDummyPots.Count>0){
            foreach(var entry in warmingDummyPots.Values){
                if(IsWarmingEntryValid(entry) && entry.Food.gameObject==gear.gameObject){
                    __instance.m_RestoreWorldPosition=entry.Dummy.transform.position;
                    __instance.m_RestoreWorldRotation=entry.Dummy.transform.rotation;
                    return;
                }
            }
        }
        if(ship is {Root:{} hullRoot} && hullRoot!=null &&
           deckItems.TryGetValue(gear.gameObject.GetInstanceID(),out var heldItem) &&
           heldItem.Held && heldItem.Root==gear.gameObject){
            var hull=hullRoot.transform;
            __instance.m_RestoreWorldPosition=hull.TransformPoint(heldItem.LocalPosition);
            __instance.m_RestoreWorldRotation=hull.rotation*heldItem.LocalRotation;
        }
    }

    static void CargoAfterInspectExit(PlayerManager __instance,GameObject? __state)
    {
        if(__instance.m_InspectModeActive)return;
        var origin=inspectOriginSlot;
        inspectOriginSlot=null;
        if(__state==null)return;
        if(!CargoIsStored(__state) && !CargoInPlayerUse(__state) &&
           origin is {} orig && orig.Root==__state && orig.Slot!=null &&
           orig.Slot.gameObject.activeInHierarchy && DeckOwner(orig.Slot.transform) is {} slotOwner){
            if(orig.Slot.GetPlacedGear() is {} hostGear && hostGear!=null &&
               hostGear.m_CookingPotItem is {} hostPot && hostPot!=null &&
               hostPot.m_GearItemBeingCooked is {} hostFood && hostFood!=null &&
               hostFood.gameObject==__state){
                if(!__state.transform.IsChildOf(hostGear.transform))
                    __state.transform.SetPositionAndRotation(hostGear.transform.position,hostGear.transform.rotation);
                HandOffToDeckSlot(hostGear.gameObject,slotOwner);
                Physics.SyncTransforms();
                return;
            }
            if(__state.GetComponent<GearItem>() is {} inspectGear && inspectGear!=null &&
               (orig.Slot.GetPlacedGear() is not {} inspPlaced || inspPlaced==null || inspPlaced.gameObject==__state)){
                EnsureSlotGearAttachedAndReady(orig.Slot,inspectGear,orig.Slot.transform.rotation*orig.RelativeRotation);
                HandOffToDeckSlot(__state,slotOwner);
                Physics.SyncTransforms();
                return;
            }
        }
        if(!CargoIsStored(__state) && !CargoInPlayerUse(__state) && warmingDummyPots.Count>0){
            foreach(var entry in warmingDummyPots.Values){
                if(IsWarmingEntryValid(entry) && entry.Food.gameObject==__state){
                    if(!__state.transform.IsChildOf(entry.Dummy.transform))
                        __state.transform.SetPositionAndRotation(entry.Dummy.transform.position,entry.Dummy.transform.rotation);
                    Physics.SyncTransforms();
                    return;
                }
            }
        }
        CargoRestoreOrLift(__state);
    }

    static void CargoBeforePlacePointDrop() => placePointDropDepth++;
    static void CargoEndPlacePointDrop(){ if(placePointDropDepth>0)placePointDropDepth--; }
    static void CargoAfterPlacePointDrop(GearPlacePoint __instance,GearItem? __0)
    {
        if(ship==null || hydratingCargo)return;
        SyncDeckPlacePointAfterChange(__instance,null);
        if(__0!=null && !CargoIsStored(__0.gameObject) && !CargoInPlayerUse(__0.gameObject) &&
           FindOccupyingDeckSlotOwner(__0.gameObject,out _)==null){
            if(NearCargoDeck(__0.gameObject))CargoWorldPlacement(__0.gameObject);
            else ReleaseAboardEmitters(__0.gameObject);
        }
    }
    static void CargoAfterPlacePointItemPlaced(GearPlacePoint __instance,GearItem? __0)
        => SyncDeckPlacePointAfterChange(__instance,__0);
    static void CargoAfterPlacePointPlaceGear(GearPlacePoint __instance)
        => SyncDeckPlacePointAfterChange(__instance,null);

    static void SyncDeckPlacePointAfterChange(GearPlacePoint? point,GearItem? previousGear)
    {
        if(hydratingCargo || ship==null || point==null)return;
        if(DeckOwner(point.transform) is not {} slotOwner || !R4CargoPayload.OwnedComponent(slotOwner.Root,point))return;
        var current=point.GetPlacedGear();
        if(current!=null)HandOffToDeckSlot(current.gameObject,slotOwner);
        if(previousGear!=null && previousGear!=current && previousGear.gameObject.activeInHierarchy &&
           !CargoIsStored(previousGear.gameObject) && !CargoInPlayerUse(previousGear.gameObject) &&
           FindOccupyingDeckSlotOwner(previousGear.gameObject,out _)==null){
            if(NearCargoDeck(previousGear.gameObject))CargoWorldPlacement(previousGear.gameObject);
            else ReleaseAboardEmitters(previousGear.gameObject);
        }
    }

    static void CargoAfterCookingStarted(CookingPotItem __instance,GearItem? __0)
    {
        if(hydratingCargo || ship?.Root==null || __instance==null || __0==null)return;
        if(!__instance.IsDummyPot()){
            if(FindOccupyingDeckSlotOwner(__instance.gameObject,out _) is {} potOwner)
                AdaptAboardEmitters(__0.gameObject,potOwner.Root!=null?IsInsideEnclosedCabin(ship,potOwner.Root):IsInsideEnclosedCabin(ship,__instance.gameObject));
            return;
        }
        if((FindOccupyingDeckSlotOwner(__instance.gameObject,out _) ?? FindOccupyingDeckSlotOwner(__0.gameObject,out _)) is {} slotOwner){
            RemoveWarmingDummyPot(__instance.gameObject.GetInstanceID(),releaseClaim:true);
            HandOffToDeckSlot(__instance.gameObject,slotOwner);
            return;
        }
        TryTrackWarmingDummyPot(__instance,__0);
    }

    static bool CargoIsStored(GameObject item)
    {
        if(!item.activeInHierarchy)return true;
        var gear=item.GetComponent<GearItem>();
        if(gear!=null)return gear.m_InPlayerInventory || gear.IsInsideContainer() || gear.IsMarkedForNextUpdateDestroy();
        var decor=item.GetComponent<DecorationItem>();
        var inventory=decor!=null?GameManager.GetInventoryComponent():null;
        return decor!=null && inventory!=null && inventory.DecorationInInventory(decor);
    }

    static void CargoRestoreOrLift(GameObject item)
    {
        if(CargoIsStored(item))CargoLifted(item);
        else if(!CargoInPlayerUse(item))CargoPlacementCancelled(item);
    }

    static void CargoWorldPlacement(GameObject item)
    {
        if(CargoIsStored(item))CargoLifted(item);
        else if(!CargoInPlayerUse(item))CargoPlaced(item);
    }

    static void CargoConfirmedMeshWorldPlacement(GameObject item)
    {
        if(CargoIsStored(item))CargoLifted(item);
        else if(!CargoInPlayerUse(item))CargoPlaced(item,allowDetachExternalInterior:true);
    }

    static void CargoGearDropped(GearItem? __result,bool __2)
    {
        if(__result==null)return;
        ReleaseConfirmedShoreClaim(__result.gameObject);
        if(ship==null || placePointDropDepth>0)return;
        if(__2)CargoWorldPlacement(__result.gameObject);
        else MelonCoroutines.Start(CargoAfterDropFrame(__result.gameObject,ship));
    }

    static bool CargoBeforeTransfer(Component __0)=>hydratingCargo || __0==null || CanStartMovingCargo(__0.gameObject);

    static partial void CheckMeshPlacementBlocked(ref bool blocked);
    static bool MeshPlacementBlockedByPosture(){bool b=false;CheckMeshPlacementBlocked(ref b);return b;}
    static bool CanEnterMeshPlacement(GameObject __0,ref bool __result)
    {
        if(!hydratingCargo && MeshPlacementBlockedByPosture()){__result=false;return false;}
        if(!CanStartMovingCargo(__0)){__result=false;return false;}
        return true;
    }

    static bool CanStartMovingCargo(GameObject __0)
    {
        if(hydratingCargo || !R4CargoPayload.ContainsWaitingBin(__0))return true;
        var vessel=ship;
        if(vessel?.Root==null || scene!=GameManager.m_ActiveScene)return false;
        var hull=vessel.Root.transform;
        Action KeepAboard(R4CargoPayload.PackedDecoration member,Vector3 world){
            var local=hull.InverseTransformPoint(world);
            if(!R4CabinShape.Envelope.Contains(local))local=V(vessel.Data.EntryFeet);
            var row=new R4CargoPose{Key=member.Key,Payload=member.Item.ForDeck(member.Key),Position=A(local),
                Rotation=new[]{0f,0f,0f,1f},LastWorld=A(hull.TransformPoint(local)),LastRotation=CargoArray(hull.rotation)};
            missingCargo.Add(row);
            return ()=>missingCargo.Remove(row);
        }
        hydratingCargo=true;
        try{
            if(R4CargoPayload.ReleaseWaitingCabinet(__0,KeepAboard)){
                Notice(L10n.Pick("未恢复的柜内物资已留在船上，恢复后可在原柜摆放处领取。","Pending contents stayed aboard and will appear where the cabinet stood."));
                return true;
            }
        }catch(Exception ex){MelonLogger.Warning(ex.Message);}
        finally{hydratingCargo=false;}
        Notice(L10n.Pick("柜内物资尚未转交飞艇，这次搬动已取消。","The cabinet stayed in place because its contents could not be transferred aboard."));
        return false;
    }

    static bool CargoBeforeBreakdown(BreakDown __instance,out GameObject? __state)
    {
        __state=ship==null?null:R4CargoIdentity.Root(__instance.gameObject);
        if(__state!=null && !CanStartMovingCargo(__state)){__state=null;return false;}
        return true;
    }

    static void CargoAfterBreakdown(GameObject? __state)
    {
        if(__state!=null)CargoBreakdownFinished(__state);
    }

    static int lastDropWatchFrame=-1;
    static readonly HashSet<int> droppedWatchIds=new();
    static void CargoHandDropped(GameObject __0)
    {
        if(__0!=null)ReleaseConfirmedShoreClaim(__0);
        if(ship!=null && __0!=null && __0.GetComponent<GearItem>()!=null){
            if(!CargoInPlayerUse(__0) && !CargoIsStored(__0)){
                CargoWorldPlacement(__0);
                return;
            }
            if(CargoInPlayerUse(__0)){
                int frame=Time.frameCount;
                if(frame!=lastDropWatchFrame){lastDropWatchFrame=frame;droppedWatchIds.Clear();}
                if(droppedWatchIds.Add(__0.GetInstanceID()))
                    MelonCoroutines.Start(CargoAfterDropFrame(__0,ship));
            }
        }
    }

    static int releaseThrowDepth;
    static GameObject? releasedThrownItem;
    static void CargoBeforeThrow(PlayerManager __instance,out GameObject? __state)
    {
        releaseThrowDepth++;
        releasedThrownItem=null;
        var thrown=ship!=null ? __instance.m_ThrownItem : null;
        __state=thrown!=null ? thrown.gameObject : null;
    }

    static void CargoAfterReleaseFromHands(GameObject? __result)
    {
        if(releaseThrowDepth>0 && __result!=null)releasedThrownItem=__result;
    }

    static void CargoAfterThrow(GameObject? __state)
    {
        var thrown=releasedThrownItem ?? __state;
        releasedThrownItem=null;
        if(thrown==null)return;
        ReleaseConfirmedShoreClaim(thrown);
        if(ship==null || CargoIsStored(thrown) || CargoInPlayerUse(thrown))return;
        CargoWorldPlacement(thrown);
    }

    static void CargoEndThrow()
    {
        if(releaseThrowDepth>0)releaseThrowDepth--;
        if(releaseThrowDepth==0)releasedThrownItem=null;
    }

    static void CargoAfterInstantiateAtLocation(GearItem? __0)
    {
        if(ship==null || placePointDropDepth>0 || __0==null)return;
        if(__0.m_AmmoCasingItem==null && __0.m_AmmoItem==null && __0.m_FlareGunRoundItem==null)return;
        if(__0.m_DisableSerialization || CargoIsStored(__0.gameObject) || CargoInPlayerUse(__0.gameObject) || !NearCargoDeck(__0.gameObject))return;
        ReleaseConfirmedShoreClaim(__0.gameObject);
        CargoWorldPlacement(__0.gameObject);
    }

    // Fallback when a caller drops an item before releasing hands, or for
    // non-foot drops whose caller repositions or consumes the item afterwards.
    static System.Collections.IEnumerator CargoAfterDropFrame(GameObject item,AirshipAsset owner)
    {
        yield return null;
        if(ReferenceEquals(ship,owner) && item!=null)CargoWorldPlacement(item);
    }

    static void CargoDecorationBoxDropped(DropppedDecorationStorageCustomSpawnedItem? __result)
    {
        if(__result!=null)ReleaseConfirmedShoreClaim(__result.gameObject);
        if(ship!=null && __result!=null)CargoWorldPlacement(__result.gameObject);
    }

    static void CargoGearInInventory(Inventory __instance,GearItem __0)
    {
        if(ship!=null && __0!=null && (__0.m_InPlayerInventory || __0.IsMarkedForNextUpdateDestroy() || __instance.GameObjectInInventory(__0.gameObject)))
            CargoLifted(__0.gameObject);
    }

    static void CargoDecorInInventory(Inventory __instance,DecorationItem __0)
    {
        if(__0!=null && __instance.DecorationInInventory(__0)){
            ReleaseCarriedSource(__0.gameObject);
            if(ship!=null)CargoLifted(__0.gameObject);
        }
    }

    static void CargoGearInContainer(GearItem __0)
    {
        if(ship!=null && __0!=null && __0.IsInsideContainer())CargoLifted(__0.gameObject);
    }

    static void CargoDecorInContainer(Container __instance,DecorationItem __0)
    {
        if(__0!=null && __instance.m_DecorationItems.Contains(__0)){
            ReleaseCarriedSource(__0.gameObject);
            if(ship!=null)CargoLifted(__0.gameObject);
        }
    }

    static void CargoInHands(PlayerManager __instance,GearItem? __0)
    {
        if(ship!=null && __0!=null && __instance.m_ItemInHands==__0)CargoLifted(__0.gameObject);
    }
}
