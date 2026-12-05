using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    static bool CollidesWithPlayer(Collider other)=>!Physics.GetIgnoreLayerCollision(capsule!.gameObject.layer,other.gameObject.layer)
        && !Physics.GetIgnoreCollision(capsule,other);

    static bool RoomToStand(Vector3 feet,float radius,bool externalOnly=false)
    {
        float r=Mathf.Max(.1f,radius-.015f);
        var bottom=feet+Vector3.up*(r+.055f);
        var top=feet+Vector3.up*(Mathf.Max(2*r,capsule!.height)-r+.055f);
        var hits=overlaps;
        int count=Physics.OverlapCapsuleNonAlloc(bottom,top,r,hits,~0,QueryTriggerInteraction.Ignore);
        if(count==hits.Length){
            hits=Physics.OverlapCapsule(bottom,top,r,~0,QueryTriggerInteraction.Ignore);
            count=hits.Length;
        }
        for(int i=0;i<count;i++){
            var col=hits[i];
            if(col!=null && !IsPlayer(col) && (!externalOnly || External(col)) && CollidesWithPlayer(col))return false;
        }
        return true;
    }
}
