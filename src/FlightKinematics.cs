using System.Numerics;
namespace TTAirship;

public readonly record struct Pose(Vector3 Position,Quaternion Rotation);
internal readonly record struct HorizontalVelocity(float Forward,float Right)
{
    internal float Speed => MathF.Sqrt(Forward*Forward+Right*Right);
    internal HorizontalVelocity Scale(float fraction) => new(Forward*fraction,Right*fraction);
}
internal readonly record struct FlightMotion(Pose Pose,HorizontalVelocity Horizontal,float Up,float TurnFraction);
public static class FlightKinematics
{
    [ThreadStatic] static bool hasStepStartRot;
    [ThreadStatic] static Quaternion stepStartRot,stepEndRot;

    internal static bool TryGetStepStartRotation(Quaternion endRotation,out Quaternion startRotation)
    {
        if(hasStepStartRot && MathF.Abs(Quaternion.Dot(stepEndRot,endRotation))>.999999f){
            startRotation=stepStartRot;
            return true;
        }
        startRotation=default;
        return false;
    }

    public static Pose Advance(Pose pose,float forward,float up,float yaw,float dt,float radius,Func<Pose,Vector3,float,bool> clear)
    {
        dt=Math.Clamp(dt,0,.1f);
        float radians=yaw*MathF.PI/180;
        int steps=Math.Max(1,(int)MathF.Ceiling((MathF.Abs(forward)+MathF.Abs(up)+MathF.Abs(radians)*radius)*dt/.12f));
        float step=dt/steps;
        for(int i=0;i<steps;i++){
            var q=Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY,radians*step)*pose.Rotation);
            var delta=(Vector3.Transform(Vector3.UnitZ,q)*forward+Vector3.UnitY*up)*step;
            var next=new Pose(pose.Position+delta,q);
            // Cover the full angular arc, including rotation of each section's
            // centre around the ship root, not just its final orientation.
            bool prevHas=hasStepStartRot;var prevStart=stepStartRot;var prevEnd=stepEndRot;
            if(radians!=0f){hasStepStartRot=true;stepStartRot=pose.Rotation;stepEndRot=q;}
            else hasStepStartRot=false;
            bool ok;
            try{ok=clear(next,delta,radius*MathF.Abs(radians)*step);}
            finally{hasStepStartRot=prevHas;stepStartRot=prevStart;stepEndRot=prevEnd;}
            if(!ok)break;
            pose=next;
        }
        return pose;
    }
    // Scalar callers supply only the speed along the hull and retain their original steering path.
    public static Pose AdvanceSteered(Pose pose,float forward,float up,float yawRate,float pitchTarget,
        float dt,float radius,Func<Pose,Vector3,float,bool> clear) =>
        SweepSteered(pose,forward,up,yawRate,pitchTarget,dt,radius,clear,out _);

    internal static Pose SweepSteered(Pose pose,float forward,float up,float yawRate,float pitchTarget,
        float dt,float radius,Func<Pose,Vector3,float,bool> clear,out float acceptedFraction)
    {
        var velocity=new HorizontalVelocity(forward,0);
        return Sweep(pose,ref velocity,up,yawRate,pitchTarget,dt,radius,0,clear,out acceptedFraction);
    }

    // Velocities are expressed in the moving frame of the hull, with positive Right to starboard.
    // Each accepted change of heading reprojects the same world momentum onto that new frame.
    internal static FlightMotion AdvanceTrack(Pose pose,HorizontalVelocity horizontal,float up,float yawRate,
        float pitchTarget,float dt,float radius,float sideDragSeconds,Func<Pose,Vector3,float,bool> clear)
    {
        var after=horizontal;
        var end=Sweep(pose,ref after,up,yawRate,pitchTarget,dt,radius,sideDragSeconds,clear,out float accepted);
        if(accepted>0)return new(end,after.Scale(accepted),up*accepted,accepted);

        // Recover free translation from contact without dragging a hull through a wall or the ground.
        // Resolve every alternative from the same start, stopping after one accepted path.
        const float degrees=180f/MathF.PI;
        float pitch=MathF.Asin(Math.Clamp(Vector3.Transform(Vector3.UnitZ,pose.Rotation).Y,-1f,1f))*degrees;
        bool hadRotation=yawRate!=0f || MathF.Abs(pitchTarget-pitch)>1e-6f;
        if(hadRotation && (horizontal!=default || up!=0f)){
            after=horizontal;
            end=Sweep(pose,ref after,up,0,pitch,dt,radius,sideDragSeconds,clear,out accepted,keepRotation:true);
            if(accepted>0)return new(end,after.Scale(accepted),up*accepted,0);
        }
        bool TryUp(out FlightMotion lift){
            var v=default(HorizontalVelocity);
            var p=Sweep(pose,ref v,up,0,pitch,dt,radius,sideDragSeconds,clear,out float frac,keepRotation:true);
            lift=new(p,default,up*frac,0);
            return frac>0;
        }
        bool TryHorizontal(out FlightMotion move){
            var v=horizontal;
            var p=Sweep(pose,ref v,0,0,pitch,dt,radius,sideDragSeconds,clear,out float frac,keepRotation:true);
            move=new(p,v.Scale(frac),0,0);
            return frac>0;
        }
        bool TrySplitHorizontal(float vertical,out FlightMotion slide){
            if(horizontal.Forward!=0 && horizontal.Right!=0){
                // The bow can slide sideways off a wall; a scraping side can still move along it.
                bool forwardFirst=MathF.Abs(horizontal.Forward)>=MathF.Abs(horizontal.Right);
                for(int i=0;i<2;i++){
                    bool tryForward=i==0 ? forwardFirst : !forwardFirst;
                    var v=tryForward ? new HorizontalVelocity(horizontal.Forward,0) : new HorizontalVelocity(0,horizontal.Right);
                    var p=Sweep(pose,ref v,vertical,0,pitch,dt,radius,sideDragSeconds,clear,out float frac,keepRotation:true);
                    if(frac>0){slide=new(p,v.Scale(frac),vertical*frac,0);return true;}
                }
            }
            slide=default;
            return false;
        }
        if(up!=0f && horizontal!=default){
            if(horizontal.Speed>MathF.Abs(up)){
                if(TryHorizontal(out var m))return m;
                if(TrySplitHorizontal(up,out var su))return su;
                if(TrySplitHorizontal(0f,out var sh))return sh;
                if(TryUp(out var u))return u;
            }else{
                if(TrySplitHorizontal(up,out var su))return su;
                if(TryUp(out var u))return u;
                if(TryHorizontal(out var m))return m;
                if(TrySplitHorizontal(0f,out var sh))return sh;
            }
        }else if(up!=0f){
            if(TryUp(out var u))return u;
        }else if(horizontal!=default){
            if(TryHorizontal(out var m))return m;
            if(TrySplitHorizontal(0f,out var sh))return sh;
        }
        return new(pose,default,0,0);
    }

    static Pose Sweep(Pose pose,ref HorizontalVelocity velocity,float up,float yawRate,float pitchTarget,
        float dt,float radius,float sideDragSeconds,Func<Pose,Vector3,float,bool> clear,out float acceptedFraction,
        bool keepRotation=false)
    {
        acceptedFraction=1f;
        dt=Math.Clamp(dt,0,.1f);
        const float rad=MathF.PI/180f;
        if(dt<=0)return pose;
        var nose=Vector3.Transform(Vector3.UnitZ,pose.Rotation);
        float heading=MathF.Atan2(nose.X,nose.Z);
        float pitch=MathF.Asin(Math.Clamp(nose.Y,-1,1));
        float turn=keepRotation ? 0f : yawRate*rad*dt;
        float tilt=keepRotation ? 0f : pitchTarget*rad-pitch;
        if(!keepRotation && MathF.Abs(tilt)<=1e-6f)tilt=0f;
        float travel=(velocity.Speed+MathF.Abs(up))*dt;
        float arc=keepRotation ? 0f : radius*(MathF.Abs(turn)+MathF.Abs(tilt));
        int steps=Math.Max(1,(int)MathF.Ceiling((travel+arc)/.12f));
        float stepTime=dt/steps;
        float cosStep=MathF.Cos(turn/steps),sinStep=MathF.Sin(turn/steps);
        float drag=sideDragSeconds>0f ? MathF.Exp(-stepTime/sideDragSeconds) : 0;
        for(int i=1;i<=steps;i++){
            float t=(float)i/steps;
            float yaw=heading+turn*t;
            var rot=keepRotation ? pose.Rotation : Quaternion.CreateFromYawPitchRoll(yaw,-(pitch+tilt*t),0);
            var nextVelocity=velocity;
            if(sideDragSeconds>0 && (turn!=0 || velocity.Right!=0)){
                float along=velocity.Forward*cosStep+velocity.Right*sinStep;
                float side=(velocity.Right*cosStep-velocity.Forward*sinStep)*drag;
                if(turn==0 && MathF.Abs(side)<=.001f)side=0;
                nextVelocity=new(along,side);
            }
            float sin=MathF.Sin(yaw),cos=MathF.Cos(yaw);
            var delta=new Vector3(sin*nextVelocity.Forward+cos*nextVelocity.Right,up,
                cos*nextVelocity.Forward-sin*nextVelocity.Right)*stepTime;
            var next=new Pose(pose.Position+delta,rot);
            bool prevHas=hasStepStartRot;var prevStart=stepStartRot;var prevEnd=stepEndRot;
            if(!keepRotation && (turn!=0f || tilt!=0f)){hasStepStartRot=true;stepStartRot=pose.Rotation;stepEndRot=rot;}
            else hasStepStartRot=false;
            bool ok;
            try{ok=clear(next,delta,arc/steps);}
            finally{hasStepStartRot=prevHas;stepStartRot=prevStart;stepEndRot=prevEnd;}
            if(!ok){
                acceptedFraction=(float)(i-1)/steps;
                break;
            }
            pose=next;
            velocity=nextVelocity;
        }
        return pose;
    }

    public static Vector3 Carry(Vector3 world,Pose oldPose,Pose newPose)=>newPose.Position+
        Vector3.Transform(Vector3.Transform(world-oldPose.Position,Quaternion.Inverse(oldPose.Rotation)),newPose.Rotation);
    public static (Vector3 Center,Vector3 Extents) SweptBox(Vector3 localCenter,Vector3 size,Pose end,Vector3 translation,float angularPad)
    {
        var local=Vector3.Transform(translation,Quaternion.Inverse(end.Rotation));
        return (end.Position+Vector3.Transform(localCenter,end.Rotation)-translation*.5f,
            size*.5f+Vector3.Abs(local)*.5f+new Vector3(angularPad));
    }
}
