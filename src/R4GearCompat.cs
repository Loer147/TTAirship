extern alias Il2Cpp;
using Il2Cpp;
using System.Reflection;
using UnityEngine;
using UnityEngine.AddressableAssets;
using Il2CppCallback = Il2Cpp::Il2CppSystem.Action<Il2Cpp.GearItem>;

namespace TTAirship;

internal static class R4GearCompat
{
    static readonly Func<string, GearItemSaveDataProxy, GearItem?> byName =
        Bind<string, GearItemSaveDataProxy, Transform, Il2CppCallback, GearItem>(typeof(GearItem));
    static readonly Func<AssetReference, GearItemSaveDataProxy, GearItem?> byAddress =
        Bind<AssetReference, GearItemSaveDataProxy, Transform, Il2CppCallback, GearItem>(typeof(GearItem));

    internal static void EnsureBound()
    {
        _ = byName;
        _ = byAddress;
    }

    internal static GearItem? InstantiateAndDeserialize(string prefabName, GearItemSaveDataProxy proxy) =>
        byName(prefabName, proxy);

    internal static GearItem? InstantiateAndDeserialize(AssetReference assetReference, GearItemSaveDataProxy proxy) =>
        byAddress(assetReference, proxy);

    internal static Func<TFirst, TProxy, TReturn?> Bind<TFirst, TProxy, TTransform, TCallback, TReturn>(Type declaringType)
        where TReturn : class
    {
        MethodInfo? callbackMatch = null;
        MethodInfo? boolMatch = null;
        MethodInfo? fallbackMatch = null;

        foreach (var candidate in declaringType.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            if (candidate.Name != "InstantiateAndDeserializeGearItem" || candidate.IsGenericMethodDefinition) continue;
            if (candidate.ReturnType != typeof(TReturn)) continue;
            var ps = candidate.GetParameters();
            if (ps.Length != 5) continue;
            if (ps[0].ParameterType != typeof(TFirst) ||
                ps[1].ParameterType != typeof(TProxy) ||
                ps[2].ParameterType != typeof(TTransform) ||
                ps[3].ParameterType != typeof(bool)) continue;

            var p4 = ps[4].ParameterType;
            if (p4 == typeof(TCallback)) { callbackMatch = candidate; break; }
            if (p4 == typeof(bool)) boolMatch ??= candidate;
            else fallbackMatch ??= candidate;
        }

        var chosen = callbackMatch ?? boolMatch ?? fallbackMatch
            ?? throw new MissingMethodException(declaringType.FullName,
                $"InstantiateAndDeserializeGearItem({typeof(TFirst).Name}, {typeof(TProxy).Name}, {typeof(TTransform).Name}, Boolean, ...)");

        var fifthType = chosen.GetParameters()[4].ParameterType;
        if (fifthType == typeof(TCallback))
        {
            var fn = (Func<TFirst, TProxy, TTransform?, bool, TCallback?, TReturn?>)
                Delegate.CreateDelegate(typeof(Func<TFirst, TProxy, TTransform?, bool, TCallback?, TReturn?>), chosen);
            return (first, proxy) => fn(first, proxy, default, false, default);
        }
        if (fifthType == typeof(bool))
        {
            var fn = (Func<TFirst, TProxy, TTransform?, bool, bool, TReturn?>)
                Delegate.CreateDelegate(typeof(Func<TFirst, TProxy, TTransform?, bool, bool, TReturn?>), chosen);
            return (first, proxy) => fn(first, proxy, default, false, false);
        }

        object? defaultFifth = fifthType.IsValueType ? Activator.CreateInstance(fifthType) : null;
        return (first, proxy) => (TReturn?)chosen.Invoke(null, new object?[] { first, proxy, null, false, defaultFifth });
    }
}
