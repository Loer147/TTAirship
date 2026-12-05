using Il2Cpp;
using UnityEngine;
using UnityEngine.Rendering.PostProcessing;

namespace TTAirship;

public sealed partial class Mod
{
    const float SeatEyeRise=.27f;
    static readonly R4InstrumentFocus instrumentFocus=new();
    static PostProcessLayer? deckPost;
    [ThreadStatic] static bool renderingDeckView;
    static QualityLevelSettings? qualitySource,flightQuality;
    static Camera? mutedWeaponCamera;
    static int originalWeaponMask;
    static readonly R4Presentation flightRender=new("驾驶画面"),qualityDisplay=new("舱内抗锯齿"),
        windowRender=new("夜窗绘制"),weaponRestore=new("手持物镜头恢复");

    static bool PilotHasView()=>boiler?.Busy!=true && !Paused() &&
        GameManager.GetPlayerManagerComponent()?.GetControlMode()==PlayerControlMode.Locked;

    // TLD builds world velocity from camera movement and depth. A cab moving
    // with the eye is then reprojected as if it were stationary scenery. Its
    // composite camera can use SMAA while aboard without changing game quality.
    struct FlightRenderState
    {
        internal PilotRenderState Optics;
        internal ImpactRenderPose Impact;
        internal ChartRenderPose Chart;
    }

    static void BeforeFlightRender(CameraGlobalRT __instance,out FlightRenderState __state)
    {
        __state=new FlightRenderState{Optics=new PilotRenderState{PreviousDeck=renderingDeckView}};
        renderingDeckView=false;
        if(!flightRender.Ready){RestoreWeaponMask();return;}
        try {
            if(!LiveHull() || !aboard)return;
            if(__instance!=GameManager.GetCameraGlobalRT())return;
            var mode=GameManager.GetPlayerManagerComponent()?.GetControlMode();
            bool playerView=!faulted && __instance.m_OverrideCamera==null && boiler?.Busy!=true && !Paused() &&
                (controls.Seated ? mode==PlayerControlMode.Locked : mode==PlayerControlMode.Normal || OnLadder);
            if(!playerView){ResetImpactShake();RestoreWeaponMask();RestoreDeckAntialiasing();return;}

            var layer=__instance.m_ImageEffectsPostProcessLayer;
            if(layer!=deckPost)RestoreDeckAntialiasing();
            deckPost=layer;
            renderingDeckView=layer!=null;

            if(ImpactRenderPose.Active)return;
            if(chartFocused){
                __state.Chart.Apply(__instance,ship!.Navigation);
            }else if(!controls.Seated){
                RestoreWeaponMask();
                __state.Impact.Apply(__instance,false);
                return;
            }else{
                // Native gameplay can update the seated world camera after LateUpdate.
                UpdateCamera();
                if(!controls.ThirdPerson)
                    __state.Optics.Focus(__instance,instrumentFocus.Magnification);
                __state.Impact.Apply(__instance,controls.ThirdPerson);
            }
            var weapon=__instance.m_WeaponCamera;
            if(weapon!=mutedWeaponCamera)RestoreWeaponMask();
            if(weapon!=null && mutedWeaponCamera==null){
                originalWeaponMask=weapon.cullingMask;
                mutedWeaponCamera=weapon;
                weapon.cullingMask=0;
            }
        }catch(Exception error){
            flightRender.Failed(error);
            EndFlightRender(__state);
            __state=new FlightRenderState{Optics=new PilotRenderState{PreviousDeck=__state.Optics.PreviousDeck}};
            RestoreWeaponMask();RestoreDeckAntialiasing();
        }
    }

    // 2.60 reads quality once inside OnPreCull (0xE5992C), then writes AA
    // and computes projection jitter. Changing the layer before this is lost.
    static void QualityForFlightRender(ref QualityLevelSettings __result)
    {
        if(!renderingDeckView || !qualityDisplay.Ready)return;
        try{ApplyFlightQuality(ref __result);}
        catch(Exception error){qualityDisplay.Failed(error);RestoreDeckAntialiasing();}
    }
    static void ApplyFlightQuality(ref QualityLevelSettings __result)
    {
        if(__result==null || __result.m_AntiAliasingQuality!=QualityAntiAliasing.TAA)return;
        if(qualitySource==null || qualitySource.Pointer!=__result.Pointer){
            flightQuality=__result.MemberwiseClone().Cast<QualityLevelSettings>();
            flightQuality.m_AntiAliasingQuality=QualityAntiAliasing.SMAA;
            qualitySource=__result;
            deckPost?.temporalAntialiasing?.ResetHistory();
        }
        // These are the two other fields read from this result by OnPreCull.
        flightQuality!.m_MotionBlurQuality=__result.m_MotionBlurQuality;
        flightQuality.m_SSAO=__result.m_SSAO;
        __result=flightQuality;
    }

    static void EndFlightRender(FlightRenderState __state)
    {
        try{__state.Chart.Restore();}catch(Exception error){flightRender.Failed(error);}
        try{__state.Impact.Restore();}catch(Exception error){flightRender.Failed(error);}
        try{__state.Optics.Restore();}catch(Exception error){flightRender.Failed(error);}
        finally{renderingDeckView=__state.Optics.PreviousDeck;}
    }

    struct PilotRenderState
    {
        [ThreadStatic] static bool focusActive;
        internal bool PreviousDeck;
        Camera? world,output;
        float worldBefore,outputBefore,narrow;

        internal void Focus(CameraGlobalRT rig,float magnification)
        {
            if(focusActive || magnification<=1f)return;
            var camera=rig.m_WorldCamera;
            if(camera==null || camera.orthographic)return;
            worldBefore=camera.fieldOfView;
            narrow=R4InstrumentFocus.FieldOfView(worldBefore,magnification);
            // MatchWorldCamera copies world FOV into the composite camera inside OnPreCull.
            // Both return to the values supplied by the game before this render.
            var composite=rig.m_Camera;
            if(composite!=null && composite!=camera){
                outputBefore=composite.fieldOfView;
                output=composite;
            }
            focusActive=true;world=camera;
            camera.fieldOfView=narrow;
        }

        internal void Restore()
        {
            if(world is null)return;
            try{
                if(world!=null && Mathf.Abs(world.fieldOfView-narrow)<.01f)world.fieldOfView=worldBefore;
            }finally{
                focusActive=false;
                if(output!=null && Mathf.Abs(output.fieldOfView-narrow)<.01f)output.fieldOfView=outputBefore;
            }
        }
    }

    // 2.60 calls Camera.Render() itself for the layer containing first-person
    // arms, gloves and the held item, even on an otherwise disabled camera.
    static void BeforeRenderScene(CameraGlobalRT __instance,RenderTexture __0,ref bool renderWeaponCamera,
        out R4CabinFixtures? __state)
    {
        __state=null;
        try{
            if(!LiveHull())return;
            if((controls.Seated || chartFocused) && mutedWeaponCamera!=null && __instance.m_WeaponCamera==mutedWeaponCamera)
                renderWeaponCamera=false;
            if(!windowRender.Ready || __0==null || __instance!=GameManager.GetCameraGlobalRT())return;
            var fixtures=ship!.Fixtures;
            var world=__instance.m_WorldCamera;
            if(world==null)return;
            fixtures.DrawWindowGround(world,ship);
            if(!chartFocused && fixtures.DrawWindowGlow(__instance,__0))__state=fixtures;
        }catch(Exception error){windowRender.Failed(error);ship?.Fixtures.ReleaseWindowGlow();}
    }

    // TLD 2.60 renders the world and the image-effects camera to the same target
    // inside RenderScene. Blend after grading and before TLD crops that target.
    static void AfterRenderScene(CameraGlobalRT __instance,RenderTexture __0,R4CabinFixtures? __state,Exception? __exception)
    {
        // The world camera must lose its temporary window passes even when TLD
        // or another render hook aborts this view before there is a finished image.
        if(__state==null)return;
        try{__state.FinishWindowGlow(__instance,__exception==null?__0:null);}
        catch(Exception error){windowRender.Failed(error);__state.ReleaseWindowGlow();}
    }

    static void RestoreWeaponMask()
    {
        try{
            if(mutedWeaponCamera!=null && mutedWeaponCamera.cullingMask==0)
                mutedWeaponCamera.cullingMask=originalWeaponMask;
            mutedWeaponCamera=null;
        }catch(Exception error){weaponRestore.Failed(error);}
    }

    static void RestoreDeckAntialiasing()
    {
        try{if(deckPost!=null && qualitySource!=null)deckPost.temporalAntialiasing?.ResetHistory();}
        catch(Exception error){qualityDisplay.Failed(error);}
        finally{renderingDeckView=false;qualitySource=null;flightQuality=null;deckPost=null;}
    }
}

internal sealed class R4InstrumentFocus
{
    float progress;
    bool waitForRelease;
    internal float Magnification=>1f+progress*progress*(3f-2f*progress);

    internal void Leave(){progress=0;waitForRelease=true;}

    internal void Advance(bool held,float dt)
    {
        if(!held)waitForRelease=false;
        float step=Math.Max(0f,dt)/.25f;
        progress=Math.Clamp(progress+(held&&!waitForRelease?step:-step),0f,1f);
    }

    // Focal length changes magnification; halving the angle alone gives different
    // enlargement at different player FOV settings.
    internal static float FieldOfView(float original,float magnification) =>
        2f*MathF.Atan(MathF.Tan(original*MathF.PI/360f)/magnification)*(180f/MathF.PI);
}
