using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace TTAirship;

// Each wake lies along the recent world-space path of its actual
// control surface. Moving or turning the ship never carries old air with it.
internal sealed class R4TailWind : IDisposable
{
    static readonly (string Node, Vector3 Out)[] fins =
    {
        ("R4Tail.ElevatorPort", Vector3.right), ("R4Tail.ElevatorStarboard", Vector3.left),
        ("R4Tail.RudderUpper", Vector3.up), ("R4Tail.RudderLower", Vector3.down)
    };
    readonly Transform root;
    readonly List<Wing> wings = new(4);
    const int FrameCount=64;
    Texture2D[] frames=Array.Empty<Texture2D>();
    float phase;

    internal R4TailWind(AirshipAsset ship)
    {
        root = ship.Root.transform;
        // Both shaders in the 2.60 player consume the line's vertex alpha. The
        // sprite pass depth-tests against the hull without soft-particle fading.
        var shader = Shader.Find("Sprites/Default");
        bool particle = shader == null || !shader.isSupported;
        if (particle) shader = Shader.Find("Legacy Shaders/Particles/Alpha Blended");
        if (shader == null || !shader.isSupported)
        {
            MelonLoader.MelonLogger.Warning("找不到可用的尾翼风迹透明材质。");
            return;
        }
        try{
            frames=new Texture2D[FrameCount];
            FillMistFrames(frames);
            for(int i=0;i<fins.Length;i++)BuildWing(ship,shader,particle,i);
        }catch{Dispose();throw;}
        if(wings.Count!=fins.Length)MelonLoader.MelonLogger.Warning($"飞艇尾翼风迹仅找到 {wings.Count}/{fins.Length} 个释放点。");
    }

    void BuildWing(AirshipAsset ship,Shader shader,bool particle,int i)
    {
        var fin=fins[i];
        var mesh=ship.Data.Meshes.FirstOrDefault(m=>m.Node==fin.Node);
        if(mesh==null || !ship.TryNode(fin.Node,out var node))return;
        var offset=Tip(mesh.Vertices,fin.Out);
        int firstFrame=i*17;
        var material=new Material(shader);
        GameObject? trace=null;
        try
        {
            material.name=fin.Node+" vapour";
            material.mainTexture=frames[firstFrame];
            if (particle) material.SetColor("_TintColor", new Color(.5f,.5f,.5f,.5f));
            trace = new GameObject(fin.Node + " wake");
            trace.layer=ship.Root.layer;
            trace.transform.SetParent(root, false);
            var line = trace.AddComponent(Il2CppType.Of<LineRenderer>()).Cast<LineRenderer>();
            line.enabled = false;
            line.sharedMaterial = material;
            line.useWorldSpace = true;
            line.positionCount = R4WindTrack.Count;
            line.startWidth = 1.10f;
            line.endWidth = 4.65f;
            line.endColor = new Color(1,1,1,0);
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            wings.Add(new Wing(node, offset, root.InverseTransformPoint(node.TransformPoint(offset)), line, material,firstFrame));
        }catch{
            if(trace!=null)Object.Destroy(trace);
            Object.Destroy(material);
            throw;
        }
    }

    // The highest span samples come from the rounded outer edge on both faces.
    // Place the release point on its centreline just outside that edge, aft.
    internal static Vector3 Tip(float[] vertices, Vector3 outward)
    {
        float span = float.NegativeInfinity, aft = float.PositiveInfinity;
        for (int i=0; i<vertices.Length; i+=3)
            span = Math.Max(span, vertices[i]*outward.x + vertices[i+1]*outward.y);
        for (int i=0; i<vertices.Length; i+=3)
            if (vertices[i]*outward.x + vertices[i+1]*outward.y >= span-.06f)
                aft = Math.Min(aft, vertices[i+2]);
        return outward*(span+.065f) + Vector3.forward*(aft+.025f);
    }

    // Small, separate curling patches leave open air between them. The soft colour
    // changes from patch to patch, so that neither edge becomes a dark outline.
    static void FillMistFrames(Texture2D[] textures)
    {
        const int fieldWidth=192,width=128,height=48;
        var field=new Color32[fieldWidth*height];
        var rng=new System.Random(73531);
        var patches=new (float u,float v,float length,float radius,float curl,float tilt,float tint)[16];
        for(int i=0;i<patches.Length;i++)
        {
            float Rand()=> (float)rng.NextDouble();
            patches[i]=((i/2+.13f+.53f*Rand())/8f,-.50f+Rand(),.031f+.027f*Rand(),
                .19f+.23f*Rand(),.07f+.16f*Rand(),-.18f+.36f*Rand(),Rand());
        }
        for(int y=0;y<height;y++)
        for(int x=0;x<fieldWidth;x++)
        {
            float u=(float)x/fieldWidth,v=2f*y/(height-1)-1f;
            float density=0,tone=0;
            foreach(var p in patches)
            {
                float dist=u-p.u;
                float dx=(dist-MathF.Round(dist))/p.length;
                if(Math.Abs(dx)>2.6f)continue;
                float centre=p.v+p.curl*MathF.Sin(1.9f*dx+5f*p.tint)+p.tilt*dx;
                float dy=(v-centre)/p.radius;
                float weight=MathF.Exp(-1.4f*dx*dx-dy*dy);
                density+=weight;
                tone+=weight*p.tint;
            }
            float tint=density>0 ? tone/density : .5f;
            float turbulence=.85f+.15f*MathF.Cos(MathF.Tau*(9*u+.9f*v+.28f*MathF.Sin(MathF.Tau*(3*u-.45f*v))));
            float alpha=Math.Min(1f,density)*turbulence*Math.Clamp((1-Math.Abs(v))*5,0,1);
            field[y*fieldWidth+x]=new Color32((byte)(112+118*tint),(byte)(133+103*tint),
                (byte)(146+94*tint),(byte)MathF.Round(255*alpha));
        }
        var pixels=new Color32[width*height];
        for(int f=0;f<FrameCount;f++)
        {
            int offset=fieldWidth-f*fieldWidth/FrameCount;
            for(int y=0;y<height;y++)
            for(int x=0;x<width;x++)
            {
                var sample=field[y*fieldWidth+(x+offset)%fieldWidth];
                // Soft release at the wingtip, including when a dense patch arrives.
                sample.a=(byte)(sample.a*Math.Min(1f,x*.13f));
                pixels[y*width+x]=sample;
            }
            var texture=textures[f]=new Texture2D(width,height,TextureFormat.RGBA32,false);
            texture.name="R4 wisps "+f;
            texture.hideFlags=HideFlags.DontUnloadUnusedAsset;
            texture.wrapMode=TextureWrapMode.Clamp;
            texture.filterMode=FilterMode.Bilinear;
            texture.SetPixels32(pixels);
            texture.Apply(false,true);
        }
    }

    internal static float Daylight(float hour,float dawnStart,float dawnEnd,float duskStart,float duskEnd)
    {
        if(!float.IsFinite(hour) || !(dawnStart<dawnEnd && dawnEnd<=duskStart && duskStart<duskEnd))return 1f;
        float dawn=Math.Clamp((hour-dawnStart)/(dawnEnd-dawnStart),0f,1f);
        float dusk=Math.Clamp((duskEnd-hour)/(duskEnd-duskStart),0f,1f);
        return Math.Min(dawn,dusk);
    }

    internal void Tick(float elapsedRealSeconds,float daylight=1f)
    {
        // The texture window covers two thirds of the repeating air field. Advancing
        // it one window per trail lifetime leaves released air behind the moving tip.
        if(elapsedRealSeconds>0 && elapsedRealSeconds<=.4f)
            phase=(phase+elapsedRealSeconds*(2f/3f)/R4WindTrack.SampleLifetime)%1f;
        int frame=(int)(phase*FrameCount);
        float light=daylight*daylight*(3f-2f*daylight);
        float opacity=.48f*(.10f+.90f*light);
        foreach (var wing in wings)
        {
            // The untreated point is rigidly carried by the hull. It gates
            // airflow so that turning a rudder on a parked ship makes no wake.
            var tip = wing.Node.TransformPoint(wing.Offset);
            var carried = root.TransformPoint(wing.CarriedOffset);
            bool show = wing.Track.Step(tip,carried,elapsedRealSeconds);
            if (show)
            {
                wing.Track.CopyTo(wing.Points);
                wing.Line.SetPositions(wing.Points);
                float strength = wing.Track.Strength;
                wing.Line.widthMultiplier = .42f + .86f*strength;
                wing.Line.startColor = new Color(1,1,1,opacity*strength);
                int next=(frame+wing.FirstFrame)%FrameCount;
                if(next!=wing.Frame)
                {
                    wing.Material.mainTexture=frames[next];
                    wing.Frame=next;
                }
            }
            if (wing.Line.enabled != show) wing.Line.enabled = show;
        }
    }

    internal void Reset()
    {
        foreach (var wing in wings)
        {
            wing.Track.Reset();
            if (wing.Line.enabled) wing.Line.enabled = false;
        }
    }

    public void Dispose()
    {
        foreach (var wing in wings)
        {
            if (wing.Line != null) Object.Destroy(wing.Line.gameObject);
            if (wing.Material != null) Object.Destroy(wing.Material);
        }
        wings.Clear();
        foreach(var texture in frames) Object.Destroy(texture);
        frames=Array.Empty<Texture2D>();
    }

    sealed record Wing(Transform Node, Vector3 Offset, Vector3 CarriedOffset, LineRenderer Line, Material Material,int FirstFrame)
    {
        internal int Frame=FirstFrame;
        internal readonly R4WindTrack Track = new();
        internal readonly Il2CppStructArray<Vector3> Points = new(R4WindTrack.Count);
    }
}

internal sealed class R4WindTrack
{
    internal const int Count=35;
    const float Period=.04f;
    internal const float SampleLifetime=(Count-2)*Period;
    readonly Vector3[] samples = new Vector3[Count-1];
    int last;
    float clock;
    bool ready;
    Vector3 previous, carrier, head;
    internal float Strength { get; private set; }

    internal void Reset() { ready=false; Strength=0; }

    internal bool Step(Vector3 tip, Vector3 carried, float dt)
    {
        if (!float.IsFinite(dt) || dt<=0 || dt>.4f || !ready ||
            (carried-carrier).magnitude > .4f+40f*dt || (tip-previous).magnitude > .5f+55f*dt)
        {
            ready=true;
            previous=head=tip; carrier=carried;
            Array.Fill(samples,tip); clock=0; last=0; Strength=0;
            return false;
        }
        float transport = (carried-carrier).magnitude/dt;
        float speed = (tip-previous).magnitude/dt;
        float ratio=Math.Clamp((speed-.65f)/(SteamPlant.MaximumForwardSpeed-.65f),0f,1f);
        float target = transport < .45f ? 0f : MathF.Pow(ratio,.72f);
        previous=tip; carrier=carried;
        float oldStrength=Strength;
        Strength += (target-Strength)*(1f-MathF.Exp(-dt/(target>Strength?.065f:.095f)));
        if (target==0 && Strength<.008f)
        {
            Strength=0; head=tip;
            if (oldStrength!=0) Array.Fill(samples,tip);
            clock=0;
            return false;
        }
        // Freeze the last emission point on stopping; any subsequent motion
        // of an unpowered control surface cannot draw a new stroke while parked.
        Vector3 next = transport>=.45f ? tip : head;
        if (oldStrength==0) Array.Fill(samples,head);
        float first = Period-clock;
        for (float t=first;t<=dt;t+=Period)
        {
            last=(last+1)%samples.Length;
            samples[last]=Vector3.LerpUnclamped(head,next,t/dt);
        }
        clock=(clock+dt)%Period;
        head=next;
        return true;
    }

    internal Vector3 Point(int index) => index==0 ? head :
        samples[(last+samples.Length-index+1)%samples.Length];

    internal void CopyTo(Il2CppStructArray<Vector3> output)
    {
        for (int i=0;i<Count;i++) output[i]=Point(i);
    }
}
