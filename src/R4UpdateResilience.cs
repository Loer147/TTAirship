using System.Reflection;
using System.Text.Json.Nodes;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Gameplay;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    [Flags]
    internal enum CargoSaveMasks
    {
        None = 0,
        Gear = 1,
        Containers = 2,
        Placements = 4,
        Decorations = 8
    }

    static readonly List<HarmonyLib.Harmony> peripheralHarmonies = new();
    static readonly List<(string Zh, string En)> degradedSubsystems = new();
    static int peripheralSequence;
    static bool vaultReadOnlyMode;
    static string vaultFailureReason = "";
    static string? vaultRawJson, vaultGroundedJson;
    static string vaultHandledSlotScene = "", vaultLastScene = "";
    static bool degradedNoticeShown, vaultNoRecordNoticeShown, vaultParkNoticeShown;
    static CargoSaveMasks expectedSaveMasks, observedSaveMasks;
    static bool saveMaskWarningShown;

    void PatchCore(Type type, string method, string? prefix, string? postfix, Type[]? args = null)
        => PatchOn(HarmonyInstance, type, method, prefix, postfix, args);

    static void PatchOn(HarmonyLib.Harmony harmony, Type type, string method, string? prefix, string? postfix, Type[]? args = null)
    {
        var original = R4GearCompat.ResolveHarmonyTarget(type, method, args);
        harmony.Patch(original,
            prefix: prefix == null ? null : new HarmonyMethod(typeof(Mod), prefix),
            postfix: postfix == null ? null : new HarmonyMethod(typeof(Mod), postfix));
    }

    bool TryInstallPeripheral(string zhName, string enName, Action<HarmonyLib.Harmony> install)
    {
        var sub = new HarmonyLib.Harmony($"TTAirship.peripheral.{++peripheralSequence}");
        try
        {
            install(sub);
            peripheralHarmonies.Add(sub);
            return true;
        }
        catch (Exception ex)
        {
            try { sub.UnpatchSelf(); }
            catch (Exception rollback) { MelonLogger.Warning($"飞艇外围功能回滚提示（{zhName}）：{rollback.Message}"); }
            degradedSubsystems.Add((zhName, enName));
            MelonLogger.Warning($"[TTAirship] 外围功能「{zhName}」未能加载，已自动暂停：{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    void UnpatchAllOwned()
    {
        foreach (var sub in peripheralHarmonies)
        {
            try { sub.UnpatchSelf(); }
            catch (Exception ex) { MelonLogger.Warning(ex.Message); }
        }
        peripheralHarmonies.Clear();
        try { HarmonyInstance.UnpatchSelf(); }
        catch (Exception ex) { MelonLogger.Warning(ex.Message); }
    }

    void EnterVaultReadOnlyMode(Exception coreError)
    {
        UnpatchAllOwned();
        vaultReadOnlyMode = true;
        vaultFailureReason = $"{coreError.GetType().Name}: {coreError.Message}";
        try
        {
            InstallVaultGuard();
        }
        catch (Exception guardEx)
        {
            MelonLogger.Warning($"[TTAirship] 封存模式存档守卫受限：{guardEx.GetType().Name}: {guardEx.Message}");
        }
        ready = true;
        MelonLogger.Error($"[TTAirship] 检测到游戏接口变化，飞艇核心已自动进入「只读封存保护模式」：{vaultFailureReason}。存档槽中的飞艇与舱内物资将原样保留，你仍可正常游玩与保存原版存档。");
    }

    static void ResetVaultSessionState()
    {
        vaultRawJson = vaultGroundedJson = null;
        vaultHandledSlotScene = vaultLastScene = "";
    }

    static void TickDegradedNotice()
    {
        if (degradedNoticeShown || degradedSubsystems.Count == 0 || !WorldReady()) return;
        degradedNoticeShown = true;
        string list = AirshipOptions.English
            ? string.Join(", ", degradedSubsystems.Select(x => x.En))
            : string.Join("、", degradedSubsystems.Select(x => x.Zh));
        Notice(AirshipOptions.English
            ? $"Airship auxiliary feature(s) paused due to game update: {list}. Flying and cargo saving still work."
            : $"检测到游戏版本变化，飞艇辅助功能已自动暂停：{list}。飞艇驾驶与物资保存不受影响。");
    }

    static void TickVaultReadOnlyMode()
    {
        if (SaveGameSystem.IsRestoreInProgress() || Il2Cpp.SceneManager.IsLoading() || !WorldReady()) return;
        string activeScene = GameManager.m_ActiveScene ?? "";
        if (string.IsNullOrEmpty(activeScene)) return;
        if (activeScene != vaultLastScene)
        {
            vaultLastScene = activeScene;
            stablePlacementFrames = 0;
        }
        if (!BindPlayer() || !NativePlacementComplete()) return;
        string slotName = SaveGameSystem.GetCurrentSaveName() ?? "";
        if (string.IsNullOrEmpty(slotName)) return;
        string key = slotName + "\n" + activeScene;
        if (vaultHandledSlotScene == key) return;

        try
        {
            if (!R4VoyageStore.TryReadRawJson(slotName, activeScene, out var raw))
            {
                vaultHandledSlotScene = key;
                if (!vaultNoRecordNoticeShown)
                {
                    vaultNoRecordNoticeShown = true;
                    Notice(L10n.Pick(
                        "检测到游戏版本更新，飞艇已自动暂停以保护存档；当前存档可正常游玩。",
                        "A game update paused the airship to keep your save safe. You can continue playing normally."), 10f);
                }
                return;
            }
            vaultHandledSlotScene = key;
            vaultRawJson = raw;
            if (TryGroundVaultJson(raw, activeScene, out var updatedJson, out var shipPos))
            {
                SafeGroundPlayerFromAir(shipPos);
                vaultGroundedJson = updatedJson;
                Notice(L10n.Pick(
                    "检测到游戏版本更新，飞艇核心已自动封存：已将你安全放到地面，飞艇与艇上全部家具物资均完好保留，可正常游玩存档。",
                    "A game update placed the airship in read-only vault protection: you have been safely placed on the ground and all onboard cargo is preserved."), 14f);
            }
            else if (!vaultParkNoticeShown)
            {
                vaultParkNoticeShown = true;
                Notice(L10n.Pick(
                    "检测到游戏版本更新，飞艇已进入只读封存保护：飞艇与舱内全部物资完好保留，当前可正常游玩存档。",
                    "A game update placed the airship in read-only vault protection. Your ship and cargo are preserved safely."), 12f);
            }
        }
        catch (IOException ex)
        {
            MelonLogger.Warning($"[TTAirship] 正在等待封存飞艇档案就绪，稍后重试：{ex.Message}");
        }
        catch (Exception ex)
        {
            vaultHandledSlotScene = key;
            MelonLogger.Warning($"[TTAirship] 读取封存飞艇档案时发生异常：{ex.Message}");
        }
    }

    internal static bool TryGroundVaultJson(string rawJson, string activeScene, out string updatedJson, out float[]? shipPosition)
    {
        updatedJson = rawJson;
        shipPosition = null;
        if (string.IsNullOrWhiteSpace(rawJson) || string.IsNullOrEmpty(activeScene)) return false;
        var node = JsonNode.Parse(rawJson);
        if (node is not JsonObject root) return false;
        if (root["Format"]?.GetValue<int>() != 1) return false;
        if (!string.Equals((string?)root["Region"], activeScene, StringComparison.Ordinal)) return false;
        if (root["Vessel"] is not JsonObject vessel) return false;

        if (vessel["Position"] is JsonArray posArr && posArr.Count == 3)
        {
            shipPosition = new[]
            {
                posArr[0]?.GetValue<float>() ?? 0f,
                posArr[1]?.GetValue<float>() ?? 0f,
                posArr[2]?.GetValue<float>() ?? 0f
            };
        }
        if ((bool?)vessel["Aboard"] != true) return false;

        vessel["Aboard"] = false;
        vessel["ResumeBlockedSeat"] = false;
        vessel["ClimbedLadder"] = null;
        updatedJson = root.ToJsonString();
        return true;
    }

    static void HandleVaultReadOnlySave(SlotData? slot)
    {
        string currentSlot = SaveGameSystem.GetCurrentSaveName() ?? "";
        if (string.IsNullOrEmpty(currentSlot) || slot == null) return;
        try
        {
            if (!string.IsNullOrEmpty(vaultGroundedJson))
            {
                R4VoyageStore.Write(currentSlot, slot, vaultGroundedJson);
                vaultRawJson = vaultGroundedJson;
                vaultGroundedJson = null;
            }
            else if (!string.IsNullOrEmpty(vaultRawJson) && !R4VoyageStore.SlotHasAirshipEntry(slot))
            {
                R4VoyageStore.Write(currentSlot, slot, vaultRawJson);
            }
        }
        catch (Exception ex)
        {
            MelonLogger.Warning($"[TTAirship] 只读封存写入保护提示：{ex.Message}");
        }
    }

    static void SafeGroundPlayerFromAir(float[]? shipPos)
    {
        if (player == null || motor == null || capsule == null) return;
        var origin = player.position;
        if (!FindSafeGroundBelow(origin, out var safe))
        {
            if (shipPos is { Length: 3 } sp)
            {
                var fallbackOrigin = new Vector3(sp[0], sp[1], sp[2]);
                if (!FindSafeGroundBelow(fallbackOrigin, out safe)) safe = origin;
            }
            else safe = origin;
        }
        MovePlayerFeet(safe, 0.05f);
        ResetMotorFallState(motor);
        var pm = GameManager.GetPlayerManagerComponent();
        if (pm != null && pm.GetControlMode() is PlayerControlMode.Locked or PlayerControlMode.Climbing or PlayerControlMode.InSeat or PlayerControlMode.InVehicle)
            pm.SetControlMode(PlayerControlMode.Normal);
    }

    static bool FindSafeGroundBelow(Vector3 origin, out Vector3 safeGround)
    {
        if (TryProbeSolidGround(origin + Vector3.up * 1.5f, 600f, out var direct))
        {
            if (!IsHazardousLandingSpot(direct)) { safeGround = direct; return true; }
            foreach (float radius in new[] { 6f, 12f, 20f, 35f })
            {
                for (int k = 0; k < 8; k++)
                {
                    float rad = k * Mathf.PI * 0.25f;
                    var sample = new Vector3(direct.x + Mathf.Cos(rad) * radius, origin.y + 40f, direct.z + Mathf.Sin(rad) * radius);
                    if (TryProbeSolidGround(sample, 640f, out var candidate) && !IsHazardousLandingSpot(candidate))
                    {
                        safeGround = candidate;
                        return true;
                    }
                }
            }
            safeGround = direct;
            return true;
        }
        safeGround = default;
        return false;
    }

    static bool TryProbeSolidGround(Vector3 from, float distance, out Vector3 hitPoint)
    {
        var hits = Physics.RaycastAll(from, Vector3.down, distance, AirshipAsset.ObstacleMask, QueryTriggerInteraction.Ignore);
        float best = float.PositiveInfinity;
        hitPoint = default;
        for (int i = 0; i < hits.Length; i++)
        {
            var h = hits[i];
            if (h.collider == null || IsPlayer(h.collider) || !CollidesWithPlayer(h.collider)) continue;
            if (h.normal.y < 0.45f || h.distance >= best) continue;
            best = h.distance;
            hitPoint = h.point;
        }
        return best < float.PositiveInfinity;
    }

    static bool IsHazardousLandingSpot(Vector3 footPoint)
    {
        int count = Physics.OverlapSphereNonAlloc(footPoint + Vector3.up * 0.6f, 1.25f, overlaps, ~0, QueryTriggerInteraction.Collide);
        for (int i = 0; i < count; i++)
        {
            var c = overlaps[i];
            if (c == null) continue;
            var go = c.gameObject;
            if (go.GetComponent<FallDeathTrigger>() != null || go.GetComponentInParent<FallDeathTrigger>() != null ||
                go.GetComponent<IceCrackingTrigger>() != null || go.GetComponentInParent<IceCrackingTrigger>() != null ||
                go.GetComponent<WetZoneTrigger>() != null || go.GetComponentInParent<WetZoneTrigger>() != null ||
                go.GetComponent<DamageTrigger>() != null || go.GetComponentInParent<DamageTrigger>() != null)
                return true;
        }
        return false;
    }

    static void ResetMotorFallState(vp_FPSController controller)
    {
        controller.m_FallSpeed = 0f;
        controller.m_LastFallSpeed = 0f;
        controller.m_HighestFallSpeed = 0f;
        controller.m_FallImpact = 0f;
        controller.m_FallDistance = 0f;
    }

    internal static CargoSaveMasks DetectMissedSaveMasks(CargoSaveMasks expected, CargoSaveMasks observed)
        => expected & ~observed;

    static void PrepareSaveMaskSentinel()
    {
        expectedSaveMasks = CargoSaveMasks.None;
        observedSaveMasks = CargoSaveMasks.None;
        var activeDecorations = DecorationItem.s_DecorationItems;
        foreach (var root in ShipSaveRoots())
        {
            if ((expectedSaveMasks & CargoSaveMasks.Gear) == 0)
            {
                foreach (var g in root.GetComponentsInChildren<GearItem>(true))
                {
                    if (g != null && !g.m_DisableSerialization && !g.m_InPlayerInventory && R4CargoPayload.OwnedComponent(root, g))
                    {
                        expectedSaveMasks |= CargoSaveMasks.Gear;
                        break;
                    }
                }
            }
            if ((expectedSaveMasks & CargoSaveMasks.Containers) == 0)
            {
                foreach (var c in root.GetComponentsInChildren<Container>(true))
                {
                    if (c != null && !c.m_DisableSerialization && R4CargoPayload.OwnedComponent(root, c))
                    {
                        expectedSaveMasks |= CargoSaveMasks.Containers;
                        break;
                    }
                }
            }
            if ((expectedSaveMasks & CargoSaveMasks.Placements) == 0)
            {
                foreach (var p in root.GetComponentsInChildren<Placeable>(true))
                {
                    if (p != null && !string.IsNullOrEmpty(p.m_Guid) && R4CargoPayload.OwnedComponent(root, p) &&
                        PlaceableManager.GetPlacementState(p) == PlacementState.Active)
                    {
                        expectedSaveMasks |= CargoSaveMasks.Placements;
                        break;
                    }
                }
            }
            if ((expectedSaveMasks & CargoSaveMasks.Decorations) == 0 && activeDecorations != null)
            {
                foreach (var d in root.GetComponentsInChildren<DecorationItem>(true))
                {
                    if (d != null && R4CargoPayload.OwnedComponent(root, d) && activeDecorations.Contains(d))
                    {
                        expectedSaveMasks |= CargoSaveMasks.Decorations;
                        break;
                    }
                }
            }
            if (expectedSaveMasks == (CargoSaveMasks.Gear | CargoSaveMasks.Containers | CargoSaveMasks.Placements | CargoSaveMasks.Decorations))
                break;
        }
    }

    static void VerifySaveMaskSentinel()
    {
        var missed = DetectMissedSaveMasks(expectedSaveMasks, observedSaveMasks);
        if (missed == CargoSaveMasks.None) return;
        MelonLogger.Warning($"[TTAirship] 运行时存档遮罩哨兵告警：以下类别在本次保存期间未触发原版遮罩：{missed}（期望 {expectedSaveMasks}，实测 {observedSaveMasks}）。游戏可能已修改对应保存方法。");
        if (saveMaskWarningShown) return;
        saveMaskWarningShown = true;
        Notice(L10n.Pick(
            "警告：检测到游戏本次保存未响应部分飞艇货物过滤，建议更新前先不要覆盖旧档。",
            "Warning: some airship cargo save filters did not fire during this save. Keep a backup of your save."), 10f);
    }

    static void ResetSaveMaskSentinel()
    {
        expectedSaveMasks = CargoSaveMasks.None;
        observedSaveMasks = CargoSaveMasks.None;
    }

    static void Notice(string text, float seconds)
    {
        message = text;
        messageUntil = Time.realtimeSinceStartup + seconds;
        MelonLogger.Msg(text);
    }
}
