extern alias Il2Cpp;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Gear;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using BlueprintList = Il2Cpp::Il2CppSystem.Collections.Generic.List<Il2CppTLD.Gear.BlueprintData>;

namespace TTAirship;

internal static class SignalFlareRecipe
{
    const string RecipeName = "BP_TTAirshipSignalFlare";
    const string RedFlareIcon = "23613e81838de9043a63170a513ddcf6";
    static BlueprintData? recipe;
    // This handle keeps the result, its red-flare donor and the inventory icon
    // available for as long as any native blueprint can refer to them.
    static AsyncOperationHandle<GameObject>? signalAsset;

    internal static void Install(HarmonyLib.Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(BlueprintManager), nameof(BlueprintManager.GetAllBlueprints)),
            postfix: new HarmonyMethod(typeof(SignalFlareRecipe), nameof(IncludeRecipe)));
    }

    static void IncludeRecipe(BlueprintList __result)
    {
        if (__result == null || GameManager.IsMainMenuActive() || GameManager.IsStoryMode()) return;
        try
        {
            if (recipe == null) recipe = CreateRecipe();
            if (!__result.Contains(recipe)) __result.Add(recipe);
        }
        catch (Exception ex)
        {
            MelonLogger.Warning($"未能载入飞艇信号棒的工作台配方：{ex.Message}");
        }
    }

    static BlueprintData CreateRecipe()
    {
        R14Catalog.RegisterSignal();
        var signal = signalAsset ?? Addressables.LoadAssetAsync<GameObject>(SignalFlare.Address);
        try
        {
            var result = signal.WaitForCompletion()?.GetComponent<GearItem>();
            if (result == null) throw new InvalidDataException("专用信号棒未能载入。");
            var redFlare = Addressables.LoadAssetAsync<GameObject>("GEAR_FlareA");
            try
            {
                var ingredient = redFlare.WaitForCompletion()?.GetComponent<GearItem>();
                if (ingredient == null) throw new InvalidDataException("普通红色信号棒未能载入。");
                var blueprint = Build(ingredient, result);
                signalAsset = signal;
                return blueprint;
            }
            finally { Addressables.Release(redFlare); }
        }
        catch
        {
            if (signal.IsValid()) Addressables.Release(signal);
            signalAsset = null;
            throw;
        }
    }

    static BlueprintData Build(GearItem ingredient, GearItem result)
    {
        var blueprint = ScriptableObject.CreateInstance<BlueprintData>();
        blueprint.name = RecipeName;
        blueprint.hideFlags = HideFlags.DontUnloadUnusedAsset;
        blueprint.m_XPModesToDisable = new();
        blueprint.m_AppliedSkill = blueprint.m_ImprovedSkill = SkillType.None;
        blueprint.m_CanIncreaseRepairSkill = false;
        blueprint.SetCraftedResult(result);
        blueprint.m_CraftedResultCount = 1;
        blueprint.m_DurationMinutes = 10;
        blueprint.m_CraftingAudio = new Il2CppAK.Wwise.Event();
        blueprint.m_CraftingIcon = new AssetReferenceTexture2D(RedFlareIcon);
        blueprint.m_RequiredCraftingLocation = CraftingLocation.Workbench;
        blueprint.m_RequiresLight = true;
        blueprint.m_AppearsInSurvivalOnly = true;
        blueprint.m_Locked = blueprint.Locked = false;
        blueprint.m_RequiredGear = new Il2CppReferenceArray<BlueprintData.RequiredGearItem>(
            new[] { new BlueprintData.RequiredGearItem { m_Item = ingredient, m_Count = 1 } });
        blueprint.m_RequiredPowder = new Il2CppReferenceArray<BlueprintData.RequiredPowder>(0);
        blueprint.m_RequiredLiquid = new Il2CppReferenceArray<BlueprintData.RequiredLiquid>(0);
        blueprint.m_OptionalTools = new Il2CppReferenceArray<ToolsItem>(0);
        return blueprint;
    }
}
