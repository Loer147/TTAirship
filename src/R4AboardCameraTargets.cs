using Il2Cpp;
using UnityEngine;

namespace TTAirship;

internal static class R4AboardCameraTargets
{
    static System.Numerics.Vector3 N(Vector3 v) => new(v.x, v.y, v.z);
    static Vector3 U(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);
    static Vector3 CarryPoint(Vector3 world, Pose oldPose, Pose nextPose)
        => U(FlightKinematics.Carry(N(world), oldPose, nextPose));

    static float Wrap360(float deg)
    {
        deg %= 360f;
        if (deg < 0f) deg += 360f;
        return deg;
    }

    internal static void CarryYawLimits(vp_FPSCamera? fpsCamera, float yawDegrees)
    {
        if (fpsCamera == null || Mathf.Abs(yawDegrees) <= .00001f) return;
        var def = fpsCamera.DefaultRotationYawLimit;
        var cur = fpsCamera.RotationYawLimit;
        if (cur != def)
        {
            fpsCamera.RotationYawLimit = new Vector2(
                Wrap360(cur.x + yawDegrees),
                Wrap360(cur.y + yawDegrees));
        }
        if (fpsCamera.m_LockRotationLimit)
        {
            var locked = fpsCamera.m_LockedRotationYawLimit;
            if (locked != def)
            {
                fpsCamera.m_LockedRotationYawLimit = new Vector2(
                    Wrap360(locked.x + yawDegrees),
                    Wrap360(locked.y + yawDegrees));
            }
        }
    }

    internal static void Carry(Pose oldPose, Pose nextPose, Quaternion oldRotation, Quaternion nextRotation,
        float yawDegrees, Transform? playerRoot, vp_FPSCamera? fpsCamera)
    {
        var pa = GameManager.GetPlayerAnimationComponent();
        if (pa != null && pa.m_LookAtActive)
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

        CarryActivePlayerTimeline(oldPose, nextPose, hasRotation, deltaRotation, hasYaw, yawDegrees, fpsCamera, pa);
    }

    static void CarryActivePlayerTimeline(Pose oldPose, Pose nextPose, bool hasRotation, Quaternion deltaRotation,
        bool hasYaw, float yawDegrees, vp_FPSCamera? fpsCamera, PlayerAnimation? pa)
    {
        try
        {
            if (!Il2CppTLD.Trader.TraderRadio.s_IsOnRadio && !TLD_TimelineDirector.s_IsGameplayPlayerTimelineActive)
                return;

            if (pa != null && pa.m_CinematicRefPotsitionInitialized)
            {
                pa.m_WorldSpaceViewRefPosition = CarryPoint(pa.m_WorldSpaceViewRefPosition, oldPose, nextPose);
                if (hasRotation)
                    pa.m_WorldSpaceViewRefRotation = deltaRotation * pa.m_WorldSpaceViewRefRotation;
            }

            if (GameManager.GetPlayerTimelineDirector() is { } dir && dir != null)
            {
                if (dir.m_IsPlaying)
                {
                    dir.m_FPPositionOnPlay = CarryPoint(dir.m_FPPositionOnPlay, oldPose, nextPose);
                    if (hasRotation)
                        dir.m_FPRotationOnPlay = deltaRotation * dir.m_FPRotationOnPlay;
                }
                if (dir.GetComponent<TimelinePlayback>() is { } tp && tp != null && tp.m_TimelineBeingPlayedOnPlayer)
                {
                    tp.m_PlayerSyncStartPosition = CarryPoint(tp.m_PlayerSyncStartPosition, oldPose, nextPose);
                    if (hasRotation)
                    {
                        tp.m_PlayerSyncStartRotation = deltaRotation * tp.m_PlayerSyncStartRotation;
                        tp.m_OriginalCameraRotation = deltaRotation * tp.m_OriginalCameraRotation;
                    }
                    if (hasYaw)
                    {
                        var origLim = tp.m_OriginalCameraYawLimit;
                        var defLim = fpsCamera != null ? fpsCamera.DefaultRotationYawLimit : new Vector2(-360f, 360f);
                        if (origLim != Vector2.zero && origLim != defLim)
                        {
                            tp.m_OriginalCameraYawLimit = new Vector2(
                                Wrap360(origLim.x + yawDegrees),
                                Wrap360(origLim.y + yawDegrees));
                        }
                    }
                }
            }
        }
        catch { }
    }
}
