using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace TTAirship;

// The exported selection is authoritative: slots choose clips, including shared
// recordings and the three separately interruptible phases of pressure release.
internal sealed class R4SoundCatalog
{
    internal readonly Dictionary<string,string> Files = new(StringComparer.Ordinal);
    internal readonly Dictionary<string,string[]> Slots = new(StringComparer.Ordinal);
    internal readonly Dictionary<string,int> Steps = new(StringComparer.Ordinal);

    internal R4SoundCatalog(Stream map)
    {
        using var doc=JsonDocument.Parse(map);
        foreach(var asset in doc.RootElement.GetProperty("assets").EnumerateObject())
            Files.Add(asset.Name,Path.GetFileName(asset.Value.GetProperty("file").GetString()!));
        foreach(var action in doc.RootElement.GetProperty("actions").EnumerateArray())
        {
            var slot=action.GetProperty("slot").GetString()!;
            var names=action.GetProperty("assets").EnumerateArray().Select(x=>x.GetString()!).ToArray();
            if(names.Length==0 || names.Any(n=>!Files.ContainsKey(n))) throw new InvalidDataException("Missing selected sound in "+slot);
            Slots.Add(slot,names);
            if(action.TryGetProperty("steps",out var steps)) Steps.Add(slot,steps.GetInt32());
        }
    }

    internal static (int Channels,int Rate,float[] Samples) ReadPcm(Stream stream)
    {
        using var reader=new BinaryReader(stream,Encoding.ASCII,true);
        uint Id()=>reader.ReadUInt32();
        if(Id()!=0x46464952) throw new InvalidDataException("Expected RIFF");
        long end=8L+reader.ReadUInt32();
        if(Id()!=0x45564157 || end>stream.Length) throw new InvalidDataException("Incomplete WAVE");
        int channels=0,rate=0;
        byte[]? bytes=null;
        while(stream.Position+8<=end)
        {
            uint tag=Id(),length=reader.ReadUInt32();
            long next=stream.Position+length+(length&1);
            if(next>end) throw new InvalidDataException("Invalid WAVE chunk");
            if(tag==0x20746d66)
            {
                if(length<16 || reader.ReadUInt16()!=1) throw new InvalidDataException("Expected PCM");
                channels=reader.ReadUInt16();rate=reader.ReadInt32();
                reader.ReadUInt32();
                if(reader.ReadUInt16()!=2*channels || reader.ReadUInt16()!=16) throw new InvalidDataException("Expected 16 bit PCM");
            }
            else if(tag==0x61746164) bytes=reader.ReadBytes(checked((int)length));
            stream.Position=next;
        }
        if(channels is <1 or >2 || rate<=0 || bytes==null || bytes.Length==0 || bytes.Length%(2*channels)!=0)
            throw new InvalidDataException("Invalid PCM layout");
        var samples=new float[bytes.Length/2];
        for(int i=0;i<samples.Length;i++) samples[i]=BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(i*2,2))/32768f;
        return (channels,rate,samples);
    }

    internal static int Notch(float value,float range,int steps)
    {
        if(steps==0) return Math.Clamp((int)MathF.Round(value),-1,1);
        return (int)MathF.Floor(Math.Clamp(value/range,0f,1f)*steps+.00001f);
    }

    // Both thrust handles share one clock. The tilt handle has its own.
    // Drop teeth crossed during cooldown so no clicks trail a stationary hand.
    internal static bool TakeThrottleClick(double now,ref double nextAllowed)
    {
        // Exact detent/frame coincidences should survive binary clock rounding.
        if(now + 1e-9 < nextAllowed)return false;
        nextAllowed=now+1d/18d;
        return true;
    }
}
