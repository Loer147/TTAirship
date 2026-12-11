using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Il2Cpp;
using MelonLoader;
using MelonLoader.Utils;
using ModSettings;

[assembly: MelonOptionalDependencies("ModSettings")]

namespace TTAirship;

internal static class AirshipOptions
{
    // 0 follows the game, 1 selects Chinese and 2 selects English.
    internal sealed record Choices(int Language = 0, bool WoodworkingTools = false,
        bool HeavyHammer = false, bool Hacksaw = false, bool Prybar = false,
        int MasterVolume = 100, int EngineVolume = 100, int PropellerVolume = 100);

    static Choices confirmed = new();
    static bool gameEnglish = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "zh";
    static long nextLanguageCheck;
    static bool menuRegistered;
    static bool languageReadFailed;
    static StringTable? labeledTable;
    static bool labeledEnglish;
    const string LabelPrefix = "TT_Airship_Options_";
    internal const string No = LabelPrefix + "No", Yes = LabelPrefix + "Yes";
    static readonly (string Key, string Chinese, string English)[] menuLabels =
    {
        (LabelPrefix + "Audio", "飞艇音量", "Airship volume"),
        (LabelPrefix + "MasterVolume", "飞艇总音量", "Master volume"),
        (LabelPrefix + "EngineVolume", "蒸汽机音量", "Steam engine volume"),
        (LabelPrefix + "PropellerVolume", "螺旋桨音量", "Propeller volume"),
        (LabelPrefix + "Tools", "新艇初始工具", "Tools on new airships"),
        (LabelPrefix + "Woodworking", "木工工具", "Woodworking Tools"),
        (LabelPrefix + "Hammer", "重锤", "Heavy Hammer"),
        (LabelPrefix + "Hacksaw", "钢锯", "Hacksaw"),
        (LabelPrefix + "Prybar", "撬棍", "Prybar"),
        (No, "否", "No"),
        (Yes, "是", "Yes")
    };
    static string SettingsFile => Path.Combine(MelonEnvironment.ModsDirectory, "TTAirship.json");

    public static bool English => confirmed.Language switch { 1 => false, 2 => true, _ => gameEnglish };
    public static float MasterVolume => confirmed.MasterVolume * .01f;
    public static float EngineVolume => confirmed.EngineVolume * .01f;
    public static float PropellerVolume => confirmed.PropellerVolume * .01f;
    internal static Choices Current => confirmed;

    internal static Choices Normalize(Choices value) => value with
    {
        Language = value.Language is < 0 or > 2 ? 0 : value.Language,
        MasterVolume = Math.Clamp(value.MasterVolume, 0, 100),
        EngineVolume = Math.Clamp(value.EngineVolume, 0, 100),
        PropellerVolume = Math.Clamp(value.PropellerVolume, 0, 100)
    };

    public static int StarterTools() => (confirmed.WoodworkingTools ? 1 : 0) | (confirmed.HeavyHammer ? 2 : 0)
        | (confirmed.Hacksaw ? 4 : 0) | (confirmed.Prybar ? 8 : 0);

    public static void Initialize()
    {
        try
        {
            if (File.Exists(SettingsFile))
                confirmed = JsonSerializer.Deserialize<Choices>(File.ReadAllText(SettingsFile)) ?? new();
            confirmed = Normalize(confirmed);
        }
        catch (Exception ex) { MelonLogger.Warning($"TTAirship settings could not be read: {ex.Message}"); }

        if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "ModSettings"))
        {
            try { RegisterMenu(); menuRegistered = true; }
            catch (Exception ex) { MelonLogger.Warning($"TTAirship settings menu unavailable: {ex.Message}"); }
        }
    }

    // Keep the optional base type out of the JIT path when ModSettings is absent.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RegisterMenu() => new AirshipSettingsMenu(confirmed).AddToModSettings("TTAirship");

    public static void PollGameLanguage()
    {
        long now = Environment.TickCount64;
        if ((!menuRegistered && confirmed.Language != 0) || now < nextLanguageCheck) return;
        nextLanguageCheck = now + 1000;
        try
        {
            if (confirmed.Language == 0)
            {
                string language = Localization.Language;
                if (!string.IsNullOrWhiteSpace(language))
                    gameEnglish = !language.Contains("Chinese", StringComparison.OrdinalIgnoreCase)
                        && !language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) && !language.Contains("中文");
            }
            if (menuRegistered) RefreshMenuLabels();
            languageReadFailed = false;
        }
        catch (Exception ex)
        {
            // An unavailable native settings panel must not interrupt flight or a region crossing.
            if (!languageReadFailed) MelonLogger.Warning($"TTAirship localization will retry: {ex.Message}");
            languageReadFailed = true;
        }
    }

    static void RefreshMenuLabels()
    {
        var table = Localization.s_CurrentLanguageStringTable;
        bool english = English;
        if (table == null || (table == labeledTable && labeledEnglish == english) || !table.IsInitialized()) return;
        foreach (var item in menuLabels)
        {
            var entry = table.GetEntryFromKey(item.Key) ?? table.AddEntryForKey(item.Key);
            var languages = entry.m_Languages;
            for (int i = 0; i < languages.Count; i++)
                languages[i] = english ? item.English : item.Chinese;
        }
        if (InterfaceManager.IsPanelEnabled<Panel_OptionsMenu>())
        {
            var panel = InterfaceManager.GetPanel<Panel_OptionsMenu>();
            foreach (var label in panel.GetComponentsInChildren<UILocalize>(true))
            {
                if (label.key?.StartsWith(LabelPrefix, StringComparison.Ordinal) != true) continue;
                label.OnLocalize();
                label.transform.parent.GetComponent<ConsoleComboBox>()?.OnLocalize();
            }
        }
        labeledTable = table;
        labeledEnglish = english;
    }

    internal static void Confirm(Choices selection)
    {
        selection = Normalize(selection);
        if (selection == confirmed) return;
        string path = SettingsFile;
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(selection, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".tmp", path, true);
        confirmed = selection;
        nextLanguageCheck = 0;
        PollGameLanguage();
    }
}

internal sealed class AirshipSettingsMenu : ModSettingsBase
{
    [Name("语言 / Language")]
    [Choice("跟随游戏 / Use game language", "中文", "English")]
    public int language;

    [Section("TT_Airship_Options_Audio", Localize = true)]
    [Name("TT_Airship_Options_MasterVolume", Localize = true)]
    [Slider(0, 100, 101, NumberFormat = "{0:0}%")]
    public int masterVolume = 100;

    [Name("TT_Airship_Options_EngineVolume", Localize = true)]
    [Slider(0, 100, 101, NumberFormat = "{0:0}%")]
    public int engineVolume = 100;

    [Name("TT_Airship_Options_PropellerVolume", Localize = true)]
    [Slider(0, 100, 101, NumberFormat = "{0:0}%")]
    public int propellerVolume = 100;

    [Section("TT_Airship_Options_Tools", Localize = true)]
    [Name("TT_Airship_Options_Woodworking", Localize = true)]
    [Choice(AirshipOptions.No, AirshipOptions.Yes, Localize = true)]
    public bool woodworkingTools;

    [Name("TT_Airship_Options_Hammer", Localize = true)]
    [Choice(AirshipOptions.No, AirshipOptions.Yes, Localize = true)]
    public bool heavyHammer;

    [Name("TT_Airship_Options_Hacksaw", Localize = true)]
    [Choice(AirshipOptions.No, AirshipOptions.Yes, Localize = true)]
    public bool hacksaw;

    [Name("TT_Airship_Options_Prybar", Localize = true)]
    [Choice(AirshipOptions.No, AirshipOptions.Yes, Localize = true)]
    public bool prybar;

    internal AirshipSettingsMenu(AirshipOptions.Choices settings) => Show(settings);

    void Show(AirshipOptions.Choices settings)
    {
        language = settings.Language;
        masterVolume = settings.MasterVolume;
        engineVolume = settings.EngineVolume;
        propellerVolume = settings.PropellerVolume;
        woodworkingTools = settings.WoodworkingTools;
        heavyHammer = settings.HeavyHammer;
        hacksaw = settings.Hacksaw;
        prybar = settings.Prybar;
    }

    protected override void OnConfirm()
    {
        try { AirshipOptions.Confirm(new(language, woodworkingTools, heavyHammer, hacksaw, prybar, masterVolume, engineVolume, propellerVolume)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Show(AirshipOptions.Current);
            RefreshGUI();
            throw;
        }
    }
}
