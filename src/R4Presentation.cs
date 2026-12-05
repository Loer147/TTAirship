using System.Diagnostics;
using MelonLoader;

namespace TTAirship;

// Optional work on the Unity main thread. A healthy frame reads one field.
// After failure only this effect waits, and repeated failures keep one log per minute.
internal sealed class R4Presentation
{
    readonly string name;
    long retryAt,reportAt;

    internal R4Presentation(string name)=>this.name=name;

    internal bool Ready
    {
        get
        {
            if(retryAt==0)return true;
            if(Stopwatch.GetTimestamp()<retryAt)return false;
            retryAt=0;
            return true;
        }
    }

    internal void Failed(Exception error)
    {
        long now=Stopwatch.GetTimestamp();
        retryAt=now+2*Stopwatch.Frequency;
        if(now<reportAt)return;
        reportAt=now+60*Stopwatch.Frequency;
        MelonLogger.Warning($"飞艇{name}出现错误。\n{error}");
    }
}
