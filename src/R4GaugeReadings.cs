namespace TTAirship;

// These are the moving indications only. Propeller phases, operating controls
// and alarm inputs stay on the instantaneous mechanical values.
internal sealed class R4GaugeReadings
{
    internal const float AirspeedRange = 70f;
    readonly Dictionary<string,float> displayed = new(StringComparer.Ordinal);
    float verticalSeconds, verticalSum, sampledVertical;

    internal void Reset()
    {
        displayed.Clear();
        verticalSeconds = verticalSum = sampledVertical = 0;
    }

    internal float Read(string id, float actual, float seconds)
    {
        float rate = id switch {
            "vertical_speed" => 7f,                 // m/s per second
            "airspeed" => 12f,                      // km/h per second
            "heading" => 36f, "pitch" => 18f,       // degrees per second
            "turn_rate" => 16f,                     // degrees/s per second
            "rpm.l" or "rpm.r" => 360f,             // rpm per second
            "steam_pressure" => 12f,                // dial units per second
            "fire_temperature" => 90f, "cabin_temperature" => 3f, // Celsius per second
            "water_level" or "fuel_level" or "gas_charge" => 18f, // percent per second
            "engine_load" or "boiler_integrity" => 30f,
            "buoyancy" => 2.5f,
            _ => 0
        };
        if (rate == 0 || !float.IsFinite(actual)) return actual;
        if (id == "airspeed") actual = Math.Clamp(actual, 0f, AirspeedRange);
        if (!displayed.TryGetValue(id, out float previous)) {
            if (id == "vertical_speed") sampledVertical = actual;
            return displayed[id] = actual;
        }
        if (seconds <= 0) return previous;
        if (id == "vertical_speed") {
            // Average the displacement/time of a short interval. Tiny
            // back-and-forth at steady descent should not rattle the column.
            verticalSum += actual * seconds;
            verticalSeconds += seconds;
            if (verticalSeconds >= .10f) {
                float mean = verticalSum / verticalSeconds;
                if (Math.Abs(mean) <= .025f) sampledVertical = 0;
                else if (Math.Abs(mean - sampledVertical) >= .035f) sampledVertical = mean;
                verticalSeconds = verticalSum = 0;
            }
            actual = sampledVertical;
        }
        float delta = actual - previous;
        if (id == "heading") {
            if (delta > 180f) delta -= 360f;
            else if (delta < -180f) delta += 360f;
        }
        float next = previous + Math.Clamp(delta, -rate * seconds, rate * seconds);
        if (id == "heading") {
            if (next >= 360f) next -= 360f;
            else if (next < 0f) next += 360f;
        }
        return displayed[id] = next;
    }
}
