using N = System.Numerics.Vector3;
using UnityEngine;
using Particle = UnityEngine.ParticleSystem.Particle;

namespace TTAirship;

internal sealed class R4SnowEmitter
{
    internal readonly ParticleSystem System;
    internal readonly ParticleSystemRenderer Renderer;
    readonly ParticleSystemRenderSpace alignment;
    readonly bool stretch, horizontal, local, uniform, sampleGrowth;
    readonly float halfWidth, halfLength;
    float[]? growth;
    N eye, viewForward, planeNormal;

    internal R4SnowEmitter(ParticleSystem system, ParticleSystemRenderer renderer, bool region, bool variableSize)
    {
        System=system;
        Renderer=renderer;
        var mode=renderer.renderMode;
        stretch=mode==ParticleSystemRenderMode.Stretch;
        horizontal=mode==ParticleSystemRenderMode.HorizontalBillboard || region && system.name.StartsWith("FX_SnowSweep",StringComparison.Ordinal);
        alignment=renderer.alignment;
        local=alignment==ParticleSystemRenderSpace.Local;
        uniform=!system.hasNonUniformParticleSizes;
        sampleGrowth=variableSize;
        var pivot=renderer.pivot;
        halfWidth=.5f+Math.Abs(pivot.x);
        halfLength=(.5f+Math.Abs(pivot.y))*(stretch ? Math.Max(1f,renderer.lengthScale) : 1f);
    }

    internal void SetView(in Matrix4x4 camera, in Matrix4x4 cabinFromWorld)
    {
        eye=new N(camera.m03,camera.m13,camera.m23);
        viewForward=Unit(new N(camera.m02,camera.m12,camera.m22),N.UnitZ);
        if(horizontal || local || alignment==ParticleSystemRenderSpace.World)
        {
            var space=local ? cabinFromWorld*System.transform.localToWorldMatrix : cabinFromWorld;
            planeNormal=horizontal ? Unit(new N(space.m01,space.m11,space.m21),N.UnitY) : Unit(new N(space.m02,space.m12,space.m22),N.UnitZ);
        }
    }

    internal void PrepareGrowth(ReadOnlySpan<Particle> particles)
    {
        if (!sampleGrowth || growth!=null) return;
        // The vanilla drift prefabs have a single size-over-lifetime curve, possibly
        // scaled up to 5x. Sample the native curve once using a copy of a real particle.
        foreach (ref readonly var particle in particles)
        {
            if (particle.m_StartLifetime<=0 || particle.m_StartSize.x<=0) continue;
            var sample=particle;
            var factors=new float[33];
            for(int i=0;i<factors.Length;i++)
            {
                sample.m_Lifetime=sample.m_StartLifetime*(1f-i/32f);
                factors[i]=Math.Abs(System.GetParticleCurrentSize3D(ref sample).x/sample.m_StartSize.x);
            }
            growth=factors;
            return;
        }
    }

    internal bool Touches(in Particle p, Vector3 center, in Matrix4x4 cabinFromParticle)
    {
        float w=p.m_StartSize.x*halfWidth;
        float h=(uniform ? p.m_StartSize.x : p.m_StartSize.y)*halfLength;
        float radius=MathF.Sqrt(w*w+h*h);
        if (growth!=null && p.m_StartLifetime>0)
        {
            float age=Math.Clamp((1-p.m_Lifetime/p.m_StartLifetime)*32,0,32);
            int i=Math.Min(31,(int)age);
            radius*=growth[i]+(growth[i+1]-growth[i])*(age-i);
        }
        if (radius<=.015f || center.y < -.008f-radius || center.y > 4.769f+radius ||
            Math.Abs(center.x)>5.545f+radius || center.z < -12.6454f-radius || center.z > 25.305f+radius)
            return false;
        var point=new N(center.x,center.y,center.z);
        var normal=viewForward;
        if(stretch)
        {
            var v=p.m_Velocity;
            var a=p.m_AnimatedVelocity;
            var d=new N(v.x+a.x,v.y+a.y,v.z+a.z);
            var velocity=new N(cabinFromParticle.m00*d.X+cabinFromParticle.m01*d.Y+cabinFromParticle.m02*d.Z,
                cabinFromParticle.m10*d.X+cabinFromParticle.m11*d.Y+cabinFromParticle.m12*d.Z,
                cabinFromParticle.m20*d.X+cabinFromParticle.m21*d.Y+cabinFromParticle.m22*d.Z);
            // The long axis follows the velocity; the normal faces the eye about that axis.
            float speed2=velocity.LengthSquared();
            if (speed2>1e-8f)
            {
                var ray=eye-point;
                normal=Unit(ray-velocity*(N.Dot(ray,velocity)/speed2),N.Zero);
            }
        }
        else if(horizontal || local || alignment==ParticleSystemRenderSpace.World) normal=planeNormal;
        else if(alignment==ParticleSystemRenderSpace.Facing) normal=Unit(eye-point,viewForward);
        return R4SnowSheet.Touches(point,normal,radius);
    }

    static N Unit(N value, N fallback)
    {
        float squared=value.LengthSquared();
        return squared>1e-8f ? value/MathF.Sqrt(squared) : fallback;
    }
}
