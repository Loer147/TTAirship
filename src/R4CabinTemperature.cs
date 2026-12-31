using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace TTAirship;

internal sealed partial class R4CabinEnvironment
{
    private static readonly Vector3 BoilerFireboxLocal = new(0f, .58f, 13.10f);
    private const float BoilerWarmthStartCelsius = 80f;
    private const float BoilerWarmthFullCelsius = 600f;
    private const float BoilerInnerRadius = 2.5f;
    private const float BoilerOuterRadius = 5.2f;
    private const float BoilerMaxRadiantBonus = 12f;
    private static R4CabinEnvironment? heatedCabin;
    private readonly SteamPlant? plant;
    private float published = float.NaN;
    private float publishedBonus = float.NaN;

    internal R4CabinEnvironment(Transform root, SteamPlant steam) : this(root)
    {
        plant = steam;
        heatedCabin = this;
    }

    internal static void Install(HarmonyLib.Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(Weather), "CalculateCurrentTemperature"),
            postfix: new HarmonyMethod(typeof(R4CabinEnvironment), nameof(ApplyAirTemperature)));
    }

    // 2.60 stores the daily interpolated outdoor temperature before its indoor
    // branch. Rebuild the weather-only outdoor air, independent of the player's
    // room, nearby fires, clothes, wind chill, or the thermometric display.
    internal static void SampleOutside(SteamPlant plant)
    {
        var weather = GameManager.GetWeatherComponent();
        var storm = GameManager.GetTimeOfDayComponent()?.m_WeatherSystem;
        var mode = GameManager.GetExperienceModeManagerComponent();
        if (weather == null || !weather.m_HasCalculatedTemperature || storm == null || mode == null) return;
        float days = (storm.m_ElapsedHours + storm.m_ElapsedHoursAccumulator) / 24f;
        float value = weather.GetBaseTemperature() - weather.m_CurrentBlizzardDegreesDrop
                    - mode.GetOutdoorTempDropCelcius(days) + weather.m_ArtificalTempIncrease;
        if (!float.IsFinite(value)) return;
        plant.CabinOutsideTemperature = value;
        if (plant.CabinTemperature == null) R4CabinHeat.Advance(plant, 0);
    }

    float BoilerRadiantBonus()
    {
        if (plant == null || shipRoot == null || space == null || registeredPlayer == null ||
            registeredPlayer.m_IndoorSpaceTrigger != space) return 0f;
        float boilerTemp = plant.Temperature;
        if (!float.IsFinite(boilerTemp) || boilerTemp <= BoilerWarmthStartCelsius) return 0f;
        var player = GameManager.GetPlayerTransform();
        if (player == null) return 0f;
        var chestLocal = shipRoot.InverseTransformPoint(player.position + Vector3.up * .9f);
        if (!float.IsFinite(chestLocal.sqrMagnitude)) return 0f;
        float dist = Vector3.Distance(chestLocal, BoilerFireboxLocal);
        if (dist >= BoilerOuterRadius) return 0f;
        float thermal = Mathf.InverseLerp(BoilerWarmthStartCelsius, BoilerWarmthFullCelsius, boilerTemp);
        float falloff = Mathf.Clamp01(1f - (dist - BoilerInnerRadius) / (BoilerOuterRadius - BoilerInnerRadius));
        return BoilerMaxRadiantBonus * thermal * falloff;
    }

    partial void UpdateHeating()
    {
        if (plant?.CabinTemperature is not float room || registeredPlayer == null)
        {
            published = float.NaN;
            publishedBonus = float.NaN;
            return;
        }
        var weather = GameManager.GetWeatherComponent();
        if (weather == null || registeredPlayer.m_IndoorSpaceTrigger != space)
        {
            published = float.NaN;
            publishedBonus = float.NaN;
            return;
        }
        // The native room trigger supplies the base air for all consumers that
        // calculate temperature during this call. The postfix preserves the
        // personal heat-source delta while making the wall reading authoritative.
        space.m_TemperatureDeltaCelsius = room - weather.m_IndoorTemperatureCelsius;
        float bonus = BoilerRadiantBonus();
        if (!float.IsFinite(published) || Math.Abs(room - published) >= .1f ||
            !float.IsFinite(publishedBonus) || Math.Abs(bonus - publishedBonus) >= .25f ||
            (bonus == 0f && publishedBonus > 0f) || (bonus > 0f && publishedBonus == 0f))
        {
            published = room;
            publishedBonus = bonus;
            weather.CalculateCurrentTemperature();
        }
    }

    static void ApplyAirTemperature(Weather __instance)
    {
        var cabin = heatedCabin;
        if (cabin?.plant?.CabinTemperature is not float room || cabin.registeredPlayer == null ||
            cabin.space == null || cabin.registeredPlayer.m_IndoorSpaceTrigger != cabin.space) return;
        float bonus = cabin.BoilerRadiantBonus();
        float previousAir = __instance.m_CurrentTemperatureWithoutHeatSources;
        __instance.m_CurrentTemperature += room - previousAir + bonus;
        __instance.m_CurrentTemperatureWithoutHeatSources = room;
    }

    partial void ReleaseHeating()
    {
        published = float.NaN;
        publishedBonus = float.NaN;
        if (heatedCabin == this) heatedCabin = null;
    }
}
