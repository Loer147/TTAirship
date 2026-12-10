using MelonLoader;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace TTAirship;

internal static class R4UnityAudioEnabler
{
    static bool checkedEarly;
    static bool runtimeNotified;
    static string bannerText = "";
    static float bannerUntil;

    internal static AudioEnableOutcome Outcome { get; private set; } = AudioEnableOutcome.NotChecked;

    internal static void EnsureEnabledEarly()
    {
        if (checkedEarly) return;
        checkedEarly = true;
        try
        {
            string ggmPath = R4GlobalAudioPatcher.ResolveGlobalGameManagersPath();
            Outcome = R4GlobalAudioPatcher.PatchFileIfDisabled(ggmPath, "[TTAirship]", null, static msg => MelonLogger.Msg(msg));
        }
        catch (Exception ex)
        {
            Outcome = AudioEnableOutcome.LockedOrFailed;
            try { MelonLogger.Msg($"[TTAirship] Early Unity audio check skipped: {ex.Message}"); } catch { }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static AudioEnableOutcome PatchFileIfDisabled(string ggmPath, Stream? customTpkStream = null, Action<string>? log = null)
        => R4GlobalAudioPatcher.PatchFileIfDisabled(ggmPath, "[TTAirship]", customTpkStream, log);

    internal static string ActiveBanner(float realtimeNow)
        => realtimeNow < bannerUntil ? bannerText : "";

    internal static void ClearBanner()
    {
        bannerText = "";
        bannerUntil = 0f;
    }

    internal static void CheckRuntimeOnBoard()
    {
        if (runtimeNotified) return;
        runtimeNotified = true;

        bool disabled = false;
        int sampleRate = 0;
        try
        {
            disabled = AudioSettings.unityAudioDisabled;
            sampleRate = AudioSettings.GetSampleRate();
            MelonLogger.Msg($"[TTAirship] Unity audio runtime status: disabled={disabled}, sampleRate={sampleRate}, earlyOutcome={Outcome}.");
        }
        catch (Exception ex)
        {
            MelonLogger.Msg($"[TTAirship] Unity audio runtime check skipped: {ex.Message}");
            return;
        }

        if (disabled || sampleRate <= 0)
        {
            string msg = Outcome == AudioEnableOutcome.PatchedThisBoot
                ? L10n.Pick(
                    "已自动开启飞艇音效通道，重启一次游戏后即可听到全部飞艇声音。",
                    "Airship audio channel auto-enabled — restart the game once to hear all airship sounds.")
                : L10n.Pick(
                    "当前未开启音效通道，飞艇专属音效静音（请确认 TTAirshipAudio.dll 或 AudioCore.dll 已放入 Plugins 文件夹）。",
                    "Unity audio channel is disabled; custom airship sounds are muted (ensure TTAirshipAudio.dll or AudioCore.dll is in Plugins).");

            bannerText = msg;
            bannerUntil = Time.realtimeSinceStartup + 15f;
            MelonLogger.Msg(msg);
            try { Il2Cpp.HUDMessage.AddMessage(msg, false, true); } catch { }
        }
    }
}
