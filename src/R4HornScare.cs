using UnityEngine;
#if !TTAIRSHIP_POLICY_ONLY
using Il2Cpp;
#endif

namespace TTAirship;

internal static class R4HornScare
{
    internal const float RegularScareRadius = 75f;
    internal const float HeavyBeastScareRadius = 50f;
    internal const float PulseIntervalSeconds = 1.0f;
    internal const float MinRetriggerSeconds = 0.35f;

    internal static float MaxScareRadius(bool heavyBeast)
        => heavyBeast ? HeavyBeastScareRadius : RegularScareRadius;

    // Matches Il2Cpp.AiMode integer values across TLD 2.58-2.61 while compiling cleanly in offline test hosts.
    internal static bool ShouldScareModeCode(int modeCode, bool scriptedInterruptible) => modeCode switch
    {
        1  // Attack
        or 3  // Feeding
        or 5  // FollowWaypoints
        or 6  // HoldGround
        or 7  // Idle
        or 8  // Investigate
        or 9  // InvestigateFood
        or 10 // InvestigateSmell
        or 12 // Sleep
        or 13 // Stalking
        or 15 // Wander
        or 16 // WanderPaused
        or 23 // HideAndSeek (Timberwolf pack combat)
        or 24 // JoinPack
        or 26 // Howl
            => true,
        19 // ScriptedSequence
            => scriptedInterruptible,
        _ => false // None(0), Dead(2), Flee(4), Rooted(11), Struggle(14), GoToPoint(17), InteractWithProp(18), Stunned(20), ScratchingAntlers(21), PatrolPointsOfInterest(22), PassingAttack(25), Disabled(27)
    };

    internal static bool TryComputeHullFleeOrigin(
        Vector3 hullPos, Quaternion hullRot, float sternZ, float bowZ,
        Vector3 animalPos, float maxRadius, out Vector3 fleeOrigin, out float distanceSq)
    {
        if (sternZ > bowZ) (sternZ, bowZ) = (bowZ, sternZ);
        var local = Quaternion.Inverse(hullRot) * (animalPos - hullPos);
        float clampedZ = Mathf.Clamp(local.z, sternZ, bowZ);
        var axisPoint = hullPos + hullRot * new Vector3(0f, 0.5f, clampedZ);
        var delta = animalPos - axisPoint;
        distanceSq = delta.sqrMagnitude;
        if (distanceSq > maxRadius * maxRadius || !float.IsFinite(distanceSq))
        {
            fleeOrigin = axisPoint;
            return false;
        }
        // When hovering directly overhead (< 0.5m horizontal offset from centerline), push the
        // virtual scare origin sideways so the animal flees laterally out from under the hull.
        if (delta.x * delta.x + delta.z * delta.z < 0.25f)
        {
            var right = hullRot * Vector3.right;
            var nudge = right * (local.x >= 0f ? -1.5f : 1.5f);
            fleeOrigin = new Vector3(animalPos.x + nudge.x, axisPoint.y, animalPos.z + nudge.z);
        }
        else
        {
            fleeOrigin = axisPoint;
        }
        return true;
    }

    internal struct PulseGate
    {
        bool active;
        float nextPulseAt;

        internal void Reset()
        {
            active = false;
            nextPulseAt = 0f;
        }

        internal bool Step(bool hornActive, float unscaledNow)
        {
            if (!hornActive)
            {
                active = false;
                if (nextPulseAt > unscaledNow + MinRetriggerSeconds)
                    nextPulseAt = unscaledNow + MinRetriggerSeconds;
                return false;
            }
            if (!active)
            {
                active = true;
                if (unscaledNow < nextPulseAt) return false;
                nextPulseAt = unscaledNow + PulseIntervalSeconds;
                return true;
            }
            if (unscaledNow < nextPulseAt) return false;
            nextPulseAt = unscaledNow + PulseIntervalSeconds;
            return true;
        }
    }
}

#if !TTAIRSHIP_POLICY_ONLY
public sealed partial class Mod
{
    static readonly R4Presentation hornScareDisplay = new("汽笛驱兽");
    static R4HornScare.PulseGate hornScareGate;
    static readonly HashSet<IntPtr> hornScaredPacks = new();

    static partial void ResetHornScare()
    {
        hornScareGate.Reset();
        hornScaredPacks.Clear();
    }

    static void TickHornScare(bool hornActive)
    {
        float now = Time.unscaledTime;
        if (!ActiveHullForProtection() || voyage.Passage != null)
        {
            hornScareGate.Step(false, now);
            return;
        }
        if (!hornScareGate.Step(hornActive, now)) return;

        var list = BaseAiManager.m_BaseAis;
        if (list == null || list.Count == 0) return;

        var asset = ship!;
        var hullTr = asset.Root.transform;
        var hullPos = hullTr.position;
        var hullRot = hullTr.rotation;
        float sternZ = asset.Data.Bounds[0][2];
        float bowZ = asset.Data.Bounds[1][2];

        hornScaredPacks.Clear();
        PackManager? packMgr = null;
        bool fetchedPackMgr = false;

        for (int i = 0; i < list.Count; i++)
        {
            try
            {
                var ai = list[i];
                if (ai == null || !ai.isActiveAndEnabled || !ai.gameObject.activeInHierarchy || ai.m_CurrentHP <= 0f)
                    continue;
                if (ai.m_WildlifeMode == WildlifeMode.Aurora)
                    continue;
                if (ai.Cougar != null || ai.m_AiSubType == AiSubType.Cougar || !ai.CanFleeFromFear())
                    continue;
                if (ai.m_HuntedPart2WaypointController != null || ai.m_BearHuntAiRedux != null ||
                    ai.TryCast<Il2CppTLD.AI.AiBearChallengeHunted>() != null)
                    continue;

                bool heavyBeast = ai.Bear != null || ai.Moose != null || ai.m_AiSubType is AiSubType.Bear or AiSubType.Moose;
                float maxRadius = R4HornScare.MaxScareRadius(heavyBeast);
                if (!R4HornScare.TryComputeHullFleeOrigin(hullPos, hullRot, sternZ, bowZ, ai.transform.position, maxRadius, out var fleeOrigin, out _))
                    continue;

                var mode = ai.GetAiMode();
                bool canAffectPack = mode != AiMode.Dead && mode != AiMode.Struggle && mode != AiMode.Disabled &&
                                     (mode != AiMode.ScriptedSequence || ai.m_ScriptedSequenceInterruptible);
                if (canAffectPack && ai.m_PackAnimal is { } packAnimal && packAnimal != null && PackManager.InPack(packAnimal))
                {
                    var leader = packAnimal.m_GroupLeader != null ? packAnimal.m_GroupLeader : packAnimal;
                    if (hornScaredPacks.Add(leader.Pointer))
                    {
                        if (!fetchedPackMgr) { packMgr = GameManager.GetPackManager(); fetchedPackMgr = true; }
                        packMgr?.ModifyGroupMoraleOnFlareGunRound(packAnimal, false);
                    }
                }

                mode = ai.GetAiMode();
                if (!R4HornScare.ShouldScareModeCode((int)mode, ai.m_ScriptedSequenceInterruptible))
                    continue;

                ai.SetFleeReason(BaseAi.AiFleeReason.NoiseMaker);
                ai.FleeFrom(fleeOrigin);
            }
            catch
            {
                // Skip a faulty/partially-destroyed individual AI without aborting the rest of the whistle pulse.
            }
        }
    }
}
#endif
