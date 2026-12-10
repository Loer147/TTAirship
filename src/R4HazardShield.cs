using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using static TTAirship.AirshipAsset;

namespace TTAirship;

public sealed partial class Mod
{
    static string? suppressedIceCrackingAudio;

    static void ResetHazardShieldState()
    {
        suppressedIceCrackingAudio = null;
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
           (ship!.Owns(c) || c.transform.IsChildOf(ship.Root.transform) || DeckOwns(c.transform));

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
        TryHook(typeof(BaseAi), nameof(BaseAi.EnterAttackModeIfPossible), nameof(BeforeAiAttack), null, new[] { typeof(Vector3), typeof(bool) });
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
                     GameManager.GetPlayerObject() is { } playerObj)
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
                if (t != null && t.m_PlayerInTrigger && t.m_IceCrackingTimer < t.m_SecondsBeforeIceCracks)
                    t.m_IceCrackingTimer = t.m_SecondsBeforeIceCracks;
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
            if (hud?.m_ThinIceAnimator != null)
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
            InterfaceManager.GetPanel<Panel_HUD>()?.ClearWarningMessage();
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

    static void AfterInvisibleToAi(ref bool __result)
    {
        if (!__result && ActiveHullForProtection() && aboard && (OnLadder || (!doorOpen && ShelteredInCabin())))
            __result = true;
    }

    static bool BeforeAiAttack(BaseAi __instance, ref bool __result)
    {
        if (ActiveHullForProtection() && aboard && (OnLadder || ShelteredInCabin()) &&
            __instance.m_CurrentTarget != null && __instance.m_CurrentTarget.IsPlayer())
        {
            __result = false;
            return false;
        }
        return true;
    }

    static void BeforeStruggleInterrupt()
    {
        if (!ActiveHullForProtection()) return;
        ReleaseForNativeInterrupt();
    }
}
