namespace TTAirship;

internal static class L10n
{
    internal static string Pick(string chinese, string english) => AirshipOptions.English ? english : chinese;

    internal static UnityEngine.Font InterfaceFont(int size)
    {
        var font = UnityEngine.Font.CreateDynamicFontFromOSFont(
            new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStringArray(
                new[] { "Microsoft YaHei", "Microsoft JhengHei", "Noto Sans CJK SC", "Segoe UI", "Arial" }), size);
        if (font != null) font.hideFlags |= UnityEngine.HideFlags.DontUnloadUnusedAsset;
        return font!;
    }
}
