#if !TTAIRSHIP_POLICY_ONLY
extern alias Il2Cpp;
#endif
using System.Numerics;
#if !TTAIRSHIP_POLICY_ONLY
using System.Reflection;
using System.Runtime.CompilerServices;
using Il2Cpp;
using Il2CppTLD.ModularElectrolizer;
using UnityEngine;
using NativeElectrolizerList = Il2Cpp::Il2CppSystem.Collections.Generic.List<Il2CppTLD.ModularElectrolizer.AuroraModularElectrolizer>;
using NativeIntList = Il2Cpp::Il2CppSystem.Collections.Generic.List<int>;
using NativeLightSimpleList = Il2Cpp::Il2CppSystem.Collections.Generic.List<Il2Cpp.AuroraLightingSimple>;
using NativeVector3List = Il2Cpp::Il2CppSystem.Collections.Generic.List<UnityEngine.Vector3>;
#endif

namespace TTAirship;

internal readonly record struct WindShelterDecision(
    bool Sheltered,
    bool ComponentEnabled,
    bool ExternalForcesEnabled);

internal static class R4AboardParticlePolicy
{
    internal const int SimulationSpaceLocal = 0;
    internal const int SimulationSpaceWorld = 1;
    internal const int SimulationSpaceCustom = 2;

    internal static bool ShouldSwitchSimulationSpaceToLocal(int currentSpace, int activeParticles, out bool clearExisting)
    {
        if (currentSpace == SimulationSpaceWorld)
        {
            clearExisting = activeParticles > 0;
            return true;
        }
        clearExisting = false;
        return false;
    }

    internal static bool ShouldRestoreSimulationSpace(int currentSpace, int originalSpace, int activeParticles, out bool clearExisting)
    {
        if (currentSpace != originalSpace)
        {
            clearExisting = activeParticles > 0;
            return true;
        }
        clearExisting = false;
        return false;
    }

    internal static WindShelterDecision ComputeWindForceShelterState(
        bool insideEnclosedCabin,
        bool belongsToWoodStove,
        bool origComponentEnabled,
        bool origExternalForcesEnabled)
    {
        bool sheltered = insideEnclosedCabin || belongsToWoodStove;
        return sheltered
            ? new WindShelterDecision(true, false, false)
            : new WindShelterDecision(false, origComponentEnabled, origExternalForcesEnabled);
    }

    internal static void CarryWorldTrailPoints(Span<System.Numerics.Vector3> points, int validCount, Pose oldHull, Pose nextHull)
    {
        int count = Math.Min(validCount, points.Length);
        for (int i = 0; i < count; i++)
            points[i] = FlightKinematics.Carry(points[i], oldHull, nextHull);
    }

    internal static void CarryWorldTrailDirections(Span<System.Numerics.Vector3> directions, int validCount, Pose oldHull, Pose nextHull)
    {
        var deltaRot = System.Numerics.Quaternion.Normalize(nextHull.Rotation * System.Numerics.Quaternion.Inverse(oldHull.Rotation));
        int count = Math.Min(validCount, directions.Length);
        for (int i = 0; i < count; i++)
            directions[i] = System.Numerics.Vector3.Transform(directions[i], deltaRot);
    }
}

#if !TTAIRSHIP_POLICY_ONLY
internal static class R4AboardFireAndParticles
{
    sealed record ParticleRecord(ParticleSystem Ps, ParticleSystemSimulationSpace OriginalSpace);
    sealed record WindRecord(ParticleWindForce Wind, bool OrigWindEnabled, ParticleSystem? Ps, bool OrigExtEnabled, bool IsWoodStoveChild);
    sealed record FireRecord(Fire Fire, bool OrigChimneyExpected, bool OrigUseClosestChimney, SmokeTrail? OrigExternalSmokeTrail);
    sealed record LightRecord(LightTracking Light, bool OrigStaticPosition);

    sealed class ElectrolizerRecord
    {
        internal readonly AuroraModularElectrolizer Electrolizer;
        internal readonly bool OrigDynamicPosition;
        internal readonly bool ModifiedDynamic;
        internal int CachedIndex;
        internal int MappedDynamicIndex;
        internal UnityEngine.Vector3 LastArraySyncPos;

        internal ElectrolizerRecord(
            AuroraModularElectrolizer electrolizer,
            bool origDynamicPosition,
            bool modifiedDynamic,
            int cachedIndex,
            int mappedDynamicIndex,
            UnityEngine.Vector3 lastArraySyncPos)
        {
            Electrolizer = electrolizer;
            OrigDynamicPosition = origDynamicPosition;
            ModifiedDynamic = modifiedDynamic;
            CachedIndex = cachedIndex;
            MappedDynamicIndex = mappedDynamicIndex;
            LastArraySyncPos = lastArraySyncPos;
        }
    }

    sealed class AuroraSimpleRecord
    {
        internal readonly AuroraLightingSimple Light;
        internal int CachedIndex;

        internal AuroraSimpleRecord(AuroraLightingSimple light, int cachedIndex)
        {
            Light = light;
            CachedIndex = cachedIndex;
        }
    }

    sealed class AdaptedRoot
    {
        internal readonly GameObject Root;
        internal readonly ParticleRecord[] Particles;
        internal readonly WindRecord[] Winds;
        internal readonly FireRecord[] Fires;
        internal readonly LightRecord[] Lights;
        internal readonly SmokeTrail[] SmokeTrails;
        internal readonly ElectrolizerRecord[] Electrolizers;
        internal readonly AuroraSimpleRecord[] AuroraLights;
        internal List<TransformAtNight>? NightTransforms;
        internal bool LastSheltered;
        internal bool HasAuroraProps => Electrolizers.Length > 0 || AuroraLights.Length > 0;
        internal bool HasNightTransforms => NightTransforms is { Count: > 0 };

        internal AdaptedRoot(
            GameObject root,
            ParticleRecord[] particles,
            WindRecord[] winds,
            FireRecord[] fires,
            LightRecord[] lights,
            SmokeTrail[] smokeTrails,
            ElectrolizerRecord[] electrolizers,
            AuroraSimpleRecord[] auroraLights,
            List<TransformAtNight>? nightTransforms,
            bool sheltered)
        {
            Root = root;
            Particles = particles;
            Winds = winds;
            Fires = fires;
            Lights = lights;
            SmokeTrails = smokeTrails;
            Electrolizers = electrolizers;
            AuroraLights = auroraLights;
            NightTransforms = nightTransforms;
            LastSheltered = sheltered;
        }
    }

    static readonly Dictionary<int, AdaptedRoot> adaptedRoots = new();
    static readonly R4Presentation emitterDisplay = new("舱内火源与粒子适配");
    static readonly R4Presentation auroraDisplay = new("舱内极光电器适配");
    // TLD 2.61+ exposes m_DynamicPosition and m_AuroraElectrolizerDynamicPositionMapping;
    // TLD 2.58 omits both and relies on m_AuroraElectrolizerPosList + s_ForceArrayRebuild.
    static readonly PropertyInfo? electrolizerDynamicPositionProp =
        typeof(AuroraModularElectrolizer).GetProperty("m_DynamicPosition", BindingFlags.Public | BindingFlags.Instance);
    static readonly PropertyInfo? auroraDynamicMappingProp =
        typeof(AuroraManager).GetProperty("m_AuroraElectrolizerDynamicPositionMapping", BindingFlags.Public | BindingFlags.Static);
    static readonly bool hasElectrolizerDynamicMapping = auroraDynamicMappingProp != null;
    const float LegacyAuroraRebuildDistanceSqr = 16f;
    static int activeSmokeTrailRoots;
    static int activeAuroraRoots;
    static int activeNightTransformRoots;

    static bool IsOwnedByRoot(GameObject root, Component component)
        => component.transform == root.transform || R4CargoPayload.OwnedComponent(root, component);

    static bool TryGetDynamicPosition(AuroraModularElectrolizer electrolizer, out bool value)
    {
        if (electrolizerDynamicPositionProp?.GetValue(electrolizer) is bool current)
        {
            value = current;
            return true;
        }
        value = false;
        return false;
    }

    static bool TrySetDynamicPosition(AuroraModularElectrolizer electrolizer, bool value)
    {
        if (electrolizerDynamicPositionProp == null) return false;
        electrolizerDynamicPositionProp.SetValue(electrolizer, value);
        return true;
    }

    static NativeIntList? GetDynamicPositionMapping()
        => auroraDynamicMappingProp?.GetValue(null) as NativeIntList;

    static int FindElectrolizerIndex(NativeElectrolizerList? list, AuroraModularElectrolizer electrolizer, int cachedIndex)
    {
        if (list == null) return -1;
        int count = list.Count;
        if (cachedIndex >= 0 && cachedIndex < count && list[cachedIndex] == electrolizer)
            return cachedIndex;
        for (int i = 0; i < count; i++)
        {
            if (list[i] == electrolizer) return i;
        }
        return -1;
    }

    static int FindLightSimpleIndex(NativeLightSimpleList? list, AuroraLightingSimple light, int cachedIndex)
    {
        if (list == null) return -1;
        int count = list.Count;
        if (cachedIndex >= 0 && cachedIndex < count && list[cachedIndex] == light)
            return cachedIndex;
        for (int i = 0; i < count; i++)
        {
            if (list[i] == light) return i;
        }
        return -1;
    }

    static bool ContainsIndex(NativeIntList list, int index)
    {
        for (int i = 0, count = list.Count; i < count; i++)
        {
            if (list[i] == index) return true;
        }
        return false;
    }

    static void RemoveIndex(NativeIntList list, int index)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (list[i] == index) list.RemoveAt(i);
        }
    }

    static void CleanupDeadElectrolizer(
        ElectrolizerRecord rec,
        NativeElectrolizerList? list,
        ref NativeIntList? mapping,
        ref bool fetchedMapping)
    {
        int staleIndex = rec.MappedDynamicIndex;
        rec.CachedIndex = -1;
        rec.MappedDynamicIndex = -1;
        if (!hasElectrolizerDynamicMapping || staleIndex < 0 || list == null) return;
        if (staleIndex >= list.Count || list[staleIndex] != null) return;
        if (!fetchedMapping)
        {
            fetchedMapping = true;
            mapping = GetDynamicPositionMapping();
        }
        if (mapping != null)
            RemoveIndex(mapping, staleIndex);
    }

    static void CleanupDeadAuroraProps(AdaptedRoot entry)
    {
        if (entry.Electrolizers.Length == 0 || !hasElectrolizerDynamicMapping) return;
        try
        {
            var list = AuroraManager.m_AuroraElectrolizerList;
            NativeIntList? mapping = null;
            bool fetchedMapping = false;
            for (int i = 0; i < entry.Electrolizers.Length; i++)
            {
                var rec = entry.Electrolizers[i];
                if (rec.Electrolizer == null)
                    CleanupDeadElectrolizer(rec, list, ref mapping, ref fetchedMapping);
            }
        }
        catch (Exception error)
        {
            auroraDisplay.Failed(error);
        }
    }

    static void AdaptAuroraProps(
        GameObject root,
        out ElectrolizerRecord[] electrolizers,
        out AuroraSimpleRecord[] auroraLights)
    {
        electrolizers = Array.Empty<ElectrolizerRecord>();
        auroraLights = Array.Empty<AuroraSimpleRecord>();
        if (!auroraDisplay.Ready) return;
        List<ElectrolizerRecord>? eList = null;
        List<AuroraSimpleRecord>? sList = null;
        try
        {
            NativeElectrolizerList? managerElectrolizers = null;
            NativeVector3List? managerElectrolizerPos = null;
            NativeIntList? mapping = null;
            bool fetchedElectrolizerLists = false;

            foreach (var e in root.GetComponentsInChildren<AuroraModularElectrolizer>(true))
            {
                if (e == null || !IsOwnedByRoot(root, e)) continue;
                if (!fetchedElectrolizerLists)
                {
                    fetchedElectrolizerLists = true;
                    managerElectrolizers = AuroraManager.m_AuroraElectrolizerList;
                    managerElectrolizerPos = AuroraManager.m_AuroraElectrolizerPosList;
                    mapping = GetDynamicPositionMapping();
                }

                bool origDynamic = TryGetDynamicPosition(e, out bool currentDynamic) && currentDynamic;
                bool modifiedDynamic = false;
                if (!origDynamic && TrySetDynamicPosition(e, true))
                    modifiedDynamic = true;

                var pos = e.transform.position;
                int idx = FindElectrolizerIndex(managerElectrolizers, e, -1);
                int mappedIndex = -1;
                if (idx >= 0)
                {
                    if (managerElectrolizerPos != null && idx < managerElectrolizerPos.Count)
                    {
                        var prevPos = managerElectrolizerPos[idx];
                        managerElectrolizerPos[idx] = pos;
                        if (mapping == null && AuroraManager.s_UseJobs && AuroraManager.s_NativeArraySetup &&
                            (prevPos - pos).sqrMagnitude > 1e-4f)
                        {
                            AuroraManager.s_ForceArrayRebuild = true;
                        }
                    }
                    if (mapping != null && !ContainsIndex(mapping, idx))
                    {
                        mapping.Add(idx);
                        mappedIndex = idx;
                    }
                }

                (eList ??= new List<ElectrolizerRecord>()).Add(
                    new ElectrolizerRecord(e, origDynamic, modifiedDynamic, idx, mappedIndex, pos));
            }

            NativeLightSimpleList? managerSimple = null;
            NativeVector3List? managerSimplePos = null;
            bool fetchedSimpleLists = false;

            foreach (var als in root.GetComponentsInChildren<AuroraLightingSimple>(true))
            {
                if (als == null || !IsOwnedByRoot(root, als)) continue;
                if (!fetchedSimpleLists)
                {
                    fetchedSimpleLists = true;
                    managerSimple = AuroraManager.m_AuroraLightSimpleList;
                    managerSimplePos = AuroraManager.m_AuroraLightSimplePosList;
                }

                int idx = FindLightSimpleIndex(managerSimple, als, -1);
                if (idx >= 0 && managerSimplePos != null && idx < managerSimplePos.Count)
                    managerSimplePos[idx] = als.transform.position;

                (sList ??= new List<AuroraSimpleRecord>()).Add(new AuroraSimpleRecord(als, idx));
            }
        }
        catch (Exception error)
        {
            auroraDisplay.Failed(error);
        }
        finally
        {
            if (eList != null) electrolizers = eList.ToArray();
            if (sList != null) auroraLights = sList.ToArray();
        }
    }

    static void SyncAuroraPositions(AdaptedRoot entry, bool forceRebuildIfMoved = false)
    {
        if (!entry.HasAuroraProps || !auroraDisplay.Ready) return;
        try
        {
            if (entry.Electrolizers.Length > 0)
            {
                var list = AuroraManager.m_AuroraElectrolizerList;
                var posList = AuroraManager.m_AuroraElectrolizerPosList;
                NativeIntList? mapping = null;
                bool fetchedMapping = false;

                for (int i = 0; i < entry.Electrolizers.Length; i++)
                {
                    var rec = entry.Electrolizers[i];
                    if (rec.Electrolizer == null)
                    {
                        CleanupDeadElectrolizer(rec, list, ref mapping, ref fetchedMapping);
                        continue;
                    }

                    int idx = FindElectrolizerIndex(list, rec.Electrolizer, rec.CachedIndex);
                    if (idx < 0) continue;
                    rec.CachedIndex = idx;

                    var pos = rec.Electrolizer.transform.position;
                    bool posChanged = false;
                    if (posList != null && idx < posList.Count)
                    {
                        var prevPos = posList[idx];
                        posList[idx] = pos;
                        posChanged = (prevPos - pos).sqrMagnitude > 1e-4f;
                    }

                    if (hasElectrolizerDynamicMapping)
                    {
                        if (rec.MappedDynamicIndex != idx && (rec.ModifiedDynamic || !rec.OrigDynamicPosition))
                        {
                            if (!fetchedMapping)
                            {
                                fetchedMapping = true;
                                mapping = GetDynamicPositionMapping();
                            }
                            if (mapping != null)
                            {
                                if (!ContainsIndex(mapping, idx))
                                    mapping.Add(idx);
                                rec.MappedDynamicIndex = idx;
                            }
                        }
                    }
                    else if (AuroraManager.s_UseJobs && AuroraManager.s_NativeArraySetup &&
                             ((forceRebuildIfMoved && (posChanged || (pos - rec.LastArraySyncPos).sqrMagnitude > 1e-4f)) ||
                              (pos - rec.LastArraySyncPos).sqrMagnitude >= LegacyAuroraRebuildDistanceSqr))
                    {
                        rec.LastArraySyncPos = pos;
                        AuroraManager.s_ForceArrayRebuild = true;
                    }
                }
            }

            if (entry.AuroraLights.Length > 0)
            {
                var list = AuroraManager.m_AuroraLightSimpleList;
                var posList = AuroraManager.m_AuroraLightSimplePosList;
                for (int i = 0; i < entry.AuroraLights.Length; i++)
                {
                    var rec = entry.AuroraLights[i];
                    if (rec.Light == null) continue;
                    int idx = FindLightSimpleIndex(list, rec.Light, rec.CachedIndex);
                    if (idx < 0) continue;
                    rec.CachedIndex = idx;
                    if (posList != null && idx < posList.Count)
                        posList[idx] = rec.Light.transform.position;
                }
            }
        }
        catch (Exception error)
        {
            auroraDisplay.Failed(error);
        }
    }

    static void RestoreAuroraProps(AdaptedRoot entry)
    {
        if (!entry.HasAuroraProps) return;
        try
        {
            if (entry.Electrolizers.Length > 0)
            {
                var list = AuroraManager.m_AuroraElectrolizerList;
                var posList = AuroraManager.m_AuroraElectrolizerPosList;
                NativeIntList? mapping = null;
                bool fetchedMapping = false;

                for (int i = 0; i < entry.Electrolizers.Length; i++)
                {
                    var rec = entry.Electrolizers[i];
                    if (rec.Electrolizer == null)
                    {
                        CleanupDeadElectrolizer(rec, list, ref mapping, ref fetchedMapping);
                        continue;
                    }

                    if (rec.ModifiedDynamic)
                        TrySetDynamicPosition(rec.Electrolizer, rec.OrigDynamicPosition);

                    int idx = FindElectrolizerIndex(list, rec.Electrolizer, rec.CachedIndex);
                    if (rec.ModifiedDynamic || rec.MappedDynamicIndex >= 0)
                    {
                        if (hasElectrolizerDynamicMapping && !fetchedMapping)
                        {
                            fetchedMapping = true;
                            mapping = GetDynamicPositionMapping();
                        }
                        if (mapping != null)
                        {
                            if (idx >= 0)
                                RemoveIndex(mapping, idx);
                            if (rec.MappedDynamicIndex >= 0 && rec.MappedDynamicIndex != idx &&
                                list != null && rec.MappedDynamicIndex < list.Count && list[rec.MappedDynamicIndex] == null)
                                RemoveIndex(mapping, rec.MappedDynamicIndex);
                        }
                    }

                    if (idx >= 0 && posList != null && idx < posList.Count)
                    {
                        posList[idx] = rec.Electrolizer.transform.position;
                        if (AuroraManager.s_UseJobs && AuroraManager.s_NativeArraySetup)
                            AuroraManager.s_ForceArrayRebuild = true;
                    }

                    rec.CachedIndex = -1;
                    rec.MappedDynamicIndex = -1;
                }
            }

            if (entry.AuroraLights.Length > 0)
            {
                var list = AuroraManager.m_AuroraLightSimpleList;
                var posList = AuroraManager.m_AuroraLightSimplePosList;
                for (int i = 0; i < entry.AuroraLights.Length; i++)
                {
                    var rec = entry.AuroraLights[i];
                    if (rec.Light == null) continue;
                    int idx = FindLightSimpleIndex(list, rec.Light, rec.CachedIndex);
                    if (idx >= 0 && posList != null && idx < posList.Count)
                        posList[idx] = rec.Light.transform.position;
                    rec.CachedIndex = -1;
                }
            }
        }
        catch (Exception error)
        {
            auroraDisplay.Failed(error);
        }
    }

    static void PruneDeadRootsIfNeeded()
    {
        if (adaptedRoots.Count <= 8) return;
        List<int>? dead = null;
        foreach (var kv in adaptedRoots)
        {
            if (kv.Value.Root == null)
                (dead ??= new List<int>()).Add(kv.Key);
        }
        if (dead == null) return;
        for (int i = 0; i < dead.Count; i++)
        {
            if (adaptedRoots.Remove(dead[i], out var removed))
            {
                CleanupDeadAuroraProps(removed);
                if (removed.SmokeTrails.Length > 0 && activeSmokeTrailRoots > 0)
                    activeSmokeTrailRoots--;
                if (removed.HasAuroraProps && activeAuroraRoots > 0)
                    activeAuroraRoots--;
                if (removed.HasNightTransforms && activeNightTransformRoots > 0)
                    activeNightTransformRoots--;
            }
        }
    }

    static bool CarryNightTransforms(AdaptedRoot entry, Pose oldPose, Pose nextPose, UnityEngine.Quaternion unityDeltaRot)
    {
        var list = entry.NightTransforms;
        if (list == null) return false;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var tan = list[i];
            if (tan == null)
            {
                list.RemoveAt(i);
                continue;
            }
            if (!tan.enabled || !tan.gameObject.activeInHierarchy) continue;
            if (tan.m_AdjustPosition)
            {
                var origPos = tan.m_OriginalPosition;
                var carriedOrig = FlightKinematics.Carry(new System.Numerics.Vector3(origPos.x, origPos.y, origPos.z), oldPose, nextPose);
                tan.m_OriginalPosition = new UnityEngine.Vector3(carriedOrig.X, carriedOrig.Y, carriedOrig.Z);
                var targetPos = tan.m_Position;
                var carriedTarget = FlightKinematics.Carry(new System.Numerics.Vector3(targetPos.x, targetPos.y, targetPos.z), oldPose, nextPose);
                tan.m_Position = new UnityEngine.Vector3(carriedTarget.X, carriedTarget.Y, carriedTarget.Z);
            }
            if (tan.m_AdjustRotation)
            {
                tan.m_OriginalRotation = (unityDeltaRot * UnityEngine.Quaternion.Euler(tan.m_OriginalRotation)).eulerAngles;
                tan.m_Rotation = (unityDeltaRot * UnityEngine.Quaternion.Euler(tan.m_Rotation)).eulerAngles;
            }
        }
        if (list.Count == 0)
        {
            entry.NightTransforms = null;
            return false;
        }
        return true;
    }

    static bool SyncNightTransforms(AdaptedRoot entry)
    {
        var list = entry.NightTransforms;
        if (list == null) return false;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var tan = list[i];
            if (tan == null)
            {
                list.RemoveAt(i);
                continue;
            }
            float t = Mathf.Clamp01(tan.m_NightPercentage);
            if (tan.m_AdjustPosition)
            {
                var offset = tan.m_Position - tan.m_OriginalPosition;
                var newOrig = tan.transform.position - offset * t;
                tan.m_OriginalPosition = newOrig;
                tan.m_Position = newOrig + offset;
            }
            if (tan.m_AdjustRotation)
            {
                var rotOffset = tan.m_Rotation - tan.m_OriginalRotation;
                var newOrigRot = tan.transform.eulerAngles - rotOffset * t;
                tan.m_OriginalRotation = newOrigRot;
                tan.m_Rotation = newOrigRot + rotOffset;
            }
        }
        if (list.Count == 0)
        {
            entry.NightTransforms = null;
            return false;
        }
        return true;
    }

    internal static void Adapt(GameObject? root, bool insideEnclosedCabin)
    {
        if (root == null || !emitterDisplay.Ready) return;
        try { AdaptCore(root, insideEnclosedCabin); }
        catch (Exception error) { emitterDisplay.Failed(error); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void AdaptCore(GameObject root, bool insideEnclosedCabin)
    {
        int id = root.GetInstanceID();
        if (adaptedRoots.TryGetValue(id, out var existing))
        {
            if (existing.Root == null)
            {
                CleanupDeadAuroraProps(existing);
                if (existing.SmokeTrails.Length > 0 && activeSmokeTrailRoots > 0)
                    activeSmokeTrailRoots--;
                if (existing.HasAuroraProps && activeAuroraRoots > 0)
                    activeAuroraRoots--;
                if (existing.HasNightTransforms && activeNightTransformRoots > 0)
                    activeNightTransformRoots--;
                adaptedRoots.Remove(id);
            }
            else
            {
                if (existing.LastSheltered != insideEnclosedCabin)
                {
                    existing.LastSheltered = insideEnclosedCabin;
                    ApplyWindShelter(existing.Winds, insideEnclosedCabin);
                }
                if (existing.HasAuroraProps)
                    SyncAuroraPositions(existing, forceRebuildIfMoved: true);
                if (existing.HasNightTransforms && !SyncNightTransforms(existing) && activeNightTransformRoots > 0)
                    activeNightTransformRoots--;
                return;
            }
        }

        PruneDeadRootsIfNeeded();

        var particles = new List<ParticleRecord>();
        foreach (var ps in root.GetComponentsInChildren<ParticleSystem>(true))
        {
            if (ps == null || !IsOwnedByRoot(root, ps)) continue;
            var main = ps.main;
            var origSpace = main.simulationSpace;
            if (R4AboardParticlePolicy.ShouldSwitchSimulationSpaceToLocal((int)origSpace, ps.particleCount, out bool clearExisting))
            {
                main.simulationSpace = ParticleSystemSimulationSpace.Local;
                if (clearExisting) ps.Clear(false);
                particles.Add(new ParticleRecord(ps, origSpace));
            }
        }

        List<Transform>? ownedStoves = null;
        foreach (var ws in root.GetComponentsInChildren<WoodStove>(true))
        {
            if (ws == null || !IsOwnedByRoot(root, ws)) continue;
            (ownedStoves ??= new List<Transform>()).Add(ws.transform);
        }

        var winds = new List<WindRecord>();
        foreach (var pwf in root.GetComponentsInChildren<ParticleWindForce>(true))
        {
            if (pwf == null || !IsOwnedByRoot(root, pwf)) continue;
            var ps = pwf.GetComponent<ParticleSystem>();
            bool isWoodStoveChild = false;
            if (ownedStoves != null)
            {
                var pt = pwf.transform;
                for (int s = 0; s < ownedStoves.Count; s++)
                {
                    if (pt == ownedStoves[s] || pt.IsChildOf(ownedStoves[s]))
                    {
                        isWoodStoveChild = true;
                        break;
                    }
                }
            }
            var rec = new WindRecord(pwf, pwf.enabled, ps, pwf.m_EnableForcesByDefault, isWoodStoveChild);
            winds.Add(rec);
        }
        var windArray = winds.ToArray();
        ApplyWindShelter(windArray, insideEnclosedCabin);

        var fires = new List<FireRecord>();
        foreach (var fire in root.GetComponentsInChildren<Fire>(true))
        {
            if (fire == null || !IsOwnedByRoot(root, fire)) continue;
            bool origExpected = fire.m_ChimneyExpected;
            bool origClosest = fire.m_UseClosestChimney;
            var extTrail = fire.m_SmokeTrail != null && !IsOwnedByRoot(root, fire.m_SmokeTrail) ? fire.m_SmokeTrail : null;
            if (origExpected || origClosest || extTrail != null)
            {
                fire.m_ChimneyExpected = false;
                fire.m_UseClosestChimney = false;
                if (extTrail != null) fire.m_SmokeTrail = null;
                fires.Add(new FireRecord(fire, origExpected, origClosest, extTrail));
            }
        }

        var lights = new List<LightRecord>();
        foreach (var lt in root.GetComponentsInChildren<LightTracking>(true))
        {
            if (lt == null || !IsOwnedByRoot(root, lt)) continue;
            bool origStatic = lt.m_StaticPosition;
            if (origStatic)
            {
                lt.m_StaticPosition = false;
                lights.Add(new LightRecord(lt, origStatic));
            }
        }

        var trails = new List<SmokeTrail>();
        foreach (var st in root.GetComponentsInChildren<SmokeTrail>(true))
        {
            if (st == null || !IsOwnedByRoot(root, st)) continue;
            trails.Add(st);
        }

        AdaptAuroraProps(root, out var electrolizers, out var auroraLights);

        List<TransformAtNight>? nightTransforms = null;
        foreach (var tan in root.GetComponentsInChildren<TransformAtNight>(true))
        {
            if (tan == null || !IsOwnedByRoot(root, tan)) continue;
            if (tan.enabled && (tan.m_AdjustPosition || tan.m_AdjustRotation))
                (nightTransforms ??= new List<TransformAtNight>()).Add(tan);
        }

        var entry = new AdaptedRoot(
            root,
            particles.ToArray(),
            windArray,
            fires.ToArray(),
            lights.ToArray(),
            trails.ToArray(),
            electrolizers,
            auroraLights,
            nightTransforms,
            insideEnclosedCabin);
        adaptedRoots[id] = entry;
        if (entry.SmokeTrails.Length > 0)
            activeSmokeTrailRoots++;
        if (entry.HasAuroraProps)
            activeAuroraRoots++;
        if (entry.HasNightTransforms)
            activeNightTransformRoots++;
    }

    static void ApplyWindShelter(WindRecord[] winds, bool insideEnclosedCabin)
    {
        for (int i = 0; i < winds.Length; i++)
        {
            var rec = winds[i];
            if (rec.Wind == null) continue;
            var decision = R4AboardParticlePolicy.ComputeWindForceShelterState(
                insideEnclosedCabin,
                rec.IsWoodStoveChild,
                rec.OrigWindEnabled,
                rec.OrigExtEnabled);
            rec.Wind.enabled = decision.ComponentEnabled;
            if (rec.Ps != null)
            {
                var ext = rec.Ps.externalForces;
                ext.enabled = decision.ExternalForcesEnabled;
            }
        }
    }

    internal static void Release(GameObject? root)
    {
        if (root == null || adaptedRoots.Count == 0) return;
        try { ReleaseCore(root); }
        catch (Exception error) { emitterDisplay.Failed(error); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ReleaseCore(GameObject root)
    {
        ReleaseById(root.GetInstanceID());
        if (root.GetComponent<CookingPotItem>() is {} pot && pot != null &&
            pot.m_GearItemBeingCooked is {} food && food != null && food.gameObject != null)
        {
            ReleaseById(food.gameObject.GetInstanceID());
        }
    }

    static void ReleaseById(int id)
    {
        if (!adaptedRoots.Remove(id, out var entry)) return;
        if (entry.SmokeTrails.Length > 0 && activeSmokeTrailRoots > 0)
            activeSmokeTrailRoots--;
        if (entry.HasAuroraProps && activeAuroraRoots > 0)
            activeAuroraRoots--;
        if (entry.HasNightTransforms && activeNightTransformRoots > 0)
            activeNightTransformRoots--;
        RestoreEntry(entry);
    }

    static void RestoreEntry(AdaptedRoot entry)
    {
        for (int i = 0; i < entry.Particles.Length; i++)
        {
            var rec = entry.Particles[i];
            if (rec.Ps == null) continue;
            var main = rec.Ps.main;
            if (R4AboardParticlePolicy.ShouldRestoreSimulationSpace((int)main.simulationSpace, (int)rec.OriginalSpace, rec.Ps.particleCount, out bool clearExisting))
            {
                main.simulationSpace = rec.OriginalSpace;
                if (clearExisting) rec.Ps.Clear(false);
            }
        }

        for (int i = 0; i < entry.Winds.Length; i++)
        {
            var rec = entry.Winds[i];
            if (rec.Wind != null) rec.Wind.enabled = rec.OrigWindEnabled;
            if (rec.Ps != null)
            {
                var ext = rec.Ps.externalForces;
                ext.enabled = rec.OrigExtEnabled;
            }
        }

        for (int i = 0; i < entry.Fires.Length; i++)
        {
            var rec = entry.Fires[i];
            if (rec.Fire == null) continue;
            rec.Fire.m_ChimneyExpected = rec.OrigChimneyExpected;
            rec.Fire.m_UseClosestChimney = rec.OrigUseClosestChimney;
            if (rec.OrigExternalSmokeTrail != null && rec.Fire.m_SmokeTrail == null)
                rec.Fire.m_SmokeTrail = rec.OrigExternalSmokeTrail;
        }

        for (int i = 0; i < entry.Lights.Length; i++)
        {
            var rec = entry.Lights[i];
            if (rec.Light == null) continue;
            rec.Light.m_StaticPosition = rec.OrigStaticPosition;
            if (rec.OrigStaticPosition)
                rec.Light.m_WorldPosition = rec.Light.transform.position;
        }

        RestoreAuroraProps(entry);
        if (entry.HasNightTransforms)
            SyncNightTransforms(entry);
    }

    internal static void ReleaseAll()
    {
        if (adaptedRoots.Count == 0) return;
        try { ReleaseAllCore(); }
        catch (Exception error)
        {
            adaptedRoots.Clear();
            activeSmokeTrailRoots = 0;
            activeAuroraRoots = 0;
            activeNightTransformRoots = 0;
            emitterDisplay.Failed(error);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ReleaseAllCore()
    {
        foreach (var entry in adaptedRoots.Values)
            RestoreEntry(entry);
        adaptedRoots.Clear();
        activeSmokeTrailRoots = 0;
        activeAuroraRoots = 0;
        activeNightTransformRoots = 0;
    }

    internal static void SyncAuroraPositionsNow()
    {
        bool syncAurora = activeAuroraRoots > 0 && auroraDisplay.Ready;
        bool syncNight = activeNightTransformRoots > 0 && emitterDisplay.Ready;
        if (!syncAurora && !syncNight) return;
        try { SyncAuroraPositionsNowCore(syncAurora, syncNight); }
        catch (Exception error)
        {
            if (syncAurora) auroraDisplay.Failed(error);
            if (syncNight) emitterDisplay.Failed(error);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void SyncAuroraPositionsNowCore(bool syncAurora, bool syncNight)
    {
        int liveAuroraRoots = 0;
        int liveNightRoots = 0;
        List<int>? dead = null;
        foreach (var kv in adaptedRoots)
        {
            var entry = kv.Value;
            if (entry.Root == null)
            {
                CleanupDeadAuroraProps(entry);
                (dead ??= new List<int>()).Add(kv.Key);
                continue;
            }
            if (entry.HasAuroraProps)
            {
                liveAuroraRoots++;
                if (syncAurora) SyncAuroraPositions(entry, forceRebuildIfMoved: true);
            }
            if (entry.HasNightTransforms)
            {
                if (!syncNight || SyncNightTransforms(entry))
                    liveNightRoots++;
            }
        }
        if (dead != null)
        {
            for (int i = 0; i < dead.Count; i++)
            {
                if (adaptedRoots.Remove(dead[i], out var removed) && removed.SmokeTrails.Length > 0 && activeSmokeTrailRoots > 0)
                    activeSmokeTrailRoots--;
            }
        }
        activeAuroraRoots = liveAuroraRoots;
        activeNightTransformRoots = liveNightRoots;
    }

    internal static void CarrySmokeTrails(Pose oldPose, Pose nextPose)
    {
        if ((activeSmokeTrailRoots == 0 && activeAuroraRoots == 0 && activeNightTransformRoots == 0) || !emitterDisplay.Ready) return;
        try { CarrySmokeTrailsCore(oldPose, nextPose); }
        catch (Exception error)
        {
            activeSmokeTrailRoots = 0;
            activeAuroraRoots = 0;
            activeNightTransformRoots = 0;
            emitterDisplay.Failed(error);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CarrySmokeTrailsCore(Pose oldPose, Pose nextPose)
    {
        var deltaRot = System.Numerics.Quaternion.Normalize(nextPose.Rotation * System.Numerics.Quaternion.Inverse(oldPose.Rotation));
        var unityDeltaRot = new UnityEngine.Quaternion(deltaRot.X, deltaRot.Y, deltaRot.Z, deltaRot.W);
        int liveTrailRoots = 0;
        int liveAuroraRoots = 0;
        int liveNightRoots = 0;
        List<int>? dead = null;
        foreach (var kv in adaptedRoots)
        {
            var entry = kv.Value;
            if (entry.Root == null)
            {
                CleanupDeadAuroraProps(entry);
                (dead ??= new List<int>()).Add(kv.Key);
                continue;
            }
            if (entry.HasAuroraProps)
            {
                liveAuroraRoots++;
                SyncAuroraPositions(entry);
            }
            if (entry.HasNightTransforms && CarryNightTransforms(entry, oldPose, nextPose, unityDeltaRot))
                liveNightRoots++;
            if (entry.SmokeTrails.Length == 0) continue;
            liveTrailRoots++;
            for (int t = 0; t < entry.SmokeTrails.Length; t++)
            {
                var st = entry.SmokeTrails[t];
                if (st == null || !st.gameObject.activeInHierarchy) continue;
                var positions = st.positions;
                int count = st.currentNumberOfPoints;
                if (positions == null || count <= 0) continue;
                int clamped = Math.Min(count, positions.Length);
                var dirs = st.directions;
                int dirCount = dirs != null ? Math.Min(clamped, dirs.Length) : 0;
                var line = st.line;
                int lineCount = line != null ? Math.Min(clamped, line.positionCount) : 0;
                for (int i = 0; i < clamped; i++)
                {
                    var p = positions[i];
                    var carried = FlightKinematics.Carry(new System.Numerics.Vector3(p.x, p.y, p.z), oldPose, nextPose);
                    var next = new UnityEngine.Vector3(carried.X, carried.Y, carried.Z);
                    positions[i] = next;
                    if (i < dirCount)
                    {
                        var d = dirs![i];
                        var rotated = System.Numerics.Vector3.Transform(new System.Numerics.Vector3(d.x, d.y, d.z), deltaRot);
                        dirs[i] = new UnityEngine.Vector3(rotated.X, rotated.Y, rotated.Z);
                    }
                    if (i < lineCount)
                        line!.SetPosition(i, next);
                }
            }
        }
        if (dead != null)
        {
            for (int i = 0; i < dead.Count; i++)
                adaptedRoots.Remove(dead[i]);
        }
        activeSmokeTrailRoots = liveTrailRoots;
        activeAuroraRoots = liveAuroraRoots;
        activeNightTransformRoots = liveNightRoots;
    }
}

public sealed partial class Mod
{
    static partial void AdaptAboardEmitters(GameObject? root, bool insideEnclosedCabin)
        => R4AboardFireAndParticles.Adapt(root, insideEnclosedCabin);
    static partial void ReleaseAboardEmitters(GameObject? root)
        => R4AboardFireAndParticles.Release(root);
    static partial void ReleaseAllAboardEmitters()
        => R4AboardFireAndParticles.ReleaseAll();
}
#endif
