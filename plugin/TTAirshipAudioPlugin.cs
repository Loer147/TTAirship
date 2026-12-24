using MelonLoader;

[assembly: MelonInfo(typeof(TTAirship.TTAirshipAudioPlugin), "TTAirshipAudio", "1.1.17", "Local integration")]
[assembly: MelonGame("Hinterland", "TheLongDark")]

namespace TTAirship;

public sealed class TTAirshipAudioPlugin : MelonPlugin
{
    public override void OnPreInitialization()
    {
        AppDomain.CurrentDomain.SetData("TTAirship.PluginLoaded", true);
        try
        {
            string ggmPath = R4GlobalAudioPatcher.ResolveGlobalGameManagersPath();
            var outcome = R4GlobalAudioPatcher.PatchFileIfDisabled(ggmPath, "[TTAirshipAudio]", null, static msg => MelonLogger.Msg(msg));
            AppDomain.CurrentDomain.SetData("TTAirship.AudioOutcome", (int)outcome);
        }
        catch (Exception ex)
        {
            AppDomain.CurrentDomain.SetData("TTAirship.AudioOutcome", (int)AudioEnableOutcome.LockedOrFailed);
            try { MelonLogger.Msg($"[TTAirshipAudio] Pre-init Unity audio check skipped: {ex.Message}"); } catch { }
        }
    }
}
