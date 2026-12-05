using System.Numerics;

namespace TTAirship;

internal readonly record struct HullStrike(Vector3 Point,Vector3 Normal,float InwardSpeed,float Damage);

internal sealed class R4Impact
{
    const float LandingLimit=2.0f, DescentWarningOff=1.8f;
    const float AudibleContact=.55f;
    sealed class Contact
    {
        internal int Obstacle;
        internal Vector3 Normal,Point;
        internal double LastSeen;
        internal double ReportedAt=-1;
    }

    readonly List<Contact> contacts=new();
    double time,flashUntil;
    bool descending;
    HullStrike strongest;

    internal float LampLevel => time<flashUntil ? 3f : descending ? 1f : 0f;

    internal void Reset()
    {
        contacts.Clear();
        time=flashUntil=0;
        descending=false;
        strongest=default;
    }

    internal void BeginFrame(float seconds)
    {
        time+=seconds;
        strongest=default;
        for(int i=contacts.Count-1;i>=0;--i)
            if(time-contacts[i].LastSeen>.30)contacts.RemoveAt(i);
    }

    internal static Vector3 VelocityAt(Vector3 velocity,Vector3 angularVelocity,Vector3 arm)=>
        velocity+Vector3.Cross(angularVelocity,arm);

    internal void RefreshQuietContact(int obstacle)
    {
        foreach(var touch in contacts)
            if(touch.Obstacle==obstacle)touch.LastSeen=time;
    }

    // No movement means no separation. A parked pilot can spend several
    // seconds at neutral and then push on the very same surface again.
    internal void HoldAtRest()
    {
        foreach(var touch in contacts)touch.LastSeen=time;
    }

    // Inputs are the speed immediately before obstruction and the outward surface
    // normal. The vertical part directed into a supporting surface is less well
    // absorbed by the gondola than a horizontal impact of the same speed.
    internal void Observe(int obstacle,Vector3 point,Vector3 normal,Vector3 velocity,float? centreVertical=null)
    {
        float inward=-Vector3.Dot(velocity,normal);
        if(inward<=0)return;
        Contact? touch=null;
        foreach(var existing in contacts){
            bool near=Vector3.DistanceSquared(existing.Point,point)<2.25f;
            bool aligned=Vector3.Dot(existing.Normal,normal)>.82f;
            if(aligned && (near || existing.Obstacle==obstacle)){touch=existing;break;}
        }
        float speed=inward, excess;
        if(normal.Y>=.45f){
            // A slow touchdown on a supporting face is quiet. Its horizontal
            // component can still strike an uphill face, even on the same mesh.
            float closingFromSide=-(velocity.X*normal.X+velocity.Z*normal.Z);
            float side=Math.Clamp(closingFromSide,0f,inward);
            float sink=Math.Min(-(centreVertical??velocity.Y),inward/normal.Y);
            // A rotating bow/stern can hit the ground while the centre hovers.
            float rotational=Math.Clamp(((centreVertical??velocity.Y)-velocity.Y)*normal.Y,0f,inward);
            speed=Math.Max(side,rotational);
            excess=Math.Max(0f,speed-2.4f);
            if(sink>LandingLimit){
                speed=Math.Max(speed,sink);
                excess=Math.Max(excess,(sink-1.4f)*3f);
            }
        }else{
            // Preserve the existing inward-speed response for side impacts,
            // including trees, cliffs, overhangs and upper hull contacts.
            float down=Math.Clamp(-velocity.Y*Math.Max(0f,normal.Y)/inward,0f,1f);
            speed=inward>=AudibleContact+.45f*down ? inward : 0f;
            excess=Math.Max(0f,inward-(2.4f-down))*(1f+2f*down);
        }
        bool audible=speed>=AudibleContact;
        // Resting on the ground at 60fps must not allocate contacts. Existing
        // contacts still renew on tiny pushes, so pushing against a wall cannot
        // repeatedly damage the ship until there has been a genuine separation.
        if(touch==null){
            if(!audible)return;
            touch=new Contact{Obstacle=obstacle,Normal=normal};contacts.Add(touch);
        }
        touch.LastSeen=time;
        touch.Point=point;
        touch.Normal=normal;
        if(!audible || (touch.ReportedAt>=0 && touch.ReportedAt!=time))return;
        float damage=Math.Min(70f,.32f*excess*excess);
        if(damage>strongest.Damage || (damage==strongest.Damage && speed>strongest.InwardSpeed))
            strongest=new(point,normal,speed,damage);
        touch.ReportedAt=time;
    }

    internal HullStrike FinishFrame(float verticalSpeed)
    {
        if(verticalSpeed<=-LandingLimit)descending=true;
        else if(verticalSpeed>=-DescentWarningOff)descending=false;
        if(strongest.InwardSpeed>0f)flashUntil=time+3;
        return strongest;
    }
}
