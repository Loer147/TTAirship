using N = System.Numerics.Vector3;
using UnityEngine;

namespace TTAirship;

// A camera-facing snow card can cross the wall even when its particle is outdoors.
// A disc enclosing the card is conservative at its corners, but has no thickness:
// an exterior card parallel to a window remains visible right up to the glass.
internal static class R4SnowSheet
{
    const float Bottom = -.008f, Top = 4.769f, Aft = -12.6454f, Nose = 25.305f;
    const int Rows = 12, Columns = 76;
    const float StepY = (Top-Bottom)/Rows, StepZ = (Nose-Aft)/Columns;
    readonly record struct Width(float Min, float Max);
    static Width[]? sections;

    internal static void Prepare()
    {
        if (sections != null) return;
        var cells = new Width[Rows*Columns];
        ReadOnlySpan<float> samples = stackalloc float[] { .002f, .5f, .998f };
        for (int row = 0; row < Rows; row++)
        for (int col = 0; col < Columns; col++)
        {
            float left = 0, right = 0;
            // Include both ends of the slice around sloping panes, walls and raised floors.
            foreach (float fy in samples)
            foreach (float fz in samples)
            {
                float y = Bottom+(row+fy)*StepY, z = Aft+(col+fz)*StepZ;
                left = Math.Min(left, Edge(y, z, -1));
                right = Math.Max(right, Edge(y, z, 1));
            }
            cells[row*Columns+col] = new Width(left, right);
        }
        sections = cells;
    }

    static float Edge(float y, float z, int sign)
    {
        float lo = 0, hi = 5.545f;
        Vector3 p = default;
        p.y = y;
        p.z = z;
        for (int i = 0; i < 13; i++)
        {
            float mid = (lo+hi)*.5f;
            p.x = sign*mid;
            if (R4CabinShape.Contains(p)) lo = mid; else hi = mid;
        }
        return sign*lo;
    }

    static int Row(float y) => Math.Clamp((int)((y-Bottom)/StepY), 0, Rows-1);
    static int Column(float z) => Math.Clamp((int)((z-Aft)/StepZ), 0, Columns-1);

    internal static bool Touches(N point, N unitNormal, float radius)
    {
        if (radius <= 0 || point.X < -5.545f-radius || point.X > 5.545f+radius ||
            point.Y < Bottom-radius || point.Y > Top+radius || point.Z < Aft-radius || point.Z > Nose+radius)
            return false;
        // Project the disc onto each cabin axis before visiting the few affected hull slices.
        var normal = N.Abs(unitNormal);
        var extent = N.SquareRoot(N.Max(N.Zero, N.One-normal*normal))*radius;
        var min = point-extent;
        var max = point+extent;
        if (max.X < -5.545f || min.X > 5.545f || max.Y < Bottom || min.Y > Top || max.Z < Aft || min.Z > Nose)
            return false;
        float r2 = radius*radius;
        var cells = sections!;
        for (int row = Row(min.Y), endY = Row(max.Y); row <= endY; row++)
        for (int col = Column(min.Z), endZ = Column(max.Z); col <= endZ; col++)
        {
            var width = cells[row*Columns+col];
            if (width.Min == width.Max || max.X < width.Min || min.X > width.Max) continue;
            var low = new N(width.Min, Bottom+row*StepY, Aft+col*StepZ);
            var high = new N(width.Max, low.Y+StepY, low.Z+StepZ);
            if (N.DistanceSquared(point, N.Clamp(point, low, high)) > r2) continue;
            var center = (low+high)*.5f;
            if (Math.Abs(N.Dot(point-center, unitNormal)) <= N.Dot((high-low)*.5f, normal)+.0001f)
                return true;
        }
        return false;
    }
}
