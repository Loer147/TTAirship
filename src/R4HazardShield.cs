using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.AI;
using MelonLoader;
using UnityEngine;
using static TTAirship.AirshipAsset;

namespace TTAirship;

public sealed partial class Mod
{
    static string? suppressedIceCrackingAudio;
    static float stationaryNavSeconds;

    static partial void ResetHornScare();
    static partial void ResetSpaceExit();
    static partial void ResetBoardingBlock();
    static void ResetHazardShieldState()
    {
        suppressedIceCrackingAudio = null;
        stationaryNavSeconds = 0f;
        ResetHornScare();
        ResetSpaceExit();
        ResetBoardingBlock();
    }

    static bool ReadyForWildlifeNavCarve()
        => ActiveHullForProtection()
           && plant.BallonetMode == 0
           && Mathf.Abs(plant.ForwardSpeed) <= 0.2f
           && Mathf.Abs(plant.SideSpeed) <= 0.2f
           && Mathf.Abs(plant.VerticalSpeed) <= 0.15f
           && Mathf.Abs(plant.TurnRate) <= 0.2f
           && Mathf.Abs(plant.PitchRate) <= 0.05f
           && actualAirspeed <= 0.5f
           && Mathf.Abs(actualVertical) <= 0.15f
           && Mathf.Abs(actualTurn) <= 0.2f;

    static void UpdateWildlifeNavBlockersState()
    {
        if (ship == null) return;
        float navDt = Time.unscaledDeltaTime;
        if (ReadyForWildlifeNavCarve() && navDt > 0f)
            stationaryNavSeconds = Mathf.Min(1f, stationaryNavSeconds + Mathf.Min(navDt, 0.1f));
        else
            stationaryNavSeconds = 0f;
        ship.UpdateWildlifeNavBlockers(stationaryNavSeconds >= 0.35f, doorOpen || ladderDown);
    }

    internal static bool ShouldYieldToNativeControl(PlayerControlMode mode, bool inStruggle)
        => inStruggle || mode is PlayerControlMode.Struggle
            or PlayerControlMode.BearSpear
            or PlayerControlMode.ScrapMetalStruggle
            or PlayerControlMode.InFPCinematic
            or PlayerControlMode.Dead;

    static bool NativeForcedInterruptActive()
    {
        var pm = GameManager.GetPlayerManagerComponent();
        var struggle = GameManager.GetPlayerStruggleComponent();
        return ShouldYieldToNativeControl(pm != null ? pm.GetControlMode() : PlayerControlMode.Normal, struggle != null && struggle.InStruggle());
    }

    static bool ActiveHullForProtection()
        => ready && !faulted && !vaultReadOnlyMode && ship?.Root != null && signalDescent == null && scene == GameManager.m_ActiveScene;

    static bool ProtectedOnShip()
        => ActiveHullForProtection() && aboard && (controls.Seated || OnLadder || voyage.Passage != null || RidingHull());

    static bool ShelteredInCabin()
        => ActiveHullForProtection() && aboard && climbing != Ladder.Outside &&
           (controls.Seated || voyage.Passage != null ||
            (capsule != null && R4CabinShape.Contains(ship!.Root.transform.InverseTransformPoint(capsule.transform.TransformPoint(capsule.center)))));

    static bool ShipOrCargoCollider(Collider? c)
        => c != null && ActiveHullForProtection() &&
           (ship!.Owns(c) || c.transform.IsChildOf(ship.Root.transform) || DeckOwns(c.transform) || OwnsExternalMountCollider(c));

    static void ReleaseForNativeInterrupt()
    {
        CloseChartFocus(false);
        cockpit.Release();
        instrumentFocus.Leave();
        orbitClearance.CancelRotation();
        if (controls.Seated)
        {
            var exit = ship != null ? SeatExitFeet() : null;
            controls.Stand();
            try { RestoreCamera(); }
            finally { ReleaseSeatControl(); }
            if (exit.HasValue) MovePlayerFeet(exit.Value);
            else motor?.Stop();
        }
        if (OnLadder)
        {
            if (climbing == Ladder.Outside) LetGoOutside();
            else LetGoBoiler();
        }
        clickFrame = -1;
        ResetSpaceExit();
        ResetBoardingBlock();
    }

    static void InstallHazardShield(HarmonyLib.Harmony harmony)
    {
        int installed = 0;
        void TryHook(Type type, string method, string? prefix, string? postfix, Type[]? args = null)
        {
            try
            {
                PatchOn(harmony, type, method, prefix, postfix, args);
                installed++;
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"[TTAirship] 环境/野兽防护子项 {type.Name}.{method} 未能接入，已单独跳过：{ex.Message}");
            }
        }

        // A1: Gorge / high-bridge FallDeathTrigger
        TryHook(typeof(FallDeathTrigger), "OnTriggerEnter", nameof(BeforeFallDeathEnter), null, new[] { typeof(Collider) });

        // A2: Thin ice (count-balanced)
        TryHook(typeof(IceCrackingWarningTrigger), "OnTriggerEnter", nameof(BeforeIceWarningEnter), null, new[] { typeof(Collider) });
        TryHook(typeof(IceCrackingManager), "Update", nameof(BeforeIceManagerUpdate), null, Type.EmptyTypes);
        TryHook(typeof(IceCrackingTrigger), nameof(IceCrackingTrigger.FallInWater), nameof(BeforeIceFallInWater), null, Type.EmptyTypes);

        // A2: Wet zones & cargo light extinguishment
        TryHook(typeof(WetZoneTrigger), "OnTriggerEnter", nameof(BeforeWetZoneEnter), null, new[] { typeof(Collider) });
        TryHook(typeof(WetZoneTrigger), "Update", nameof(BeforeWetZoneUpdate), null, Type.EmptyTypes);
        TryHook(typeof(WetZoneApplyOnlyTrigger), "OnTriggerEnter", nameof(BeforeWetApplyEnter), null, new[] { typeof(Collider) });
        TryHook(typeof(WetZoneApplyOnlyTrigger), "Update", nameof(BeforeWetApplyUpdate), null, Type.EmptyTypes);

        // A2: Environmental damage & suffocation volumes
        TryHook(typeof(DamageTrigger), "OnTriggerEnter", nameof(BeforeDamageTriggerCollider), null, new[] { typeof(Collider) });
        TryHook(typeof(DamageTrigger), "OnTriggerStay", nameof(BeforeDamageTriggerCollider), null, new[] { typeof(Collider) });
        TryHook(typeof(DamageTrigger), "OnTriggerExit", nameof(BeforeDamageTriggerExit), null, Type.EmptyTypes);
        TryHook(typeof(AfflictionTriggerVolume), "OnTriggerEnter", nameof(BeforeAfflictionEnter), null, new[] { typeof(Collider) });

        // A3: Predator wall-clipping / ladder protection & struggle emergency unseat
        TryHook(typeof(PlayerManager), nameof(PlayerManager.PlayerIsInvisibleToAi), null, nameof(AfterInvisibleToAi), Type.EmptyTypes);
        TryHook(typeof(BaseAi), nameof(BaseAi.CanPlayerBeReached), null, nameof(AfterCanPlayerBeReached));
        TryHook(typeof(BaseAi), nameof(BaseAi.EnterAttackModeIfPossible), nameof(BeforeAiAttack), null, new[] { typeof(Vector3), typeof(bool) });
        TryHook(typeof(BaseAi), nameof(BaseAi.SetAiMode), nameof(BeforeSetAiMode), null, new[] { typeof(AiMode) });
        TryHook(typeof(BaseAi), nameof(BaseAi.OnMooseStartStompAttack), nameof(BeforeMooseStomp), null, Type.EmptyTypes);
        TryHook(typeof(CougarManager), nameof(CougarManager.MaybeAimNearMiss), nameof(BeforeCougarNearMiss), null, new[] { typeof(Vector3) });
        TryHook(typeof(CougarManager), nameof(CougarManager.CanPlayCinematic), null, nameof(AfterCougarCanPlayCinematic), Type.EmptyTypes);
        TryHook(typeof(AiCougar), nameof(AiCougar.SetWillDoPassingAttack), nameof(BeforeCougarPassingAttack), null, Type.EmptyTypes);
        TryHook(typeof(AiCougar), nameof(AiCougar.CanDoPassingAttack), null, nameof(AfterCougarCanPassingAttack), Type.EmptyTypes);
        TryHook(typeof(AiCougar), nameof(AiCougar.WillDoPassingAttack), null, nameof(AfterCougarCanPassingAttack), Type.EmptyTypes);
        TryHook(typeof(AiCougar), nameof(AiCougar.DoPassingAttackDamage), nameof(BeforeCougarPassingDamage), null, Type.EmptyTypes);
        TryHook(typeof(AiTimberwolf), nameof(AiTimberwolf.CanPerformPassingAttack), null, nameof(AfterTimberwolfCanPassingAttack), Type.EmptyTypes);
        TryHook(typeof(AiTimberwolf), nameof(AiTimberwolf.CanDoPassingAttack), null, nameof(AfterTimberwolfCanPassingAttack), Type.EmptyTypes);
        TryHook(typeof(AiTimberwolf), nameof(AiTimberwolf.EnterPassingAttack), nameof(BeforeTimberwolfPassingAttack), null, Type.EmptyTypes);
        TryHook(typeof(AiTimberwolf), nameof(AiTimberwolf.DoPassingAttackDamage), nameof(BeforeTimberwolfPassingDamage), null, Type.EmptyTypes);
        TryHook(typeof(AiTimberwolf), nameof(AiTimberwolf.OnAnimationEvent_OnPassingAttackChomp), nameof(BeforeTimberwolfPassingDamage), null, Type.EmptyTypes);
        TryHook(typeof(PlayerStruggle), nameof(PlayerStruggle.Begin), nameof(BeforeStruggleInterrupt), null, new[] { typeof(GameObject) });
        TryHook(typeof(PlayerStruggle), nameof(PlayerStruggle.BeginSpearStruggle), nameof(BeforeStruggleInterrupt), null, new[] { typeof(GameObject), typeof(bool) });

        if (installed == 0)
            throw new InvalidOperationException("All hazard shield hooks failed to bind.");
    }

    static bool BeforeFallDeathEnter(Collider? __0)
        => __0 == null || !ProtectedOnShip() || !IsPlayer(__0);

    static bool BeforeIceWarningEnter(IceCrackingWarningTrigger __instance, Collider? __0)
    {
        if (__0 == null || !ProtectedOnShip() || !IsPlayer(__0)) return true;
        if (!string.IsNullOrEmpty(__instance.m_IceCrackingAudio))
            suppressedIceCrackingAudio = __instance.m_IceCrackingAudio;
        var mgr = GameManager.GetIceCrackingManager();
        if (mgr != null)
        {
            if (mgr.m_NumTriggersInside <= 0 && player != null)
            {
                mgr.m_EnteredWarningPosition = player.position;
                mgr.m_NumTriggersInside = 0;
            }
            mgr.m_NumTriggersInside++;
            mgr.m_FadeInTimeSeconds = __instance.m_FadeInTimeSeconds;
        }
        return false;
    }

    static bool BeforeIceManagerUpdate(IceCrackingManager __instance)
    {
        if (!ProtectedOnShip())
        {
            if (__instance.m_NumTriggersInside <= 0)
                suppressedIceCrackingAudio = null;
            else if (__instance.m_IceCrackingSoundID == 0 &&
                     !string.IsNullOrEmpty(suppressedIceCrackingAudio) &&
                     GameManager.GetPlayerObject() is { } playerObj && playerObj != null)
            {
                string audio = suppressedIceCrackingAudio;
                suppressedIceCrackingAudio = null;
                __instance.m_IceCrackingSoundID = GameAudioManager.PlaySound(audio, playerObj);
            }
            return true;
        }
        var triggers = __instance.m_IceFallTriggers;
        if (triggers != null)
        {
            for (int i = 0; i < triggers.Count; i++)
            {
                var t = triggers[i];
                if (t != null && t.m_PlayerInTrigger)
                {
                    if (t.m_IceCrackingTimer < t.m_SecondsBeforeIceCracks)
                        t.m_IceCrackingTimer = t.m_SecondsBeforeIceCracks;
                }
            }
        }
        if (__instance.m_IceCrackingSoundID != 0)
        {
            uint sid = __instance.m_IceCrackingSoundID;
            GameAudioManager.StopPlayingID(ref sid, 100);
            __instance.m_IceCrackingSoundID = sid;
        }
        __instance.m_CurrentVolume = 0f;
        if (__instance.m_ShowingWeakIceLabel)
        {
            __instance.m_ShowingWeakIceLabel = false;
            var hud = InterfaceManager.GetPanel<Panel_HUD>();
            if (hud != null && hud.m_ThinIceAnimator != null)
                hud.m_ThinIceAnimator.SetBool(__instance.m_AnimParameter_ShowThinIceIndicator, false);
        }
        return false;
    }

    static bool BeforeIceFallInWater() => !ProtectedOnShip();

    static bool BeforeWetZoneEnter(WetZoneTrigger __instance, Collider? __0)
    {
        if (__0 == null || !ProtectedOnShip() || !IsPlayer(__0)) return true;
        __instance.m_PlayerInTrigger = true;
        __instance.m_SecondsInTrigger = 0f;
        __instance.m_ShowedContactLocID = false;
        return false;
    }

    static bool BeforeWetZoneUpdate(WetZoneTrigger __instance)
    {
        if (!__instance.m_PlayerInTrigger || !ProtectedOnShip()) return true;
        __instance.m_SecondsInTrigger = 0f;
        if (__instance.m_ShowedContactLocID)
        {
            __instance.m_ShowedContactLocID = false;
            if (InterfaceManager.GetPanel<Panel_HUD>() is { } hud && hud != null)
                hud.ClearWarningMessage();
        }
        return false;
    }

    static bool BeforeWetApplyEnter(WetZoneApplyOnlyTrigger __instance, Collider? __0)
    {
        if (__0 == null) return true;
        if (ProtectedOnShip() && IsPlayer(__0))
        {
            __instance.m_PlayerInTrigger = true;
            return false;
        }
        if (ActiveHullForProtection() && DeckOwns(__0.transform)) return false;
        return true;
    }

    static bool BeforeWetApplyUpdate(WetZoneApplyOnlyTrigger __instance)
        => !__instance.m_PlayerInTrigger || !ProtectedOnShip();

    static bool BeforeDamageTriggerCollider(Collider? __0)
    {
        if (__0 == null) return true;
        if (ProtectedOnShip() && IsPlayer(__0)) return false;
        if (ShipOrCargoCollider(__0)) return false;
        return true;
    }

    static bool BeforeDamageTriggerExit() => !ProtectedOnShip();

    static bool BeforeAfflictionEnter(AfflictionTriggerVolume __instance, Collider? __0)
        => __0 == null || __instance.m_BlockSuffocating || doorOpen || !ShelteredInCabin() || !IsPlayer(__0);

    static bool IsAiTargetingPlayer(BaseAi ai)
    {
        var target = ai.m_CurrentTarget;
        return target != null && target.IsPlayer();
    }

    static bool IsCougarTargetingPlayerOrUnassigned(BaseAi ai)
    {
        var target = ai.m_CurrentTarget;
        return target == null || target.IsPlayer();
    }

    static void AfterInvisibleToAi(ref bool __result)
    {
        if (!__result && ActiveHullForProtection() && aboard &&
            (controls.Seated || OnLadder || voyage.Passage != null || (!doorOpen && ShelteredInCabin())))
            __result = true;
    }

    static void AfterCanPlayerBeReached(ref bool __result)
    {
        if (__result && ProtectedOnShip())
            __result = false;
    }

    static bool BeforeAiAttack(BaseAi __instance, ref bool __result)
    {
        if (ProtectedOnShip() && IsAiTargetingPlayer(__instance))
        {
            __result = false;
            return false;
        }
        return true;
    }

    static void BeforeSetAiMode(BaseAi __instance, ref AiMode __0)
    {
        if ((__0 != AiMode.PassingAttack && __0 != AiMode.Struggle) || !ProtectedOnShip())
            return;
        bool isCougar = __instance.Cougar != null || __instance.TryCast<AiCougar>() != null;
        if (__0 == AiMode.PassingAttack && isCougar)
        {
            if (!IsCougarTargetingPlayerOrUnassigned(__instance)) return;
            __0 = AiMode.Wander;
            __instance.m_DoPassingAttack = false;
            __instance.ClearTarget();
            return;
        }
        if (!IsAiTargetingPlayer(__instance)) return;
        if (!isCougar && !controls.Seated && !OnLadder && doorOpen)
        {
            __0 = AiMode.HoldGround;
            return;
        }
        __0 = AiMode.Wander;
        if (isCougar) __instance.m_DoPassingAttack = false;
        __instance.ClearTarget();
    }

    static bool BeforeMooseStomp(BaseAi __instance)
    {
        if (!ProtectedOnShip() || !IsAiTargetingPlayer(__instance)) return true;
        __instance.CantReachTarget();
        return false;
    }

    static bool BeforeCougarNearMiss() => !ProtectedOnShip();

    static void AfterCougarCanPlayCinematic(ref bool __result)
    {
        if (__result && ProtectedOnShip()) __result = false;
    }

    static bool BeforeCougarPassingAttack(AiCougar __instance)
        => !ProtectedOnShip() || !IsCougarTargetingPlayerOrUnassigned(__instance);

    static void AfterCougarCanPassingAttack(AiCougar __instance, ref bool __result)
    {
        if (__result && ProtectedOnShip() && IsCougarTargetingPlayerOrUnassigned(__instance)) __result = false;
    }

    static bool BeforeCougarPassingDamage(AiCougar __instance)
        => !ProtectedOnShip() || !IsCougarTargetingPlayerOrUnassigned(__instance);

    static bool BeforeTimberwolfPassingAttack(AiTimberwolf __instance)
        => !ProtectedOnShip() || !IsCougarTargetingPlayerOrUnassigned(__instance);

    static void AfterTimberwolfCanPassingAttack(AiTimberwolf __instance, ref bool __result)
    {
        if (__result && ProtectedOnShip() && IsCougarTargetingPlayerOrUnassigned(__instance)) __result = false;
    }

    static bool BeforeTimberwolfPassingDamage(AiTimberwolf __instance)
        => !ProtectedOnShip() || !IsCougarTargetingPlayerOrUnassigned(__instance);

    static bool BeforeStruggleInterrupt(GameObject? __0)
    {
        if (!ActiveHullForProtection()) return true;
        if (ProtectedOnShip())
        {
            if (__0 != null && __0.GetComponent<BaseAi>() is { } ai && ai != null)
            {
                ai.ClearTarget();
                ai.SetAiMode(AiMode.Wander);
            }
            return false;
        }
        ReleaseForNativeInterrupt();
        return true;
    }
}
