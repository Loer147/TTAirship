namespace TTAirship;

// Engine-independent controls. Used by the runtime and executable regression tests.
public sealed class FlightRules
{
    public static bool KeepSeparate(string name)=>new[]{"驾驶椅","驾驶盘","指针","表针","滑块","摇杆","推力杆","桨轴","姿态球","反馈圆点","炉门","阀轮","阀门","桨叶","轮毂"}.Any(name.Contains);
    public bool Seated {get;private set;}
    public bool Cruise {get;private set;}
    public bool ThirdPerson {get;private set;}
    public const float Speed=4f, ClimbSpeed=2f, TurnSpeed=12f;
    public void Sit(){Seated=true;ThirdPerson=false;}
    public void Stand(){Seated=false;ThirdPerson=false;}
    public void ToggleCruise(){if(Seated)Cruise=!Cruise;}
    public void ToggleView(){if(Seated)ThirdPerson=!ThirdPerson;}
    public void Stop(){Seated=false;Cruise=false;ThirdPerson=false;}
    public (float Forward,float Up,float Yaw) Motion(bool w,bool s,bool a,bool d,bool q,bool e,bool paused)
    {
        if(paused)return (0,0,0);
        float f=Seated?(w?1:0)-(s?1:0):0;
        if(f==0&&Cruise)f=1;
        return(f*Speed,Seated?((q?1:0)-(e?1:0))*ClimbSpeed:0,Seated?((d?1:0)-(a?1:0))*TurnSpeed:0);
    }
}
