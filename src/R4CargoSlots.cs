using System.Runtime.CompilerServices;
using Il2Cpp;
using Il2CppTLD.PDID;
using UnityEngine;
using static TTAirship.AirshipAsset;
using UObject = UnityEngine.Object;

namespace TTAirship;

public sealed partial class Mod
{
    // Cache the fixed sockets of this deck registration. Read the occupant every move:
    // the game may replace a pot, inspect it, or pick it up between two flight frames.
    sealed class CargoSocket
    {
        internal readonly GearPlacePoint Point;
        internal GearItem? Gear;
        internal Vector3 Offset,LastPosition;
        internal Quaternion Rotation,LastRotation;
        internal CargoSocket(GearPlacePoint point)=>Point=point;
    }
    sealed record HeldSlotRider(GameObject FurnitureRoot,GearPlacePoint Slot,GearItem Gear,Vector3 LocalPosition,Quaternion LocalRotation);
    sealed class WarmingDummyEntry
    {
        internal readonly CookingPotItem Dummy;
        internal readonly GearItem Food;
        internal R4CargoKey FoodKey;
        internal Vector3 LocalPosition;
        internal Quaternion LocalRotation;
        internal int SupportId;
        internal R4CargoKey? SupportKey;
        internal float[]? SupportPosition;
        internal bool Held;
        internal WarmingDummyEntry(CookingPotItem dummy,GearItem food,R4CargoKey foodKey,Vector3 localPos,Quaternion localRot,
            int supportId,R4CargoKey? supportKey,float[]? supportPosition)
        {
            Dummy=dummy;Food=food;FoodKey=foodKey;LocalPosition=localPos;LocalRotation=localRot;
            SupportId=supportId;SupportKey=supportKey;SupportPosition=supportPosition;
        }
    }
    sealed record HeldWarmingRider(GameObject FurnitureRoot,WarmingDummyEntry Entry,Vector3 LocalPosition,Quaternion LocalRotation);

    sealed class DeckSlotCache
    {
        internal readonly CargoSocket[] Sockets;
        internal readonly CookingPotItem[] Pots;
        internal DeckSlotCache(GameObject root)
        {
            Sockets=root==null ? Array.Empty<CargoSocket>() :
                root.GetComponentsInChildren<GearPlacePoint>(true)
                    .Where(s=>s!=null && R4CargoPayload.OwnedComponent(root,s))
                    .Select(s=>new CargoSocket(s)).ToArray();
            Pots=root==null ? Array.Empty<CookingPotItem>() :
                root.GetComponentsInChildren<CookingPotItem>(true)
                    .Where(p=>p!=null && R4CargoPayload.OwnedComponent(root,p)).ToArray();
        }
    }

    static readonly ConditionalWeakTable<DeckItem,DeckSlotCache> cargoSlots=new();
    static readonly List<HeldSlotRider> heldSlotRiders=new();
    static readonly List<HeldWarmingRider> heldWarmingRiders=new();
    static readonly Dictionary<int,WarmingDummyEntry> warmingDummyPots=new();
    static readonly Dictionary<string,GameObject> savedWarmingFoodRoots=new(StringComparer.Ordinal);
    static readonly Vector3 factoryPotLocalPos=new(3.5100002f,1.2520896f,4.4800000f);
    static readonly Vector3 factoryStoveLocalPos=new(3.6180794f,0.0f,4.1900005f);

    static DeckSlotCache GetSlotCache(DeckItem item)
        => cargoSlots.GetValue(item,static i=>new DeckSlotCache(i.Root));

    static void CarrySlotContents(DeckItem item)
    {
        var slots=GetSlotCache(item).Sockets;
        if(slots.Length==0)return;
        var owner=item.Root.transform;
        foreach(var state in slots){
            var slot=state.Point;
            if(slot==null || !slot.gameObject.activeInHierarchy){state.Gear=null;continue;}
            var gear=slot.GetPlacedGear();
            if(gear==null || !gear.gameObject.activeInHierarchy || gear.m_InPlayerInventory || gear.m_InsideContainer ||
               gear.m_IsInSatchel || gear.transform.IsChildOf(owner) || CargoInPlayerUse(gear.gameObject)){
                state.Gear=null;continue;
            }
            var t=gear.transform;
            if(state.Gear!=gear || !state.LastPosition.Equals(t.position) || !state.LastRotation.Equals(t.rotation)){
                bool gearChanged=state.Gear!=gear;
                var inverse=Quaternion.Inverse(item.LastOrientation);
                var offset=inverse*(t.position-item.LastPosition);
                var destination=owner.position+owner.rotation*offset;
                // The native reference can still contain an item that was just taken off.
                float radius=Mathf.Max(slot.MIN_DIST_GEAR_PLACEMENT,.05f);
                if((destination-slot.transform.position).sqrMagnitude>radius*radius){state.Gear=null;continue;}
                if(gearChanged){
                    R4CargoPayload.StabilizePlacedSlotGear(slot,gear);
                    AdaptAboardSlotGear(item.Root,gear);
                }
                state.Gear=gear;state.Offset=offset;state.Rotation=inverse*t.rotation;
            }
            var position=owner.position+owner.rotation*state.Offset;
            var rotation=owner.rotation*state.Rotation;
            t.SetPositionAndRotation(position,rotation);
            if(gear.m_CookingPotItem is {} gearPot && gearPot!=null &&
               gearPot.m_GearItemBeingCooked is {} gearFood && gearFood!=null &&
               !gearFood.transform.IsChildOf(t) && !CargoInPlayerUse(gearFood.gameObject))
                gearFood.transform.SetPositionAndRotation(position,rotation);
            // Keep a stable local pose rather than integrating frame-by-frame rounding across a region.
            state.LastPosition=t.position;state.LastRotation=t.rotation;
        }
    }

    static IEnumerable<GearItem> NestedCargoGear(GameObject root)
    {
        var seen=new HashSet<int>();
        foreach(var slot in root.GetComponentsInChildren<GearPlacePoint>(true)){
            if(slot==null || !R4CargoPayload.OwnedComponent(root,slot))continue;
            var gear=slot.GetPlacedGear();
            if(!R4CargoPayload.IsLiveSlotOccupant(gear) || !seen.Add(gear!.gameObject.GetInstanceID()))continue;
            yield return gear;
            if(gear.m_CookingPotItem is {} gearPot && gearPot!=null &&
               gearPot.m_GearItemBeingCooked is {} gearFood && gearFood!=null &&
               seen.Add(gearFood.gameObject.GetInstanceID()))
                yield return gearFood;
        }
        foreach(var pot in root.GetComponentsInChildren<CookingPotItem>(true))
            if(pot!=null && R4CargoPayload.OwnedComponent(root,pot) &&
               pot.m_GearItemBeingCooked is {} potFood && potFood!=null &&
               seen.Add(potFood.gameObject.GetInstanceID()))
                yield return potFood;
    }

    static DeckItem? FindOccupyingDeckSlotOwner(GameObject? candidate,out GearPlacePoint? occupiedSlot)
    {
        occupiedSlot=null;
        if(candidate==null || deckItems.Count==0)return null;
        bool anyOccupied=false;
        bool TryCandidate(GameObject target,out DeckItem? foundOwner,out GearPlacePoint? foundSlot){
            foundOwner=null;foundSlot=null;
            foreach(var item in deckItems.Values){
                if(item.Root==null || item.Root==target)continue;
                var slots=GetSlotCache(item).Sockets;
                for(int i=0;i<slots.Length;i++){
                    var slot=slots[i].Point;
                    if(slot==null)continue;
                    var occ=slot.GetPlacedGear();
                    if(!R4CargoPayload.IsLiveSlotOccupant(occ))continue;
                    anyOccupied=true;
                    if(occ!.gameObject==target ||
                       (occ.m_CookingPotItem is {} occPot && occPot!=null &&
                        occPot.m_GearItemBeingCooked is {} occFood && occFood!=null &&
                        occFood.gameObject==target)){
                        foundOwner=item;foundSlot=slot;return true;
                    }
                }
            }
            return false;
        }
        if(TryCandidate(candidate,out var owner,out occupiedSlot))return owner;
        if(!anyOccupied)return null;
        var root=R4CargoIdentity.Root(candidate);
        if(root!=null && root!=candidate && TryCandidate(root,out owner,out occupiedSlot))return owner;
        return null;
    }

    static partial void CheckFastGearInDeckSlot(GameObject candidate,ref bool handled,ref bool inSlot)
    {
        handled=true;
        if(candidate==null || deckItems.Count==0)return;
        bool anyOccupied=false;
        bool Matches(GameObject target){
            foreach(var item in deckItems.Values){
                if(item.Root==null || item.Root==target)continue;
                var cache=GetSlotCache(item);
                for(int i=0;i<cache.Sockets.Length;i++){
                    var slot=cache.Sockets[i].Point;
                    if(slot==null)continue;
                    var occ=slot.GetPlacedGear();
                    if(!R4CargoPayload.IsLiveSlotOccupant(occ))continue;
                    anyOccupied=true;
                    if(occ!.gameObject==target ||
                       (occ.m_CookingPotItem is {} occPot && occPot!=null &&
                        occPot.m_GearItemBeingCooked is {} occFood && occFood!=null &&
                        occFood.gameObject==target))return true;
                }
                for(int i=0;i<cache.Pots.Length;i++){
                    var pot=cache.Pots[i];
                    if(pot==null)continue;
                    var potFood=pot.m_GearItemBeingCooked;
                    if(potFood==null)continue;
                    anyOccupied=true;
                    if(potFood.gameObject==target)return true;
                }
            }
            return false;
        }
        if(Matches(candidate)){inSlot=true;return;}
        if(!anyOccupied)return;
        var root=R4CargoIdentity.Root(candidate);
        if(root!=null && root!=candidate && Matches(root))inSlot=true;
    }

    static void HandOffToDeckSlot(GameObject? candidate,DeckItem? slotOwner=null)
    {
        if(candidate==null)return;
        var root=candidate.GetComponent<GearItem>()!=null?candidate:R4CargoIdentity.Root(candidate);
        if(root==null)return;
        ReleaseWarmingByRoot(root);
        DropStandaloneDeckTracking(root);
        if(root.GetComponent<CookingPotItem>() is {} handoffPot && handoffPot!=null &&
           handoffPot.m_GearItemBeingCooked is {} food && food!=null && food.gameObject!=root){
            ReleaseWarmingByRoot(food.gameObject);
            DropStandaloneDeckTracking(food.gameObject);
        }
        slotOwner??=FindOccupyingDeckSlotOwner(root,out _);
        if(slotOwner!=null){
            if(ship!=null){
                bool sheltered=slotOwner.Root!=null ? IsInsideEnclosedCabin(ship,slotOwner.Root) : IsInsideEnclosedCabin(ship,root);
                AdaptAboardEmitters(root,sheltered);
                if(root.GetComponent<CookingPotItem>() is {} potItem && potItem!=null &&
                   potItem.m_GearItemBeingCooked is {} potFood && potFood!=null && potFood.gameObject!=null)
                    AdaptAboardEmitters(potFood.gameObject,sheltered);
            }
            if(!slotOwner.Held && slotOwner.Root!=null && slotOwner.Root.activeInHierarchy)
                CarrySlotContents(slotOwner);
        }
    }

    static void AdaptAboardSlotGear(GameObject? ownerRoot,GearItem? gear)
    {
        if(ship==null || gear==null || gear.gameObject==null)return;
        bool sheltered=ownerRoot!=null ? IsInsideEnclosedCabin(ship,ownerRoot) : IsInsideEnclosedCabin(ship,gear.gameObject);
        AdaptAboardEmitters(gear.gameObject,sheltered);
        if(gear.m_CookingPotItem is {} pot && pot!=null &&
           pot.m_GearItemBeingCooked is {} food && food!=null && food.gameObject!=null)
            AdaptAboardEmitters(food.gameObject,sheltered);
    }

    static partial void TryHandOffDeckSlotPlacement(GameObject root,ref bool handedOff)
    {
        if(handedOff || root==null)return;
        if(FindOccupyingDeckSlotOwner(root,out _) is {} slotOwner){
            HandOffToDeckSlot(root,slotOwner);
            handedOff=true;
        }
    }

    static partial void DropDummySlotTracking(GameObject root) => DropStandaloneDeckTracking(root);

    static void DropStandaloneDeckTracking(GameObject root)
    {
        if(root.GetComponent<Rigidbody>() is {} rb && rb!=null && !rb.isKinematic)rb.isKinematic=true;
        int id=root.GetInstanceID();
        settlingCargo.Remove(id);
        looseProps.Remove(id);
        checkStandingItems.Remove(id);
        ForgetSavedCargo(root);
        if(deckItems.Remove(id,out var old)){
            old.Frozen=null;
            ReleaseCargoClaim(old.Pose.Key);
            changedSupports.Add(id);
        }
    }

    internal static bool CanSlotAcceptGear(GearPlacePoint? slot,GearItem? gear)
        => slot!=null && slot.gameObject.activeInHierarchy && gear!=null &&
           (slot.IsAllowedGearItem(gear) ||
            (slot.m_AllowAllCookingItems && (gear.m_Cookable!=null || gear.m_CookingPotItem!=null)));

    static void EnsureSlotGearAttachedAndReady(GearPlacePoint slot,GearItem gear,Quaternion desiredRotation)
    {
        gear.transform.SetPositionAndRotation(slot.transform.position,desiredRotation);
        var current=slot.GetPlacedGear();
        if(current==null){
            if(CanSlotAcceptGear(slot,gear))slot.ItemPlaced(null,gear);
        }else if(current==gear){
            gear.SetPlacePoint(slot);
            slot.UpdateAttachedFire(null,gear);
        }
        if(slot.GetPlacedGear()==gear && gear.m_CookingPotItem is {} pot && pot!=null &&
           (pot.GetGearPlacePoint()!=null || slot.m_FireToAttach!=null)){
            pot.m_CanOnlyWarmUpFood=false;
        }
        var settled=slot.GetPlacedGear()??gear;
        R4CargoPayload.StabilizePlacedSlotGear(slot,settled);
        if(DeckOwner(slot.transform) is {} slotDeckOwner)
            AdaptAboardSlotGear(slotDeckOwner.Root,settled);
        else if(ship!=null && IsInsideEnclosedCabin(ship,slot.gameObject))
            AdaptAboardSlotGear(slot.gameObject,settled);
        else if(settled!=null)
            ReleaseAboardEmitters(settled.gameObject);
    }

    static partial void PruneNestedDeckItems()
    {
        if(deckItems.Count<2)return;
        List<(GameObject Target,DeckItem Owner)>? toPrune=null;
        foreach(var owner in deckItems.Values){
            if(owner.Root==null)continue;
            var cache=GetSlotCache(owner);
            if(cache.Sockets.Length==0 && cache.Pots.Length==0)continue;
            for(int i=0;i<cache.Sockets.Length;i++){
                var slot=cache.Sockets[i].Point;
                if(slot==null)continue;
                var occ=slot.GetPlacedGear();
                if(!R4CargoPayload.IsLiveSlotOccupant(occ))continue;
                if(occ!.gameObject!=owner.Root &&
                   deckItems.TryGetValue(occ.gameObject.GetInstanceID(),out var nestedItem) && !nestedItem.Held){
                    (toPrune??=new()).Add((occ.gameObject,owner));
                }
                if(occ.m_CookingPotItem is {} occPot && occPot!=null &&
                   occPot.m_GearItemBeingCooked is {} occFood && occFood!=null &&
                   occFood.gameObject!=owner.Root &&
                   deckItems.TryGetValue(occFood.gameObject.GetInstanceID(),out var nestedFood) && !nestedFood.Held){
                    (toPrune??=new()).Add((occFood.gameObject,owner));
                }
            }
            for(int i=0;i<cache.Pots.Length;i++){
                var pot=cache.Pots[i];
                if(pot==null)continue;
                if(pot.m_GearItemBeingCooked is {} potFood && potFood!=null &&
                   potFood.gameObject!=owner.Root &&
                   deckItems.TryGetValue(potFood.gameObject.GetInstanceID(),out var nestedPotFood) && !nestedPotFood.Held){
                    (toPrune??=new()).Add((potFood.gameObject,owner));
                }
            }
        }
        if(toPrune==null)return;
        foreach(var (target,owner) in toPrune)
            HandOffToDeckSlot(target,owner);
    }

    static partial void TryAttachUntouchedFactoryPotToStove() => AttachUntouchedFactoryPotToStoveNow();

    internal static bool AttachUntouchedFactoryPotToStoveNow()
    {
        if(ship?.Root==null || deckItems.Count<2)return false;
        DeckItem? stoveItem=null, potItem=null;
        foreach(var item in deckItems.Values){
            if(item.Root==null || item.Held || !item.Root.activeInHierarchy || !item.Pose.OriginalMount)continue;
            if(CargoIsStored(item.Root) || CargoInPlayerUse(item.Root))continue;
            if(item.Pose.Key.InteriorId==R14Interior.FactoryStoveId &&
               (item.LocalPosition-factoryStoveLocalPos).sqrMagnitude<=.65f*.65f){
                stoveItem=item;
            }else if(item.Pose.Key.InteriorId==R14Interior.FactoryPotId &&
               (item.LocalPosition-factoryPotLocalPos).sqrMagnitude<=.22f*.22f){
                potItem=item;
            }
        }
        if(stoveItem==null || potItem==null)return false;
        var potGear=potItem.Root.GetComponent<GearItem>();
        if(potGear==null || potGear.IsAttachedToPlacePoint() || FindOccupyingDeckSlotOwner(potItem.Root,out _)!=null)return false;
        GearPlacePoint? bestSlot=null;
        float bestDistSq=.32f*.32f;
        var potPos=potItem.Root.transform.position;
        foreach(var slot in stoveItem.Root.GetComponentsInChildren<GearPlacePoint>(true)){
            if(slot==null || !slot.gameObject.activeInHierarchy || !R4CargoPayload.OwnedComponent(stoveItem.Root,slot))continue;
            if(slot.GetPlacedGear()!=null || !CanSlotAcceptGear(slot,potGear))continue;
            float dSq=(slot.transform.position-potPos).sqrMagnitude;
            if(dSq<=bestDistSq){bestDistSq=dSq;bestSlot=slot;}
        }
        if(bestSlot==null)return false;
        var desiredRot=potItem.Root.transform.rotation;
        bool prevHydrating=hydratingCargo;
        hydratingCargo=true;
        try{
            bestSlot.PlaceGear(potGear,true);
        }finally{
            hydratingCargo=prevHydrating;
        }
        if(bestSlot.GetPlacedGear()!=potGear)return false;
        potGear.transform.SetPositionAndRotation(bestSlot.transform.position,desiredRot);
        if(potGear.m_CookingPotItem is {} cpi && cpi!=null)cpi.m_CanOnlyWarmUpFood=false;
        Physics.SyncTransforms();
        HandOffToDeckSlot(potItem.Root,stoveItem);
        return true;
    }

    static bool IsWarmingEntryValid(WarmingDummyEntry e)
        => e.Dummy!=null && e.Dummy.gameObject.activeInHierarchy && e.Food!=null &&
           e.Dummy.m_GearItemBeingCooked==e.Food && !e.Food.m_InPlayerInventory &&
           !e.Food.IsInsideContainer() && !e.Food.IsMarkedForNextUpdateDestroy() &&
           FindOccupyingDeckSlotOwner(e.Dummy.gameObject,out _)==null;

    static void RemoveWarmingDummyPot(int dummyGoId,bool releaseClaim=false)
    {
        if(warmingDummyPots.Remove(dummyGoId,out var old) && releaseClaim)
            ReleaseCargoClaim(old.FoodKey);
    }

    static partial void ReleaseWarmingByRoot(GameObject root)
    {
        if(warmingDummyPots.Count==0 || root==null)return;
        int id=root.GetInstanceID();
        foreach(var kv in warmingDummyPots.ToArray()){
            if(kv.Key==id ||
               (kv.Value.Dummy!=null && kv.Value.Dummy.gameObject==root) ||
               (kv.Value.Food!=null && kv.Value.Food.gameObject==root)){
                RemoveWarmingDummyPot(kv.Key,releaseClaim:true);
            }
        }
    }

    static void ReleaseOrRecoverWarmingEntry(int dummyGoId,WarmingDummyEntry entry,bool carryFromHull=false)
    {
        if(dummyGoId!=0){
            warmingDummyPots.Remove(dummyGoId);
        }else{
            foreach(var kv in warmingDummyPots.ToArray()){
                if(ReferenceEquals(kv.Value,entry))warmingDummyPots.Remove(kv.Key);
            }
        }
        ReleaseCargoClaim(entry.FoodKey);
        if(entry.Dummy!=null)ReleaseAboardEmitters(entry.Dummy.gameObject);
        if(entry.Food==null || !entry.Food.gameObject.activeInHierarchy ||
           entry.Food.m_InPlayerInventory || entry.Food.IsInsideContainer() ||
           entry.Food.m_IsInSatchel || entry.Food.IsMarkedForNextUpdateDestroy() ||
           CargoInPlayerUse(entry.Food.gameObject)){
            if(entry.Food!=null)ReleaseAboardEmitters(entry.Food.gameObject);
            return;
        }
        entry.Food.ToggleColliders(true);
        if(FindOccupyingDeckSlotOwner(entry.Food.gameObject,out _) is {} slotOwner){
            HandOffToDeckSlot(entry.Food.gameObject,slotOwner);
            return;
        }
        if(carryFromHull && ship?.Root!=null && !entry.Held && !IsRegisteredDeckCargo(entry.Food.gameObject)){
            var hull=ship.Root.transform;
            entry.Food.transform.SetPositionAndRotation(hull.TransformPoint(entry.LocalPosition),hull.rotation*entry.LocalRotation);
            Physics.SyncTransforms();
        }
        if(!IsRegisteredDeckCargo(entry.Food.gameObject)){
            if(NearCargoDeck(entry.Food.gameObject))CargoWorldPlacement(entry.Food.gameObject);
            else ReleaseAboardEmitters(entry.Food.gameObject);
        }
    }

    static partial void CheckWarmingTracked(GameObject root,ref bool tracked)
    {
        if(tracked || warmingDummyPots.Count==0 || root==null)return;
        foreach(var e in warmingDummyPots.Values){
            if((e.Dummy!=null && e.Dummy.gameObject==root) || (e.Food!=null && e.Food.gameObject==root)){
                tracked=true;
                return;
            }
        }
    }

    static partial void CleanupWarmingDummyPots()
    {
        if(warmingDummyPots.Count==0)return;
        List<(int Id,WarmingDummyEntry Entry)>? stale=null;
        foreach(var kv in warmingDummyPots){
            if(!IsWarmingEntryValid(kv.Value))
                (stale??=new()).Add((kv.Key,kv.Value));
        }
        if(stale==null)return;
        foreach(var (id,entry) in stale)
            ReleaseOrRecoverWarmingEntry(id,entry);
    }

    static bool TryTrackWarmingDummyPot(CookingPotItem dummy,GearItem food)
    {
        if(ship?.Root==null || dummy==null || !dummy.IsDummyPot() || food==null ||
           CargoIsStored(dummy.gameObject) || food.m_InPlayerInventory ||
           food.IsInsideContainer() || food.m_IsInSatchel || food.IsMarkedForNextUpdateDestroy())
            return false;
        int dummyId=dummy.gameObject.GetInstanceID();
        deckItems.TryGetValue(food.gameObject.GetInstanceID(),out var prevFoodItem);
        warmingDummyPots.TryGetValue(dummyId,out var prevEntry);
        var contact=SupportedCargo(dummy.gameObject,false,.15f,allowCabinFallback:true);
        if(contact is not {Aboard:true} && !IsInsideEnclosedCabin(ship,dummy.gameObject)){
            RemoveWarmingDummyPot(dummyId);
            ReleaseAboardEmitters(dummy.gameObject);
            ReleaseAboardEmitters(food.gameObject);
            if(prevEntry!=null)ReleaseCargoClaim(prevEntry.FoodKey);
            else if(prevFoodItem!=null)CargoLifted(food.gameObject);
            return false;
        }
        if(!R4CargoIdentity.TryReadKeyForRemoval(food.gameObject,out var foodKey) || foodKey.Kind!="gear"){
            RemoveWarmingDummyPot(dummyId);
            ReleaseAboardEmitters(dummy.gameObject);
            ReleaseAboardEmitters(food.gameObject);
            if(prevEntry!=null)ReleaseCargoClaim(prevEntry.FoodKey);
            return false;
        }
        if(string.IsNullOrEmpty(foodKey.Id)){
            foodKey.Id=Guid.NewGuid().ToString("D");
            ObjectGuid.MaybeAttachObjectGuidAddOrReplace(food.gameObject,foodKey.Id);
        }
        food.m_ObjectGuid=food.GetComponent<ObjectGuid>();
        if(food.m_ObjectGuid==null || ObjectGuid.MaybeGetGuidFromGameObject(food.gameObject)!=foodKey.Id){
            RemoveWarmingDummyPot(dummyId);
            ReleaseAboardEmitters(dummy.gameObject);
            ReleaseAboardEmitters(food.gameObject);
            if(prevEntry!=null)ReleaseCargoClaim(prevEntry.FoodKey);
            return false;
        }
        if(prevFoodItem?.Pose.Key.InteriorId>0)foodKey.InteriorId=prevFoodItem.Pose.Key.InteriorId;
        if(dummy.GetComponent<Rigidbody>() is {} rb && rb!=null && !rb.isKinematic)rb.isKinematic=true;
        var hull=ship.Root.transform;
        var dt=dummy.transform;
        var localPos=hull.InverseTransformPoint(dt.position);
        var localRot=Quaternion.Inverse(hull.rotation)*dt.rotation;
        DeckItem? parent=contact is {Aboard:true} c ? c.Parent : null;
        if(parent==null && prevFoodItem!=null && prevFoodItem.SupportId!=0 && deckItems.TryGetValue(prevFoodItem.SupportId,out var prevSup))
            parent=prevSup;
        if(parent==null && prevEntry!=null && prevEntry.SupportId!=0 && deckItems.TryGetValue(prevEntry.SupportId,out var prevWarmSup))
            parent=prevWarmSup;
        warmingDummyPots[dummyId]=new WarmingDummyEntry(dummy,food,foodKey,localPos,localRot,
            parent?.Root.GetInstanceID()??0,parent?.Pose.Key,parent?.Pose.Position);
        DropStandaloneDeckTracking(food.gameObject);
        bool shelteredDummy=IsInsideEnclosedCabin(ship,dummy.gameObject);
        AdaptAboardEmitters(dummy.gameObject,shelteredDummy);
        AdaptAboardEmitters(food.gameObject,shelteredDummy);
        RememberCargoClaim(foodKey);
        return true;
    }

    static partial void CarryWarmingDummyPots()
    {
        if(warmingDummyPots.Count==0 || ship?.Root==null)return;
        var hull=ship.Root.transform;
        List<(int Id,WarmingDummyEntry Entry)>? stale=null;
        foreach(var kv in warmingDummyPots){
            var entry=kv.Value;
            if(!IsWarmingEntryValid(entry)){
                (stale??=new()).Add((kv.Key,entry));
                continue;
            }
            if(entry.Held || CargoInPlayerUse(entry.Dummy.gameObject))continue;
            var pos=hull.TransformPoint(entry.LocalPosition);
            var rot=hull.rotation*entry.LocalRotation;
            entry.Dummy.transform.SetPositionAndRotation(pos,rot);
            if(!entry.Food.transform.IsChildOf(entry.Dummy.transform) && !CargoInPlayerUse(entry.Food.gameObject))
                entry.Food.transform.SetPositionAndRotation(pos,rot);
        }
        if(stale==null)return;
        foreach(var (id,entry) in stale)
            ReleaseOrRecoverWarmingEntry(id,entry,carryFromHull:true);
    }

    static partial void AppendWarmingDummyManifest(List<R4CargoPose> result,bool frozen)
    {
        savedWarmingFoodRoots.Clear();
        if(warmingDummyPots.Count==0 || ship?.Root==null)return;
        foreach(var kv in warmingDummyPots.ToArray()){
            var entry=kv.Value;
            if(!IsWarmingEntryValid(entry)){
                ReleaseOrRecoverWarmingEntry(kv.Key,entry);
                continue;
            }
            if(frozen && (entry.Held || CargoInPlayerUse(entry.Dummy.gameObject))){
                ReleaseCargoClaim(entry.FoodKey);
                warmingDummyPots.Remove(kv.Key);
                continue;
            }
            if(scene!=GameManager.m_ActiveScene)continue;
            try{
                var capturedFood=R4CargoPayload.Capture(entry.Food.gameObject,entry.FoodKey);
                capturedFood.Active=true;
                var pose=new R4CargoPose{
                    Key=entry.FoodKey,
                    Position=A(entry.LocalPosition),
                    Rotation=CargoArray(entry.LocalRotation),
                    LastWorld=A(entry.Dummy.transform.position),
                    LastRotation=CargoArray(entry.Dummy.transform.rotation),
                    SupportKey=entry.SupportKey,
                    SupportPosition=entry.SupportPosition,
                    Payload=capturedFood,
                    PreferNative=false
                };
                result.Add(pose);
                savedWarmingFoodRoots[CargoToken(entry.FoodKey)]=entry.Food.gameObject;
                RememberCargoClaim(entry.FoodKey);
            }catch(Exception ex){
                ReportCargoProblem(entry.FoodKey,ex);
            }
        }
    }

    static partial void CollectWarmingSaveRoots(HashSet<int> visited,List<GameObject> output)
    {
        if(savedWarmingFoodRoots.Count==0)return;
        foreach(var kv in savedWarmingFoodRoots){
            var go=kv.Value;
            if(go==null || !savedCargoMask.ContainsKey(kv.Key))continue;
            if(visited.Add(go.GetInstanceID()))output.Add(go);
        }
    }

    static partial void CheckHeldWarmingForTravel(ref bool anyHeld)
    {
        if(anyHeld || warmingDummyPots.Count==0)return;
        foreach(var entry in warmingDummyPots.Values){
            if(entry.Held && IsWarmingEntryValid(entry)){anyHeld=true;return;}
        }
    }

    static void CaptureHeldSlotRiders(GameObject[] roots)
    {
        heldSlotRiders.Clear();
        heldWarmingRiders.Clear();
        if(ship?.Root==null || roots.Length==0)return;
        var seen=new HashSet<int>();
        var rootIds=new HashSet<int>();
        foreach(var root in roots){
            if(root==null || (!IsRegisteredDeckCargo(root) && DeckOwner(root.transform)==null && !IsInsideEnclosedCabin(ship,root)))continue;
            rootIds.Add(root.GetInstanceID());
            foreach(var slot in root.GetComponentsInChildren<GearPlacePoint>(true)){
                if(slot==null || !slot.gameObject.activeInHierarchy || !R4CargoPayload.OwnedComponent(root,slot))continue;
                var gear=slot.GetPlacedGear();
                if(gear==null || !gear.gameObject.activeInHierarchy || gear.transform.IsChildOf(root.transform))continue;
                if(CargoIsStored(gear.gameObject) || !seen.Add(gear.gameObject.GetInstanceID()))continue;
                var st=slot.transform;
                var gt=gear.transform;
                heldSlotRiders.Add(new(root,slot,gear,st.InverseTransformPoint(gt.position),Quaternion.Inverse(st.rotation)*gt.rotation));
            }
        }
        if(warmingDummyPots.Count==0)return;
        foreach(var entry in warmingDummyPots.Values){
            if(!IsWarmingEntryValid(entry) || !rootIds.Contains(entry.SupportId))continue;
            foreach(var root in roots){
                if(root==null || root.GetInstanceID()!=entry.SupportId)continue;
                var ft=root.transform;
                var dt=entry.Dummy.transform;
                entry.Held=true;
                heldWarmingRiders.Add(new(root,entry,ft.InverseTransformPoint(dt.position),Quaternion.Inverse(ft.rotation)*dt.rotation));
                break;
            }
        }
    }

    static void SyncHeldSlotRiders()
    {
        foreach(var r in heldSlotRiders){
            if(r.Slot==null || r.Gear==null || !r.Gear.gameObject.activeInHierarchy || CargoIsStored(r.Gear.gameObject))continue;
            var pos=r.Slot.transform.TransformPoint(r.LocalPosition);
            var rot=r.Slot.transform.rotation*r.LocalRotation;
            r.Gear.transform.SetPositionAndRotation(pos,rot);
            if(r.Gear.m_CookingPotItem is {} syncPot && syncPot!=null &&
               syncPot.m_GearItemBeingCooked is {} food && food!=null && !food.transform.IsChildOf(r.Gear.transform))
                food.transform.SetPositionAndRotation(pos,rot);
        }
        foreach(var w in heldWarmingRiders){
            if(w.FurnitureRoot==null || !IsWarmingEntryValid(w.Entry))continue;
            var pos=w.FurnitureRoot.transform.TransformPoint(w.LocalPosition);
            var rot=w.FurnitureRoot.transform.rotation*w.LocalRotation;
            w.Entry.Dummy.transform.SetPositionAndRotation(pos,rot);
            if(!w.Entry.Food.transform.IsChildOf(w.Entry.Dummy.transform))
                w.Entry.Food.transform.SetPositionAndRotation(pos,rot);
        }
    }

    static bool IsHeldSlotRiderCollider(Collider c)
    {
        if((heldSlotRiders.Count==0 && heldWarmingRiders.Count==0) || c==null)return false;
        var ct=c.transform;
        foreach(var r in heldSlotRiders){
            if(r.Gear==null)continue;
            var gt=r.Gear.transform;
            if(ct==gt || ct.IsChildOf(gt))return true;
            if(r.Gear.m_CookingPotItem is {} rPot && rPot!=null &&
               rPot.m_GearItemBeingCooked is {} rFood && rFood!=null){
                var ft=rFood.transform;
                if(ct==ft || ct.IsChildOf(ft))return true;
            }
        }
        foreach(var w in heldWarmingRiders){
            if(w.Entry.Dummy==null)continue;
            var dt=w.Entry.Dummy.transform;
            if(ct==dt || ct.IsChildOf(dt))return true;
            if(w.Entry.Food!=null){
                var ft=w.Entry.Food.transform;
                if(ct==ft || ct.IsChildOf(ft))return true;
            }
        }
        return false;
    }

    static void FinishHeldSlotRiders()
    {
        if(heldSlotRiders.Count==0 && heldWarmingRiders.Count==0)return;
        var riders=heldSlotRiders.ToArray();
        var warmRiders=heldWarmingRiders.ToArray();
        heldSlotRiders.Clear();
        heldWarmingRiders.Clear();
        Physics.SyncTransforms();
        foreach(var r in riders){
            if(r.Gear==null || !r.Gear.gameObject.activeInHierarchy || CargoIsStored(r.Gear.gameObject))continue;
            if(ship!=null && r.FurnitureRoot!=null && r.FurnitureRoot.activeInHierarchy && !CargoIsStored(r.FurnitureRoot) &&
               r.Slot!=null && r.Slot.gameObject.activeInHierarchy){
                var rot=r.Slot.transform.rotation*r.LocalRotation;
                EnsureSlotGearAttachedAndReady(r.Slot,r.Gear,rot);
                var pos=r.Slot.transform.TransformPoint(r.LocalPosition);
                r.Gear.transform.SetPositionAndRotation(pos,rot);
                if(r.Gear.m_CookingPotItem is {} finPot && finPot!=null &&
                   finPot.m_GearItemBeingCooked is {} food && food!=null && !food.transform.IsChildOf(r.Gear.transform))
                    food.transform.SetPositionAndRotation(pos,rot);
                if(FindOccupyingDeckSlotOwner(r.Gear.gameObject,out _) is {} confirmedOwner)
                    HandOffToDeckSlot(r.Gear.gameObject,confirmedOwner);
                else if(r.Slot.GetPlacedGear()==r.Gear && DeckOwner(r.Slot.transform) is {} owner)
                    HandOffToDeckSlot(r.Gear.gameObject,owner);
                else
                    SettleDislodgedSlotGear(r.Slot,r.Gear);
            }else{
                SettleDislodgedSlotGear(r.Slot,r.Gear);
            }
        }
        foreach(var w in warmRiders){
            w.Entry.Held=false;
            if(!IsWarmingEntryValid(w.Entry) || w.Entry.Dummy==null || w.Entry.Food==null){
                ReleaseOrRecoverWarmingEntry(0,w.Entry);
                continue;
            }
            if(ship?.Root!=null && w.FurnitureRoot!=null && w.FurnitureRoot.activeInHierarchy && !CargoIsStored(w.FurnitureRoot)){
                var pos=w.FurnitureRoot.transform.TransformPoint(w.LocalPosition);
                var rot=w.FurnitureRoot.transform.rotation*w.LocalRotation;
                w.Entry.Dummy.transform.SetPositionAndRotation(pos,rot);
                if(!w.Entry.Food.transform.IsChildOf(w.Entry.Dummy.transform))
                    w.Entry.Food.transform.SetPositionAndRotation(pos,rot);
                if(DeckOwner(w.FurnitureRoot.transform) is not {} supportOwner){
                    RemoveWarmingDummyPot(w.Entry.Dummy.gameObject.GetInstanceID(),releaseClaim:true);
                    ReleaseAboardEmitters(w.Entry.Dummy.gameObject);
                    ReleaseAboardEmitters(w.Entry.Food.gameObject);
                    continue;
                }
                var hull=ship.Root.transform;
                w.Entry.LocalPosition=hull.InverseTransformPoint(pos);
                w.Entry.LocalRotation=Quaternion.Inverse(hull.rotation)*rot;
                w.Entry.SupportId=supportOwner.Root.GetInstanceID();
                w.Entry.SupportKey=supportOwner.Pose.Key;
                w.Entry.SupportPosition=supportOwner.Pose.Position;
            }else{
                SettleDislodgedWarmingDummy(w.Entry);
            }
        }
    }

    static partial void ReleaseOwnedSlotGearToDeck(GameObject furnitureRoot)
    {
        if(ship?.Root==null || furnitureRoot==null)return;
        foreach(var slot in furnitureRoot.GetComponentsInChildren<GearPlacePoint>(true)){
            if(slot==null || !R4CargoPayload.OwnedComponent(furnitureRoot,slot))continue;
            var gear=slot.GetPlacedGear();
            if(gear==null || gear.transform.IsChildOf(furnitureRoot.transform))continue;
            SettleDislodgedSlotGear(slot,gear);
        }
        int supId=furnitureRoot.GetInstanceID();
        foreach(var kv in warmingDummyPots.ToArray()){
            if(kv.Value.SupportId==supId)SettleDislodgedWarmingDummy(kv.Key,kv.Value);
        }
    }

    static void SettleDislodgedWarmingDummy(WarmingDummyEntry entry)
        => SettleDislodgedWarmingDummy(entry.Dummy!=null?entry.Dummy.gameObject.GetInstanceID():0,entry);

    static void SettleDislodgedWarmingDummy(int dummyId,WarmingDummyEntry entry)
    {
        if(dummyId!=0)RemoveWarmingDummyPot(dummyId,releaseClaim:true);
        if(entry.Dummy==null){
            ReleaseCargoClaim(entry.FoodKey);
            return;
        }
        RemoveWarmingDummyPot(entry.Dummy.gameObject.GetInstanceID(),releaseClaim:true);
        ReleaseAboardEmitters(entry.Dummy.gameObject);
        var dummyGi=entry.Dummy.GetComponent<GearItem>();
        if(dummyGi!=null){
            SettleDislodgedSlotGear(null,dummyGi);
            return;
        }
        if(entry.Food==null){
            UObject.Destroy(entry.Dummy.gameObject);
            return;
        }
        entry.Dummy.m_GearItemBeingCooked=null;
        entry.Food.transform.SetParent(null,true);
        entry.Food.gameObject.SetActive(true);
        entry.Food.ToggleColliders(true);
        UObject.Destroy(entry.Dummy.gameObject);
        LowerDislodgedGearOntoDeck(entry.Food.gameObject);
    }

    static void SettleDislodgedSlotGear(GearPlacePoint? slot,GearItem gear)
    {
        if(slot!=null && slot.GetPlacedGear()==gear){
            gear.SetPlacePoint(null);
            bool prevHydrating=hydratingCargo;
            hydratingCargo=true;
            try{slot.ItemPlaced(gear,null);}
            finally{hydratingCargo=prevHydrating;}
        }else if(gear.IsAttachedToPlacePoint()){
            gear.SetPlacePoint(null);
        }
        GameObject? droppedGo=null;
        if(gear.m_CookingPotItem is {} pot && pot!=null && (pot.IsDummyPot() || gear.m_DisableSerialization)){
            var food=pot.m_GearItemBeingCooked;
            if(food!=null){
                pot.m_GearItemBeingCooked=null;
                food.transform.SetParent(null,true);
                food.gameObject.SetActive(true);
                food.ToggleColliders(true);
                droppedGo=food.gameObject;
            }
            gear.gameObject.SetActive(false);
            GearManager.DestroyGearObject(gear);
        }else if(gear.gameObject.activeInHierarchy && !CargoIsStored(gear.gameObject)){
            if(slot!=null && gear.transform.IsChildOf(slot.transform))gear.transform.SetParent(null,true);
            droppedGo=gear.gameObject;
        }
        if(droppedGo!=null)LowerDislodgedGearOntoDeck(droppedGo);
    }

    static void LowerDislodgedGearOntoDeck(GameObject droppedGo)
    {
        if(ship?.Root==null || CargoIsStored(droppedGo) || CargoInPlayerUse(droppedGo))return;
        Physics.SyncTransforms();
        var hit=FloorContact(droppedGo,CargoBounds(droppedGo),3.5f);
        if(hit.HasValue){
            float drop=Math.Max(0,hit.Value.Distance-.09f);
            droppedGo.transform.position+=Vector3.down*drop;
            Physics.SyncTransforms();
        }
        if(NearCargoDeck(droppedGo))CargoWorldPlacement(droppedGo);
        else ReleaseAboardEmitters(droppedGo);
    }

    static partial void ClearCargoSlotHooks()
    {
        heldSlotRiders.Clear();
        heldWarmingRiders.Clear();
        warmingDummyPots.Clear();
        savedWarmingFoodRoots.Clear();
        ClearPlacementOriginSlots();
    }
}
