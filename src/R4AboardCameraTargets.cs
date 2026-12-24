using Il2Cpp;
using UnityEngine;

namespace TTAirship;

internal static class R4AboardCameraTargets
{
    static System.Numerics.Vector3 N(Vector3 v) => new(v.x, v.y, v.z);
    static Vector3 U(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
    static Vector3 CarryPoint(Vector3 world, Pose oldPose, Pose nextPose)
        => U(FlightKinematics.Carry(N(world), oldPose, nextPose));

    internal static void Carry(Pose oldPose, Pose nextPose, Quaternion oldRotation, Quaternion nextRotation,
        float yawDegrees, Transform? playerRoot, vp_FPSCamera? fpsCamera)
    {
        if (GameManager.GetPlayerAnimationComponent() is {} pa && pa != null && pa.m_LookAtActive)
        {
            pa.m_LookAtTarget = CarryPoint(pa.m_LookAtTarget, oldPose, nextPose);
        }

        Quaternion deltaRotation = nextRotation * Quaternion.Inverse(oldRotation);
        bool hasRotation = deltaRotation.x * deltaRotation.x
                           + deltaRotation.y * deltaRotation.y
                           + deltaRotation.z * deltaRotation.z > 1e-12f;
        bool hasYaw = Mathf.Abs(yawDegrees) > .00001f;
        Quaternion yawRotation = hasYaw ? Quaternion.Euler(0f, yawDegrees, 0f) : Quaternion.identity;

        if (fpsCamera != null && fpsCamera.m_PanViewCamera is {} pan && pan != null &&
            (pan.m_IsPanning || pan.m_IsDetachedFromPlayer))
        {
            pan.m_TargetPos = CarryPoint(pan.m_TargetPos, oldPose, nextPose);
            pan.m_OriginalPos = CarryPoint(pan.m_OriginalPos, oldPose, nextPose);
            pan.m_LerpStartPos = CarryPoint(pan.m_LerpStartPos, oldPose, nextPose);
            if (hasRotation)
            {
                pan.m_TargetRot = deltaRotation * pan.m_TargetRot;
                pan.m_LerpStartRot = deltaRotation * pan.m_LerpStartRot;
            }
            if (hasYaw)
                pan.m_OriginalRot = yawRotation * pan.m_OriginalRot;
            if (pan.m_IsDetachedFromPlayer && !pan.m_IsPanning && pan.transform is {} pt && pt != null &&
                (playerRoot == null || !pt.IsChildOf(playerRoot)))
            {
                pt.SetPositionAndRotation(
                    CarryPoint(pt.position, oldPose, nextPose),
                    hasRotation ? deltaRotation * pt.rotation : pt.rotation);
            }
        }

        if (GameManager.GetPlayerInConstrainedCamera() is {} cc && cc != null &&
            cc.m_ConstrainedState != PlayerInConstrainedCamera.ConstrainedState.Unconstrained)
        {
            cc.m_TargetPos = CarryPoint(cc.m_TargetPos, oldPose, nextPose);
            cc.m_LerpStartPos = CarryPoint(cc.m_LerpStartPos, oldPose, nextPose);
            if (hasRotation)
            {
                cc.m_TargetRot = deltaRotation * cc.m_TargetRot;
                cc.m_LerpStartRot = deltaRotation * cc.m_LerpStartRot;
            }
            if (hasYaw)
            {
                cc.m_LerpStartCameraYaw += yawDegrees;
                cc.m_TargetCameraYaw += yawDegrees;
            }
        }

        if (hasYaw &&
            GameManager.GetPlayerManagerComponent() is {} pm && pm != null && pm.m_IsLookAtTargetForTimeActive)
        {
            var timed = pm.m_LookAtTargetForTime;
            timed.m_RestoreCameraOrientation = yawRotation * timed.m_RestoreCameraOrientation;
            timed.m_CameraTargetOrientation = yawRotation * timed.m_CameraTargetOrientation;
            pm.m_LookAtTargetForTime = timed;
        }
    }
}
