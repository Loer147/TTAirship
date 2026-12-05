using System.Numerics;

namespace TTAirship;

internal sealed class R4OrbitCamera
{
    internal delegate float Clearance(Vector3 origin, Vector3 direction, float length);
    float previousDistance;
    bool shortened;
    const double RotationSeconds = .20;
    readonly List<(double Start,double Duration,Vector2 Degrees)> mouseTravel = new();
    double clock;
    float remainingPitch;

    internal void Reset() { previousDistance=0; shortened=false; CancelRotation(); }

    internal void CancelRotation()
    {
        mouseTravel.Clear();
        remainingPitch=0;
        clock=0;
    }

    // Average mouse angular velocity over a short time window. A constant movement
    // therefore builds up and releases linearly, and even a one-frame nudge travels
    // exactly its original angle. Integrate over actual frame intervals at both ends.
    internal void Rotate(ref float yaw,ref float pitch,float dx,float dy,float dt)
    {
        if(dt<=0)return;
        float targetPitch=Math.Clamp(pitch+remainingPitch,-65f,80f);
        dy=Math.Clamp(targetPitch+dy,-65f,80f)-targetPitch;
        if(dx!=0 || dy!=0){
            mouseTravel.Add((clock,dt,new Vector2(dx,dy)));
            remainingPitch+=dy;
        }
        if(mouseTravel.Count==0)return;
        double end=clock+dt;
        Vector2 degrees=default;
        for(int i=mouseTravel.Count-1;i>=0;--i){
            var sample=mouseTravel[i];
            double from=clock-sample.Start;
            double to=end-sample.Start;
            double part=Fraction(to,sample.Duration)-Fraction(from,sample.Duration);
            degrees+=sample.Degrees*(float)part;
            if(to>=sample.Duration+RotationSeconds)mouseTravel.RemoveAt(i);
        }
        yaw=MathF.IEEERemainder(yaw+degrees.X,360f);
        pitch=Math.Clamp(pitch+degrees.Y,-65f,80f);
        remainingPitch-=degrees.Y;
        clock=end;
        if(mouseTravel.Count==0)CancelRotation();
    }

    static double Fraction(double elapsed,double duration)
    {
        if(elapsed>=duration+RotationSeconds)return 1;
        static double Area(double t)=>t<=0 ? 0 : t>=RotationSeconds ? t-RotationSeconds*.5 : t*t/(2*RotationSeconds);
        return (Area(elapsed)-Area(elapsed-duration))/duration;
    }

    // The focus is the centre of the hull bounds. Pull in on the selected ray
    // first. If that would put the eye inside the ship, try the same azimuth
    // above the obstruction instead (e.g. looking up at a landed airship).
    internal Vector3 Resolve(Vector3 focus, Vector3 offset, Quaternion hull, Vector3 extents,
        float dt, Clearance clearance)
    {
        float wanted=offset.Length();
        if(wanted<=.001f)return focus;
        var direction=offset/wanted;
        var inverse=Quaternion.Conjugate(hull);
        float limit=clearance(focus,direction,wanted);
        float outside=ExitDistance(direction);
        if(limit<wanted && limit<outside){
            var flat=new Vector3(direction.X,0,direction.Z);
            flat=flat.LengthSquared()>.000001f?Vector3.Normalize(flat):Vector3.UnitZ;
            const float halfPi=MathF.PI/2;
            float elevation=MathF.Asin(Math.Clamp(direction.Y,-1,1));
            while(elevation<halfPi){
                elevation=Math.Min(halfPi,elevation+MathF.PI/12f);
                var raised=flat*MathF.Cos(elevation)+Vector3.UnitY*MathF.Sin(elevation);
                float clear=clearance(focus,raised,wanted);
                float exit=ExitDistance(raised);
                if(clear>=exit || clear-exit>limit-outside){
                    direction=raised;limit=clear;outside=exit;
                }
                if(clear>=exit)break;
            }
        }
        float distance=limit;
        if(shortened && previousDistance<limit){
            float recovery=1f-MathF.Exp(-6f*Math.Max(0,dt));
            distance=Math.Min(limit,Math.Max(outside,previousDistance+(limit-previousDistance)*recovery));
            if(limit-distance<.03f)distance=limit;
        }
        previousDistance=distance;
        shortened=distance<wanted-.01f;
        return focus+direction*Math.Max(.001f,distance);

        float ExitDistance(Vector3 ray){
            var v=Vector3.Abs(Vector3.Transform(ray,inverse));
            return .35f+Math.Min(extents.X/Math.Max(.00001f,v.X),
                Math.Min(extents.Y/Math.Max(.00001f,v.Y),extents.Z/Math.Max(.00001f,v.Z)));
        }
    }
}
