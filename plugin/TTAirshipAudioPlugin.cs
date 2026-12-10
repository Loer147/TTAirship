using MelonLoader;

[assembly: MelonInfo(typeof(TTAirship.TTAirshipAudioPlugin), "TTAirshipAudio", "1.1.5", "Local integration")]
[assembly: MelonGame("Hinterland", "TheLongDark")]

namespace TTAirship;

public sealed class TTAirshipAudioPlugin : MelonPlugin
{
    public override void OnPreInitialization()
    {
        try
        {
            string ggmPath = R4GlobalAudioPatcher.ResolveGlobalGameManagersPath();
            R4GlobalAudioPatcher.PatchFileIfDisabled(ggmPath, "[TTAirshipAudio]", null, static msg => MelonLogger.Msg(msg));
        }
        catch (Exception ex)
        {
            try { MelonLogger.Msg($"[TTAirshipAudio] Pre-init Unity audio check skipped: {ex.Message}"); } catch { }
        }
    }
}
