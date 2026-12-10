using System.Reflection;
using System.Runtime.CompilerServices;

namespace TTAirship;

internal enum AudioEnableOutcome
{
    NotChecked,
    AlreadyEnabled,
    PatchedThisBoot,
    SkippedNoTpk,
    SkippedUnexpectedLayout,
    LockedOrFailed
}

internal static class R4GlobalAudioPatcher
{
    internal static string ResolveGlobalGameManagersPath()
    {
        string? dataDir = TryGetUnityDataDirectory();
        if (!string.IsNullOrEmpty(dataDir))
            return Path.Combine(dataDir, "globalgamemanagers");

        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "tld_Data", "globalgamemanagers");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string? TryGetUnityDataDirectory()
    {
        try
        {
            return MelonLoader.Utils.MelonEnvironment.UnityGameDataDirectory;
        }
        catch
        {
            return null;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static AudioEnableOutcome PatchFileIfDisabled(
        string ggmPath,
        string logPrefix = "[TTAirship]",
        Stream? customTpkStream = null,
        Action<string>? log = null)
    {
        if (string.IsNullOrEmpty(ggmPath) || !File.Exists(ggmPath))
            return AudioEnableOutcome.LockedOrFailed;

        byte[] origBytes;
        try
        {
            using var fs = new FileStream(ggmPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var readMs = new MemoryStream((int)Math.Min(int.MaxValue, fs.Length));
            fs.CopyTo(readMs);
            origBytes = readMs.ToArray();
        }
        catch (Exception ex)
        {
            log?.Invoke($"{logPrefix} Unable to read globalgamemanagers: {ex.Message}");
            return AudioEnableOutcome.LockedOrFailed;
        }

        using var tpkMemStream = LoadClassPackageStream(customTpkStream);
        if (tpkMemStream == null)
        {
            log?.Invoke($"{logPrefix} MelonLoader classdata.tpk not found; skipping early Unity audio check.");
            return AudioEnableOutcome.SkippedNoTpk;
        }

        int diffIndex = -1;
        var am = new AssetsTools.NET.Extra.AssetsManager();
        try
        {
            am.LoadClassPackage(tpkMemStream);
            using var inMs = new MemoryStream(origBytes, writable: false);
            var afi = am.LoadAssetsFile(inMs, "globalgamemanagers", false);
            if (afi?.file == null)
                return AudioEnableOutcome.SkippedUnexpectedLayout;

            am.LoadClassDatabaseFromPackage(afi.file.Metadata.UnityVersion);
            var list = afi.file.GetAssetsOfType(AssetsTools.NET.Extra.AssetClassID.AudioManager);
            if (list == null || list.Count == 0)
                return AudioEnableOutcome.SkippedUnexpectedLayout;

            var audioInfo = list[0];
            var baseField = am.GetBaseField(afi, audioInfo);
            var disableField = baseField?.Get("m_DisableAudio");
            if (disableField == null || disableField.IsDummy || disableField.Value == null)
                return AudioEnableOutcome.SkippedUnexpectedLayout;

            if (!disableField.Value.AsBool)
            {
                log?.Invoke($"{logPrefix} Unity audio channel already enabled.");
                return AudioEnableOutcome.AlreadyEnabled;
            }

            disableField.Value.AsBool = false;
            audioInfo.SetNewData(baseField);

            byte[] newBytes;
            using (var outMs = new MemoryStream(origBytes.Length))
            using (var writer = new AssetsTools.NET.AssetsFileWriter(outMs))
            {
                afi.file.Write(writer, 0);
                newBytes = outMs.ToArray();
            }
            am.UnloadAllAssetsFiles();

            if (newBytes.Length != origBytes.Length)
            {
                log?.Invoke($"{logPrefix} Unexpected globalgamemanagers size delta ({origBytes.Length} -> {newBytes.Length}); skipping audio patch.");
                return AudioEnableOutcome.SkippedUnexpectedLayout;
            }

            int diffCount = 0;
            for (int i = 0; i < origBytes.Length; i++)
            {
                if (origBytes[i] != newBytes[i])
                {
                    diffCount++;
                    diffIndex = i;
                    if (diffCount > 1) break;
                }
            }

            if (diffCount != 1 || diffIndex < 0 || origBytes[diffIndex] != 1 || newBytes[diffIndex] != 0)
            {
                log?.Invoke($"{logPrefix} Unexpected globalgamemanagers diff layout (diffCount={diffCount}); skipping audio patch.");
                return AudioEnableOutcome.SkippedUnexpectedLayout;
            }
        }
        catch (Exception ex)
        {
            log?.Invoke($"{logPrefix} Unexpected globalgamemanagers layout: {ex.Message}");
            return AudioEnableOutcome.SkippedUnexpectedLayout;
        }
        finally
        {
            try { am.UnloadAllAssetsFiles(); } catch { }
        }

        try
        {
            using var writeFs = new FileStream(ggmPath, FileMode.Open, FileAccess.Write, FileShare.Read);
            writeFs.Seek(diffIndex, SeekOrigin.Begin);
            writeFs.WriteByte(0);
            writeFs.Flush(true);
        }
        catch (Exception ex)
        {
            log?.Invoke($"{logPrefix} Unable to write globalgamemanagers: {ex.Message}");
            return AudioEnableOutcome.LockedOrFailed;
        }

        log?.Invoke($"{logPrefix} Unity audio channel was disabled in globalgamemanagers; auto-enabled (offset 0x{diffIndex:X}).");
        return AudioEnableOutcome.PatchedThisBoot;
    }

    static MemoryStream? LoadClassPackageStream(Stream? customTpkStream)
    {
        if (customTpkStream != null)
        {
            var ms = new MemoryStream();
            if (customTpkStream.CanSeek) customTpkStream.Position = 0;
            customTpkStream.CopyTo(ms);
            ms.Position = 0;
            return ms;
        }

        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            string[] names;
            try { names = asm.GetManifestResourceNames(); }
            catch { continue; }

            string? name = Array.Find(names, static n => n.EndsWith("classdata.tpk", StringComparison.OrdinalIgnoreCase));
            if (name == null) continue;

            using Stream? s = asm.GetManifestResourceStream(name);
            if (s == null) continue;

            var ms = new MemoryStream();
            s.CopyTo(ms);
            ms.Position = 0;
            return ms;
        }
        return null;
    }
}
