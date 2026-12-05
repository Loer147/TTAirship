using Il2Cpp;
using UnityEngine;

namespace TTAirship;

internal static class R4Footsteps
{
    internal static string? Surface(string name,string role) => (name,role) switch
    {
        ("COL_CAB_Entrance_Steel_Sill",_) => "Metal",
        (_,"walk_surface") => "WoodSolid",
        (_,"walkable_platform" or "boiler_drum" or "boiler_foundation" or "service_ladder_body"
            or "ladder_rung" or "ladder_side" or "platform_edge") => "Metal",
        _ => null
    };

    // Keep signed progress. Leaning back and forth over the same few centimetres
    // does not accumulate extra footfalls; a sustained descent sounds just like an ascent.
    internal static bool CrossedRung(ref float travel,float metres,float spacing)
    {
        travel+=metres;
        if(Math.Abs(travel)<spacing)return false;
        travel%=spacing;
        return true;
    }

    internal static void Climb(ref float travel,float metres,float spacing,Vector3 footPosition)
    {
        if(CrossedRung(ref travel,metres,spacing))
            GameManager.GetFootStepSoundsComponent()?.PlayFootStepSound(footPosition,"Metal");
    }
}
