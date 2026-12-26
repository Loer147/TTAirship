using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    static Vector3? nextArrivalPosition;
    static R4AirRoutes.Endpoint? arrivalEndpoint;
    static float arrivalYaw, arrivalClearance;
    static int arrivalAttempts;

    static void ResetArrivalSearch()
    {
        nextArrivalPosition=null;
        arrivalEndpoint=null;
        arrivalAttempts=0;
    }

    static bool TryArrivalPose(R4Passage passage,SavedShip vessel,out Vector3 position)
    {
        var asset=ship!;
        float bottomY=asset.Data.Bounds[0][1];
        if(nextArrivalPosition==null || arrivalEndpoint==null){
            var endpoint=R4AirRoutes.AllFrom(scene).Single(x=>x.Id==passage.Id && x.Destination==voyage.Region);
            asset.SetRig("boarding.ladder",vessel.LadderPosition);
            asset.SetRig("thrust.tilt",vessel.Plant?.Tilt??0f);
            asset.SetRig("tail.rudder",0f);
            asset.SetRig("tail.elevator",0f);
            asset.OpenDoor(vessel.DoorOpen,instant:true);
            asset.UpdateRig();
            var extents=asset.FlightBounds.extents;
            arrivalClearance=Mathf.Max(extents.x,extents.z)+12f;
            var basePos=U(R4AirRoutes.ArrivalCenter(endpoint,arrivalClearance,0f,passage.Height));
            basePos.y=Mathf.Max(basePos.y,endpoint.MinRootY);
            float probeTop=Mathf.Max(basePos.y,endpoint.ApproachY)+260f;
            if(SurfaceBelow(new Vector3(basePos.x,probeTop,basePos.z),probeTop-basePos.y+120f,out var ground))
                basePos.y=Mathf.Max(basePos.y,ground.point.y-bottomY+6f);
            nextArrivalPosition=basePos;
            arrivalEndpoint=endpoint;
            arrivalYaw=Bearing(-U(endpoint.Outward));
            arrivalAttempts=0;
        }

        var rotation=Quaternion.Euler(0f,arrivalYaw,0);
        if(arrivalAttempts==0){
            position=nextArrivalPosition.Value;
            for(int i=0;i<8;i++){
                if(ClearPose(position,rotation,Vector3.zero)){
                    ResetArrivalSearch();
                    return true;
                }
                position.y+=8f;
            }
            arrivalAttempts=1;
            return false;
        }

        var ep=arrivalEndpoint;
        float safeMinY=Mathf.Max(nextArrivalPosition.Value.y,ep.ApproachY);
        var centerPos=U(R4AirRoutes.ArrivalCenter(ep,arrivalClearance,0f,0f));
        centerPos.y=safeMinY;
        if(arrivalAttempts==1){
            var inward=-U(ep.Outward);
            var right=Vector3.Cross(Vector3.up,inward);
            if(right.sqrMagnitude<1e-4f)right=Vector3.right;
            else right.Normalize();
            Vector3[] dirs={
                Vector3.zero,inward,right,-right,
                (inward+right).normalized,(inward-right).normalized
            };
            float[] radii=ep.Scene=="BlackrockPrisonSurvivalZone" ? new[]{0f,20f} : new[]{0f,45f,90f};
            foreach(float r in radii){
                for(int d=r==0f?0:1;d<dirs.Length;d++){
                    if(r==0f && d>0)break;
                    var p=centerPos+dirs[d]*r;
                    p.y=safeMinY;
                    if(SurfaceBelow(new Vector3(p.x,p.y+260f,p.z),380f,out var g))
                        p.y=Mathf.Max(p.y,g.point.y-bottomY+6f);
                    for(int lift=0;lift<2;lift++){
                        var cand=p+Vector3.up*(lift*24f);
                        if(ClearPose(cand,rotation,Vector3.zero)){
                            position=cand;
                            ResetArrivalSearch();
                            return true;
                        }
                    }
                }
            }
            arrivalAttempts=2;
            position=default;
            return false;
        }

        position=centerPos;
        position.y=safeMinY+96f;
        if(SurfaceBelow(new Vector3(position.x,position.y+260f,position.z),380f,out var highGround))
            position.y=Mathf.Max(position.y,highGround.point.y-bottomY+20f);
        for(int lift=0;lift<12;lift++){
            var cand=position+Vector3.up*(lift*20f);
            if(ClearPose(cand,rotation,Vector3.zero)){position=cand;break;}
        }
        ResetArrivalSearch();
        return true;
    }
}
