using System.Numerics;
using TTAirship.R4;

namespace TTAirship;

// R4 vertices have already been baked in game axes, with the rest rotation
// baked into the vertices. Apply only the change from that authored pose.
internal static class R4RigSpace
{
    internal const string ProjectedHorizon="INT_R3_姿态俯仰球";
    internal static (Vector3 Scale,Quaternion Rotation) Projection(Matrix4x4 parent)
    {
        var basis=AirshipRig.ToGameMatrix(parent,1f);
        if(!Matrix4x4.Decompose(basis,out var scale,out var rotation,out _))
            throw new InvalidDataException("Invalid R4 horizon projection");
        return (scale,Quaternion.Normalize(rotation));
    }
    internal static Quaternion ProjectedAngle(Matrix4x4 local) =>
        Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(AirshipRig.ToGameMatrix(local,1f)));
    internal static (Vector3 Position, Quaternion Rotation) World(Matrix4x4 matrix,Matrix4x4 rest,
        Matrix4x4 inverseRest,Vector3 pivot,float scale)
    {
        var movement=(matrix.Translation-rest.Translation)*(scale/.0024f);
        var r=Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(inverseRest*matrix));
        return (pivot+new Vector3(movement.Y,movement.Z,-movement.X),
                new Quaternion(-r.Y,-r.Z,r.X,r.W));
    }
}
