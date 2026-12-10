using Il2Cpp;
using UnityEngine;

namespace TTAirship;

// The camera looks along the board's +Z, with the paper facing its -Z.
// Frame the entire casting, including the column of physical keys on the left.
internal static class R4ChartFrame
{
    internal const float EyeDistance=.80f;
    internal static float Height(float aspect)=>Math.Max(.575f/.76f,1.05f/(.86f*aspect));
    internal static float FieldOfView(float aspect)=>2f*MathF.Atan(Height(aspect)/(2f*EyeDistance))*Mathf.Rad2Deg;
    internal static Vector2 AtDepth(Vector2 viewport,float aspect,float depth)
    {
        float h=Height(aspect)*(EyeDistance+depth)/EyeDistance;
        return new Vector2((viewport.x-.5f)*aspect*h,(viewport.y-.5f)*h);
    }
}

internal sealed partial class R4Navigation
{
    sealed record ChartPick(BoxCollider Collider,string Action,Vector3 Center,float HalfWidth,float HalfHeight);
    readonly List<ChartPick> chartPicks=new();
    internal Quaternion ViewRotation=>board.rotation;
    internal Vector3 ViewEye=>board.TransformPoint(Vector3.back*R4ChartFrame.EyeDistance);
    internal Vector2 FocusPaper(Vector2 viewport,float aspect)=>R4ChartFrame.AtDepth(viewport,aspect,TerrainDepth);
    internal string? FocusRegion=>selectedChart?.Key;
    internal string? FocusTarget(Vector2 viewport,float aspect,out Vector3 world)
    {
        string? target=null;
        float near=float.PositiveInfinity;
        world=default;
        foreach(var pick in chartPicks){
            float z=pick.Center.z-.002f;
            if(z>=near || !pick.Collider.enabled || !pick.Collider.gameObject.activeInHierarchy)continue;
            var xy=R4ChartFrame.AtDepth(viewport,aspect,z);
            if(Math.Abs(xy.x-pick.Center.x)>pick.HalfWidth || Math.Abs(xy.y-pick.Center.y)>pick.HalfHeight)continue;
            near=z;target=pick.Action;
            world=board.TransformPoint(new Vector3(xy.x,xy.y,z));
        }
        return target;
    }
    internal void FocusZoom(Vector2 paper,int direction)
    {
        if(selectedChart!=null)Zoom(direction,SheetFraction(paper));
    }
}

public sealed partial class Mod
{
    static bool chartFocused,chartDragging,chartDismissHeld,chartEscapeHeld;
    static bool chartPriorCursor;
    static CursorLockMode chartPriorLock;
    static InputManager.CursorState chartPriorCursorState;
    static Vector2 chartPressPixel,chartLastPointer;
    static int chartWidth,chartHeight,chartExitFrame=-1,chartEscapeFrame=-1;
    static string? chartHover,chartPressedRegion;
    static Transform? chartReticle,chartHoldReticle;
    static Vector3 chartReticleScale,chartHoldScale;
    static readonly R4Presentation chartView=new("航图操作"),chartReticleDisplay=new("航图准星"),chartCursor=new("航图光标");

    static void OpenChartFocus(string action)
    {
        if(!chartView.Ready)return;
        try{EnterChartView(action);}catch(Exception error){chartView.Failed(error);CloseChartFocus();}
    }
    static void EnterChartView(string action)
    {
        if(ship==null || !aboard || controls.ThirdPerson || OnLadder)return;
        if(action is "map.world" or "map.region")ship.Navigation.Select(action);
        cockpit.Release();instrumentFocus.Leave();
        chartPriorCursor=Cursor.visible;chartPriorLock=Cursor.lockState;
        chartPriorCursorState=InputManager.m_CursorState;
        chartFocused=true;
        InputManager.ShowCursor(true);
        ReadChartReticle();
    }

    static void CloseChartFocus(bool handToMenu=false)
    {
        if(!chartFocused)return;
        chartFocused=false;chartPressedRegion=null;chartDragging=false;chartHover=null;
        try{chartDismissHeld=Input.GetMouseButton(1);chartExitFrame=clickFrame=Time.frameCount;}
        catch(Exception error){chartView.Failed(error);}
        RestoreChartReticles();
        if(!handToMenu)RestoreChartCursor();
        instrumentFocus.Leave();cockpit.Release();
    }
    static void RestoreChartCursor()
    {
        try{InputManager.ShowCursor(chartPriorCursor);}catch(Exception error){chartCursor.Failed(error);}
        try{InputManager.m_CursorState=chartPriorCursorState;}catch(Exception error){chartCursor.Failed(error);}
        try{Cursor.lockState=chartPriorLock;}catch(Exception error){chartCursor.Failed(error);}
        try{Cursor.visible=chartPriorCursor;}catch(Exception error){chartCursor.Failed(error);}
    }
    static void RestoreChartReticles()
    {
        try{HideChartReticle(ref chartReticle,ref chartReticleScale,null);}catch(Exception error){chartReticleDisplay.Failed(error);}
        try{HideChartReticle(ref chartHoldReticle,ref chartHoldScale,null);}catch(Exception error){chartReticleDisplay.Failed(error);}
    }

    static bool UpdateChartDismiss()
    {
        if(!chartFocused && (chartReticle is not null || chartHoldReticle is not null) && chartReticleDisplay.Ready)
            RestoreChartReticles();
        if(chartDismissHeld && Time.frameCount!=chartExitFrame){
            // A new press can immediately follow the release without an idle frame.
            if(Input.GetMouseButtonDown(1) || !Input.GetMouseButton(1) && !Input.GetMouseButtonUp(1))
                chartDismissHeld=false;
        }
        return chartDismissHeld;
    }

    static bool ChartOwnsClick()=>chartFocused || UpdateChartDismiss();

    void InstallChartExit(HarmonyLib.Harmony harmony)
    {
        PatchOn(harmony,typeof(InputManager),"GetEscapePressed",null,nameof(FilterChartEscape));
        PatchOn(harmony,typeof(InputManager),"GetPauseMenuTogglePressed",null,nameof(FilterChartEscape));
    }

    static void FilterChartEscape(ref bool __result)
    {
        if(__result && ConsumeChartEscape())__result=false;
    }

    // The native pause handler and the chart can poll the same key in either order.
    static bool ConsumeChartEscape()
    {
        int frame=Time.frameCount;
        if(frame==chartEscapeFrame)return true;
        if(!chartFocused && !chartEscapeHeld)return false;
        bool pressed=Input.GetKeyDown(KeyCode.Escape);
        if(chartEscapeHeld){
            if(!pressed && Input.GetKey(KeyCode.Escape))return true;
            chartEscapeHeld=false;
            if(!pressed && Input.GetKeyUp(KeyCode.Escape)){chartEscapeFrame=frame;return true;}
        }
        if(!chartFocused || !pressed || Paused())return false;
        chartEscapeFrame=frame;chartEscapeHeld=true;
        CloseChartFocus();
        return true;
    }

    // F7 snapshots the cursor before displaying its own window.
    static void BeforeTrainerMenu()=>CloseChartFocus();

    static bool AllowChartMouseLook(vp_FPSCamera __instance)=>
        __instance!=fps || !chartFocused && Time.frameCount!=chartExitFrame;

    static void BeforeShowGameCursor(ref bool __0)
    {
        if(chartFocused && !__0 && !Paused())__0=true;
    }

    static void ReadChartReticle()
    {
        if(!chartReticleDisplay.Ready)return;
        try{
            var hud=InterfaceManager.GetPanel<Panel_HUD>();
            HideChartReticle(ref chartReticle,ref chartReticleScale,hud?.m_Sprite_Crosshair?.transform);
            HideChartReticle(ref chartHoldReticle,ref chartHoldScale,hud?.m_Sprite_CrosshairClickHold?.transform);
        }catch(Exception error){chartReticleDisplay.Failed(error);}
    }

    static void HideChartReticle(ref Transform? old,ref Vector3 scale,Transform? next)
    {
        if(next!=null && old==next)return;
        if(old!=null && old.localScale==Vector3.zero)old.localScale=scale;
        old=null;
        if(next!=null){scale=next.localScale;old=next;next.localScale=Vector3.zero;}
    }

    static void ReadChartFocus()
    {
        try{UpdateChartView();}
        catch(Exception error){chartView.Failed(error);CloseChartFocus();}
    }
    static void UpdateChartView()
    {
        if(ConsumeChartEscape())return;
        var rig=GameManager.GetCameraGlobalRT();
        var mode=GameManager.GetPlayerManagerComponent().GetControlMode();
        if(Input.GetMouseButtonDown(1) || rig==null || rig.m_OverrideCamera!=null || !aboard || controls.ThirdPerson ||
            mode!=(controls.Seated?PlayerControlMode.Locked:PlayerControlMode.Normal)){
            CloseChartFocus();return;
        }
        ReadChartReticle();
        int w=Screen.width,h=Screen.height;
        if(w!=chartWidth || h!=chartHeight){chartPressedRegion=null;chartWidth=w;chartHeight=h;}
        if(w<=0 || h<=0)return;
        var mouse=Input.mousePosition;
        var viewport=new Vector2(mouse.x/w,mouse.y/h);
        float aspect=(float)w/h;
        var chart=ship!.Navigation;
        var paper=chart.FocusPaper(viewport,aspect);
        var target=chart.FocusTarget(viewport,aspect,out var world);
        var wheel=Input.mouseScrollDelta.y;
        if(wheel!=0 && target=="map.surface"){
            chartPressedRegion=null;
            chart.FocusZoom(paper,wheel>0?1:-1);
        }else ReadChartPointer(chart,target,world,paper,new Vector2(mouse.x,mouse.y));
        chartHover=target!=null?chart.Hint(target,world):null;
        if(chartPressedRegion!=null && chartDragging && chart.CanPan)chartHover=L10n.Pick("航图","Navigation chart");
    }

    static void ReadChartPointer(R4Navigation chart,string? target,Vector3 world,Vector2 paper,Vector2 pixel)
    {
        if(Input.GetMouseButtonDown(0)){
            chartPressedRegion=null;chartDragging=false;
            if(chart.FocusRegion!=null && target is "map.surface" or "map.board"){
                chartPressedRegion=chart.FocusRegion;
                chartPressPixel=pixel;chartLastPointer=paper;
            }else if(target!=null)chart.Select(target);
        }
        if(chartPressedRegion==null)return;
        bool released=Input.GetMouseButtonUp(0);
        if(chartPressedRegion!=chart.FocusRegion || !released && !Input.GetMouseButton(0)){
            chartPressedRegion=null;return;
        }
        float threshold=Math.Clamp(chartHeight/180f,4f,10f);
        if((pixel-chartPressPixel).sqrMagnitude>=threshold*threshold)chartDragging=true;
        if(chartDragging){
            if(chart.CanPan)chart.Pan(paper-chartLastPointer);
            chartLastPointer=paper;
        }else if(released){
            if(target=="map.surface")chart.SelectPoint(world);
            else if(target=="map.board")chart.ClearSelection();
        }
        if(released)chartPressedRegion=null;
    }

    // Only the rendered view borrows the world camera. The seated and walking
    // cameras keep their own look state as the ship continues to move.
    struct ChartRenderPose
    {
        Camera? world,output;
        Vector3 position,otherPosition;
        Quaternion rotation,otherRotation;
        float fov,otherFov;

        internal void Apply(CameraGlobalRT rig,R4Navigation chart)
        {
            var cam=rig.m_WorldCamera;
            if(cam==null || Screen.height<=0 || Screen.width<=0)return;
            position=cam.transform.localPosition;rotation=cam.transform.localRotation;fov=cam.fieldOfView;
            var other=rig.m_Camera;
            if(other!=null && other!=cam){
                otherPosition=other.transform.localPosition;
                otherRotation=other.transform.localRotation;otherFov=other.fieldOfView;output=other;
            }
            world=cam;
            cam.transform.SetPositionAndRotation(chart.ViewEye,chart.ViewRotation);
            cam.fieldOfView=R4ChartFrame.FieldOfView((float)Screen.width/Screen.height);
        }
        internal void Restore()
        {
            try{
                if(output!=null)RestoreCamera(output,otherPosition,otherRotation,otherFov);
            }finally{
                if(world!=null)RestoreCamera(world,position,rotation,fov);
            }

            static void RestoreCamera(Camera camera,Vector3 pos,Quaternion rot,float oldFov)
            {
                try{camera.transform.SetLocalPositionAndRotation(pos,rot);}
                finally{camera.fieldOfView=oldFov;}
            }
        }
    }
}
