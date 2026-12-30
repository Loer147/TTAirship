using System.Runtime.CompilerServices;
using Il2Cpp;
using Il2CppTLD.PDID;
using UnityEngine;

namespace TTAirship;

internal sealed partial class R4CargoPayload
{
    static float ComputeOfflineFireBurnHours(Fire? fire, CookingPotItemSaveDataProxy proxy, float offlineHours)
    {
        if (fire == null || offlineHours <= 0f) return 0f;
        if (fire.m_IsPerpetual) return offlineHours;
        float totalFireBurnHours = fire.GetBurningTimeTODHours();
        if (totalFireBurnHours <= 0f) return 0f;
        return Math.Clamp(totalFireBurnHours - MathF.Max(0f, proxy.m_FireBurningTimeTODHours), 0f, offlineHours);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static partial void AdjustDummyPotProgress(CookingPotItem dummy, string slotData, CookingPotItemSaveDataProxy proxy, ref bool handled)
    {
        handled = true;
        var tod = GameManager.GetTimeOfDayComponent();
        float nowHours = tod != null ? tod.GetHoursPlayedNotPaused() : proxy.m_HoursPlayedWhenSerialized;
        float offlineHours = MathF.Max(0f, nowHours - proxy.m_HoursPlayedWhenSerialized);
        var fire = dummy.GetFireBeingUsed() ?? dummy.GetGearPlacePoint()?.m_FireToAttach;
        float activeBurn = ComputeOfflineFireBurnHours(fire, proxy, offlineHours);
        float prevCook = MathF.Max(0f, proxy.m_CookingElapsedHours);
        float prevGrace = MathF.Max(0f, proxy.m_GracePeriodElapsedHours);
        dummy.m_CookingElapsedHours = prevCook + activeBurn;
        dummy.m_GracePeriodElapsedHours = offlineHours > activeBurn ? prevGrace + (offlineHours - activeBurn) : 0f;
        dummy.m_CanOnlyWarmUpFood = proxy.m_CanOnlyWarmUpFood;
        dummy.m_ForceParticleUpdate = true;
        if (dummy.m_GearItemBeingCooked != null && dummy.m_GearItemBeingCooked.m_Cookable != null)
        {
            float cookMin = dummy.ModifiedCookTimeMinutes();
            float readyMin = dummy.ModifiedReadyTimeMinutes();
            if (cookMin > 0f)
                dummy.UpdateCookingTimeAndState(cookMin, MathF.Max(0f, readyMin));
        }
    }

    internal static float ComputeCookedNormalizedCondition(float rawNormalized, float? cookedHp, float cookedMaxHp)
    {
        if (cookedHp.HasValue && float.IsFinite(cookedHp.Value) && float.IsFinite(cookedMaxHp) && cookedMaxHp > 0f)
            return Math.Clamp(cookedHp.Value / cookedMaxHp, 0f, 1f);
        return Math.Clamp((float.IsFinite(rawNormalized) ? rawNormalized : 0f) + 0.5f, 0f, 1f);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static partial void TryResolveBurntOutDummyPot(GearPlacePoint point, GearItem rawGear, string slotData, ref GearItem? cookedResult)
    {
        if (rawGear == null || !slotData.StartsWith("dummy:", StringComparison.Ordinal)) return;
        var cookable = rawGear.m_Cookable;
        if (cookable == null) return;
        var proxy = Utils.DeserializeObject<CookingPotItemSaveDataProxy>(slotData["dummy:".Length..]);
        if (proxy == null) return;

        var tod = GameManager.GetTimeOfDayComponent();
        float nowHours = tod != null ? tod.GetHoursPlayedNotPaused() : proxy.m_HoursPlayedWhenSerialized;
        float elapsedHours = MathF.Max(0f, nowHours - proxy.m_HoursPlayedWhenSerialized);
        float activeBurn = ComputeOfflineFireBurnHours(point.m_FireToAttach, proxy, elapsedHours);

        var skill = GameManager.GetSkillCooking();
        float cookScale = skill != null ? skill.GetCookingTimeScale() : 1f;
        float readyScale = skill != null ? skill.GetReadyTimeScale() : 1f;
        float baseMinutes = cookable.GetCookTimeMinutesForCaloriesRemaining();
        if (baseMinutes <= 0f) baseMinutes = cookable.m_CookTimeMinutes;
        float cookReqMinutes = MathF.Max(0.06f, baseMinutes * cookScale);
        float readyReqMinutes = MathF.Max(0f, cookable.m_ReadyTimeMinutes * readyScale);

        float prevCook = MathF.Max(0f, proxy.m_CookingElapsedHours);
        float totalCookMinutes = (prevCook + activeBurn) * 60f;
        if (totalCookMinutes < cookReqMinutes) return;

        bool ruined = totalCookMinutes > cookReqMinutes + readyReqMinutes;

        var cookedPrefab = cookable.m_CookedPrefab;
        if (cookedPrefab == null)
        {
            if (rawGear.m_FoodItem != null)
            {
                rawGear.m_FoodItem.m_HeatPercent = 100f;
                if (ruined) rawGear.ForceWornOut();
            }
            return;
        }

        var cooked = GearItem.InstantiateGearItem(cookedPrefab.name);
        if (cooked == null) return;
        try
        {
            float? cookedHp = null;
            float cookedMaxHp = 0f;
            if (rawGear.GearItemData != null && cooked.GearItemData != null && cooked.GearItemData.MaxHP > 0f)
            {
                cookedMaxHp = cooked.GearItemData.MaxHP;
                cookedHp = CookingPotItem.GetCookedHp(rawGear.CurrentHP, rawGear.GearItemData, cooked.GearItemData);
            }
            cooked.SetNormalizedHP(ComputeCookedNormalizedCondition(rawGear.GetNormalizedCondition(), cookedHp, cookedMaxHp), false);
            if (rawGear.m_FoodItem != null && cooked.m_FoodItem != null && rawGear.m_FoodItem.m_CaloriesTotal > 0f)
            {
                float ratio = Math.Clamp(rawGear.m_FoodItem.m_CaloriesRemaining / rawGear.m_FoodItem.m_CaloriesTotal, 0f, 1f);
                cooked.m_FoodItem.m_CaloriesRemaining = cooked.m_FoodItem.m_CaloriesTotal * ratio;
                cooked.m_FoodItem.m_HeatPercent = 100f;
            }
            if (ruined) cooked.ForceWornOut();
            ObjectGuid.MaybeAttachObjectGuidAddOrReplace(cooked.gameObject, Guid.NewGuid().ToString("D"));
            cooked.m_ObjectGuid = cooked.GetComponent<ObjectGuid>();
            cookedResult = cooked;
        }
        catch
        {
            GearManager.DestroyGearObject(cooked);
            throw;
        }
    }
}
