using UnityEngine;

namespace TTAirship;

internal static class R4Tail
{
    // Axes point along the swept hinge lines in the exported neutral game mesh.
    internal static void Apply(IReadOnlyDictionary<string,Transform> nodes, float turn, float pull)
    {
        float rudder = 24f * Mathf.Clamp(turn, -1f, 1f);
        float elevator = 22f * Mathf.Clamp(pull, -1f, 1f);
        nodes["R4Tail.RudderUpper"].localRotation = Quaternion.AngleAxis(rudder, new Vector3(0f, 1f, -.42f));
        nodes["R4Tail.RudderLower"].localRotation = Quaternion.AngleAxis(rudder, new Vector3(0f, 1f, .42f));
        nodes["R4Tail.ElevatorPort"].localRotation = Quaternion.AngleAxis(elevator, new Vector3(1f, 0f, -.42f));
        nodes["R4Tail.ElevatorStarboard"].localRotation = Quaternion.AngleAxis(elevator, new Vector3(1f, 0f, .42f));
    }
}
