namespace TTAirship;

internal static class R4MachineMix
{
    internal const float PropellerPeak=.70f;
    internal const float PropellerRadius=76f;
    internal const float CabinPropellerGain=.67f;
    internal const float EngineBaseGain=.864f;

    // Local metre coordinates of R4's interior partitions. The washroom door
    // is recessed into the aft room: the narrow space between its two return
    // walls still belongs to the corridor. The caller checks hull and floor.
    internal static string? RoomDoorAt(float x,float z,bool furnished=false)
    {
        const float divider=-8.65f;
        if(z>=divider)
            return z<-3.52f && x>-2.02f ? "bedroom.door" : null;
        if(furnished)return x> -1.95f?"bathroom.door":null;
        bool inDoorRecess=z>-9.91f && x>=-3.98f && x<=-2.32f;
        return inDoorRecess ? null : "bathroom.door";
    }

    // The recording is dominated by its 61 Hz fundamental. Lift its existing
    // blade harmonics before applying the cabin filter so that small speakers
    // reproduce them too. Warm the shelf around the loop and scale both stereo
    // channels together, preserving the recording's transients and seam.
    internal static void PreparePropeller(float[] samples,int channels,int rate)
    {
        const float shelf=6.0f;
        float alpha=(float)(1-Math.Exp(-2*Math.PI*230/rate));
        float peak=0;
        for(int c=0;c<channels;c++)
        {
            float low=0;
            for(int i=c;i<samples.Length;i+=channels)low+=alpha*(samples[i]-low);
            for(int i=c;i<samples.Length;i+=channels)
            {
                float input=samples[i];
                low+=alpha*(input-low);
                samples[i]=low+shelf*(input-low);
                peak=Math.Max(peak,Math.Abs(samples[i]));
            }
        }
        if(peak==0)return;
        // The old peak-normalized track left most of the rotation in the sub-bass.
        // A soft knee brings the repetitive blade pulses forward between its isolated peaks.
        const float drive=3.4f;
        float gain=PropellerPeak/MathF.Tanh(drive);
        for(int i=0;i<samples.Length;i++)samples[i]=gain*MathF.Tanh(samples[i]*drive/peak);
    }

    internal static (float gain,float pitch) Machine(float rpm,float maximum,bool propeller)
    {
        float speed=Math.Clamp(Math.Abs(rpm)/maximum,0f,1f);
        // The selected engine track is eight chuffs in 4.32 seconds:
        // one chuff per shaft revolution at the current mechanical RPM.
        if(propeller)
        {
            // Ease in the low-speed harmonics from standstill and join the
            // original running pitch and its slope at a quarter of rated RPM.
            float low=Math.Min(1f,4f*speed);
            return (.497f*MathF.Sqrt(speed),Math.Max(.02f,.88f*speed+.52f*low*(2f-low)));
        }
        return (EngineBaseGain*MathF.Sqrt(speed),Math.Max(.02f,4.32f*speed*maximum/(8f*60f)));
    }

    internal static float Distance(float metres,float radius)
    {
        // Keep exterior machinery audible across the ordinary 38–158 m orbit,
        // then fall off progressively. Small fittings use a much shorter radius.
        float d=Math.Max(0f,metres-radius)/radius;
        return 1f/(1f+d*d);
    }

    internal static (float gain,float pitch) PassageWind(float metresPerSecond)
    {
        float speed=Math.Clamp((metresPerSecond-.12f)/(SteamPlant.MaximumForwardSpeed-.12f),0,1);
        return (.95f*MathF.Pow(speed,.85f),.72f+.60f*speed);
    }

    internal static (float gain,float pitch,bool heavy) Impact(float inwardSpeed)
    {
        float strength=Math.Clamp(inwardSpeed/15.6f,0,1);
        bool heavy=inwardSpeed>=2.8f;
        float gain=heavy?.67f+.33f*Math.Clamp((inwardSpeed-2.8f)/10f,0,1):
            .21f+.40f*Math.Clamp(inwardSpeed/2.8f,0,1);
        return (gain,1.08f-.21f*strength,heavy);
    }

    internal static float Approach(float value,float target,float dt,float seconds)
    {
        float next=target+(value-target)*MathF.Exp(-Math.Max(0,dt)/seconds);
        return Math.Abs(next-target)<.001f?target:next;
    }
}
