using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    internal static R4CabinEnvironment? CargoCabin => cabinEnvironment;
    internal static bool CanCloseCabinEdit => WorldReady() && scene==GameManager.m_ActiveScene
        && GameManager.GetPlayerManagerComponent()?.PlayerIsDead()==false;
    static partial void CheckOtherInteriorActive(ref bool active);
    internal static bool IsOtherInteriorActive(){bool active=false;CheckOtherInteriorActive(ref active);return active;}
    static partial void CheckSafehouseKeyYield(ref bool yieldKey);
    internal static bool ShouldYieldSafehouseKey(){bool y=false;CheckSafehouseKeyYield(ref y);return y;}
    static partial void CheckCabinCustomizationBlocked(ref bool blocked);
    internal static bool IsCabinCustomizationBlocked(){bool b=false;CheckCabinCustomizationBlocked(ref b);return b;}
    static partial void CheckExternalPlacementPreview(GameObject? go,ref bool isPreview);
    internal static bool IsExternalPlacementPreview(GameObject? go){bool p=false;CheckExternalPlacementPreview(go,ref p);return p;}
    static partial void ResetCargoSafehouse() => R4CargoSafehouse.Reset();
}

internal sealed partial class R4CabinEnvironment
{
    internal bool CargoRoomActive => shipRoot!=null && space!=null && registeredPlayer!=null &&
        (registeredPlayer.m_IndoorSpaceTrigger==space || !Mod.IsOtherInteriorActive());
    internal bool ContainsCargoPoint(Vector3 world) => shipRoot!=null && R4CabinShape.Contains(shipRoot.InverseTransformPoint(world));
    internal bool ContainsCabinCargoPoint(Vector3 world) => shipRoot!=null && R4CabinShape.ContainsCabinCargo(shipRoot.InverseTransformPoint(world));
    internal bool IsCabinFurniture(DecorationItem item) => shipRoot!=null && item!=null && !item.transform.IsChildOf(shipRoot)
        && !Mod.IsExternallyManagedCargo(item.gameObject)
        && (Mod.IsFittedInteriorRoot(item.gameObject) || Mod.IsRegisteredDeckCargo(item.gameObject) || ContainsCabinCargoPoint(item.transform.position));
    partial void LeaveCargoCustomization() => R4CargoSafehouse.Leave(this);
}

// The game caches stationary safehouse trigger colliders when placement starts.
// This hull instead owns its existing moving, shaped indoor volume.
internal static class R4CargoSafehouse
{
    static R4CabinEnvironment? editing;
    static int lastStopFrame = -1;
    internal static int LastStopFrame => lastStopFrame;
    internal static bool EditingCabin
    {
        get
        {
            if(editing!=null && !editing.CargoRoomActive)editing=null;
            return editing!=null;
        }
    }
    internal static void Reset(){editing=null;lastStopFrame=-1;}

    internal static void Install(HarmonyLib.Harmony harmony)
    {
        void Hook(Type type,string method,string? prefix=null,string? postfix=null)
        {
            var target=AccessTools.Method(type,method)??throw new MissingMethodException(type.FullName,method);
            harmony.Patch(target,prefix:prefix==null?null:new HarmonyMethod(typeof(R4CargoSafehouse),prefix),
                postfix:postfix==null?null:new HarmonyMethod(typeof(R4CargoSafehouse),postfix));
        }
        Hook(typeof(SafehouseManager),"TryStartCustomizing",prefix:nameof(CanStartCustomizing));
        Hook(typeof(SafehouseManager),"StartCustomizing",prefix:nameof(Starting),postfix:nameof(Started));
        Hook(typeof(SafehouseManager),"InCustomizableSafehouse",postfix:nameof(CabinEligible));
        Hook(typeof(SafehouseManager),"StopCustomizing",prefix:nameof(Stopped));
        Hook(typeof(SafehouseManager),"MaybeUpdateLastSafePosition",postfix:nameof(LastSafePosition));
        Hook(typeof(SafehouseManager),"IsDecorationItemInsideSafehouse",postfix:nameof(DecorationInside));
        Hook(typeof(PlayerManager),"IsHitPointOutOfBounds",postfix:nameof(HitOutside));
        Hook(typeof(PlayerManager),"IsWall",postfix:nameof(RejectWindowGlassWall));
        Hook(typeof(DecorationItem),"get_IsEnabled",postfix:nameof(DecorationEnabled));
        Hook(typeof(DecorationItem),"OnStartCustomization",prefix:nameof(CanHighlightDecoration));
        Hook(typeof(DecorationItem),"PerformInteraction",prefix:nameof(CanOperateDecoration));
        Hook(typeof(DecorationItem),"PerformAlternativeInteraction",prefix:nameof(CanOperateDecoration));
    }

    static bool CanStartCustomizing(ref bool __result)
    {
        if(Mod.IsCabinCustomizationBlocked() || (Mod.CargoCabin?.CargoRoomActive==true && Mod.ShouldYieldSafehouseKey())){
            __result=false;
            return false;
        }
        return true;
    }

    static bool Starting()
    {
        if(Mod.IsCabinCustomizationBlocked()){editing=null;return false;}
        var cabin=Mod.CargoCabin;
        if(cabin?.CargoRoomActive==true){
            if(Mod.ShouldYieldSafehouseKey()){editing=null;return false;}
            editing=cabin;
        }else editing=null;
        return true;
    }
    static void Started(SafehouseManager __instance){if(!__instance.IsCustomizing())editing=null;}
    static void CabinEligible(ref bool __result)
    {
        if(!__result && Mod.CargoCabin?.CargoRoomActive==true)
            __result=true;
    }

    static void Stopped(){editing=null;lastStopFrame=Time.frameCount;}

    internal static void Leave(R4CabinEnvironment cabin)
    {
        if(editing!=cabin)return;
        editing=null;
        // StopCustomizing requests a survival save. During teardown the native
        // mode belongs to the departing scene and must not save into a new slot.
        if(!Mod.CanCloseCabinEdit)return;
        var manager=GameManager.GetSafehouseManager();
        if(manager!=null && manager.IsCustomizing())manager.TryStopCustomizing();
    }

    static void LastSafePosition(SafehouseManager __instance)
    {
        if(editing?.CargoRoomActive!=true)return;
        var player=GameManager.GetPlayerTransform();
        if(player==null)return;
        // Keep the exit fallback on the walkable side of the door, even as
        // the ship moves. The native property stores the player's world pose.
        Vector3 feet=player.position, body=feet+Vector3.up*.9f;
        if(editing.ContainsCargoPoint(body) && editing.ContainsCargoPoint(body+player.right*.3f)
           && editing.ContainsCargoPoint(body-player.right*.3f) && editing.ContainsCargoPoint(body+player.forward*.3f)
           && editing.ContainsCargoPoint(body-player.forward*.3f))
            __instance.LastPositionInsideInterior=feet;
    }

    static void DecorationInside(DecorationItem __0,ref bool __result)
    {
        if(!__result && Mod.CargoCabin is { CargoRoomActive: true } cabin && __0!=null && __0.gameObject.activeInHierarchy)
            __result=cabin.IsCabinFurniture(__0);
    }

    static void HitOutside(PlayerManager __instance,RaycastHit __0,ref bool __result)
    {
        var cabin=Mod.CargoCabin;
        if(cabin?.CargoRoomActive!=true || (editing!=cabin && __instance.m_ObjectToPlaceDecorationItem==null && !Mod.IsExternalPlacementPreview(__instance.m_ObjectToPlace)))return;
        // Override just the native region-boundary test. Floor/wall categories,
        // obstacles, overlap checks and placement limits are evaluated separately.
        __result=__0.collider==null || !(cabin.ContainsCabinCargoPoint(__0.point) ||
            cabin.ContainsCabinCargoPoint(__0.point+__0.normal*.025f));
    }

    static void RejectWindowGlassWall(RaycastHit __0,ref bool __result)
    {
        if(__0.collider==null)return;
        if(Mod.IsCabinWindowCollider(__0.collider)){__result=false;return;}
        if(__0.collider.name.StartsWith("COL_CAB_Cockpit_WallAndWindshield",StringComparison.Ordinal) &&
           Mod.IsCabinCockpitWindowHit(__0)){
            __result=false;return;
        }
        if(!__result && Mod.IsCabinMountableWallHit(__0))__result=true;
    }

    static bool BlockedShoreAccessToCabinFurniture(DecorationItem? item)
        => !EditingCabin && item!=null &&
           GameManager.GetSafehouseManager() is {} sh && sh.IsCustomizing() &&
           Mod.CargoCabin is { CargoRoomActive: false } parked &&
           (parked.IsCabinFurniture(item) || (Mod.IsExternallyManagedCargo(item.gameObject) && parked.ContainsCabinCargoPoint(item.transform.position)));

    static void DecorationEnabled(DecorationItem __instance,ref bool __result)
    {
        if(__result && ((EditingCabin && !editing!.IsCabinFurniture(__instance)) ||
                        BlockedShoreAccessToCabinFurniture(__instance)))__result=false;
    }
    static bool CanHighlightDecoration(DecorationItem __instance)
        => (!EditingCabin || editing!.IsCabinFurniture(__instance)) && !BlockedShoreAccessToCabinFurniture(__instance);

    static bool CanOperateDecoration(DecorationItem __instance,ref bool __result)
    {
        if((!EditingCabin || editing!.IsCabinFurniture(__instance)) && !BlockedShoreAccessToCabinFurniture(__instance))return true;
        __result=false;
        return false;
    }
}
