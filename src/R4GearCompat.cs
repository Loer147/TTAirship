extern alias Il2Cpp;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;
using UnityEngine.AddressableAssets;
using Il2CppCallback = Il2Cpp::Il2CppSystem.Action<Il2Cpp.GearItem>;
using NativeGearList = Il2Cpp::Il2CppSystem.Collections.Generic.List<Il2Cpp.GearItem>;

[assembly: InternalsVisibleTo("VerifyResilience114")]

namespace TTAirship;

internal static class R4GearCompat
{
    static readonly Type[] GearByNamePrefix = { typeof(string), typeof(GearItemSaveDataProxy), typeof(Transform), typeof(bool) };
    static readonly Type[] GearByAddressPrefix = { typeof(AssetReference), typeof(GearItemSaveDataProxy), typeof(Transform), typeof(bool) };
    static readonly Type[][] GearKnownTails = { new[] { typeof(Il2CppCallback) }, new[] { typeof(bool) } };

    static readonly Type[] GearDeserializePrefix = { typeof(GearItemSaveDataProxy), typeof(bool) };
    static readonly Type[] PlaceableFindPrefix = { typeof(string), typeof(PlaceableSaveData) };
    static readonly Type[] PlaceableDeserializePrefix = { typeof(string), typeof(PlaceableSaveData) };
    static readonly Type[] ContainerDeserializePrefix = { typeof(string), typeof(NativeGearList) };
    static readonly Type[] ProgressBarLaunchPrefix =
    {
        typeof(string), typeof(float), typeof(float), typeof(float),
        typeof(string), typeof(string), typeof(bool), typeof(bool), typeof(OnExitDelegate)
    };

    static Func<string, GearItemSaveDataProxy, GearItem?>? instantiateByName;
    static Func<AssetReference, GearItemSaveDataProxy, GearItem?>? instantiateByAddress;
    static Action<GearItem, GearItemSaveDataProxy, bool>? deserializeGear;
    static Func<string, PlaceableSaveData, Placeable?>? findOrCreatePlaceable;
    static Action<Placeable, string, PlaceableSaveData>? deserializePlaceable;
    static Action<Container, string, NativeGearList>? deserializeContainer;
    static Action<Panel_GenericProgressBar, string, float, float, float, string, string, bool, bool, OnExitDelegate>? launchProgressBar;

    internal static void EnsureCoreBound()
    {
        instantiateByName ??= BindInstantiate<string>(GearByNamePrefix);
        instantiateByAddress ??= BindInstantiate<AssetReference>(GearByAddressPrefix);
        deserializeGear ??= BindDeserializeGear();
        findOrCreatePlaceable ??= BindFindOrCreatePlaceable();
        deserializePlaceable ??= BindDeserializePlaceable();
        deserializeContainer ??= BindDeserializeContainer();
    }

    internal static void EnsureProgressBarBound()
    {
        launchProgressBar ??= BindLaunchProgressBar();
    }

    internal static GearItem? InstantiateAndDeserialize(string prefabName, GearItemSaveDataProxy proxy)
    {
        instantiateByName ??= BindInstantiate<string>(GearByNamePrefix);
        return instantiateByName(prefabName, proxy);
    }

    internal static GearItem? InstantiateAndDeserialize(AssetReference assetReference, GearItemSaveDataProxy proxy)
    {
        instantiateByAddress ??= BindInstantiate<AssetReference>(GearByAddressPrefix);
        return instantiateByAddress(assetReference, proxy);
    }

    internal static void DeserializeGear(GearItem item, GearItemSaveDataProxy proxy, bool applyPositioningFix = false)
    {
        deserializeGear ??= BindDeserializeGear();
        deserializeGear(item, proxy, applyPositioningFix);
    }

    internal static Placeable? FindOrCreatePlaceable(string guid, PlaceableSaveData data)
    {
        findOrCreatePlaceable ??= BindFindOrCreatePlaceable();
        return findOrCreatePlaceable(guid, data);
    }

    internal static void DeserializePlaceable(Placeable placeable, string guid, PlaceableSaveData data)
    {
        deserializePlaceable ??= BindDeserializePlaceable();
        deserializePlaceable(placeable, guid, data);
    }

    internal static void DeserializeContainer(Container container, string data, NativeGearList loadedItems)
    {
        deserializeContainer ??= BindDeserializeContainer();
        deserializeContainer(container, data, loadedItems);
    }

    internal static void LaunchProgressBar(
        Panel_GenericProgressBar panel,
        string name,
        float seconds,
        float minutes,
        float randomFailureThreshold,
        string audioName,
        string voiceName,
        bool suppressHeavyBreathing,
        bool skipRestoreInHands,
        OnExitDelegate del)
    {
        launchProgressBar ??= BindLaunchProgressBar();
        launchProgressBar(panel, name, seconds, minutes, randomFailureThreshold, audioName, voiceName, suppressHeavyBreathing, skipRestoreInHands, del);
    }

    internal static MethodInfo ResolveHarmonyTarget(Type declaringType, string methodName, Type[]? args = null, Action<string>? log = null)
    {
        if (args == null)
            return AccessTools.Method(declaringType, methodName)
                ?? throw new MissingMethodException(declaringType.FullName, methodName);
        var exact = AccessTools.Method(declaringType, methodName, args);
        if (exact != null) return exact;
        return ResolveUniqueMethod(declaringType, methodName, isStatic: null, returnType: null, requiredPrefix: args, adaptedLog: log ?? LogAdapted);
    }

    internal static MethodInfo ResolveUniqueMethod(
        Type declaringType,
        string methodName,
        bool? isStatic,
        Type? returnType,
        Type[] requiredPrefix,
        Type[][]? preferredTails = null,
        Action<string>? adaptedLog = null)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var candidates = new List<MethodInfo>();
        foreach (var candidate in declaringType.GetMethods(flags))
        {
            if (candidate.Name != methodName || candidate.IsGenericMethodDefinition) continue;
            if (isStatic.HasValue && candidate.IsStatic != isStatic.Value) continue;
            if (returnType != null && candidate.ReturnType != returnType) continue;
            candidates.Add(candidate);
        }

        if (preferredTails != null)
        {
            foreach (var tail in preferredTails)
            {
                var exactMatch = FindSingleExactMatch(candidates, requiredPrefix, tail);
                if (exactMatch != null) return exactMatch;
            }
        }
        else
        {
            var exactMatch = FindSingleExactMatch(candidates, requiredPrefix, Array.Empty<Type>());
            if (exactMatch != null) return exactMatch;
        }

        var prefixMatches = new List<MethodInfo>();
        foreach (var candidate in candidates)
        {
            var ps = candidate.GetParameters();
            if (ps.Length < requiredPrefix.Length) continue;
            bool match = true;
            for (int i = 0; i < requiredPrefix.Length; i++)
            {
                if (ps[i].ParameterType != requiredPrefix[i]) { match = false; break; }
            }
            if (!match) continue;
            for (int i = requiredPrefix.Length; i < ps.Length; i++)
            {
                if (ps[i].ParameterType.IsByRef) { match = false; break; }
            }
            if (match) prefixMatches.Add(candidate);
        }

        if (prefixMatches.Count == 0)
            throw new MissingMethodException(declaringType.FullName, FormatPrefixSignature(methodName, requiredPrefix));
        if (prefixMatches.Count > 1)
        {
            string found = string.Join("; ", prefixMatches.Select(FormatFullSignature));
            throw new AmbiguousMatchException(
                $"在 {declaringType.FullName}.{methodName} 找到 {prefixMatches.Count} 个同前缀冲突重载（拒绝盲猜）：{found}");
        }

        var chosen = prefixMatches[0];
        (adaptedLog ?? NoOpLog).Invoke($"[TTAirship] 已通过前缀签名自动适配游戏接口：{declaringType.Name}.{FormatFullSignature(chosen)}");
        return chosen;
    }

    internal static Func<object?, object?[], object?> BuildPrefixInvoker(MethodInfo chosen, int prefixLength)
    {
        var ps = chosen.GetParameters();
        var defaults = new object?[ps.Length - prefixLength];
        for (int i = 0; i < defaults.Length; i++)
        {
            var p = ps[prefixLength + i];
            defaults[i] = p.HasDefaultValue && p.DefaultValue is not DBNull
                ? p.DefaultValue
                : (p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null);
        }
        return (instance, prefixArgs) =>
        {
            if (prefixArgs.Length != prefixLength)
                throw new ArgumentException($"Expected {prefixLength} arguments, got {prefixArgs.Length}", nameof(prefixArgs));
            var callArgs = new object?[ps.Length];
            Array.Copy(prefixArgs, 0, callArgs, 0, prefixLength);
            if (defaults.Length > 0) Array.Copy(defaults, 0, callArgs, prefixLength, defaults.Length);
            return chosen.Invoke(instance, callArgs);
        };
    }

    static MethodInfo? FindSingleExactMatch(List<MethodInfo> candidates, Type[] prefix, Type[] tail)
    {
        MethodInfo? found = null;
        int count = 0;
        int expectedLength = prefix.Length + tail.Length;
        foreach (var candidate in candidates)
        {
            var ps = candidate.GetParameters();
            if (ps.Length != expectedLength) continue;
            bool match = true;
            for (int i = 0; i < prefix.Length; i++)
            {
                if (ps[i].ParameterType != prefix[i]) { match = false; break; }
            }
            if (!match) continue;
            for (int i = 0; i < tail.Length; i++)
            {
                if (ps[prefix.Length + i].ParameterType != tail[i]) { match = false; break; }
            }
            if (!match) continue;
            found = candidate;
            count++;
        }
        return count == 1 ? found : null;
    }

    static Func<TFirst, GearItemSaveDataProxy, GearItem?> BindInstantiate<TFirst>(Type[] prefix)
    {
        var chosen = ResolveUniqueMethod(typeof(GearItem), "InstantiateAndDeserializeGearItem", isStatic: true, typeof(GearItem), prefix, GearKnownTails, LogAdapted);
        var ps = chosen.GetParameters();
        if (ps.Length == 5)
        {
            if (ps[4].ParameterType == typeof(Il2CppCallback))
            {
                var fn = (Func<TFirst, GearItemSaveDataProxy, Transform?, bool, Il2CppCallback?, GearItem?>)
                    Delegate.CreateDelegate(typeof(Func<TFirst, GearItemSaveDataProxy, Transform?, bool, Il2CppCallback?, GearItem?>), chosen);
                return (first, proxy) => fn(first, proxy, default, false, default);
            }
            if (ps[4].ParameterType == typeof(bool))
            {
                var fn = (Func<TFirst, GearItemSaveDataProxy, Transform?, bool, bool, GearItem?>)
                    Delegate.CreateDelegate(typeof(Func<TFirst, GearItemSaveDataProxy, Transform?, bool, bool, GearItem?>), chosen);
                return (first, proxy) => fn(first, proxy, default, false, false);
            }
        }
        var invoker = BuildPrefixInvoker(chosen, prefix.Length);
        return (first, proxy) => (GearItem?)invoker(null, new object?[] { first, proxy, null, false });
    }

    static Action<GearItem, GearItemSaveDataProxy, bool> BindDeserializeGear()
    {
        var chosen = ResolveUniqueMethod(typeof(GearItem), "Deserialize", isStatic: false, typeof(void), GearDeserializePrefix, adaptedLog: LogAdapted);
        if (chosen.GetParameters().Length == 2)
        {
            var fn = (Action<GearItem, GearItemSaveDataProxy, bool>)
                Delegate.CreateDelegate(typeof(Action<GearItem, GearItemSaveDataProxy, bool>), chosen);
            return fn;
        }
        var invoker = BuildPrefixInvoker(chosen, GearDeserializePrefix.Length);
        return (item, proxy, applyFix) => invoker(item, new object?[] { proxy, applyFix });
    }

    static Func<string, PlaceableSaveData, Placeable?> BindFindOrCreatePlaceable()
    {
        var chosen = ResolveUniqueMethod(typeof(Placeable), "FindOrCreateAndDeserialize", isStatic: true, typeof(Placeable), PlaceableFindPrefix, adaptedLog: LogAdapted);
        if (chosen.GetParameters().Length == 2)
        {
            return (Func<string, PlaceableSaveData, Placeable?>)
                Delegate.CreateDelegate(typeof(Func<string, PlaceableSaveData, Placeable?>), chosen);
        }
        var invoker = BuildPrefixInvoker(chosen, PlaceableFindPrefix.Length);
        return (guid, data) => (Placeable?)invoker(null, new object?[] { guid, data });
    }

    static Action<Placeable, string, PlaceableSaveData> BindDeserializePlaceable()
    {
        var chosen = ResolveUniqueMethod(typeof(Placeable), "Deserialize", isStatic: false, typeof(void), PlaceableDeserializePrefix, adaptedLog: LogAdapted);
        if (chosen.GetParameters().Length == 2)
        {
            return (Action<Placeable, string, PlaceableSaveData>)
                Delegate.CreateDelegate(typeof(Action<Placeable, string, PlaceableSaveData>), chosen);
        }
        var invoker = BuildPrefixInvoker(chosen, PlaceableDeserializePrefix.Length);
        return (placeable, guid, data) => invoker(placeable, new object?[] { guid, data });
    }

    static Action<Container, string, NativeGearList> BindDeserializeContainer()
    {
        var chosen = ResolveUniqueMethod(typeof(Container), "Deserialize", isStatic: false, typeof(void), ContainerDeserializePrefix, adaptedLog: LogAdapted);
        if (chosen.GetParameters().Length == 2)
        {
            return (Action<Container, string, NativeGearList>)
                Delegate.CreateDelegate(typeof(Action<Container, string, NativeGearList>), chosen);
        }
        var invoker = BuildPrefixInvoker(chosen, ContainerDeserializePrefix.Length);
        return (container, data, loadedItems) => invoker(container, new object?[] { data, loadedItems });
    }

    static Action<Panel_GenericProgressBar, string, float, float, float, string, string, bool, bool, OnExitDelegate> BindLaunchProgressBar()
    {
        var chosen = ResolveUniqueMethod(typeof(Panel_GenericProgressBar), "Launch", isStatic: false, typeof(void), ProgressBarLaunchPrefix, adaptedLog: LogAdapted);
        if (chosen.GetParameters().Length == 9)
        {
            return (Action<Panel_GenericProgressBar, string, float, float, float, string, string, bool, bool, OnExitDelegate>)
                Delegate.CreateDelegate(typeof(Action<Panel_GenericProgressBar, string, float, float, float, string, string, bool, bool, OnExitDelegate>), chosen);
        }
        var invoker = BuildPrefixInvoker(chosen, ProgressBarLaunchPrefix.Length);
        return (panel, name, seconds, minutes, randomFailureThreshold, audioName, voiceName, suppressHeavyBreathing, skipRestoreInHands, del) =>
            invoker(panel, new object?[] { name, seconds, minutes, randomFailureThreshold, audioName, voiceName, suppressHeavyBreathing, skipRestoreInHands, del });
    }

    static void LogAdapted(string message) => MelonLogger.Msg(message);
    static void NoOpLog(string _) { }

    static string FormatPrefixSignature(string methodName, Type[] prefix)
        => $"{methodName}({string.Join(", ", prefix.Select(p => p.Name))}, ...)";

    static string FormatFullSignature(MethodInfo method)
        => $"{method.Name}({string.Join(", ", method.GetParameters().Select(p => p.ParameterType.Name))})";
}
