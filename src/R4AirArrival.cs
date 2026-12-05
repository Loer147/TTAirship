using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    static Vector3? nextArrivalPosition;
    static float arrivalYaw;

    static bool TryArrivalPose(R4Passage passage,SavedShip vessel,out Vector3 position)
    {
        if(nextArrivalPosition==null){
            var endpoint=passage.Id==R4AirRoutes.FerryId
                ? R4IronRoad.Arrival(scene,voyage.Region,player!)
                : airways.Single(x=>x.Id==passage.Id && x.Destination==voyage.Region);
            var asset=ship!;
            asset.SetRig("boarding.ladder",vessel.LadderPosition);
            asset.OpenDoor(vessel.DoorOpen,instant:true);
            asset.UpdateRig();
            var extents=asset.FlightBounds.extents;
            nextArrivalPosition=U(R4AirRoutes.ArrivalCenter(endpoint,Mathf.Max(extents.x,extents.z)+12,passage.Lateral,passage.Height));
            arrivalYaw=Bearing(-U(endpoint.Outward))+passage.HeadingOffset;
        }

        position=nextArrivalPosition.Value;
        var rotation=Quaternion.Euler(-vessel.Pitch,arrivalYaw,0);
        for(int i=0;i<8;i++){
            if(ClearPose(position,rotation,Vector3.zero)){
                nextArrivalPosition=null;
                return true;
            }
            position.y+=8;
        }
        nextArrivalPosition=position;
        return false;
    }
}
