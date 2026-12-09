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
        Hook(typeof(PlayerManager),"StartPlaceMesh",nameof(CanStartMovingCargo),nameof(CargoMeshStarted),typeof(GameObject),typeof(float),typeof(PlaceMeshFlags),typeof(PlaceMeshRules));
        Hook(typeof(PlayerManager),"DoPositionCheck",nameof(CargoBeforePositionCheck),nameof(CargoAfterPositionCheck));
        Hook(typeof(PlayerManager),"CalculateGhostedMeshValidPosition",nameof(CargoObservePlacementHit),null,typeof(RaycastHit));
        Hook(typeof(PlayerManager),"IsHitPointOutOfBounds",nameof(CargoObservePlacementHit),null,typeof(RaycastHit));
        Hook(typeof(PlayerManager),"AttemptToPlaceMesh",nameof(CargoBeforePlacementAttempt),nameof(CargoAfterPlacementAttempt));
        Hook(typeof(PlayerManager),"PlaceMeshInWorld",nameof(CargoBeforeNativePlacement),nameof(CargoAfterNativePlacement));
        Hook(typeof(PlayerManager),"ExitMeshPlacement",nameof(CargoBeforeMeshExit),nameof(CargoAfterMeshExit));
        Hook(typeof(PlayerManager),"EnterInspectGearMode",null,nameof(CargoInspectStarted),typeof(GearItem),typeof(Container),typeof(IceFishingHole),typeof(Harvestable),typeof(CookingPotItem));
        Hook(typeof(PlayerManager),"ExitInspectGearMode",nameof(CargoBeforeInspectExit),nameof(CargoAfterInspectExit),typeof(bool));
        Hook(typeof(GearItem),"Drop",null,nameof(CargoGearDropped),typeof(int),typeof(bool),typeof(bool),typeof(bool));
        Hook(typeof(PlayerManager),"DropRigidBody",null,nameof(CargoHandDropped),typeof(GameObject),typeof(bool));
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
        var ct=c.transform;
        if(optionalCargo.Count!=0){
            for(var p=ct;p!=null;p=p.parent){
                if(optionalCargo.ContainsKey(p.gameObject.GetInstanceID()))return true;
            }
        }
        var pm=GameManager.GetPlayerManagerComponent();
        if(pm!=null){
            if(pm.m_ProxyCollisionVolume==c)return true;
            if(pm.m_ObjectToPlace is {} ghost){
                var gt=ghost.transform;
                if(ct==gt || ct.IsChildOf(gt))return true;
                if(pm.m_DecorationItemChain is {} chain){
                    for(int i=0;i<chain.Count;i++){
                        if(chain[i]?.Item is {} child && (ct==child.transform || ct.IsChildOf(child.transform)))return true;
                    }
                }
            }
        }
        var name=c.gameObject.name;
        return name=="PerfectPlacementProbe" || name=="PerfectPlacementFurnitureProbe" || name=="PerfectPlacementVisualShape";
    }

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
        if(manager.m_ObjectToPlaceGearItem==null && manager.m_ObjectToPlaceDecorationItem==null && R4CargoIdentity.Root(root)==null)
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

    static void CargoMeshStarted(PlayerManager __instance,bool __result)
    {
        if(!__result)return;
        ResetCargoPlacement();
        foreach(var root in CargoMeshObjects(__instance))CargoPlacementStarted(root);
        StartOptionalFurnitureRiders(__instance.m_ObjectToPlace);
    }

    sealed record CargoMeshExit(GameObject[] Roots,bool Placed,bool DestroyOnCancel);

    static void CargoBeforeMeshExit(PlayerManager __instance,out CargoMeshExit? __state)
    {
        __state=null;
        var roots=CargoMeshObjects(__instance);
        if(roots.Length!=0)__state=new(roots,__instance.m_PlacedMesh,(__instance.m_PlaceFlags&PlaceMeshFlags.DestroyOnCancel)!=0);
    }

    static void CargoAfterMeshExit(PlayerManager __instance,CargoMeshExit? __state)
    {
        if(__state==null || (__instance.m_ObjectToPlace!=null && __instance.m_ObjectToPlace==__state.Roots[0]))return;
        for(int i=0;i<__state.Roots.Length;i++){
            var item=__state.Roots[i];
            if(item==null)continue;
            if(__state.Placed){
                if(item==placementCommitted)FinishConfirmedPlacement(item);
                else if(!CommitPlacement(item,i==0?pendingPlacement??placementAnchor:null))
                    CargoWorldPlacement(item);
                ReleaseConfirmedShoreClaim(item);
            }
            else if(i==0 && __state.DestroyOnCancel)CargoLifted(item);
            else CargoRestoreOrLift(item);
        }
        SettlePendingOptionalCargo(__state.Roots[0],__state.Placed);
        ResetCargoPlacement();
        FinishOrphanedOptionalCargo(__state.Placed);
    }

    static void CargoInspectStarted(PlayerManager __instance,GearItem __0)
    {
        if(ship!=null && __0!=null && __instance.m_InspectModeActive && __instance.GearItemBeingInspected()==__0)
            CargoPlacementStarted(__0.gameObject);
    }

    static void CargoBeforeInspectExit(PlayerManager __instance,out GameObject? __state)
    {
        var gear=ship!=null && __instance.m_InspectModeActive?__instance.GearItemBeingInspected():null;
        __state=gear!=null?gear.gameObject:null;
    }

    static void CargoAfterInspectExit(PlayerManager __instance,GameObject? __state)
    {
        if(__state!=null && !__instance.m_InspectModeActive)CargoRestoreOrLift(__state);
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

    static void CargoGearDropped(GearItem? __result,bool __2)
    {
        if(__result==null)return;
        ReleaseConfirmedShoreClaim(__result.gameObject);
        if(ship==null)return;
        if(__2)CargoWorldPlacement(__result.gameObject);
        else MelonCoroutines.Start(CargoAfterDropFrame(__result.gameObject,ship));
    }

    static bool CargoBeforeTransfer(Component __0)=>hydratingCargo || __0==null || CanStartMovingCargo(__0.gameObject);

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

    static void CargoHandDropped(GameObject __0)
    {
        if(__0!=null)ReleaseConfirmedShoreClaim(__0);
        if(ship!=null && __0!=null && __0.GetComponent<GearItem>()!=null)
            MelonCoroutines.Start(CargoAfterDropFrame(__0,ship));
    }

    // The native lit-item drop clears the hand only after DropRigidBody returns;
    // non-foot drops can likewise be positioned or consumed by their caller.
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
