using UnityEngine;
using static TTAirship.AirshipAsset;

namespace TTAirship;

public sealed partial class Mod
{
    // Seat-relative positions in the cockpit side aisle, followed by the space behind the seat.
    static readonly Vector2[] seatExits={
        new(-.92f,-.35f),new(-1.16f,-.42f),new(-.86f,-.65f),
        new(-1.15f,-.75f),new(-.68f,-.92f),new(-.38f,-1.05f),new(0,-1.05f)
    };

    static Vector3? SeatExitFeet()
    {
        var asset=ship;
        var body=capsule;
        if(asset==null||body==null)return null;
        var root=asset.Root.transform;
        var local=V(asset.Data.SeatFeet)+SeatSlide();
        local.y=asset.Data.StandFeet[1];
        var up=root.TransformDirection(Vector3.up);
        var floor=asset.CockpitFloor;
        if(floor==null)return null;
        Physics.SyncTransforms();
        foreach(var offset in seatExits){
            if(StandingSpot(offset.x,offset.y) is {} feet)return feet;
        }
        // If furniture occupies the usual aisle, search around the seat at deck level.
        const float spacing=.35f;
        for(int ring=1;ring<=12;ring++){
            int samples=6*ring;
            float distance=spacing*ring;
            for(int i=0;i<samples;i++){
                float angle=2*MathF.PI*i/samples;
                if(StandingSpot(-distance*MathF.Cos(angle),-distance*MathF.Sin(angle)) is {} feet)return feet;
            }
        }
        return null;

        Vector3? StandingSpot(float x,float z)
        {
            var feet=root.TransformPoint(local+new Vector3(x,0,z));
            if(!floor.Raycast(new Ray(feet+up*.20f,-up),out _,.40f))return null;
            // Match the actual upright capsule and root offset used by MovePlayerFeet.
            return RoomToStand(feet-Vector3.up*.025f,body.radius+.015f)?feet:null;
        }
    }

    static Vector3 SavedExitRoot(Vector3 feet)=>
        ship!.Root.transform.InverseTransformPoint(feet+Vector3.up*(.03f-capsule!.center.y+capsule.height*.5f));
}
