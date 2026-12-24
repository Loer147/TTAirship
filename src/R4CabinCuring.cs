using HarmonyLib;
using Il2Cpp;
using UnityEngine;
using static TTAirship.AirshipAsset;

namespace TTAirship;

internal sealed class EvolutionTransfer
{
    internal readonly GearItem RawGear;
    internal readonly GameObject RawRoot;
    internal int RawId;
    internal bool WasDeck;
    internal Vector3 LocalPos;
    internal Quaternion LocalRot;
    internal Vector3 RawWorldPos;
    internal R4CargoKey? SupportKey;
    internal float[]? SupportPosition;
    internal Collider? Surface;
    internal GameObject? SupportRoot;
    internal int SupportId;
    internal bool WasInspected;
    internal string TargetName = "";
    internal IntPtr LastTailPtr;

    internal EvolutionTransfer(GearItem rawGear, GameObject rawRoot)
    {
        RawGear = rawGear;
        RawRoot = rawRoot;
    }
}

internal static class R4CabinCuring
{
    internal static readonly R4Presentation Guard = new("舱内物品风干");

    internal static void Install(HarmonyLib.Harmony harmony)
    {
        var indoorCheck = R4GearCompat.ResolveHarmonyTarget(
            typeof(EvolveItem),
            nameof(EvolveItem.ObjectInIndoorTrigger),
            Type.EmptyTypes);
        harmony.Patch(
            indoorCheck,
            postfix: new HarmonyMethod(typeof(R4CabinCuring), nameof(AfterObjectInIndoorTrigger)));

        var evolveUpdate = R4GearCompat.ResolveHarmonyTarget(
            typeof(EvolveItem),
            nameof(EvolveItem.Update),
            Type.EmptyTypes);
        harmony.Patch(
            evolveUpdate,
            prefix: new HarmonyMethod(typeof(R4CabinCuring), nameof(BeforeEvolveUpdate)) { priority = HarmonyLib.Priority.First });

        var evolveDeserialize = R4GearCompat.ResolveHarmonyTarget(
            typeof(EvolveItem),
            nameof(EvolveItem.Deserialize),
            new[] { typeof(string) });
        harmony.Patch(
            evolveDeserialize,
            prefix: new HarmonyMethod(typeof(R4CabinCuring), nameof(BeforeEvolveDeserialize)) { priority = HarmonyLib.Priority.First },
            finalizer: new HarmonyMethod(typeof(R4CabinCuring), nameof(EndEvolveDeserialize)));

        var evolve = R4GearCompat.ResolveHarmonyTarget(
            typeof(EvolveItem),
            nameof(EvolveItem.DoEvolution),
            Type.EmptyTypes);
        harmony.Patch(
            evolve,
            prefix: new HarmonyMethod(typeof(R4CabinCuring), nameof(BeforeDoEvolution)) { priority = HarmonyLib.Priority.First },
            postfix: new HarmonyMethod(typeof(R4CabinCuring), nameof(AfterDoEvolution)));
    }

    static bool BeforeEvolveUpdate(EvolveItem __instance)
    {
        if (!Guard.Ready) return true;
        try
        {
            if (Mod.ShouldDeferCabinEvolution(__instance))
                return false;
        }
        catch (Exception ex)
        {
            Guard.Failed(ex);
        }
        return true;
    }

    static void BeforeEvolveDeserialize(EvolveItem __instance, out (bool Clamped, float SavedDays) __state)
    {
        __state = default;
        if (!Guard.Ready) return;
        try
        {
            if (Mod.ShouldDeferCabinEvolution(__instance))
            {
                __state = (true, __instance.m_TimeToEvolveGameDays);
                __instance.m_TimeToEvolveGameDays = 1e9f;
            }
        }
        catch (Exception ex)
        {
            Guard.Failed(ex);
        }
    }

    static void EndEvolveDeserialize(EvolveItem __instance, (bool Clamped, float SavedDays) __state)
    {
        if (!__state.Clamped || __instance == null) return;
        try
        {
            __instance.m_TimeToEvolveGameDays = __state.SavedDays;
        }
        catch (Exception ex)
        {
            Guard.Failed(ex);
        }
    }

    static void AfterObjectInIndoorTrigger(EvolveItem __instance, ref bool __result)
    {
        if (__result || !Guard.Ready) return;
        try
        {
            if (Mod.IsCabinCuringItem(__instance))
                __result = true;
        }
        catch (Exception ex)
        {
            Guard.Failed(ex);
        }
    }

    static bool BeforeDoEvolution(EvolveItem __instance, out EvolutionTransfer? __state)
    {
        __state = null;
        if (!Guard.Ready) return true;
        try
        {
            if (Mod.ShouldDeferCabinEvolution(__instance))
                return false;
            __state = Mod.CaptureEvolutionTransfer(__instance);
        }
        catch (Exception ex)
        {
            Guard.Failed(ex);
        }
        return true;
    }

    static void AfterDoEvolution(EvolveItem __instance, EvolutionTransfer? __state)
    {
        if (__state == null || !Guard.Ready) return;
        try
        {
            Mod.CompleteEvolutionTransfer(__state);
        }
        catch (Exception ex)
        {
            Guard.Failed(ex);
        }
    }
}

public sealed partial class Mod
{
    internal static bool IsCabinCuringItem(EvolveItem? item)
    {
        if (!ready || faulted || vaultReadOnlyMode || item == null) return false;
        var gear = item.m_GearItem;
        if (gear == null) gear = item.GetComponent<GearItem>();
        if (gear == null || gear.gameObject == null || !gear.gameObject.activeInHierarchy ||
            gear.m_InPlayerInventory || gear.m_InsideContainer || gear.m_IsInSatchel)
            return false;
        if (hydratingCargo && hydratingCabinCuringPose) return true;
        if (voyage.Passage != null) return false;

        var hull = ship ?? signalDescent?.Hull;
        if (hull?.Root == null || !hull.Root.activeInHierarchy || scene != GameManager.m_ActiveScene)
        {
            bool inSavedCabin = false;
            CheckSavedParkedCabinCuring(item.transform.position, ref inSavedCabin);
            return inSavedCabin;
        }

        R4CabinShape.Prepare(hull.Data);
        var local = hull.Root.transform.InverseTransformPoint(item.transform.position);
        if (R4CabinShape.ContainsCabinCargo(local)) return true;

        var root = R4CargoIdentity.Root(gear.gameObject);
        return root != null && deckItems.TryGetValue(root.GetInstanceID(), out var deck) &&
               deck.Held && R4CabinShape.ContainsCabinCargo(deck.LocalPosition);
    }

    static partial void CheckSavedParkedCabinCuring(Vector3 worldPos, ref bool inSavedCabin);

    internal static bool ShouldDeferCabinEvolution(EvolveItem? item)
    {
        if (!ready || faulted || vaultReadOnlyMode) return false;
        if (!hydratingCargo && !cargoRestorePending && signalDescent == null &&
            !SaveGameSystem.IsRestoreInProgress() &&
            ship?.Root != null && ship.Root.activeInHierarchy && scene == GameManager.m_ActiveScene)
            return false;
        return IsCabinCuringItem(item);
    }

    internal static EvolutionTransfer? CaptureEvolutionTransfer(EvolveItem? item)
    {
        if (!ready || faulted || vaultReadOnlyMode || ship?.Root == null || scene != GameManager.m_ActiveScene || voyage.Passage != null)
            return null;
        var rawGear = item != null ? item.m_GearItem : null;
        if (rawGear == null || rawGear.gameObject == null || rawGear.m_InPlayerInventory || rawGear.m_InsideContainer || rawGear.m_IsInSatchel)
            return null;

        var rawRoot = R4CargoIdentity.Root(rawGear.gameObject) ?? rawGear.gameObject;
        int rawId = rawRoot.GetInstanceID();
        bool inDeck = deckItems.TryGetValue(rawId, out var oldDeck);
        bool inSettling = settlingCargo.ContainsKey(rawId);
        if (!inDeck && !inSettling) return null;

        var list = GearManager.m_Gear;
        IntPtr lastTailPtr = IntPtr.Zero;
        if (list != null)
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var candidate = list[i];
                if (candidate != null && candidate.Pointer != rawGear.Pointer)
                {
                    lastTailPtr = candidate.Pointer;
                    break;
                }
            }
        }

        var pm = GameManager.GetPlayerManagerComponent();
        bool wasInspected = pm != null && pm.m_InspectModeActive &&
                            pm.GearItemBeingInspected() is { } curInspected &&
                            curInspected != null && curInspected.Pointer == rawGear.Pointer;

        string targetName = item!.m_GearItemToBecome != null ? item.m_GearItemToBecome.name : "";
        return new EvolutionTransfer(rawGear, rawRoot)
        {
            RawId = rawId,
            WasDeck = inDeck,
            LocalPos = oldDeck != null ? oldDeck.LocalPosition : ship.Root.transform.InverseTransformPoint(rawRoot.transform.position),
            LocalRot = oldDeck != null ? oldDeck.LocalRotation : Quaternion.Inverse(ship.Root.transform.rotation) * rawRoot.transform.rotation,
            RawWorldPos = rawRoot.transform.position,
            SupportKey = oldDeck?.Pose.SupportKey,
            SupportPosition = oldDeck?.Pose.SupportPosition,
            Surface = oldDeck?.Surface,
            SupportRoot = oldDeck?.SupportRoot,
            SupportId = oldDeck?.SupportId ?? 0,
            WasInspected = wasInspected,
            TargetName = StripCloneSuffix(targetName),
            LastTailPtr = lastTailPtr,
        };
    }

    internal static void CompleteEvolutionTransfer(EvolutionTransfer transfer)
    {
        if (ship?.Root == null || scene != GameManager.m_ActiveScene || voyage.Passage != null) return;

        var pm = GameManager.GetPlayerManagerComponent();
        GearItem? driedGear = null;
        if (transfer.WasInspected && pm != null && pm.m_InspectModeActive &&
            pm.GearItemBeingInspected() is { } inspected && inspected != null &&
            inspected.Pointer != transfer.RawGear.Pointer &&
            (transfer.TargetName.Length == 0 ||
             string.Equals(StripCloneSuffix(inspected.name), transfer.TargetName, StringComparison.OrdinalIgnoreCase)))
        {
            driedGear = inspected;
        }
        else
        {
            driedGear = FindEvolvedGear(transfer);
        }

        settlingCargo.Remove(transfer.RawId);
        looseProps.Remove(transfer.RawId);
        if (deckItems.TryGetValue(transfer.RawId, out var oldEntry))
            ForgetStanding(transfer.RawId, oldEntry);

        if (driedGear == null || driedGear.gameObject == null || driedGear.m_InPlayerInventory || driedGear.m_InsideContainer)
            return;

        var driedRoot = R4CargoIdentity.Root(driedGear.gameObject) ?? driedGear.gameObject;
        if (IsGearInDeckSlot(driedRoot)) return;

        if (!transfer.WasDeck)
        {
            CargoPlaced(driedRoot);
            return;
        }

        var worldPos = ship.Root.transform.TransformPoint(transfer.LocalPos);
        var worldRot = ship.Root.transform.rotation * transfer.LocalRot;
        bool nowInspecting = pm != null && pm.m_InspectModeActive &&
                             pm.GearItemBeingInspected() is { } curInspect &&
                             curInspect != null && curInspect.Pointer == driedGear.Pointer;
        if (!nowInspecting)
            driedRoot.transform.SetPositionAndRotation(worldPos, worldRot);

        if (!R4CargoIdentity.TryDescribe(driedRoot, true, out var newKey)) return;
        RecoverAuthoredPath(newKey);
        RememberCargoClaim(newKey);
        var pose = new R4CargoPose
        {
            Key = newKey,
            Position = A(transfer.LocalPos),
            Rotation = CargoArray(transfer.LocalRot),
            LastWorld = A(worldPos),
            LastRotation = CargoArray(worldRot),
            SupportKey = transfer.SupportKey,
            SupportPosition = transfer.SupportPosition,
        };
        var attached = AttachCargo(driedRoot, pose);
        attached.Surface = transfer.Surface;
        attached.SupportRoot = transfer.SupportRoot;
        attached.SupportId = transfer.SupportId;
        if (attached.Surface == null)
            RestoreSupport(attached);
        if (nowInspecting)
            attached.Held = true;
    }

    static GearItem? FindEvolvedGear(EvolutionTransfer transfer)
    {
        var list = GearManager.m_Gear;
        if (list == null || list.Count == 0) return null;

        GearItem? bestAfterTail = null;
        float bestAfterDist = 0.25f;
        GearItem? bestAny = null;
        float bestAnyDist = 0.25f;
        bool seenTail = transfer.LastTailPtr == IntPtr.Zero;

        for (int i = 0; i < list.Count; i++)
        {
            var g = list[i];
            if (g == null) continue;
            bool afterTail = seenTail;
            if (!seenTail && g.Pointer == transfer.LastTailPtr) seenTail = true;
            if (g.Pointer == transfer.RawGear.Pointer || g.gameObject == null || !g.gameObject.activeInHierarchy ||
                g.m_InPlayerInventory || g.m_InsideContainer || g.m_IsInSatchel)
                continue;
            var root = R4CargoIdentity.Root(g.gameObject) ?? g.gameObject;
            if (deckItems.ContainsKey(root.GetInstanceID())) continue;
            if (transfer.TargetName.Length > 0 &&
                !string.Equals(StripCloneSuffix(g.name), transfer.TargetName, StringComparison.OrdinalIgnoreCase))
                continue;

            float distSq = (g.transform.position - transfer.RawWorldPos).sqrMagnitude;
            if (distSq > 0.25f) continue;

            if (afterTail && distSq <= bestAfterDist)
            {
                bestAfterDist = distSq;
                bestAfterTail = g;
            }
            if (distSq <= bestAnyDist)
            {
                bestAnyDist = distSq;
                bestAny = g;
            }
        }
        return bestAfterTail ?? bestAny;
    }

    static string StripCloneSuffix(string name)
        => name.EndsWith("(Clone)", StringComparison.Ordinal) ? name[..^7] : name;
}
