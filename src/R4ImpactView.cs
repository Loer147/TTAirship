using Il2Cpp;
using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    static readonly R4CameraImpulse impactImpulse=new();
    static void ResetImpactShake()=>impactImpulse.Clear();
    static void StartImpactShake(Vector3 outwardNormal,float inwardSpeed)
    {
        if(aboard)impactImpulse.Strike(N(outwardNormal),inwardSpeed,Time.realtimeSinceStartup);
    }

    // MatchWorldCamera synchronizes the composite with the world camera inside
    // OnPreCull. Snapshot both local poses before moving either transform.
    struct ImpactRenderPose
    {
        [ThreadStatic] internal static bool Active;
        Transform? world,output;
        Vector3 worldPos,outputPos;
        Quaternion worldRot,outputRot;

        internal void Apply(CameraGlobalRT rig,bool exterior)
        {
            float now=Time.realtimeSinceStartup;
            if(Active || !impactImpulse.ActiveAt(now) || rig.m_WorldCamera==null)return;
            var eye=rig.m_WorldCamera.transform;
            var basis=eye.rotation;
            if(!impactImpulse.Sample(now,N(basis),exterior,out var offset,out var angles))return;
            var other=rig.m_Camera==null?null:rig.m_Camera.transform;
            worldPos=eye.localPosition;worldRot=eye.localRotation;
            if(other!=null && other!=eye){
                outputPos=other.localPosition;outputRot=other.localRotation;output=other;
            }
            var position=eye.position+basis*U(offset);
            var rotation=basis*Quaternion.Euler(U(angles));
            world=eye;Active=true;
            // The world camera is the source for the native composite copy.
            eye.SetPositionAndRotation(position,rotation);
        }

        internal void Restore()
        {
            if(world is null)return;
            try{
                if(output!=null){output.localPosition=outputPos;output.localRotation=outputRot;}
            }finally{
                try{if(world!=null){world.localPosition=worldPos;world.localRotation=worldRot;}}
                finally{Active=false;}
            }
        }
    }
}
