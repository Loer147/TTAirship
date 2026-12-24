using System.Numerics;
#if !TTAIRSHIP_POLICY_ONLY
using System.Runtime.CompilerServices;
using Il2Cpp;
using UnityEngine;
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

    sealed class AdaptedRoot
    {
        internal readonly GameObject Root;
        internal readonly ParticleRecord[] Particles;
        internal readonly WindRecord[] Winds;
        internal readonly FireRecord[] Fires;
        internal readonly LightRecord[] Lights;
        internal readonly SmokeTrail[] SmokeTrails;
        internal bool LastSheltered;

        internal AdaptedRoot(
            GameObject root,
            ParticleRecord[] particles,
            WindRecord[] winds,
            FireRecord[] fires,
            LightRecord[] lights,
            SmokeTrail[] smokeTrails,
            bool sheltered)
        {
            Root = root;
            Particles = particles;
            Winds = winds;
            Fires = fires;
            Lights = lights;
            SmokeTrails = smokeTrails;
            LastSheltered = sheltered;
        }
    }

    static readonly Dictionary<int, AdaptedRoot> adaptedRoots = new();
    static readonly R4Presentation emitterDisplay = new("舱内火源与粒子适配");
    static int activeSmokeTrailRoots;

    static bool IsOwnedByRoot(GameObject root, Component component)
        => component.transform == root.transform || R4CargoPayload.OwnedComponent(root, component);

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
            if (adaptedRoots.Remove(dead[i], out var removed) && removed.SmokeTrails.Length > 0 && activeSmokeTrailRoots > 0)
                activeSmokeTrailRoots--;
        }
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
                if (existing.SmokeTrails.Length > 0 && activeSmokeTrailRoots > 0)
                    activeSmokeTrailRoots--;
                adaptedRoots.Remove(id);
            }
            else
            {
                if (existing.LastSheltered != insideEnclosedCabin)
                {
                    existing.LastSheltered = insideEnclosedCabin;
                    ApplyWindShelter(existing.Winds, insideEnclosedCabin);
                }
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

        var entry = new AdaptedRoot(
            root,
            particles.ToArray(),
            windArray,
            fires.ToArray(),
            lights.ToArray(),
            trails.ToArray(),
            insideEnclosedCabin);
        adaptedRoots[id] = entry;
        if (entry.SmokeTrails.Length > 0)
            activeSmokeTrailRoots++;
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
    }

    internal static void ReleaseAll()
    {
        if (adaptedRoots.Count == 0) return;
        try { ReleaseAllCore(); }
        catch (Exception error)
        {
            adaptedRoots.Clear();
            activeSmokeTrailRoots = 0;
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
    }

    internal static void CarrySmokeTrails(Pose oldPose, Pose nextPose)
    {
        if (activeSmokeTrailRoots == 0 || !emitterDisplay.Ready) return;
        try { CarrySmokeTrailsCore(oldPose, nextPose); }
        catch (Exception error)
        {
            activeSmokeTrailRoots = 0;
            emitterDisplay.Failed(error);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CarrySmokeTrailsCore(Pose oldPose, Pose nextPose)
    {
        var deltaRot = System.Numerics.Quaternion.Normalize(nextPose.Rotation * System.Numerics.Quaternion.Inverse(oldPose.Rotation));
        int liveTrailRoots = 0;
        List<int>? dead = null;
        foreach (var kv in adaptedRoots)
        {
            var entry = kv.Value;
            if (entry.Root == null)
            {
                (dead ??= new List<int>()).Add(kv.Key);
                continue;
            }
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
