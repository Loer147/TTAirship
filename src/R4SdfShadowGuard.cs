extern alias Il2Cpp;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    static MeshDistanceFieldManager? activeSdfManager;
    static readonly R4Presentation sdfGuardDisplay = new("距离场阴影隔离");

    sealed class MeshDescriptorComparer : IEqualityComparer<MeshDistanceFieldManager.MeshDescriptor>
    {
        internal static readonly MeshDescriptorComparer Instance = new();

        public bool Equals(MeshDistanceFieldManager.MeshDescriptor? x, MeshDistanceFieldManager.MeshDescriptor? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null) return false;
            return x.Equals((Il2Cpp::Il2CppSystem.Object)y);
        }

        public int GetHashCode(MeshDistanceFieldManager.MeshDescriptor obj) => obj.GetHashCode();
    }

    static void InstallSdfShadowGuard(HarmonyLib.Harmony h)
    {
        var init = R4GearCompat.ResolveHarmonyTarget(
            typeof(MeshDistanceFieldManager),
            nameof(MeshDistanceFieldManager.Initialize),
            Type.EmptyTypes);
        h.Patch(
            init,
            prefix: new HarmonyMethod(typeof(Mod), nameof(BeforeSdfInitialize)),
            finalizer: new HarmonyMethod(typeof(Mod), nameof(AfterSdfInitialize)));
    }

    static void BeforeSdfInitialize(MeshDistanceFieldManager __instance, out List<Renderer>? __state)
    {
        __state = null;
        activeSdfManager = __instance;
        if (!ready || faulted || vaultReadOnlyMode || !sdfGuardDisplay.Ready) return;
        var hidden = new List<Renderer>();
        __state = hidden;
        try
        {
            SuspendRenderers(ship?.Root, hidden);
            if (standbyHull != ship) SuspendRenderers(standbyHull?.Root, hidden);
            if (signalDescent?.Hull is { } sigHull && sigHull != ship && sigHull != standbyHull)
                SuspendRenderers(sigHull.Root, hidden);
            foreach (var item in deckItems.Values)
            {
                if (item.Root != null) SuspendRenderers(item.Root, hidden);
            }
            R4TraderMoving.SuspendAboardRenderers(go => SuspendRenderers(go, hidden));
            foreach (var pending in missingCargo)
            {
                if (pending == null || (pending.NativeRegion != null && pending.NativeRegion != scene)) continue;
                var pendingGo = R4CargoIdentity.TryFindSaved(pending.Key);
                if (pendingGo != null) SuspendRenderers(pendingGo, hidden);
            }
            if (hidden.Count == 0) __state = null;
        }
        catch (Exception error)
        {
            RestoreRenderers(hidden);
            __state = null;
            sdfGuardDisplay.Failed(error);
        }
    }

    static Exception? AfterSdfInitialize(MeshDistanceFieldManager __instance, List<Renderer>? __state, Exception? __exception)
    {
        try
        {
            RestoreRenderers(__state);
        }
        catch (Exception error)
        {
            sdfGuardDisplay.Failed(error);
        }

        if (ready && !faulted && !vaultReadOnlyMode && sdfGuardDisplay.Ready)
        {
            try
            {
                activeSdfManager = __instance;
                PurgeAirshipInstances(__instance);
            }
            catch (Exception error)
            {
                sdfGuardDisplay.Failed(error);
            }
        }
        return __exception;
    }

    static void SuspendRenderers(GameObject? root, List<Renderer> hidden)
    {
        if (root == null) return;
        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            if (r == null || !r.enabled) continue;
            r.enabled = false;
            hidden.Add(r);
        }
    }

    static void RestoreRenderers(List<Renderer>? hidden)
    {
        if (hidden == null) return;
        for (int i = 0; i < hidden.Count; i++)
        {
            try
            {
                var r = hidden[i];
                if (r != null) r.enabled = true;
            }
            catch (Exception error)
            {
                sdfGuardDisplay.Failed(error);
            }
        }
    }

    internal static void PurgeAirshipFromSceneSdf()
    {
        if (!ready || faulted || vaultReadOnlyMode || !sdfGuardDisplay.Ready) return;
        try
        {
            var mgr = activeSdfManager != null
                ? activeSdfManager
                : UnityEngine.Object.FindObjectOfType<MeshDistanceFieldManager>(true);
            if (mgr == null) return;
            activeSdfManager = mgr;
            PurgeAirshipInstances(mgr);
        }
        catch (Exception error)
        {
            sdfGuardDisplay.Failed(error);
        }
    }

    static partial void NotifyCargoRestoredForShadows() => PurgeAirshipFromSceneSdf();

    static void ResetSdfShadowGuard() => activeSdfManager = null;

    static void PurgeAirshipInstances(MeshDistanceFieldManager mgr)
    {
        var list = mgr.m_GlobalSDFInstances;
        if (list == null || list.Count == 0) return;

        var shipRoot = ship != null && ship.Root != null ? ship.Root.transform : null;
        var standbyRoot = standbyHull != null && standbyHull.Root != null ? standbyHull.Root.transform : null;
        var signalRoot = signalDescent != null && signalDescent.Hull.Root != null ? signalDescent.Hull.Root.transform : null;

        int removed = 0;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var inst = list[i];
            if (inst == null) continue;
            var renderer = inst.m_Renderer;
            if (renderer == null) continue;
            var tr = renderer.transform;
            bool owned = (shipRoot != null && tr.IsChildOf(shipRoot))
                || (standbyRoot != null && tr.IsChildOf(standbyRoot))
                || (signalRoot != null && tr.IsChildOf(signalRoot))
                || DeckOwns(tr)
                || R4TraderMoving.OwnsAboardTransform(tr);
            if (owned)
            {
                list.RemoveAt(i);
                removed++;
            }
        }

        if (removed == 0) return;

        var queue = mgr.m_MeshesToUpdate;
        if (queue != null && queue.Count > 0)
        {
            var keep = new HashSet<MeshDistanceFieldManager.MeshDescriptor>(MeshDescriptorComparer.Instance);
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i]?.m_MeshDescriptor is { } desc) keep.Add(desc);
            }
            var popped = new List<MeshDistanceFieldManager.MeshDescriptor>(queue.Count);
            while (queue.Count > 0) popped.Add(queue.Pop());
            for (int i = popped.Count - 1; i >= 0; i--)
            {
                var item = popped[i];
                if (item != null && keep.Contains(item)) queue.Push(item);
            }
        }

        MelonLogger.Msg($"[TTAirship] 已从静态距离场阴影排除 {removed} 个飞艇/舱内网格。");
    }
}
