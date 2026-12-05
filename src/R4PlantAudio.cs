using Il2Cpp;
using UnityEngine;

namespace TTAirship;

internal sealed partial class R4Audio
{
    readonly R4PlantSoundLevels plantLevels = new();
    Voice bagCompression = null!, boilerWater = null!;
    AudioClip bagFillClip = null!, bagCompressionClip = null!, boilerWaterClip = null!;

    void BuildPlantAudio()
    {
        var root = ship.Root.transform;
        var bounds = ship.Data.Bounds;
        var envelope = new Vector3(0, (bounds[0][1] + bounds[1][1]) * .5f,
            (bounds[0][2] + bounds[1][2]) * .5f);
        inflow = Make(root, "gas inflow", 0f, 22f, .64f);
        bagCompression = Make(root, "gas compression", 0f, 12f);
        inflow.Source.transform.localPosition = bagCompression.Source.transform.localPosition = envelope;
        boilerWater = Make(Node("COL_EQ_BoilerDrum"), "boiling water", 0f, 3.5f);
        bagFillClip = R4ExtraAudioClip("airbag_fill.wav");
        bagCompressionClip = R4ExtraAudioClip("airbag_compress.wav");
        boilerWaterClip = R4ExtraAudioClip("boiler_simmer.wav");
    }

    void RestorePlantAudio(SteamPlant p)
    {
        plantLevels.Restore(p.GasCharge);
        SetGain(inflow!, 0);
        SetGain(bagCompression, 0);
        SetGain(boilerWater, 0);
    }

    internal void TickPlantAudio(SteamPlant p, bool fireBurning, float nativeHeat, double gameMinutes)
    {
        if (disposed) return;
        if (paused)
        {
            plantLevels.Restore(p.GasCharge);
            SetGain(inflow!, 0f);
            SetGain(bagCompression, 0f);
            SetGain(boilerWater, 0f);
            return;
        }
        float dt = Math.Clamp(Time.unscaledDeltaTime, 0f, .1f);
        bool clockRunning = !GameManager.m_IsPaused && Time.timeScale > 0;
        plantLevels.Advance(p, fireBurning, nativeHeat, dt, gameMinutes, clockRunning);
        UpdatePlantLoop(inflow!, bagFillClip, plantLevels.FillGain);
        UpdatePlantLoop(bagCompression, bagCompressionClip, plantLevels.CompressionGain);
        UpdatePlantLoop(boilerWater, boilerWaterClip, plantLevels.WaterGain);
    }

    void UpdatePlantLoop(Voice voice, AudioClip clip, float gain)
    {
        SetGain(voice, gain);
        Loop(voice, clip, gain > .001f);
    }
}
