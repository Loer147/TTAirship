using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace TTAirship;

internal sealed partial class R4CabinEnvironment
{
    private static R4CabinEnvironment? heatedCabin;
    private readonly SteamPlant? plant;
    private float published = float.NaN;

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

    partial void UpdateHeating()
    {
        if (plant?.CabinTemperature is not float room || registeredPlayer == null)
        {
            published = float.NaN;
            return;
        }
        var weather = GameManager.GetWeatherComponent();
        if (weather == null || registeredPlayer.m_IndoorSpaceTrigger != space) return;
        // The native room trigger supplies the base air for all consumers that
        // calculate temperature during this call. The postfix preserves the
        // personal heat-source delta while making the wall reading authoritative.
        space.m_TemperatureDeltaCelsius = room - weather.m_IndoorTemperatureCelsius;
        if (!float.IsFinite(published) || Math.Abs(room - published) >= .1f)
        {
            published = room;
            weather.CalculateCurrentTemperature();
        }
    }

    static void ApplyAirTemperature(Weather __instance)
    {
        var cabin = heatedCabin;
        if (cabin?.plant?.CabinTemperature is not float room || cabin.registeredPlayer == null ||
            cabin.registeredPlayer.m_IndoorSpaceTrigger != cabin.space) return;
        float previousAir = __instance.m_CurrentTemperatureWithoutHeatSources;
        __instance.m_CurrentTemperature += room - previousAir;
        __instance.m_CurrentTemperatureWithoutHeatSources = room;
    }

    partial void ReleaseHeating()
    {
        if (heatedCabin == this) heatedCabin = null;
    }
}
