namespace TTAirship;

internal sealed class R4PlantSoundLevels
{
    float lastCharge, flowFraction, endPulse;
    double minutesSinceSample;
    int flowDirection;
    internal float FillGain { get; private set; }
    internal float CompressionGain { get; private set; }
    internal float WaterGain { get; private set; }

    internal void Restore(float charge)
    {
        lastCharge = charge;
        flowDirection = 0;
        flowFraction = endPulse = 0f;
        minutesSinceSample = 0;
        FillGain = CompressionGain = WaterGain = 0f;
    }

    internal void Advance(SteamPlant p, bool fireBurning, float nativeHeat, float seconds, double gameMinutes, bool clockRunning)
    {
        // GasCharge changes in game-time increments. Keep the same flow
        // across render frames between steps, only after observing movement.
        float target = p.BallonetMode == 0
            ? (p.AutoBalance ? 50f : p.GasCharge)
            : (p.BallonetMode > 0 ? 100f : 0f);
        int requested = Math.Sign(target - p.GasCharge);
        float transfer = p.GasCharge - lastCharge;
        if (clockRunning && (p.BallonetMode != 0 || p.AutoBalance))
        {
            minutesSinceSample += Math.Max(0, gameMinutes);
            if (gameMinutes > 0 && transfer != 0 && Math.Sign(transfer) == Math.Sign(target - lastCharge))
            {
                flowDirection = Math.Sign(transfer);
                double interval = Math.Max(SteamPlant.BoilerStepMinutes, minutesSinceSample);
                flowFraction = Math.Clamp((float)(Math.Abs(transfer) / (interval * SteamPlant.GasPointsPerGameMinute)), 0f, 1f);
                // A final fraction of a step can reach neutral in a single update.
                // Let that actual transfer be heard even from a silent start.
                endPulse = .18f;
                minutesSinceSample = 0;
            }
            if (requested == 0)
            {
                minutesSinceSample = 0;
                if (endPulse <= 0) flowDirection = 0;
            }
            else if (requested != flowDirection) flowDirection = 0;
        }
        else
        {
            minutesSinceSample = 0;
            flowDirection = 0;
            endPulse = 0;
        }
        endPulse = Math.Max(0f, endPulse - seconds);
        lastCharge = p.GasCharge;

        float flow = MathF.Sqrt(flowFraction);
        float balanceGain = 1f;
        if (p.BallonetMode == 0 && p.AutoBalance)
        {
            float distance = Math.Clamp(Math.Abs(target - p.GasCharge) / 10f, 0f, 1f);
            float ease = distance * distance * (3f - 2f * distance);
            // Keep the last real transfer audible, then release its tail at
            // neutral. Manual filling and compression use their full flow gain.
            balanceGain = requested == 0 ? .25f * endPulse / .18f : .25f + .75f * ease;
        }
        float filling = flowDirection > 0 ? (.60f + .36f * flow) * balanceGain : 0f;
        float compressing = flowDirection < 0 ? (.40f + .20f * flow) * balanceGain : 0f;
        FillGain = clockRunning ? Fade(FillGain, filling, seconds, 6f) : 0f;
        CompressionGain = clockRunning ? Fade(CompressionGain, compressing, seconds, 3f) : 0f;
        float simmer = Math.Clamp((p.Temperature - 95f) / 25f, 0f, 1f);
        float hot = Math.Clamp((p.Temperature - 120f) / 390f, 0f, 1f);
        float flame = Math.Clamp(nativeHeat / 80f, 0f, 1f);
        float water = SteamPlant.WaterEfficiency(p.BoilerLitres);
        float boiling = fireBurning ? simmer * water * (.20f + .23f * hot + .10f * flame) : 0f;
        WaterGain = Fade(WaterGain, boiling, seconds, 1.1f);
    }

    static float Fade(float current, float target, float seconds, float rate)
    {
        float step = Math.Max(0, seconds) * rate;
        return current + Math.Clamp(target - current, -step, step);
    }
}
