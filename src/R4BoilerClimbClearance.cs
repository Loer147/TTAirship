using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    static string? LadderClimbBlocker(Vector3 feet,Vector3 next,bool attaching,bool outside=false)
    {
        var travel=next-feet;
        float distance=travel.magnitude;
        if(distance<.00001f)return null;
        var body=capsule!;
        // Keep the sole clear of the deck and the top of the boiler during the
        // horizontal part of a grab. Standing contact is expected at both ends.
        float radius=body.radius-.025f;
        var bottom=feet+Vector3.up*(body.radius+.04f);
        var top=feet+Vector3.up*Mathf.Max(body.radius+.04f,body.height-body.radius);
        var direction=travel/distance;
        var hits=lookHits;
        int count=Physics.CapsuleCastNonAlloc(bottom,top,radius,direction,hits,distance,~0,QueryTriggerInteraction.Ignore);
        if(count==hits.Length){
            hits=Physics.CapsuleCastAll(bottom,top,radius,direction,distance,~0,QueryTriggerInteraction.Ignore);
            count=hits.Length;
        }
        Collider? touching=null;
        for(int i=0;i<count;i++){
            var hit=hits[i];
            var other=hit.collider;
            if(other==null || IsPlayer(other) || !CollidesWithPlayer(other))continue;
            if(outside){
                if(!External(other))continue;
                // Unity can report an initial overlap with a synthetic normal opposite
                // to the cast. Allow lifting away from the surface under the player's boots.
                if(hit.distance==0 && hit.point.sqrMagnitude==0 && direction.y>0){
                    if(touching!=null && touching!=other)return other.name;
                    touching=other;continue;
                }
            }else if(ship!.Owns(other)){
                var name=other.name;
                if(name.StartsWith("COL_EQ_BoilerSideLadder",StringComparison.Ordinal))continue;
                if(name.StartsWith("COL_EQ_BoilerDrum",StringComparison.Ordinal) &&
                    (!attaching || ship.Root.transform.InverseTransformPoint(feet).y>=2.55f &&
                     ship.Root.transform.InverseTransformPoint(next).y>=2.55f))continue;
                if(name.StartsWith("COL_CAB_Floor_Cockpit_Engine_Saloon",StringComparison.Ordinal)
                    && ship.Root.transform.InverseTransformPoint(feet).y>=-.10f &&
                    ship.Root.transform.InverseTransformPoint(next).y>=-.10f)continue;
            }
            if(Vector3.Dot(direction,hit.normal)<-.001f)return other.name;
        }
        if(touching==null)return null;
        return SurfaceBelow(feet+Vector3.up*.24f,.45f,out var support,forClimber:true) &&
            support.collider==touching && Vector3.Dot(direction,support.normal)>0 ? null : touching.name;
    }
}
