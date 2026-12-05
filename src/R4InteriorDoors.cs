using System.Numerics;
using Mathf=UnityEngine.Mathf;

namespace TTAirship;

// The two physical door boxes are children of the authored animated leaves.
// Work in ship space so a world-upright standing or crouched player also has
// the right silhouette when the airship pitches.
internal sealed class R4InteriorDoor
{
    internal readonly record struct Body(Vector3 A,Vector3 B,float Radius);
    readonly Vector3 min,max;
    readonly Vector3[] positions;
    readonly Quaternion[] rotations;
    readonly float[] times;
    readonly float travel;

    static Vector3 V(float[] a)=>new(a[0],a[1],a[2]);

    internal R4InteriorDoor(AssetData data,string input,string collider)
    {
        var leaf=data.Colliders.Single(c=>c.Name==collider);
        var node=data.Nodes.Single(n=>n.Name==leaf.Node);
        var motion=data.ExtraMotions.Single(m=>m.Input==input && m.Node==node.Parent);
        var pivot=V(node.Pivot)-V(data.Nodes.Single(n=>n.Name==motion.Node).Pivot);
        var corners=leaf.Boxes.Single().Select(p=>pivot+V(p)).ToArray();
        min=corners.Aggregate(Vector3.Min);
        max=corners.Aggregate(Vector3.Max);
        times=motion.Times;
        positions=motion.Keys.Select(V).ToArray();
        rotations=motion.Keys.Select(k=>Quaternion.Normalize(new(k[3],k[4],k[5],k[6]))).ToArray();
        // Maximum displacement in metres for one unit of animation. The R4
        // leaves translate along Z or rotate about Y; vertical extent adds no arc.
        float reach=corners.Max(p=>MathF.Sqrt(p.X*p.X+p.Z*p.Z));
        for(int i=1;i<times.Length;i++){
            float angle=2*MathF.Acos(Math.Clamp(Math.Abs(Quaternion.Dot(rotations[i-1],rotations[i])),0f,1f));
            travel=Math.Max(travel,(Vector3.Distance(positions[i-1],positions[i])+angle*reach)/(times[i]-times[i-1]));
        }
    }

    internal bool Blocked(Body body,float from,float to)
    {
        if(from==to)return false;
        float distance=Math.Abs(from-to)*travel;
        int steps=Math.Max(1,(int)MathF.Ceiling(distance/.05f));
        // A leaf point can move at most half a sample spacing from the nearest
        // sampled position. Include that distance when testing intervening poses.
        float clearance=body.Radius+.012f+distance/(2*steps);
        float limit=clearance*clearance;
        float previous=DistanceSquared(body,from);
        for(int i=1;i<=steps;i++){
            float current=DistanceSquared(body,from+(to-from)*i/steps);
            // A door already touched by the player may withdraw from contact.
            if(current<=limit && current<=previous+.000001f)return true;
            previous=current;
        }
        return false;
    }

    float DistanceSquared(Body body,float time)
    {
        int i=1;
        while(i<times.Length-1 && time>times[i])i++;
        float t=Math.Clamp((time-times[i-1])/(times[i]-times[i-1]),0f,1f);
        var position=Vector3.Lerp(positions[i-1],positions[i],t);
        var inverse=Quaternion.Conjugate(Quaternion.Slerp(rotations[i-1],rotations[i],t));
        var a=Vector3.Transform(body.A-position,inverse);
        var b=Vector3.Transform(body.B-position,inverse);
        var direction=b-a;
        var offset=a-Vector3.Clamp(a,min,max);
        if(Vector3.Dot(offset,direction)>=0)return offset.LengthSquared();
        offset=b-Vector3.Clamp(b,min,max);
        if(Vector3.Dot(offset,direction)<=0)return offset.LengthSquared();
        // Squared segment-to-box distance is convex. Its derivative vanishes
        // at the closest point; 12 bisections locate it within half a millimetre.
        float lo=0,hi=1;
        for(int j=0;j<12;j++){
            float mid=(lo+hi)*.5f;
            var p=a+direction*mid;
            offset=p-Vector3.Clamp(p,min,max);
            if(Vector3.Dot(offset,direction)<0)lo=mid;else hi=mid;
        }
        var nearest=a+direction*((lo+hi)*.5f);
        return Vector3.DistanceSquared(nearest,Vector3.Clamp(nearest,min,max));
    }
}

public sealed partial class Mod
{
    static R4InteriorDoor.Body? RoomDoorBody()
    {
        if(ship==null || player==null || capsule==null)return null;
        var transform=ship.Root.transform;
        var center=capsule.transform.TransformPoint(capsule.center);
        float radius=capsule.radius;
        var axis=capsule.transform.up*Mathf.Max(0,capsule.height*.5f-radius);
        var a=transform.InverseTransformPoint(center-axis);
        var b=transform.InverseTransformPoint(center+axis);
        return new R4InteriorDoor.Body(new(a.x,a.y,a.z),new(b.x,b.y,b.z),radius);
    }
    static void ToggleRoomDoor(R4InteriorDoor door,ref bool open,float position,string sound)
    {
        if(open && RoomDoorBody() is {} body && door.Blocked(body,position,0)){
            Notice(L10n.Pick("门扇被挡住了，退开一点再关门。","The door is obstructed. Step back before closing it."));return;
        }
        open=!open;
        audio?.Action(sound,open);
    }
    static void StepRoomDoor(R4InteriorDoor door,ref bool open,ref float position,float step,string sound,R4InteriorDoor.Body? body)
    {
        float target=open?1:0;
        if(position==target)return;
        if(!open && body is {} occupant && door.Blocked(occupant,position,0)){
            open=true;target=1;
            audio?.Action(sound,true);
        }
        float next=Mathf.MoveTowards(position,target,step);
        if(open && body is {} person && door.Blocked(person,position,next))return;
        position=next;
    }
}
