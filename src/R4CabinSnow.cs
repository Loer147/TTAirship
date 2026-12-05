using Il2Cpp;
using Il2CppInterop.Runtime;
using MelonLoader;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Diagnostics;
using UnityEngine;
using Particle = UnityEngine.ParticleSystem.Particle;

namespace TTAirship;

// The orbit and chart modes specify the side directly. A first-person crossing
// is accepted after the eye has stayed on the new side of the doorway.
internal sealed class R4SnowViewGate
{
    static readonly long settleTicks=Stopwatch.Frequency*12/100;
    bool? inside;
    bool explicitView;
    long? crossing;

    internal bool Resolve(bool observed,bool known,long now)
    {
        if(known || explicitView || inside==null){
            inside=observed;
            crossing=null;
        }else if(inside==observed)crossing=null;
        else {
            crossing??=now;
            if(now-crossing.Value>=settleTicks){
                inside=observed;
                crossing=null;
            }
        }
        explicitView=known;
        return inside.Value;
    }
}

internal sealed class R4CabinSnow : IDisposable
{
    readonly Transform root;
    static readonly bool compatibleParticleLayout = CheckParticleLayout();
    static readonly List<DownsampleFX> detachedViews=new();
    static float nextDetachedCheck;
    Particle[]? buffer;
    ParticleSystem? blowingRoot;
    ParticleSystemRenderer? driftRenderer;
    ParticleSystem? drift;
    R4SnowEmitter? blowingCards, driftCards;
    DownsampleFX? downsample;
    bool directView, suspended, skipped, changed;
    long retryRestoreAt;
    readonly R4SnowViewGate cabinView=new();
    readonly SnowTiming timing = new();
    readonly R4RegionSnow regional = new();

    internal R4CabinSnow(Transform root) => this.root = root;

    static bool CheckParticleLayout()
    {
        try
        {
            var type = Il2CppClassPointerStore<Particle>.NativeClassPtr;
            uint alignment = 0;
            int native = type == IntPtr.Zero ? 0 : IL2CPP.il2cpp_class_value_size(type, ref alignment);
            int managed = Unsafe.SizeOf<Particle>();
            if (native == managed) return true;
            MelonLogger.Warning($"飞艇舱内挡雪已暂停。原生雪粒子为 {native} 字节，Mod 缓冲区每个粒子为 {managed} 字节。");
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("飞艇舱内挡雪已暂停，无法读取原生雪粒子的大小。 " + ex.Message);
        }
        return false;
    }

    internal void Tick(Transform? view = null, Camera? camera = null, bool? knownCabin = null)
    {
        long start=Stopwatch.GetTimestamp();
        if (suspended)
        {
            if (directView && start>=retryRestoreAt) ReleaseView();
            return;
        }
        try
        {
            changed=false;
            var zone=UpdateWeather(camera==null ? view : camera.transform,camera,knownCabin,start);
            timing.Sample(zone,start,changed,regional);
        }
        catch(Exception error)
        {
            Suspend(error);
            ReleaseView();
        }
    }

    void Suspend(Exception error)
    {
        if (suspended) return;
        suspended=true;
        buffer=null;
        regional.Clear();
        MelonLogger.Warning($"本次载入已暂停飞艇挡雪。重新读档后会再次启用。\n{error}");
    }

    internal void ReleaseView()
    {
        if (!directView) return;
        try
        {
            if (downsample!=null) downsample.enabled=true;
            directView=false;
            changed=true;
        }
        catch(Exception error)
        {
            // Retain ownership for a later retry if Unity is switching renderers.
            retryRestoreAt=Stopwatch.GetTimestamp()+Stopwatch.Frequency;
            Suspend(error);
        }
    }

    enum Zone { Idle, Cabin, Outside, FarVisible, FarHidden }

    Zone UpdateWeather(Transform? view,Camera? cullingCamera,bool? knownCabin,long timestamp)
    {
        if(root==null){ ReleaseView(); return Zone.Idle; }
        var toCabin=root.worldToLocalMatrix;
        Matrix4x4 camera=default;
        var zone=Zone.Outside;
        if(view!=null)
        {
            camera=toCabin*view.localToWorldMatrix;
            Vector3 eye=default;
            eye.x=camera.m03; eye.y=camera.m13; eye.z=camera.m23;
            if(cabinView.Resolve(knownCabin??R4CabinShape.Contains(eye),knownCabin.HasValue,timestamp))
                zone=Zone.Cabin;
            else
            {
                var center=R4CabinShape.Envelope.center;
                float x=eye.x-center.x, y=eye.y-center.y, z=eye.z-center.z;
                if(x*x+y*y+z*z>200f*200f)
                {
                    zone=Zone.FarVisible;
                    if(cullingCamera!=null && OutsideFrustum(cullingCamera.cullingMatrix*root.localToWorldMatrix))
                    {
                        ReleaseView();
                        skipped=true;
                        return Zone.FarHidden;
                    }
                }
            }
        }
        if(skipped){ regional.RefreshNearbyNextFrame(); skipped=false; }
        var storm = GameManager.GetUniStorm();
        var weather = storm == null ? null : storm.m_WeatherParticleManager;
        if (weather == null) { ReleaseView(); return Zone.Idle; }

        var blowing = weather.m_BlowingSnowSystem;
        if (blowingRoot != blowing)
        {
            ReleaseView();
            if(suspended)return zone;
            changed=true;
            blowingRoot = blowing;
            downsample=blowing==null ? null : blowing.GetComponent<DownsampleFX>();
            var renderer=blowing==null ? null : blowing.GetComponent<ParticleSystemRenderer>();
            blowingCards=blowing!=null && renderer!=null ? new(blowing,renderer,false,false) : null;
            // Both vanilla blowing-snow quality prefabs have this independently simulated child.
            var child = blowing == null ? null : blowing.transform.Find("FX_SnowDrift_Global");
            drift = child == null ? null : child.GetComponent<ParticleSystem>();
            driftRenderer = child == null ? null : child.GetComponent<ParticleSystemRenderer>();
            driftCards=drift!=null && driftRenderer!=null ? new(drift,driftRenderer,false,true) : null;
        }

        var common = weather.m_Common;
        if(view==null)camera=toCabin*common.m_CameraMat;
        if (zone==Zone.Cabin)
        {
            // OnDisable detaches the low-resolution, ZTest Always screen composite
            // and re-enables the ordinary world-space renderers on the same snow.
            if (!directView && downsample!=null && downsample.m_Initialized &&
                (detachedViews.Remove(downsample) || downsample.isActiveAndEnabled))
            {
                directView=true;
                changed=true;
                downsample.enabled=false;
            }
        }
        else ReleaseView();
        if (!compatibleParticleLayout || suspended) return zone;
        R4SnowSheet.Prepare();
        var box = common.m_CameraBounds;
        // The weather job wraps the two primary systems into this camera-local snow box.
        if (box.size.z <= 0 || OverlapsCabin(toCabin * common.m_CameraMat, box))
        {
            Filter(weather.m_FallingSnowSystem, toCabin, camera, null);
            Filter(blowing, toCabin, camera, blowingCards);
        }
        else if (blowingCards!=null && OverlapsCabin(toCabin,blowingCards.Renderer.bounds))
            Filter(blowing,toCabin,camera,blowingCards);

        // The drifting snow is an ordinary emitter outside the camera-box job. Its own
        // world-space render bounds include the full extent of the particle billboards.
        if (drift != null && driftRenderer != null && OverlapsCabin(toCabin, driftRenderer.bounds))
            Filter(drift, toCabin, camera, driftCards);

        foreach (var card in regional.Nearby(toCabin))
            if (card.System!=null && card.Renderer!=null && OverlapsCabin(toCabin,card.Renderer.bounds))
                Filter(card.System,toCabin,camera,card);
        return zone;
    }

    // Six camera clip planes in cabin coordinates. Only skip a remote hull when
    // one plane puts its ENTIRE sheltered volume out of view, including the corners.
    static bool OutsideFrustum(in Matrix4x4 m)
    {
        var h=R4CabinShape.Envelope;
        var c=h.center;
        var e=h.extents;
        bool Behind(float a,float b,float z,float w) =>
            a*c.x+b*c.y+z*c.z+w+Math.Abs(a)*e.x+Math.Abs(b)*e.y+Math.Abs(z)*e.z < -.01f;
        return Behind(m.m30+m.m00,m.m31+m.m01,m.m32+m.m02,m.m33+m.m03)
            || Behind(m.m30-m.m00,m.m31-m.m01,m.m32-m.m02,m.m33-m.m03)
            || Behind(m.m30+m.m10,m.m31+m.m11,m.m32+m.m12,m.m33+m.m13)
            || Behind(m.m30-m.m10,m.m31-m.m11,m.m32-m.m12,m.m33-m.m13)
            || Behind(m.m30+m.m20,m.m31+m.m21,m.m32+m.m22,m.m33+m.m23)
            || Behind(m.m30-m.m20,m.m31-m.m21,m.m32-m.m22,m.m33-m.m23);
    }

    sealed class SnowTiming
    {
        struct Samples { internal int frames, switches; internal long total, peak, switchPeak; }
        readonly Samples[] samples=new Samples[5];
        static readonly string[] labels={"无天气","舱内","艇外近处","远处可见","远处离屏"};
        Zone? previous;
        long nextReport;
        int previousScans, previousBounds;

        internal void Sample(Zone zone,long start,bool changed,R4RegionSnow region)
        {
            long end=Stopwatch.GetTimestamp(), elapsed=end-start;
            ref var s=ref samples[(int)zone];
            if(previous!=zone || changed){s.switches++;s.switchPeak=Math.Max(s.switchPeak,elapsed);}
            else{s.frames++;s.total+=elapsed;s.peak=Math.Max(s.peak,elapsed);}
            previous=zone;
            if(nextReport==0) nextReport=end+30*Stopwatch.Frequency;
            if(end<nextReport)return;
            const string prefix="飞艇挡雪 CPU";
            double unit=1000d/Stopwatch.Frequency;
            var line=new System.Text.StringBuilder(prefix);
            for(int i=0;i<samples.Length;i++)
            {
                var value=samples[i];
                if(value.frames+value.switches==0)continue;
                line.Append($" | {labels[i]} {value.frames}帧 均/峰{value.total*unit/Math.Max(1,value.frames):F3}/{value.peak*unit:F3}ms 切换{value.switches}次峰{value.switchPeak*unit:F3}ms");
            }
            line.Append($" | 区域登记扫描{region.RegistryScans-previousScans}次 范围扫描{region.BoundsPasses-previousBounds}次");
            MelonLogger.Msg(line.ToString());
            previousScans=region.RegistryScans;
            previousBounds=region.BoundsPasses;
            Array.Clear(samples);
            nextReport=end+30*Stopwatch.Frequency;
        }
    }

    internal static bool OverlapsCabin(Matrix4x4 boxToCabin, Bounds box, float margin=0)
    {
        var c = Point(boxToCabin, box.center);
        var e = box.extents;
        var h = R4CabinShape.Envelope;
        var d = c - h.center;
        var cabin = h.extents;
        return Math.Abs(d.x) <= cabin.x + margin + Math.Abs(boxToCabin.m00)*e.x + Math.Abs(boxToCabin.m01)*e.y + Math.Abs(boxToCabin.m02)*e.z
            && Math.Abs(d.y) <= cabin.y + margin + Math.Abs(boxToCabin.m10)*e.x + Math.Abs(boxToCabin.m11)*e.y + Math.Abs(boxToCabin.m12)*e.z
            && Math.Abs(d.z) <= cabin.z + margin + Math.Abs(boxToCabin.m20)*e.x + Math.Abs(boxToCabin.m21)*e.y + Math.Abs(boxToCabin.m22)*e.z;
    }

    void Filter(ParticleSystem? system, Matrix4x4 toCabin, in Matrix4x4 camera, R4SnowEmitter? card)
    {
        if (system == null || system.particleCount == 0) return;
        card?.SetView(camera,toCabin);
        var main = system.main;
        switch (main.simulationSpace)
        {
            case ParticleSystemSimulationSpace.Local: toCabin *= system.transform.localToWorldMatrix; break;
            case ParticleSystemSimulationSpace.World: break;
            default: return;
        }
        int capacity = main.maxParticles;
        if (capacity <= 0) return;
        if (buffer == null || buffer.Length < capacity)
            buffer = GC.AllocateUninitializedArray<Particle>(capacity, pinned: true);
        var particles = buffer;
        var data = Marshal.UnsafeAddrOfPinnedArrayElement(particles, 0);
        // Unity's NativeArray overload ultimately takes a data pointer, length, size and offset.
        // The generated [Out] array overloads discard their supplied buffer on this game build.
        int count = system.GetParticlesWithNativeArray(data, particles.Length, capacity, 0);
        var live=particles.AsSpan(0,count);
        card?.PrepareGrowth(live);
        if (RemoveCabinSnow(live, toCabin, card))
            system.SetParticlesWithNativeArray(data, particles.Length, count, 0);
        GC.KeepAlive(particles);
    }

    internal static bool RemoveCabinSnow(Span<Particle> particles, in Matrix4x4 toCabin, R4SnowEmitter? card=null)
    {
        bool changed = false;
        foreach (ref Particle p in particles)
        {
            if (p.m_Lifetime < 0) continue;
            var center=Point(toCabin,p.m_Position);
            if (!R4CabinShape.Contains(center) && (card==null || !card.Touches(p,center,toCabin))) continue;
            p.m_Lifetime = -1f;
            changed = true;
        }
        return changed;
    }

    // Even Vector3(float,float,float) calls IL2CPP in the shipped interop assembly.
    // Use direct struct fields so the bulk loop needs no per-particle engine call.
    static Vector3 Point(in Matrix4x4 m, Vector3 p)
    {
        Vector3 result = default;
        result.x = m.m00*p.x + m.m01*p.y + m.m02*p.z + m.m03;
        result.y = m.m10*p.x + m.m11*p.y + m.m12*p.z + m.m13;
        result.z = m.m20*p.x + m.m21*p.y + m.m22*p.z + m.m23;
        return result;
    }

    public void Dispose()
    {
        ReleaseView();
        if(directView && downsample is {} original)
        {
            // Dispose has no future Tick. Retain only the component whose original
            // rendering state is still owed, independently of this ship and its mesh.
            if(detachedViews.Count==0)nextDetachedCheck=Time.unscaledTime+1f;
            if(!detachedViews.Contains(original))detachedViews.Add(original);
            directView=false;
        }
        regional.Clear();
        downsample=null;
        blowingCards=driftCards=null;
        blowingRoot = null;
        drift = null;
        driftRenderer = null;
        buffer = null;
    }

    internal static void RetryDetachedViews(bool immediate=false)
    {
        if(detachedViews.Count==0)return;
        float now=Time.unscaledTime;
        if(!immediate && now<nextDetachedCheck)return;
        nextDetachedCheck=now+1f;
        for(int i=detachedViews.Count-1;i>=0;i--)
        {
            var original=detachedViews[i];
            try
            {
                if(original!=null)original.enabled=true;
                detachedViews.RemoveAt(i);
            }
            // The failure was reported at release. Keep it for the next retry.
            catch(Exception) { }
        }
    }
}
