using System.Reflection;
using Il2Cpp;
using MelonLoader;
using UnityEngine;

namespace TTAirship;

internal static class R4NativeClickHold
{
    const float DefaultVanillaDoorSeconds = 0.5f;

    static bool installed;
    static bool ownsHudHold;
    static bool ownsHudBackpiece;
    static HUDManager? lastHudManager;

    static bool accessibilityResolved;
    static PropertyInfo? settingsInstanceProp;
    static PropertyInfo? disableClickHoldProp;
    static FieldInfo? disableClickHoldField;

    static bool tldHacksResolved;
    static FieldInfo? tldHacksSettingsField;
    static FieldInfo? interactionSpeedMultField;

    internal static bool OwnsCrosshair { get; private set; }

    internal static bool IsHoldTarget(string? id) =>
        id is "door" or "boarding.toggle" or "boiler.repair" or "brake.repair";

    internal static void Install(HarmonyLib.Harmony harmony)
    {
        if (installed) return;
        harmony.Patch(
            R4GearCompat.ResolveHarmonyTarget(typeof(HUDManager), nameof(HUDManager.UpdateCrosshair), new[] { typeof(Panel_HUD) }),
            postfix: new HarmonyLib.HarmonyMethod(typeof(R4NativeClickHold), nameof(AfterUpdateCrosshair)));
        harmony.Patch(
            R4GearCompat.ResolveHarmonyTarget(typeof(Panel_HUD), nameof(Panel_HUD.Update), Type.EmptyTypes),
            postfix: new HarmonyLib.HarmonyMethod(typeof(R4NativeClickHold), nameof(AfterPanelHudUpdate)));
        installed = true;
    }

    internal static float HoldDuration(string? id)
    {
        if (!IsHoldTarget(id) || IsClickHoldDisabled()) return 0f;
        float baseSeconds = DefaultVanillaDoorSeconds;
        try
        {
            if (InterfaceManager.m_Instance is { } im && im.m_DoorInteractSeconds > 0.01f)
                baseSeconds = im.m_DoorInteractSeconds;
        }
        catch { }

        float speedMult = GetInteractionSpeedMultiplier();
        return Mathf.Clamp(baseSeconds / speedMult, 0.02f, 5f);
    }

    internal static bool IsClickHoldDisabled()
    {
        try
        {
            if (!accessibilityResolved)
            {
                accessibilityResolved = true;
                Type? settingsType = null;
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    settingsType = asm.GetType("Il2CppTLD.SaveState.SettingsState")
                        ?? asm.GetType("TLD.SaveState.SettingsState");
                    if (settingsType != null) break;
                }
                if (settingsType != null)
                {
                    const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.FlattenHierarchy;
                    settingsInstanceProp = settingsType.GetProperty("Instance", flags);
                    disableClickHoldProp = settingsType.GetProperty("m_DisableClickHold", flags);
                    if (disableClickHoldProp == null)
                        disableClickHoldField = settingsType.GetField("m_DisableClickHold", flags);
                }
            }

            if (settingsInstanceProp == null) return false;
            object? instance = settingsInstanceProp.GetValue(null);
            if (instance == null) return false;
            if (disableClickHoldProp != null) return disableClickHoldProp.GetValue(instance) is true;
            if (disableClickHoldField != null) return disableClickHoldField.GetValue(instance) is true;
        }
        catch { }
        return false;
    }

    static float GetInteractionSpeedMultiplier()
    {
        try
        {
            if (!tldHacksResolved)
            {
                tldHacksResolved = true;
                var modMain = Type.GetType("TldHacks.ModMain, TldHacks");
                if (modMain != null)
                    tldHacksSettingsField = modMain.GetField("Settings", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                var settingsType = Type.GetType("TldHacks.TldHacksSettings, TldHacks");
                if (settingsType != null)
                    interactionSpeedMultField = settingsType.GetField("TT_InteractionSpeedMult", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            }

            if (tldHacksSettingsField == null || interactionSpeedMultField == null) return 1f;
            object? settings = tldHacksSettingsField.GetValue(null);
            if (settings == null) return 1f;
            if (interactionSpeedMultField.GetValue(settings) is float mult && float.IsFinite(mult) && mult > 0.05f)
                return mult;
        }
        catch { }
        return 1f;
    }

    static void AfterUpdateCrosshair(HUDManager __instance, Panel_HUD __0)
    {
        try
        {
            if (!installed) return;
            if (__instance != null) lastHudManager = __instance;
            SyncCrosshair(__instance, __0);
        }
        catch (Exception ex) { MelonLogger.Warning($"[TTAirship] 原版长按准星同步已停用：{ex.Message}"); installed = false; Reset(); }
    }

    static void AfterPanelHudUpdate(Panel_HUD __instance)
    {
        try
        {
            if (!installed) return;
            SyncCrosshair(null, __instance);
        }
        catch (Exception ex) { MelonLogger.Warning($"[TTAirship] 原版长按进度同步已停用：{ex.Message}"); installed = false; Reset(); }
    }

    static void SyncCrosshair(HUDManager? hudManager, Panel_HUD? hud)
    {
        if (hud == null)
        {
            OwnsCrosshair = false;
            return;
        }

        var hm = hudManager != null ? hudManager : lastHudManager;
        var pm = GameManager.GetPlayerManagerComponent();
        bool crosshairsHidden = HUDManager.DoNotRenderHUD()
            || hud.m_HideReticle
            || (pm != null && pm.PlayerIsZooming())
            || (hm != null && hm.ShouldHideCrossHairs(hud));
        bool nativeBusy = crosshairsHidden
            || hud.IsItemProgressBarActive()
            || (pm != null && (pm.ActiveInteraction != null || pm.m_ObjectToPlace != null || pm.IsClickHoldActive()));

        bool holding = false;
        float elapsed = 0f, duration = 0f;
        bool hasAirshipHold = !nativeBusy
            && !IsClickHoldDisabled()
            && Mod.TryGetHoldHudState(out bool hoveringHold, out holding, out elapsed, out duration)
            && (hoveringHold || holding);

        if (hasAirshipHold)
        {
            OwnsCrosshair = true;
            if (hm != null)
                hm.m_CrosshairAlpha = 1f;

            if (hud.m_Sprite_Crosshair != null)
            {
                if (!hud.m_Sprite_Crosshair.gameObject.activeSelf)
                    hud.m_Sprite_Crosshair.gameObject.SetActive(true);
                hud.m_Sprite_Crosshair.alpha = 1f;
            }

            // Use vanilla's 0.10s tap-before-hold delay when duration allows; scale down cleanly when sped up by mods.
            float delay = duration > 0.04f ? Mathf.Clamp(hud.m_RegisterClickAsHoldDelay, 0f, duration * 0.45f) : 0f;
            if (holding && duration > 0f && elapsed > delay && hud.m_ProgressBar_Item != null)
            {
                ownsHudHold = true;
                float denom = Mathf.Max(0.01f, duration - delay);
                float fill = Mathf.Clamp01((elapsed - delay) / denom);
                hud.m_ProgressBar_Item.fillAmount = fill;
                if (!hud.m_ProgressBar_Item.gameObject.activeSelf)
                    hud.m_ProgressBar_Item.gameObject.SetActive(true);
                if (hud.m_Sprite_CrosshairClickHold != null && hud.m_Sprite_CrosshairClickHold.gameObject.activeSelf)
                    hud.m_Sprite_CrosshairClickHold.gameObject.SetActive(false);
            }
            else
            {
                ReleaseProgressWidget(hud, allowEnableBackpiece: true, crosshairsHidden: false, pm);
                if (hud.m_Sprite_CrosshairClickHold != null)
                {
                    ownsHudBackpiece = true;
                    if (!hud.m_Sprite_CrosshairClickHold.gameObject.activeSelf)
                        hud.m_Sprite_CrosshairClickHold.gameObject.SetActive(true);
                    hud.m_Sprite_CrosshairClickHold.enabled = true;
                }
            }
            return;
        }

        OwnsCrosshair = false;
        if (ownsHudHold || ownsHudBackpiece)
            ReleaseProgressWidget(hud, allowEnableBackpiece: hudManager != null, crosshairsHidden: crosshairsHidden, pm);
    }

    static void ReleaseProgressWidget(Panel_HUD hud, bool allowEnableBackpiece, bool crosshairsHidden, PlayerManager? pm)
    {
        bool hadHold = ownsHudHold;
        bool hadBackpiece = ownsHudBackpiece;
        if (!hadHold && !hadBackpiece) return;
        ownsHudHold = false;
        ownsHudBackpiece = false;
        if (hadHold && hud.m_ProgressBar_Item != null && !hud.IsItemProgressBarActive())
        {
            hud.m_ProgressBar_Item.fillAmount = 0f;
            if (hud.m_ProgressBar_Item.gameObject.activeSelf)
                hud.m_ProgressBar_Item.gameObject.SetActive(false);
        }
        if (hud.m_Sprite_CrosshairClickHold != null)
        {
            if (hadHold && !hud.m_Sprite_CrosshairClickHold.gameObject.activeSelf)
                hud.m_Sprite_CrosshairClickHold.gameObject.SetActive(true);
            if (crosshairsHidden)
                hud.m_Sprite_CrosshairClickHold.enabled = false;
            else if (!allowEnableBackpiece)
                hud.m_Sprite_CrosshairClickHold.enabled = pm != null && pm.ShouldShowClickHoldBackpiece();
        }
    }

    internal static void Reset()
    {
        OwnsCrosshair = false;
        lastHudManager = null;
        if (!ownsHudHold && !ownsHudBackpiece) return;
        try
        {
            var hud = InterfaceManager.GetPanel<Panel_HUD>();
            if (hud != null) ReleaseProgressWidget(hud, allowEnableBackpiece: false, crosshairsHidden: true, null);
            else ownsHudHold = ownsHudBackpiece = false;
        }
        catch { ownsHudHold = ownsHudBackpiece = false; }
    }
}
