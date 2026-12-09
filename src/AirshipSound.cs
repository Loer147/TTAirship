using MelonLoader;
using UnityEngine;

namespace TTAirship;

// Boiler panels can finish an action after its ship was released. They retain this
// ship's sound target, which becomes silent on release instead of forwarding to a new ship.
internal sealed class AirshipSound : IDisposable
{
    R4Audio? driver;
    bool climbMuted;
    internal bool Active=>driver!=null;

    internal void Prepare(AirshipAsset ship)
    {
        try{driver??=new R4Audio(ship);}
        catch(Exception error){Mute("预载",error);}
    }

    internal void Start(AirshipAsset ship,SteamPlant plant)
    {
        Prepare(ship);
        try{driver?.Restore(plant);}
        catch(Exception error){Mute("初始化",error);}
    }

    internal void Tick(SteamPlant plant,bool thirdPerson,bool paused,bool burning,float heat,double minutes,float actualSpeed=0f)
    {
        if(driver==null)return;
        try
        {
            driver.SetPaused(paused);
            driver.Tick(plant,thirdPerson,actualSpeed);
            driver.TickPlantAudio(plant,burning,heat,minutes);
        }
        catch(Exception error){Mute("更新",error);}
    }

    internal void SetPaused(bool value)
    {
        if(driver==null)return;
        try{driver.SetPaused(value);}
        catch(Exception error){Mute("暂停",error);}
    }

    internal void Action(string part,bool open)
    {
        if(driver==null)return;
        try{driver.Action(part,open);}
        catch(Exception error){Mute(part,error);}
    }

    internal void SignalWind(float elapsed,float speed,bool start=false)
    {
        if(driver==null)return;
        try{driver.SignalWind(elapsed,speed,start);}
        catch(Exception error){Mute("召唤下降风声",error);}
    }

    internal void Impact(Vector3 worldPoint,float inwardSpeed)
    {
        if(driver==null)return;
        try{driver.Impact(worldPoint,inwardSpeed);}
        catch(Exception error){Mute("碰撞",error);}
    }

    internal void SetHorn(bool held)
    {
        if(driver==null)return;
        try{driver.SetHorn(held);}
        catch(Exception error){Mute("汽笛",error);}
    }

    internal void Pour(bool active)
    {
        if(driver==null)return;
        try{driver.Pour(active);}
        catch(Exception error){Mute("加水",error);}
    }

    internal void PourOnce()
    {
        if(driver==null)return;
        try{driver.PourOnce();}
        catch(Exception error){Mute("加水",error);}
    }

    internal void Climb(ref float travel,float metres,float spacing,Vector3 position)
    {
        if(climbMuted)return;
        try{R4Footsteps.Climb(ref travel,metres,spacing,position);}
        catch(Exception error){
            climbMuted=true;
            MelonLogger.Warning($"本次载入已停用飞艇攀梯脚步声。\n{error}");
        }
    }

    void Mute(string operation,Exception error)
    {
        var failed=driver;
        driver=null;
        try{failed?.Dispose();}
        catch(Exception cleanup){error=new AggregateException(error,cleanup);}
        MelonLogger.Warning($"飞艇自定义音效{operation}失败，本次载入使用静音。\n{error}");
    }

    public void Dispose()
    {
        var previous=driver;
        driver=null;
        climbMuted=true;
        try{previous?.Dispose();}
        catch(Exception error){MelonLogger.Warning($"清理飞艇音效时发生错误。\n{error}");}
    }
}
