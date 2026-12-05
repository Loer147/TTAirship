using System.Numerics;

namespace TTAirship;

// Sample once per rendered view. Direction stays in world space when the
// player turns during recoil. A returning oscillation ends at exactly zero.
internal sealed class R4CameraImpulse
{
    Vector3 toward;
    float onset,duration,strength;

    internal void Clear()=>duration=0;
    internal bool ActiveAt(float now)=>duration>0 && now>=onset && now-onset<duration;

    internal void Strike(Vector3 outward,float speed,float now)
    {
        float length=outward.Length();
        if(length<.001f || speed<=0)return;
        toward=-outward/length;
        float severity=Math.Clamp((speed-.55f)/11f,0f,1f);
        strength=.075f+.925f*severity;
        duration=.15f+.31f*severity;
        onset=now;
    }

    internal bool Sample(float now,Quaternion eye,bool exterior,out Vector3 localShift,out Vector3 localAngles)
    {
        localShift=localAngles=default;
        float age=now-onset;
        if(!ActiveAt(now))return false;
        float phase=age/duration;
        float envelope=MathF.Exp(-3.6f*phase)*(1f-phase)*strength;
        float pulse=MathF.Sin(phase*3.5f*MathF.PI)*envelope;
        float bounce=MathF.Sin(phase*4.5f*MathF.PI)*envelope;
        Vector3 direction=Vector3.Transform(toward,Quaternion.Conjugate(eye));
        if(!exterior)localShift=direction*(.064f*pulse);
        // Pitch into a frontal impact, drop on landing, roll toward a side blow.
        localAngles=new Vector3(3.2f*direction.Z*pulse+4.8f*direction.Y*bounce,2f*direction.X*pulse,-4f*direction.X*pulse);
        if(exterior)localAngles*=.8f;
        return true;
    }
}
