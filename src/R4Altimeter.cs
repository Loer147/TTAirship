namespace TTAirship;

internal sealed class R4Altimeter
{
    internal const float Range = 200f;
    const float MetresPerSecond = 10f;
    float position;

    internal float Reset(float clearance)
    {
        position = Target(clearance);
        return position;
    }

    internal float Advance(float clearance, float seconds)
    {
        if (seconds > 0)
        {
            float travel = MetresPerSecond * seconds;
            position += Math.Clamp(Target(clearance) - position, -travel, travel);
        }
        return position;
    }

    static float Target(float clearance) => float.IsFinite(clearance) ? Math.Clamp(clearance,0f,Range) : Range;
}
