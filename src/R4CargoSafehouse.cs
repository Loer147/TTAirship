using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    internal static R4CabinEnvironment? CargoCabin => cabinEnvironment;
    internal static bool CanCloseCabinEdit => WorldReady() && scene==GameManager.m_ActiveScene
        && GameManager.GetPlayerManagerComponent()?.PlayerIsDead()==false;
}

internal sealed partial class R4CabinEnvironment
{
    internal bool CargoRoomActive => shipRoot!=null && space!=null && registeredPlayer!=null &&
        registeredPlayer.m_IndoorSpaceTrigger==space;
    internal bool ContainsCargoPoint(Vector3 world) => shipRoot!=null && R4CabinShape.Contains(shipRoot.InverseTransformPoint(world));
    internal bool IsCabinFurniture(DecorationItem item) => shipRoot!=null && item!=null && !item.transform.IsChildOf(shipRoot)
        && (Mod.IsFittedInteriorRoot(item.gameObject) || ContainsCargoPoint(item.transform.position));
    partial void LeaveCargoCustomization() => R4CargoSafehouse.Leave(this);
}

// The game caches stationary safehouse trigger colliders when placement starts.
// This hull instead owns its existing moving, shaped indoor volume.
internal static class R4CargoSafehouse
{
    static R4CabinEnvironment? editing;
    internal static bool EditingCabin=>editing?.CargoRoomActive==true;

    internal static void Install(HarmonyLib.Harmony harmony)
    {
        void Hook(Type type,string method,string? prefix=null,string? postfix=null)
        {
            var target=AccessTools.Method(type,method)??throw new MissingMethodException(type.FullName,method);
            harmony.Patch(target,prefix:prefix==null?null:new HarmonyMethod(typeof(R4CargoSafehouse),prefix),
                postfix:postfix==null?null:new HarmonyMethod(typeof(R4CargoSafehouse),postfix));
        }
        Hook(typeof(SafehouseManager),"StartCustomizing",prefix:nameof(Starting),postfix:nameof(Started));
        Hook(typeof(SafehouseManager),"InCustomizableSafehouse",postfix:nameof(CabinEligible));
        Hook(typeof(SafehouseManager),"StopCustomizing",prefix:nameof(Stopped));
        Hook(typeof(SafehouseManager),"MaybeUpdateLastSafePosition",postfix:nameof(LastSafePosition));
        Hook(typeof(SafehouseManager),"IsDecorationItemInsideSafehouse",postfix:nameof(DecorationInside));
        Hook(typeof(PlayerManager),"IsHitPointOutOfBounds",postfix:nameof(HitOutside));
        Hook(typeof(DecorationItem),"get_IsEnabled",postfix:nameof(DecorationEnabled));
        Hook(typeof(DecorationItem),"OnStartCustomization",prefix:nameof(CanHighlightDecoration));
        Hook(typeof(DecorationItem),"PerformInteraction",prefix:nameof(CanOperateDecoration));
        Hook(typeof(DecorationItem),"PerformAlternativeInteraction",prefix:nameof(CanOperateDecoration));
    }

    static void Starting()
    {
        var cabin=Mod.CargoCabin;
        editing=cabin?.CargoRoomActive==true ? cabin : null;
    }
    static void Started(SafehouseManager __instance){if(!__instance.IsCustomizing())editing=null;}
    static void CabinEligible(ref bool __result)
    {
        if(!__result && Mod.CargoCabin?.CargoRoomActive==true)__result=true;
    }

    static void Stopped() => editing=null;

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
        if(!__result && Mod.CargoCabin is { } cabin && __0!=null && __0.gameObject.activeInHierarchy)
            __result=cabin.IsCabinFurniture(__0);
    }

    static void HitOutside(PlayerManager __instance,RaycastHit __0,ref bool __result)
    {
        var cabin=Mod.CargoCabin;
        if(cabin?.CargoRoomActive!=true || (editing!=cabin && __instance.m_ObjectToPlaceDecorationItem==null))return;
        // Override just the native region-boundary test. Floor/wall categories,
        // obstacles, overlap checks and placement limits are evaluated separately.
        __result=__0.collider==null || !(cabin.ContainsCargoPoint(__0.point) ||
            cabin.ContainsCargoPoint(__0.point+__0.normal*.015f));
    }

    static void DecorationEnabled(DecorationItem __instance,ref bool __result)
    {
        if(__result && editing!=null && !editing.IsCabinFurniture(__instance))__result=false;
    }
    static bool CanHighlightDecoration(DecorationItem __instance)=>editing==null || editing.IsCabinFurniture(__instance);

    static bool CanOperateDecoration(DecorationItem __instance,ref bool __result)
    {
        if(editing==null || editing.IsCabinFurniture(__instance))return true;
        __result=false;
        return false;
    }
}
