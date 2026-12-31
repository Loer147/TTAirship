using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using System.Reflection;
using UnityEngine;
using static TTAirship.AirshipAsset;

[assembly:MelonInfo(typeof(TTAirship.Mod),"TTAirship","1.1.20","Local integration")]
[assembly:MelonGame("Hinterland","TheLongDark")]
[assembly:MelonPriority(200)]
namespace TTAirship;

internal sealed class SavedShip
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HashSet<string>? SuppressedAirways {get;set;}
    public int InteriorVersion {get;set;}
    public int[]? InteriorPending {get;set;}
    public R4CargoPose[] Cargo {get;set;}=Array.Empty<R4CargoPose>();
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public R4TraderMountState? TraderMounts {get;set;}
    public string? Model {get;set;}
    public float[] Position {get;set;}=Array.Empty<float>();
    public float Yaw {get;set;}
    public float Pitch {get;set;}
    public SteamPlant? Plant {get;set;}
    public string? Fire {get;set;}
    public double? SavedAtHours {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? SignalLandingHours {get;set;}
    public float HeatAtSave {get;set;}
    public float BurnMinutesAtSave {get;set;}
    public double? RawFuelMinutesAtSave {get;set;}
    public bool FuelBanked {get;set;}
    public bool BedroomOpen {get;set;}=true;
    public bool BathroomOpen {get;set;}=true;
    public bool LadderDown {get;set;}
    public float BedroomPosition {get;set;}=1;
    public float BathroomPosition {get;set;}=1;
    public float LadderPosition {get;set;}
    public float FireboxPosition {get;set;}
    public float FillPosition {get;set;}
    public int ChartFilterMask {get;set;}=31;
    public bool DoorOpen {get;set;}
    public bool CockpitLight {get;set;}
    public bool HallLight {get;set;}
    public bool BedroomLight {get;set;}
    public bool BathroomLight {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CorridorLight {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Searchlights {get;set;}
    public bool Aboard {get;set;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ResumeBlockedSeat {get;set;}
    public string? ClimbedLadder {get;set;}
    public float ClimbMetres {get;set;}
    public bool LandingFromLadder {get;set;}
    public float[] PlayerLocal {get;set;}=Array.Empty<float>();
}

public sealed partial class Mod:MelonMod
{
    static readonly FlightRules controls=new();
    static AirshipAsset? ship;
    static vp_FPSController? motor;
    static CharacterController? capsule,boardingCapsule;
    static vp_FPSCamera? fps;
    static Transform? player;
    static bool aboard,doorOpen,loaded,faulted,ready;
    static string scene="",message="";
    static float messageUntil,oldRadius,oldSlope,oldStep,oldNear;
    static float seatHelpUntil;
    static bool? displayedEnglish,requestedEnglish;
    static PlayerControlMode oldMode;
    static PlayerManager? seatOwner;
    static Camera? seatCamera,boardingCamera;
    static Vector3 oldCameraPosition;
    static Quaternion oldCameraRotation;
    static float lookYaw,lookPitch;
    static float orbitYaw,orbitPitch,orbitZoom;
    static int tickFrame=-1,clickFrame=-1,spaceExitFrame=-1;
    static bool spaceExitHeld;
    static MethodInfo? siInterior;
    static FieldInfo? modMenuOpen;
    static GUIStyle? hudStyle;
    static Font? hudFont;
    static string? measuredHudText;
    static float measuredHudWidth,measuredHudHeight;
    static Il2CppReferenceArray<Collider> overlaps=null!;
    static Il2CppStructArray<RaycastHit> lookHits=null!;
    static float maxRadius;
    static Vector3 walkStart;
    static long motorStarted;
    static bool sampleWalk;
    static int diagnosticFrames,queryCount;
    static double flightMilliseconds,motorMilliseconds,maxFlightMilliseconds,frameMilliseconds;
    static long nextVisualHitch;
    static (int Frame,double Motion,double Snow,double Glass,double Lighting,bool Chart,bool Orbit) lastVisualWork;
    static float diagnosticStart;

    public override void OnEarlyInitializeMelon()=>R4UnityAudioEnabler.EnsureEnabledEarly();
    public override void OnPreSupportModule()=>R4UnityAudioEnabler.EnsureEnabledEarly();

    public override void OnInitializeMelon()
    {
        try {
            AirshipOptions.Initialize();
            // Tier 0: keep save vault protection & load tracking online even if core fails.
            InstallVaultGuard();

            // Tier 1: core flight, cargo isolation, and ship persistence.
            try {
                R4GearCompat.EnsureCoreBound();
                PatchCore(typeof(vp_FPSController),"Update",nameof(BeforeMotor),nameof(AfterMotor));
                PatchCore(typeof(vp_FPSCamera),"LateUpdate",null,nameof(AfterCamera));
                PatchCore(typeof(InputManager),"ShowCursor",nameof(BeforeShowGameCursor),null);
                InstallVoyagesCore();
                InstallCargoPlacement(HarmonyInstance);
                InstallCargoOwnershipCore(HarmonyInstance);
                R14Catalog.InstallCore(HarmonyInstance);
                PatchCore(typeof(PlayerManager),nameof(PlayerManager.GetInteractiveObjectUnderCrosshairs),null,nameof(InteriorUnderCrosshairs));
                PatchCore(typeof(GearItem),nameof(GearItem.PerformInteraction),nameof(MoveInteriorGear),null);
            } catch(Exception coreEx) {
                EnterVaultReadOnlyMode(coreEx);
                return;
            }

            // Tier 2: peripheral experience subsystems (isolated fuses).
            TryInstallPeripheral("飞行视觉与画质","flight rendering & quality",h=>{
                var composite=R4GearCompat.ResolveHarmonyTarget(typeof(CameraGlobalRT),"OnPreCull");
                h.Patch(composite,prefix:new HarmonyMethod(typeof(Mod),nameof(BeforeFlightRender)),
                    finalizer:new HarmonyMethod(typeof(Mod),nameof(EndFlightRender)));
                PatchOn(h,typeof(QualitySettingsManager),"GetCurrentQualitySettings",null,nameof(QualityForFlightRender));
                h.Patch(R4GearCompat.ResolveHarmonyTarget(typeof(CameraGlobalRT),"RenderScene"),
                    prefix:new HarmonyMethod(typeof(Mod),nameof(BeforeRenderScene)),
                    finalizer:new HarmonyMethod(typeof(Mod),nameof(AfterRenderScene)));
            });

            TryInstallPeripheral("驾驶视角与地图快捷键","cockpit view & map hotkey",h=>{
                PatchOn(h,typeof(vp_FPSController),"Jump",nameof(BeforeJump),null);
                PatchOn(h,typeof(vp_FPSCamera),"UpdateMouseLook",nameof(AllowChartMouseLook),null);
                PatchOn(h,typeof(InputManager),"ExecuteOpenMapAction",nameof(BeforePilotMapAction),null);
                PatchOn(h,typeof(InputManager),"ExecuteOpenMapActionFromObjective",nameof(BeforePilotMapAction),null,new[]{typeof(string)});
                PatchOn(h,typeof(Panel_Map),"ResetToNormal",null,nameof(AfterMapPageReset));
                PatchOn(h,typeof(Panel_Map),"Update",null,nameof(AfterMapLocationUpdate));
                h.Patch(R4GearCompat.ResolveHarmonyTarget(typeof(Panel_Map),"Enable",new[]{typeof(bool),typeof(bool)}),
                    postfix:new HarmonyMethod(typeof(Mod),nameof(AfterMapLocationEnable)));
                InstallChartExit(h);
                foreach(var n in new[]{"OnPlace","OnDropDecoration"})
                {
                    try{PatchOn(h,typeof(Panel_Inventory),n,nameof(BeforeInventoryPlace),null);}
                    catch(Exception ex){MelonLogger.Warning($"[TTAirship] 背包摆放拦截 Panel_Inventory.{n} 已跳过：{ex.Message}");}
                }
            });

            TryInstallPeripheral("驾驶按键过滤","cockpit action filter",h=>{
                int patched=0;
                foreach(var n in new[]{"GetInteractPressed","GetInteractReleased","GetFirePressed","GetFireReleased"})
                {
                    try{PatchOn(h,typeof(InputManager),n,null,nameof(FilterMouseAction));patched++;}
                    catch(Exception ex){MelonLogger.Warning($"[TTAirship] 输入过滤项 InputManager.{n} 已跳过：{ex.Message}");}
                }
                foreach(var n in new[]{"GetAltFirePressed","GetAltFire","GetAltFireReleased"})
                {
                    try{PatchOn(h,typeof(InputManager),n,null,nameof(FilterAltFireAction));patched++;}
                    catch(Exception ex){MelonLogger.Warning($"[TTAirship] 输入过滤项 InputManager.{n} 已跳过：{ex.Message}");}
                }
                foreach(var n in new[]{"GetCrouchPressed","GetReloadPressed","GetAutoWalkDown","GetEquipPressed","GetHolsterPressed","GetStartFirePressed"})
                {
                    try{PatchOn(h,typeof(InputManager),n,null,nameof(FilterExclusiveModeAction));patched++;}
                    catch(Exception ex){MelonLogger.Warning($"[TTAirship] 输入过滤项 InputManager.{n} 已跳过：{ex.Message}");}
                }
                foreach(var n in new[]{"GetRadialButton","GetRadialButtonHeldDown","GetOpenActionsPanelPressed","GetOpenActionsPanelHeldDown"})
                {
                    try{PatchOn(h,typeof(InputManager),n,null,nameof(FilterRadialAction));patched++;}
                    catch(Exception ex){MelonLogger.Warning($"[TTAirship] 输入过滤项 InputManager.{n} 已跳过：{ex.Message}");}
                }
                if(patched==0)throw new MissingMethodException(typeof(InputManager).FullName,"InputManager action hooks");
            });

            TryInstallPeripheral("锅炉面板与进度条","boiler panels & progress bar",h=>{
                BoilerStation.PatchPanels(h);
                R4GearCompat.EnsureProgressBarBound();
            });
            TryInstallPeripheral("舱内室温系统","cabin temperature",R4CabinEnvironment.Install);
            TryInstallPeripheral("舱内雾气遮罩","cabin fog",R4CabinFog.Install);
            TryInstallPeripheral("舱内安全屋装修","cabin customization",R4CargoSafehouse.Install);
            TryInstallPeripheral("穿云信号弹与配方","signal flare & recipe",h=>{
                InstallSignalFlare(h);
                R14Catalog.InstallSignalAndNames(h);
            });
            TryInstallPeripheral("SCPlus 家具兼容","SCPlus cargo sync",InstallScCargo);
            TryInstallPeripheral("环境危险与野兽防护","hazard & wildlife shield",InstallHazardShield);
            TryInstallPeripheral("原版长按准星界面","native click-hold crosshair",R4NativeClickHold.Install);
            TryInstallPeripheral("距离场阴影隔离","SDF shadow isolation",InstallSdfShadowGuard);
            TryInstallPeripheral("舱内物品风干","cabin item curing",R4CabinCuring.Install);
            TryInstallPeripheral("可移动商人设备兼容","TraderMoving cargo sync",R4TraderMoving.Install);

            ready=true;
            LoggerInstance.Msg(degradedSubsystems.Count==0
                ? "Ready. Survival airship signal flare enabled (1.1.20)."
                : $"Ready with {degradedSubsystems.Count} paused peripheral subsystem(s) (1.1.20).");
        } catch(Exception ex){EnterVaultReadOnlyMode(ex);}
    }
    void Patch(Type type,string method,string? prefix,string? postfix)=>PatchCore(type,method,prefix,postfix);
    public override void OnLateInitializeMelon()
    {
        overlaps=new(256);lookHits=new(64);
        if(!ready || vaultReadOnlyMode)return;
        FindMapSettings();
        // Native arrays are allocated only after MelonLoader has initialized IL2CPP.
        siInterior=Type.GetType("SeamlessInteriors.SeamlessInteriorsApi, SeamlessInteriors")?.GetMethod("GetPlayerInteriorId");
        var menu=Type.GetType("TldHacks.Menu, TldHacks");
        if(menu!=null){
            modMenuOpen=AccessTools.Field(menu,"Open");
            if(AccessTools.Method(menu,"OpenMenu") is MethodInfo openMenu)
                try{HarmonyInstance.Patch(openMenu,prefix:new HarmonyMethod(typeof(Mod),nameof(BeforeTrainerMenu)));}
                catch(Exception ex){MelonLogger.Warning($"[TTAirship] TldHacks 菜单联动已跳过：{ex.Message}");}
        }
        var jump=Type.GetType("TldHacks.JumpHelper, TldHacks");
        if(jump!=null){
            try{PatchCore(jump,"Tick",nameof(AllowJumpHelper),null);}
            catch(Exception ex){MelonLogger.Warning($"[TTAirship] 跳跃插件联动已跳过：{ex.Message}");}
        }
        TryRegisterSignal();R4CabinFog.Preload();R4RoomHighlights.Preload();R4EquipmentShader.Preload();
    }
    static bool AllowJumpHelper()=>faulted || vaultReadOnlyMode || !chartFocused&&!OnLadder&&!controls.Seated&&clickFrame!=Time.frameCount;
    static bool WorldReady()=>!GameManager.IsMainMenuActive()&&!GameManager.IsStoryMode()&&GameManager.GetPlayerManagerComponent()!=null
        &&!InterfaceManager.IsPanelLoadingEnabledOrLoading()&&!SaveGameSystem.IsRestoreInProgress();
    static bool Paused()=>GameManager.m_IsPaused||Time.timeScale<=0||!InputManager.GetApplicationHasFocus()||uConsole.m_On
        ||PilotMapOpen()||InterfaceManager.IsOverlayActiveImmediate()||modMenuOpen?.GetValue(null) is true;

    static void RefreshLanguage()
    {
        try{RefreshLanguageNow();}
        catch(Exception error){localizationDisplay.Failed(error);}
    }
    static readonly R4Presentation localizationDisplay=new("文字切换");
    static void RefreshLanguageNow()
    {
        AirshipOptions.PollGameLanguage();
        bool english = AirshipOptions.English;
        if (displayedEnglish == english) return;
        // A player can switch back while a partial update is waiting to retry.
        // Only throttle repeated attempts at the same requested language.
        if(requestedEnglish==english && !localizationDisplay.Ready)return;
        if(requestedEnglish!=english)message="";
        requestedEnglish=english;
        displayedEnglish=null;
        Exception? failed=null;
        UpdatePart(RefreshCockpitLanguage);
        UpdatePart(RefreshSignalLanguage);
        Apply(ship);
        if (standbyHull != ship) Apply(standbyHull);
        if(failed==null)displayedEnglish=english;
        else localizationDisplay.Failed(failed);

        void Apply(AirshipAsset? hull)
        {
            if (hull?.Root == null) return;
            UpdatePart(hull.RefreshPhysicalLabels);
            UpdatePart(hull.Navigation.RefreshLanguage);
        }
        void UpdatePart(Action update)
        {
            try{update();}
            catch(Exception ex){failed??=ex;}
        }
    }
    static void Notice(string text){message=text;messageUntil=Time.realtimeSinceStartup+7;MelonLogger.Msg(text);}
    internal static void RefreshCockpitLanguage()
    {
        boiler?.RefreshLanguage();
    }
    public override void OnUpdate()
    {
        if(!ready)return;
        // These owners can outlive a failed or unloaded ship.
        R4CabinSnow.RetryDetachedViews();
        try {
            RefreshLanguage();
            if(GameManager.IsMainMenuActive()){
                R4UnityAudioEnabler.ClearBanner();
                ResetVaultSessionState();
                if(ship!=null||standbyHull!=null||loaded||faulted||loadingExistingSlot||peekedVoyageState!=null||voyageSlot.Length!=0)Reset();
                return;
            }
            if(vaultReadOnlyMode){TickVaultReadOnlyMode();return;}
            if(faulted)return;
            TickDegradedNotice();
            R4NativeTravel.Tick();
            if(!WorldReady()){CloseChartFocus(true);cockpit.Release();instrumentFocus.Leave();orbitClearance.CancelRotation();cabinEnvironment?.Leave();(signalDescent?.Hull.Sound??audio)?.SetPaused(true);return;}
            string currentSlot=SaveGameSystem.GetCurrentSaveName();
            if(loaded && !string.IsNullOrEmpty(currentSlot) && currentSlot!=voyageSlot)Reset();
            if(!loaded){
                if(Time.unscaledTime<retryVoyageLoad)return;
                try{LoadVoyage();}
                catch(IOException ex){
                    if(retryVoyageLoad==0)MelonLogger.Warning($"正在等待读取飞艇存档：{ex.Message}");
                    retryVoyageLoad=Time.unscaledTime+1;return;
                }
                if(!loaded)return;
            }
            if(ActiveSceneUnloaded)HandleUnloadedPrimarySceneIfNeeded();
            if(scene!=GameManager.m_ActiveScene || (ship!=null && ship.Root==null)){
                EnterVoyageRegion();
                if(scene!=GameManager.m_ActiveScene)return;
            }else if(!BindPlayer())return;
            if(R4IronRoad.Refresh(scene))airways=R4AirRoutes.From(scene);
            if(HandlePassage())return;
            if(TickSignal())return;
            CleanupWarmingDummyPots();
            TickRetiredCargo();
            UpdateChartDismiss();
            if(GameManager.GetPlayerManagerComponent().PlayerIsDead()){
                cockpit.Release(); audio?.SetPaused(true);
                if(aboard){
                    plant.StopForSignalLanding();
                    actualVertical=actualAirspeed=actualTurn=0f;
                    ReleasePlayer();
                }
                else cabinEnvironment?.Leave();
                return;
            }
            if(ship==null || ship.Root==null)return;
            TickCargo();
            CheckAirway(ship.Root.transform.position);
            if(voyage.Passage!=null)return;
            bool blocked=HandlePilotMap() || Paused() || boiler?.Busy==true;
            bool forcedNative=NativeForcedInterruptActive();
            if(blocked || forcedNative){
                if(forcedNative)ReleaseForNativeInterrupt();
                else CloseChartFocus(PilotMapOpen() || InterfaceManager.IsOverlayActiveImmediate() || uConsole.m_On || modMenuOpen?.GetValue(null) is true);
                instrumentFocus.Leave();orbitClearance.CancelRotation();cockpit.Release();
            }
            else ReadCockpit();
            TickSystems();
            if((doorOpen||ladderDown||aboard) && !OnLadder && !controls.Seated && !blocked)CheckBoardingThreshold();
            if(aboard&&!controls.Seated&&!OnLadder){
                // A console teleport, scene transition or fall outside must not drag the player back.
                var local=ship.Root.transform.InverseTransformPoint(player!.position);
                var min=V(ship.Data.Bounds[0]);var max=V(ship.Data.Bounds[1]);
                if(local.y<min.y-3||local.x<min.x-2||local.x>max.x+2||local.z<min.z-2||local.z>max.z+2)ReleasePlayer();
            }
        } catch(Exception ex){Fail(ex);}
    }
    static bool BindPlayer()
    {
        var current=GameManager.GetPlayerTransform();
        if(current==null)return false;
        if(player!=null&&player.Pointer==current.Pointer&&motor!=null&&capsule!=null&&fps!=null)return true;
        var body=GameManager.GetPlayerObject();
        if(body==null)return false;
        var nextMotor=body.GetComponent<vp_FPSController>();
        var nextCapsule=body.GetComponent<CharacterController>();
        var nextFps=GameManager.GetVpFPSCamera();
        if(nextMotor==null || nextCapsule==null || nextFps==null)return false;
        player=current;motor=nextMotor;capsule=nextCapsule;fps=nextFps;
        return true;
    }
    static bool BeforeMotor(vp_FPSController __instance)
    {
        if(!ready||faulted||vaultReadOnlyMode||ship==null||motor==null||__instance.Pointer!=motor.Pointer||scene!=GameManager.m_ActiveScene)return true;
        if(voyage.Passage!=null)return !issuedTravel || !aboard || !WorldReady();
        // Solve native walking against a stationary deck first. Transport the deck and
        // rider together afterwards, before LateUpdate/rendering, exactly once per frame.
        bool canWalk=!controls.Seated&&!OnLadder&&!chartFocused&&(!aboard||Time.frameCount!=chartExitFrame);
        sampleWalk=aboard&&canWalk;
        if(sampleWalk)walkStart=player!.position;
        motorStarted=System.Diagnostics.Stopwatch.GetTimestamp();
        return canWalk;
    }
    static void AfterMotor(vp_FPSController __instance)
    {
        if(!ready||faulted||vaultReadOnlyMode||ship==null||motor==null||__instance.Pointer!=motor.Pointer||voyage.Passage!=null||scene!=GameManager.m_ActiveScene)return;
        try {
            double nativeMs=Elapsed(motorStarted);
            // PhysX velocity can include correction after an externally moved contact.
            // Camera bob/roll must use only the native walking displacement, not flight.
            if(sampleWalk&&aboard&&Time.deltaTime>0)
                motor.m_LastMoveVelocity=(player!.position-walkStart)/Time.deltaTime;
            if(WorldReady()&&FlightRunning()&&tickFrame!=Time.frameCount){
                tickFrame=Time.frameCount;
                long start=System.Diagnostics.Stopwatch.GetTimestamp();int oldQueries=queryCount;
                MoveShip(Time.deltaTime);
                if(queryCount!=oldQueries && timingDisplay.Ready)try{RecordTiming(Elapsed(start),nativeMs);}
                catch(Exception error){timingDisplay.Failed(error);}
            }
        }catch(Exception ex){Fail(ex);}
    }
    static double Elapsed(long start)=>(System.Diagnostics.Stopwatch.GetTimestamp()-start)*1000d/System.Diagnostics.Stopwatch.Frequency;
    static void RecordTiming(double flightMs,double nativeMs)
    {
        if(diagnosticFrames++==0)diagnosticStart=Time.realtimeSinceStartup;
        flightMilliseconds+=flightMs;motorMilliseconds+=nativeMs;
        frameMilliseconds+=Time.unscaledDeltaTime*1000;maxFlightMilliseconds=Math.Max(maxFlightMilliseconds,flightMs);
        if(Time.realtimeSinceStartup-diagnosticStart<10)return;
        MelonLogger.Msg($"Airship timing ({(controls.Seated?"seated":"walking")}): frame avg {frameMilliseconds/diagnosticFrames:F1}ms; flight avg/max {flightMilliseconds/diagnosticFrames:F2}/{maxFlightMilliseconds:F2}ms; native motor avg {motorMilliseconds/diagnosticFrames:F2}ms; obstacle queries/frame {(double)queryCount/diagnosticFrames:F1}.");
        if(plant.RpmLeft!=0 || plant.RpmRight!=0 || Math.Abs(actualTurn)>.01f)
            MelonLogger.Msg($"推进状态 左/右档 {plant.GearLeft}/{plant.GearRight}，推力 {plant.ThrottleLeft:F1}/{plant.ThrottleRight:F1}%，转速 {plant.RpmLeft:F1}/{plant.RpmRight:F1} rpm，舵 {plant.YokeTurn:F2}，艇首实测 {actualTurn:F2}°/s。");
        ResetTiming();
    }
    static void ResetTiming(){diagnosticFrames=queryCount=0;flightMilliseconds=motorMilliseconds=maxFlightMilliseconds=frameMilliseconds=0;}
    static bool BeforeJump(ref bool __result)
    {
        if(faulted || vaultReadOnlyMode || !chartFocused&&!controls.Seated&&!OnLadder&&clickFrame!=Time.frameCount)return true;
        __result=false;return false;
    }
    public override void OnLateUpdate()
    {
        if(!ready||faulted||vaultReadOnlyMode||ship==null)return;
        if(signalDescent!=null||voyage.Passage!=null||scene!=GameManager.m_ActiveScene){chimneySteam?.Hide();return;}
        bool worldReady,moving,playerAlive;
        long motionStart=0;
        try{
            // Some native panels temporarily disable the walking controller altogether.
            worldReady=WorldReady();
            if(worldReady && aboard)motionStart=System.Diagnostics.Stopwatch.GetTimestamp();
            playerAlive=worldReady && !GameManager.GetPlayerManagerComponent().PlayerIsDead();
            moving=playerAlive && FlightRunning();
            if(tickFrame!=Time.frameCount && moving){
                tickFrame=Time.frameCount;
                MoveShip(Time.deltaTime);
            }
        }catch(Exception ex){Fail(ex);return;}
        bool timeVisuals=motionStart!=0;
        float daylight=1f;
        if(worldReady && daylightDisplay.Ready)try{daylight=WakeDaylight();}catch(Exception error){daylightDisplay.Failed(error);}
        if(wakeDisplay.Ready)try{
            if(moving)tailWind?.Tick(Time.deltaTime,daylight);
            else tailWind?.Reset();
        }catch(Exception error){wakeDisplay.Failed(error);}
        Camera? camera=null;
        if(viewLookup.Ready)try{
            if(controls.Seated)UpdateCamera();
            camera=controls.Seated?seatCamera:(fps!=null?fps.GetCameraComponent():null);
        }catch(Exception error){viewLookup.Failed(error);}
        if(chimneyDisplay.Ready)try{
            if(worldReady){
                var globalRt=GameManager.GetCameraGlobalRT();
                var rtCam=globalRt!=null?globalRt.m_WorldCamera:null;
                var vfxCam=rtCam!=null?rtCam:(camera!=null?camera:GameManager.GetMainCamera());
                float vfxDt=moving?Mathf.Min(.1f,Time.deltaTime):0f;
                chimneySteam?.Tick(vfxDt,plant,burnMinutesAtLastTick>0f,actualAirspeed/3.6f,SampleChimneyWind(),daylight,vfxCam);
            }else chimneySteam?.Hide();
        }catch(Exception error){chimneyDisplay.Failed(error);chimneySteam?.Hide();}
        bool exterior=controls.Seated && controls.ThirdPerson && !chartFocused;
        long snowStart=timeVisuals?System.Diagnostics.Stopwatch.GetTimestamp():0;
        if(snowDisplay.Ready)try{
            if(playerAlive && camera!=null)
                cabinSnow?.Tick(camera:camera,knownCabin:chartFocused ? true : exterior ? false : null);
            else cabinSnow?.ReleaseView();
        }catch(Exception error){snowDisplay.Failed(error);cabinSnow?.ReleaseView();}
        long glassStart=timeVisuals?System.Diagnostics.Stopwatch.GetTimestamp():0;
        if(glassDisplay.Ready)try{
            if(camera!=null)ship.UpdateGlass(camera.transform.position);
        }catch(Exception error){glassDisplay.Failed(error);}
        long lightsStart=timeVisuals?System.Diagnostics.Stopwatch.GetTimestamp():0;
        if(atmosphereDisplay.Ready)try{
            float scatter=searchlights && worldReady
                ? GameManager.GetTimeOfDayComponent()?.m_WeatherSystem?.m_CurrentWeatherStage switch {
                    WeatherStage.Blizzard or WeatherStage.DenseFog=>1f, WeatherStage.LightFog=>.65f, _=>0f
                } : 0f;
            ship.Fixtures.UpdateAtmosphere(worldReady?camera:null,daylight,scatter,outsideFlightObstacle);
        }catch(Exception error){atmosphereDisplay.Failed(error);}
        if(timeVisuals && timingDisplay.Ready)try{RecordVisualHitches(motionStart,snowStart,glassStart,lightsStart,exterior);}
        catch(Exception error){timingDisplay.Failed(error);}
    }
    static readonly R4Presentation daylightDisplay=new("日照取样"),wakeDisplay=new("尾翼风迹"),chimneyDisplay=new("烟囱蒸汽"),viewLookup=new("视角获取"),
        snowDisplay=new("舱内挡雪"),glassDisplay=new("窗玻璃"),atmosphereDisplay=new("窗光与探照灯"),
        timingDisplay=new("性能记录"),pilotViewDisplay=new("驾驶视角"),hudDisplay=new("提示文字");
    static float nextWindSample;
    static Vector3 sampledWind;
    static Vector3 SampleChimneyWind()
    {
        float now=Time.realtimeSinceStartup;
        if(now<nextWindSample)return sampledWind;
        nextWindSample=now+.25f;
        var wind=GameManager.GetWindComponent();
        if(wind==null){sampledWind=Vector3.zero;return sampledWind;}
        var dir=wind.m_CurrentDirection;
        dir.y=0f;
        float sqr=dir.sqrMagnitude;
        if(sqr<1e-6f || !float.IsFinite(sqr)){sampledWind=Vector3.zero;return sampledWind;}
        dir/=Mathf.Sqrt(sqr);
        float mps=Mathf.Clamp(wind.m_CurrentMPH*0.035f,0f,0.45f);
        sampledWind=float.IsFinite(mps)?dir*mps:Vector3.zero;
        return sampledWind;
    }
    static void RecordVisualHitches(long motion,long snow,long glass,long lights,bool orbit)
    {
        long now=System.Diagnostics.Stopwatch.GetTimestamp();
        float frame=Time.unscaledDeltaTime*1000;
        var previous=lastVisualWork;
        if(frame>=50 && now>=nextVisualHitch && previous.Frame==Time.frameCount-1){
            nextVisualHitch=now+10*System.Diagnostics.Stopwatch.Frequency;
            string mode=previous.Chart?"航图":previous.Orbit?"第三人称":"舱内";
            MelonLogger.Msg($"飞艇帧耗时 {frame:F1}ms [{mode}]，上一帧飞艇后期 CPU：运动/尾迹 {previous.Motion:F2}ms，挡雪 {previous.Snow:F2}ms，玻璃 {previous.Glass:F2}ms，灯效 {previous.Lighting:F2}ms。");
        }
        double ms=1000d/System.Diagnostics.Stopwatch.Frequency;
        lastVisualWork=(Time.frameCount,(snow-motion)*ms,(glass-snow)*ms,(lights-glass)*ms,(now-lights)*ms,chartFocused,orbit);
    }
    static float WakeDaylight()
    {
        var clock=GameManager.GetTimeOfDayComponent();
        if(clock==null)return 1f;
        var sky=clock.m_WeatherSystem;
        if(sky==null)return 1f;
        var times=sky.m_TODKeyframeTimes;
        if(times==null || times.Length<7)return 1f;
        // Native UniStorm uses this same adjusted hour and keyframe pairs for dawn and dusk.
        return R4TailWind.Daylight(sky.m_Hour-sky.m_MasterTimeKeyOffset,times[0],times[1],times[5],times[6]);
    }
    static void AfterCamera(vp_FPSCamera __instance)
    {
        if(!ready||faulted||vaultReadOnlyMode||ship==null||!controls.Seated||__instance!=fps||scene!=GameManager.m_ActiveScene||voyage.Passage!=null)return;
        if(pilotViewDisplay.Ready)try{if(PilotHasView())UpdateCamera();}catch(Exception error){pilotViewDisplay.Failed(error);}
    }
    static bool StandingNativeInteractionActive()
    {
        if(controls.Seated || OnLadder || chartFocused)return false;
        var pm=GameManager.GetPlayerManagerComponent();
        if(pm!=null && (pm.GetControlMode()!=PlayerControlMode.Normal ||
            pm.m_ObjectToPlace!=null || pm.m_InspectModeActive ||
            pm.ActiveInteraction!=null || pm.IsClickHoldActive() ||
            pm.PlayerIsZooming()))
            return true;
        var sh=GameManager.GetSafehouseManager();
        return sh!=null && sh.IsCustomizing();
    }
    static void FilterMouseAction(ref bool __result)
    {
        if(!LiveHull()||NativeForcedInterruptActive()||Paused()||boiler?.Busy==true)return;
        if(ChartOwnsClick()||OnLadder||controls.Seated||cockpit.CapturingMouse||clickFrame==Time.frameCount){__result=false;return;}
        if(StandingNativeInteractionActive())return;
        if(Input.GetMouseButton(0)){
            Aim();
            if(cockpit.HasTarget)__result=false;
        }
    }
    static void FilterAltFireAction(ref bool __result)
    {
        if(!LiveHull()||NativeForcedInterruptActive()||Paused()||boiler?.Busy==true)return;
        if(ChartOwnsClick()||OnLadder||controls.Seated||cockpit.CapturingMouse||cockpit.RefreshRightClickCapture()){__result=false;return;}
        if(StandingNativeInteractionActive())return;
        if(Input.GetMouseButtonDown(1)){
            Aim();
            if(cockpit.HasRightClickTarget(plant))__result=false;
        }
    }
    static bool IsMeshPlacementBlockedByPosture()=>LiveHull() && (controls.Seated || OnLadder);
    static void RejectPosturePlacement(bool fromOverlay)
    {
        string msg=controls.Seated
            ? L10n.Pick("请先起身离开驾驶座，再摆放物品。","Stand up from the pilot seat before placing items.")
            : L10n.Pick("请先离开梯子，再摆放物品。","Step off the ladder before placing items.");
        if(fromOverlay){
            try{GameAudioManager.PlayGUIError();}catch{}
            try{HUDMessage.AddMessage(msg,false,true);return;}catch{}
        }
        Notice(msg);
    }
    static bool BeforeInventoryPlace()
    {
        if(!IsMeshPlacementBlockedByPosture())return true;
        RejectPosturePlacement(fromOverlay:true);
        return false;
    }
    static partial void CheckMeshPlacementBlocked(ref bool blocked)
    {
        if(!IsMeshPlacementBlockedByPosture())return;
        blocked=true;
        RejectPosturePlacement(fromOverlay:InterfaceManager.IsOverlayActiveImmediate());
    }
    static partial void CheckCabinCustomizationBlocked(ref bool blocked)
    {
        if(LiveHull() && (controls.Seated || OnLadder || chartFocused || Time.frameCount==chartExitFrame || boiler?.Busy==true))
            blocked=true;
    }
    static partial void ResetSpaceExit(){spaceExitHeld=false;spaceExitFrame=-1;}
    static void CaptureSpaceExit(){spaceExitHeld=true;spaceExitFrame=Time.frameCount;}
    static bool RefreshSpaceExitCapture()
    {
        if(spaceExitHeld && Time.frameCount!=spaceExitFrame && !Input.GetKey(KeyCode.Space))
            spaceExitHeld=false;
        return spaceExitHeld;
    }
    static void FilterExclusiveModeAction(ref bool __result)
    {
        if(!LiveHull()||NativeForcedInterruptActive()||Paused()||boiler?.Busy==true)return;
        if(ChartOwnsClick()||OnLadder||controls.Seated)__result=false;
    }
    static void FilterRadialAction(ref bool __result)
    {
        if(!LiveHull()||NativeForcedInterruptActive()||Paused()||boiler?.Busy==true)return;
        if(ChartOwnsClick()||OnLadder||controls.Seated||RefreshSpaceExitCapture())__result=false;
    }
    static bool IsPlayer(Collider c)=>player!=null&&(c.transform==player||c.transform.IsChildOf(player));
    static partial void CheckHullColliderBlocksWallMount(AirshipAsset owner,Collider c,ref bool blocked)
    {
        int id=c.GetInstanceID();
        blocked=owner.HitAction(c)!=null || owner.DoorHits.Contains(id) || owner.ChairHits.Contains(id);
    }
    static readonly Func<Collider?,bool> outsideFlightObstacle=ExternalFlightObstacle;
    static readonly Dictionary<int,(int Frame,byte Kind)> flightColliderCache=new();
    static bool External(Collider? c)=>c!=null&&ship!=null&&!ship.Owns(c)&&!IsPlayer(c)&&!c.transform.IsChildOf(ship.Root.transform)&&!DeckOwns(c.transform)&&!IsPlacementCollider(c)&&!R4TraderMoving.OwnsAboardCollider(c);
    static bool IsNonObstacleItemCollider(Collider c)
    {
        if(c.gameObject.layer==vp_Layer.Gear)return true;
        int id=c.GetInstanceID();
        int frame=Time.frameCount;
        byte kind;
        if(flightColliderCache.TryGetValue(id,out var cached) &&
           (cached.Kind==1 ? frame-cached.Frame<120 : frame-cached.Frame<15)){
            kind=cached.Kind;
        }else{
            bool ignorable=R4CargoIdentity.Root(c.gameObject)!=null
                || c.GetComponentInParent<GearItem>()!=null
                || c.GetComponentInParent<CookingPotItem>()!=null
                || c.GetComponentInParent<GearPlacePoint>()!=null
                || c.GetComponentInParent<DecorationItem>()!=null
                || c.GetComponentInParent<Il2CppTLD.Placement.Placeable>()!=null
                || IsGearInDeckSlot(c.gameObject);
            if(ignorable){
                kind=1;
            }else{
                bool dynamicCabinProp=c.GetComponentInParent<BreakDown>()!=null ||
                    (c.GetComponentInParent<Rigidbody>() is {} rb && rb!=null && !rb.isKinematic);
                kind=dynamicCabinProp ? (byte)2 : (byte)0;
            }
            if(flightColliderCache.Count>4096)flightColliderCache.Clear();
            flightColliderCache[id]=(frame,kind);
        }
        if(kind==1)return true;
        if(kind==2 && ship?.Root!=null){
            var wb=c.bounds;
            if(wb.extents.sqrMagnitude<=4f &&
               R4CabinShape.ContainsCabinCargo(ship.Root.transform.InverseTransformPoint(wb.center)))
                return true;
        }
        return false;
    }
    static bool ExternalFlightObstacle(Collider? c)=>External(c)&&!IsNonObstacleItemCollider(c!);
    static bool ClearBox(Vector3 center,Vector3 extents,Quaternion rotation)
    {
        queryCount++;
        int n=Physics.OverlapBoxNonAlloc(center,extents,overlaps,rotation,AirshipAsset.ObstacleMask,QueryTriggerInteraction.Ignore);
        lastBoxCount=n;
        if(n>=overlaps.Length)return false;
        for(int i=0;i<n;i++)if(ExternalFlightObstacle(overlaps[i]))return false;
        return true;
    }
    static bool ClearPose(Vector3 position,Quaternion rotation,Vector3 translation,float angularPad=0)
    {
        return ship!=null&&ship.ClearFlightPose(position,rotation,translation,angularPad,ClearBox);
    }
    static void MoveShip(float dt)
    {
        if(ship==null||dt<=0)return;
        dt=Mathf.Min(dt,.1f);
        var t=ship.Root.transform;
        var oldP=t.position;var oldQ=t.rotation;
        var oldPose=new Pose(N(oldP),N(oldQ));
        maxRadius=ship.MaxRadius;
        var horizontal=new HorizontalVelocity(plant.ForwardSpeed,plant.SideSpeed);
        var up=plant.VerticalSpeed;var turn=plant.TurnRate;
        float initialPitch=NosePitch(oldQ);
        float pitchChange=plant.Pitch-initialPitch;
        float travel=(horizontal.Speed+Mathf.Abs(up)+Mathf.Abs(turn)*Mathf.Deg2Rad*maxRadius)*dt
            +Mathf.Abs(pitchChange)*Mathf.Deg2Rad*maxRadius;
        hullImpact.BeginFrame(dt);
        if(travel<.000001f){actualVertical=actualAirspeed=actualTurn=0;hullImpact.HoldAtRest();hullImpact.FinishFrame(0);return;}
        var bounds=ship.FlightBounds;
        bool empty=ClearBox(oldP+oldQ*bounds.center,bounds.extents+Vector3.one*(travel+.03f),oldQ);
        if(!empty)PrepareImpact(oldP,oldQ,horizontal,up,turn,pitchChange/dt);
        var motion=FlightKinematics.AdvanceTrack(oldPose,horizontal,up,turn,plant.Pitch,dt,maxRadius,
            SteamPlant.SideDragSeconds,empty?AlwaysClear:CheckPose);
        var next=motion.Pose;
        plant.ForwardSpeed=motion.Horizontal.Forward;
        plant.SideSpeed=motion.Horizontal.Right;
        var p=U(next.Position);var q=U(next.Rotation);
        var displacement=p-oldP;
        float yawDelta=Mathf.DeltaAngle(oldQ.eulerAngles.y,q.eulerAngles.y);
        actualVertical=motion.Up;actualAirspeed=displacement.magnitude/dt*3.6f;actualTurn=yawDelta/dt;
        ApplyFlightContact(actualVertical);
        // Feed back the accepted part of each sweep. Subtracting two rounded
        // world positions can read zero for a free, slowly accelerating axis.
        if(motion.TurnFraction<1){
            plant.VerticalSpeed=motion.Up;
            plant.TurnRate=turn*motion.TurnFraction;
            if(turn*plant.TurnAcceleration>0)plant.TurnAcceleration=0;
            float appliedPitch=NosePitch(q);
            // Discard angular momentum into a surface only when it clipped the requested tilt.
            if(Mathf.Abs(plant.Pitch-appliedPitch)>.001f && (plant.Pitch-appliedPitch)*plant.PitchRate>0)
                plant.PitchRate=0;
            plant.Pitch=appliedPitch;
        }
        // Quaternion.Angle rounds small steps to zero. A hovering hull may have
        // no translation at all while its differential thrust slowly builds yaw.
        bool rotated=motion.TurnFraction>0 && (turn!=0 || Mathf.Abs(plant.Pitch-initialPitch)>.000001f);
        if(displacement.sqrMagnitude<1e-12f&&!rotated){hullImpact.HoldAtRest();return;}
        // Native walking is complete. Move both transforms as one rigid frame, then sync
        // once. No capsule toggle, camera smoothing reset or extra CharacterController.Move.
        t.SetPositionAndRotation(p,q);
        CarryDeckItems();
        CarrySettlingCargo(oldP,oldQ,p,q);
        R4AboardFireAndParticles.CarrySmokeTrails(oldPose,next);
        if(aboard){
            player!.position=U(FlightKinematics.Carry(N(player.position),oldPose,next));
            float yaw=Mathf.DeltaAngle(oldQ.eulerAngles.y,q.eulerAngles.y);
            if(Mathf.Abs(yaw)>.00001f){
                R4AboardCameraTargets.CarryYawLimits(fps,yaw);
                fps!.AddToYaw(yaw);
            }
            R4AboardCameraTargets.Carry(oldPose,next,oldQ,q,yaw,player,fps);
        }
        Physics.SyncTransforms();
    }
    static bool AlwaysClear(Pose pose,System.Numerics.Vector3 delta,float pad)=>true;
    static bool CheckPose(Pose pose,System.Numerics.Vector3 delta,float pad)=>CheckFlightContact(U(pose.Position),U(pose.Rotation),U(delta),pad);
    static System.Numerics.Vector3 N(Vector3 v)=>new(v.x,v.y,v.z);
    static System.Numerics.Quaternion N(Quaternion v)=>new(v.x,v.y,v.z,v.w);
    static Vector3 U(System.Numerics.Vector3 v)=>new(v.X,v.Y,v.Z);
    static Quaternion U(System.Numerics.Quaternion v)=>new(v.X,v.Y,v.Z,v.W);
    static void Board()
    {
        if(ship==null||capsule==null||motor==null||fps==null)throw new InvalidOperationException("Player controller unavailable");
        if(aboard)return;
        boardingCapsule=capsule;
        oldRadius=capsule.radius;oldSlope=capsule.slopeLimit;oldStep=capsule.stepOffset;
        boardingCamera=fps.GetCameraComponent();
        aboard=true;capsule.radius=.3f;capsule.slopeLimit=60;capsule.stepOffset=Mathf.Max(oldStep,.22f);
        if(boardingCamera!=null){oldNear=boardingCamera.nearClipPlane;boardingCamera.nearClipPlane=.05f;}
        R4UnityAudioEnabler.CheckRuntimeOnBoard();
    }
    static void MovePlayerFeet(Vector3 feet,float clearance=.03f)
    {
        if(capsule==null||motor==null)return;
        // Native root location is not assumed to coincide with the capsule's feet.
        var offset=Vector3.up*(capsule.center.y-capsule.height*.5f);
        motor.Stop();motor.SetPosition(feet-offset+Vector3.up*clearance);Physics.SyncTransforms();
    }
    static void Sit(bool showControls=false)
    {
        if(ship==null||fps==null||capsule==null)return;
        if(R4TraderMoving.IsCarryingOrPlacing()){
            if(showControls)Notice(L10n.Pick("请先把怀里的设备放下，再入座驾驶。","Set down what you're carrying before taking the pilot's seat."));
            return;
        }
        var pm=GameManager.GetPlayerManagerComponent();
        var camera=fps.GetCameraComponent();
        if(pm==null || camera==null || motor==null)return;
        oldMode=pm.GetControlMode();seatOwner=pm;
        seatCamera=camera;oldCameraPosition=seatCamera.transform.localPosition;oldCameraRotation=seatCamera.transform.localRotation;
        controls.Sit();lookYaw=lookPitch=0;instrumentFocus.Leave();motor!.Stop();
        // Start at the previous fixed camera position; retain orbit while toggling C.
        orbitYaw=-Mathf.Atan2(.3f,.8f)*Mathf.Rad2Deg;
        orbitPitch=Mathf.Atan2(.45f,Mathf.Sqrt(.3f*.3f+.8f*.8f))*Mathf.Rad2Deg;
        orbitZoom=new Vector3(.3f,.45f,.8f).magnitude;
        pm.SetControlMode(PlayerControlMode.Locked);
        MovePlayerFeet(ship.Root.transform.TransformPoint(V(ship.Data.SeatFeet)+SeatSlide()));
        UpdateCamera();
        seatHelpUntil=showControls?Time.realtimeSinceStartup+10f:0f;
    }
    static void Stand()
    {
        if(!controls.Seated||ship==null)return;
        var feet=SeatExitFeet();
        if(feet==null){Notice(L10n.Pick("驾驶舱附近没有可站立的空位。","There is no room to stand near the pilot's seat."));return;}
        cockpit.Release();controls.Stand();clickFrame=Time.frameCount;
        try{RestoreCamera();}finally{ReleaseSeatControl();}
        MovePlayerFeet(feet.Value);
        fps!.Angle=new Vector2(ship.Root.transform.eulerAngles.y,0);
        Notice(L10n.Pick("已离座，驾驶盘正在回中。","You left the seat. The yoke is returning to centre."));
    }
    static readonly R4OrbitCamera orbitClearance=new();
    static readonly R4OrbitCamera.Clearance orbitCast=OrbitObstacleDistance;
    static int orbitFrame=-1;
    static Vector3 lastOrbitFocus,lastOrbitOffset,lastOrbitEye;
    static Quaternion lastOrbitHull;
    static float OrbitObstacleDistance(System.Numerics.Vector3 origin,System.Numerics.Vector3 direction,float length)
    {
        const float radius=.32f;
        var from=U(origin);var ray=U(direction);
        int count=Physics.SphereCastNonAlloc(from,radius,ray,lookHits,length,AirshipAsset.ObstacleMask,QueryTriggerInteraction.Ignore);
        var hits=lookHits;
        if(count==hits.Length){
            hits=Physics.SphereCastAll(from,radius,ray,length,AirshipAsset.ObstacleMask,QueryTriggerInteraction.Ignore);
            count=hits.Length;
        }
        float distance=length;
        for(int i=0;i<count;i++){
            var hit=hits[i];
            if(hit.distance<distance && ExternalFlightObstacle(hit.collider))distance=Mathf.Max(0,hit.distance-.04f);
        }
        return distance;
    }
    static void UpdateCamera()
    {
        if(!pilotViewDisplay.Ready)return;
        try{UpdatePilotCamera();}
        catch(Exception error){pilotViewDisplay.Failed(error);}
    }
    static void UpdatePilotCamera()
    {
        if(ship==null||seatCamera==null)return;
        var t=ship.Root.transform;
        Vector3 position;
        Quaternion rotation;
        if(controls.ThirdPerson){
            var center=(V(ship.Data.Bounds[0])+V(ship.Data.Bounds[1]))*.5f;
            float length=ship.Data.Bounds[1][2]-ship.Data.Bounds[0][2];
            float minimum=(V(ship.Data.Bounds[1])-V(ship.Data.Bounds[0])).magnitude*.5f+2;
            float distance=Mathf.Max(minimum,length*orbitZoom);
            var offset=Quaternion.Euler(orbitPitch,orbitYaw,0)*(Vector3.back*distance);
            var focus=t.TransformPoint(center);
            var worldOffset=t.TransformVector(offset);
            if(Time.frameCount!=orbitFrame || focus!=lastOrbitFocus || worldOffset!=lastOrbitOffset || t.rotation!=lastOrbitHull){
                float dt=Time.frameCount==orbitFrame?0:Time.unscaledDeltaTime;
                orbitFrame=Time.frameCount;lastOrbitFocus=focus;lastOrbitOffset=worldOffset;lastOrbitHull=t.rotation;
                var half=(V(ship.Data.Bounds[1])-V(ship.Data.Bounds[0]))*.5f;
                lastOrbitEye=U(orbitClearance.Resolve(N(focus),N(worldOffset),N(lastOrbitHull),N(half),dt,orbitCast));
            }
            position=lastOrbitEye;
            rotation=Quaternion.LookRotation(focus-position,Vector3.up);
        }else{
            if(orbitFrame>=0){orbitFrame=-1;orbitClearance.Reset();}
            position=t.TransformPoint(V(ship.Data.SeatEye)+Vector3.up*(SeatEyeRise+plant.SeatHeight)+SeatSlide());
            rotation=t.rotation*Quaternion.Euler(lookPitch,lookYaw,0);
        }
        var view=seatCamera.transform;
        if(view.position!=position||view.rotation!=rotation)view.SetPositionAndRotation(position,rotation);
    }
    static void RestoreCamera()
    {
        instrumentFocus.Leave();
        orbitFrame=-1;orbitClearance.Reset();
        pilotMap=null;
        try{if(seatCamera!=null)seatCamera.transform.SetLocalPositionAndRotation(oldCameraPosition,oldCameraRotation);}
        catch(Exception error){pilotViewDisplay.Failed(error);}
        RestoreWeaponMask();
        seatCamera=null;
    }
    static void ReleaseSeatControl()
    {
        var owner=seatOwner;
        if(owner!=null && owner.GetControlMode()==PlayerControlMode.Locked)owner.SetControlMode(oldMode);
        seatOwner=null;
    }
    static void ReleasePlayer()
    {
        awaitingLatePlacement=false;
        CloseChartFocus();
        ResetImpactShake();
        climbing=Ladder.None;mounting=false;steppingOff=climbingOntoDeck=false;
        if(controls.Seated){controls.Stand();try{RestoreCamera();}finally{ReleaseSeatControl();}}
        else RestoreWeaponMask();
        if(aboard){
            if(boardingCapsule!=null){boardingCapsule.radius=oldRadius;boardingCapsule.slopeLimit=oldSlope;boardingCapsule.stepOffset=oldStep;}
            if(boardingCamera!=null)boardingCamera.nearClipPlane=oldNear;
        }
        boardingCamera=null;boardingCapsule=null;
        cockpit.Release();aboard=false;
        RestoreDeckAntialiasing();
        cabinEnvironment?.Leave();
    }
    static SavedShip Snapshot()
    {
        bool seated=aboard&&controls.Seated;
        var exit=seated?SeatExitFeet():null;
        if(ship!=null){
            plant.FuelDurationScale=AirshipOptions.BoilerFuelMultiplier;
            plant.HeatRetentionScale=AirshipOptions.CabinHeatRetention;
            plant.DoorOpenFraction=ship.DoorOpenFraction;
        }
        double now=Math.Max(lastHours,WorldHours());
        SettleBoilerClock(now);
        return new(){Model="R4-steam",Position=A(ship!.Root.transform.position),
        InteriorVersion=ship.Furnished?14:0,InteriorPending=InteriorPending(),
        Yaw=ship.Root.transform.eulerAngles.y,Pitch=NosePitch(ship.Root.transform.rotation),DoorOpen=doorOpen,Aboard=aboard,
        Plant=plant,Fire=boiler?.SaveFire(),SavedAtHours=now,HeatAtSave=heatAtLastTick,BurnMinutesAtSave=burnMinutesAtLastTick,
        RawFuelMinutesAtSave=boiler?.RawFuelMinutes,FuelBanked=boiler?.FuelBanked==true,
        ChartFilterMask=ship.Navigation.FilterMask,Cargo=SnapshotCargo(),
        TraderMounts=R4TraderMoving.SnapshotMounts(ship,scene),
        BedroomOpen=bedroomOpen,BathroomOpen=bathroomOpen,LadderDown=ladderDown,
        CockpitLight=cockpitLight,HallLight=hallLight,BedroomLight=bedroomLight,BathroomLight=bathroomLight,CorridorLight=corridorLight,
        Searchlights=searchlights,
        ClimbedLadder=climbing==Ladder.Outside?"outside":climbing==Ladder.Boiler?"boiler":null,ClimbMetres=climbMetres,
        LandingFromLadder=OnLadder&&climbingOntoDeck,
        BedroomPosition=bedroomPosition,BathroomPosition=bathroomPosition,LadderPosition=ladderPosition,
        FireboxPosition=fireboxPosition,FillPosition=fillPosition,
        ResumeBlockedSeat=seated&&exit==null,
        PlayerLocal=aboard?A(exit.HasValue?SavedExitRoot(exit.Value):ship.Root.transform.InverseTransformPoint(player!.position)):Array.Empty<float>()};
    }
    static void Restore(SavedShip state,bool announce=true)
    {
        cargoRestorePending=true;
        ship??=standbyHull?.Root!=null && standbySlot==voyageSlot && standbyHull.Furnished==(state.InteriorVersion==14)
            ?UseStandbyHull(standbyHull):new AirshipAsset(state.InteriorVersion==14);
        ship.Root.transform.SetPositionAndRotation(V(state.Position),Quaternion.Euler(-state.Pitch,state.Yaw,0));
        maxRadius=ship.MaxRadius;
        if(state.Plant==null){
            BuildLandingProbes();
            var t=ship.Root.transform;var p=t.position;
            if(ClearPose(p,t.rotation,Vector3.zero) && SettleSpawn(ref p,t.rotation,1.25f))t.position=p;
        }
        ship.Root.SetActive(true);Physics.SyncTransforms();
        StartSystems(state);
        StartInterior(state.InteriorPending??Array.Empty<int>());
        LoadCargo(state,voyage.Region);
        if(state.Aboard){
            Board();
            if((state.Model is "R4-layout110" or "R4-steam")&&state.PlayerLocal.Length==3){
                motor!.SetPosition(ship.Root.transform.TransformPoint(V(state.PlayerLocal)));
                Physics.SyncTransforms();
            }else MovePlayerFeet(ship.Root.transform.TransformPoint(V(ship.Data.EntryFeet)));
            RestoreClimb(state);
            GameManager.GetPlayerManagerComponent().SetControlMode(PlayerControlMode.Normal);
            if(state.ResumeBlockedSeat)Sit();
            awaitingLatePlacement=aboard && nativePlacedRegion!=scene;
        }
        PurgeAirshipFromSceneSdf();
        if(announce)Notice(L10n.Pick("已恢复本地区飞艇。","The airship has been restored in this region."));
    }
    static void LoadedGame(bool __result,int __state)
    {
        if(!__result)return;
        ResetVaultSessionState();
        string placed=__state!=nativePlacementSerial?nativePlacedRegion:"";
        Reset();nativePlacedRegion=placed;loadingExistingSlot=true;
    }
    static void DisposeShip(){ResetSignalScene();ResetHazardShieldState();ResetSdfShadowGuard();R4NativeClickHold.Reset();ClearCargo();ReleasePlayer();controls.Stop();try{StopSystems();}catch(Exception error){MelonLogger.Error(error);}try{ship?.Dispose();}catch(Exception error){MelonLogger.Error(error);}ship=null;tickFrame=-1;sampleWalk=false;ResetTiming();}
    static void Reset(){ResetHazardShieldState();DisposeShip();ReleaseStandbyHull();ResetVoyage();loaded=false;faulted=false;scene="";}
    static void Fail(Exception ex)
    {
        if(faulted)return;
        faulted=true;MelonLogger.Error(ex);
        bool wasSeated=controls.Seated;
        bool interrupted=voyage.Passage!=null;
        if(interrupted){
            R4NativeTravel.Cancel();issuedTravel=false;
            if(!cargoRestorePending && buildingArrival!=null && voyage.Passage?.Destination==scene)
                voyage.Land(scene,buildingArrival);
            else voyage.Passage=null;
            buildingArrival=null;
        }
        if((interrupted || cargoRestorePending) && voyage.Vessel is {} retained){
            retained.Aboard=retained.ResumeBlockedSeat=false;retained.ClimbedLadder=null;
        }
        // Freeze the latest recoverable ship state. A subsequent native save
        // uses the player's own position after they have regained control.
        if(!interrupted && signalDescent==null && !cargoRestorePending && loaded && ship?.Root!=null && boiler!=null && scene.Length>0)
            Cleanup(()=>{
                var stopped=Snapshot();
                stopped.Aboard=false;stopped.ClimbedLadder=null;
                if(voyage.Passage==null)voyage.Park(scene,stopped);
            });
        cockpit.Release();climbing=Ladder.None;mounting=steppingOff=climbingOntoDeck=false;
        if(wasSeated)Cleanup(Stand);
        Cleanup(ReleasePlayer);
        Cleanup(ReleaseSeatControl);
        controls.Stop();
        Cleanup(()=>cabinSnow?.Dispose());cabinSnow=null;
        Cleanup(()=>cabinFog?.Dispose());cabinFog=null;
        Cleanup(()=>chimneySteam?.Clear());chimneySteam=null;
        Cleanup(()=>ship?.Fixtures.ReleaseWindowGlow());
        Cleanup(()=>boiler?.ClosePanels());
        Cleanup(()=>(signalDescent?.Hull.Sound??audio)?.SetPaused(true));
        Notice(L10n.Pick("飞艇遇到异常已安全停稳，重新读档即可恢复飞行。","The airship stopped safely after an unexpected error. Reload your save to fly again."));

        static void Cleanup(Action action){
            try{action();}catch(Exception cleanup){MelonLogger.Error(cleanup);}
        }
    }
    public override void OnDeinitializeMelon()
    {
        try { DisposeShip();ReleaseStandbyHull(); }
        finally {
            R4CabinFog.ReleaseShared();
            R4RoomHighlights.ReleaseShared();
            R4EquipmentShader.ReleaseShared();
            R4NativeClickHold.Reset();
            ReleaseMapLocation();
            R4CabinSnow.RetryDetachedViews(true);
            UnpatchAllOwned();
        }
    }
    public override void OnGUI()
    {
        if(!ready || !hudDisplay.Ready)return;
        try{DrawAirshipHud();}
        catch(Exception error){if(hudFont!=null)UnityEngine.Object.Destroy(hudFont);hudStyle=null;hudFont=null;measuredHudText=null;hudDisplay.Failed(error);}
    }
    static void DrawAirshipHud()
    {
        string text=Time.realtimeSinceStartup<messageUntil?message:"";
        var audioNotice=R4UnityAudioEnabler.ActiveBanner(Time.realtimeSinceStartup);
        if(!string.IsNullOrEmpty(audioNotice))text=text.Length==0?audioNotice:text+"\n"+audioNotice;
        if(chartFocused)text=chartHover??"";
        else if(LiveHull()&&!Paused()&&boiler?.Busy!=true){
            bool ladderLid=CanAimFromLadder && cockpit.Target is "boiler.fill_lid" or "boiler.water";
            var hint=OnLadder && !ladderLid ? ClimbingHint() :
                cockpit.Target is "boiler.firebox" or "boiler.fire" && boiler!=null ? boiler.HoverFire :
                cockpit.Target is "boiler.fill_lid" or "boiler.water" && boiler!=null ? boiler.HoverWater :
                cockpit.GetHint(plant);
            if(!string.IsNullOrEmpty(hint))text=text.Length==0?hint:hint+"\n"+text;
            if(controls.Seated && Time.realtimeSinceStartup<seatHelpUntil){
                var help=R4Controls.SeatHelp(controls.ThirdPerson);
                text=text.Length==0?help:text+"\n"+help;
            }
            if(aboard && approachHint.Length>0)text=approachHint+"\n"+text;
            if(!controls.ThirdPerson && (!OnLadder || CanAimFromLadder) && Event.current.type==EventType.Repaint){
                if(cockpit.ShowAimDot && !R4NativeClickHold.OwnsCrosshair && !NativeAimPointVisible()){
                    float x=Screen.width*.5f, y=Screen.height*.5f;
                    var dot=Texture2D.whiteTexture;
                    if(dot!=null){
                        var previous=GUI.color;
                        try{
                            GUI.color=new Color(0,0,0,.7f);
                            GUI.DrawTexture(new Rect(x-2.5f,y-2.5f,5,5),dot);
                            GUI.color=cockpit.Target!=null?new Color(.8f,1,.7f):new Color(1,1,1,.88f);
                            GUI.DrawTexture(new Rect(x-1.5f,y-1.5f,3,3),dot);
                        }finally{GUI.color=previous;}
                    }
                }
            }
        }
        if(string.IsNullOrEmpty(text))return;
        {
            if(hudStyle==null){hudFont=L10n.InterfaceFont(20);hudStyle=new GUIStyle(GUI.skin.label){font=hudFont,fontSize=20,alignment=TextAnchor.MiddleCenter,wordWrap=true};}
            float height=chartFocused?Math.Min(36,Screen.height*.085f):controls.Seated?96f:76f;
            float margin=chartFocused?4:40;
            float width=Screen.width*.76f;
            var content=GUIContent.Temp(text);
            if(!chartFocused){
                if(measuredHudText!=text || measuredHudWidth!=width){
                    measuredHudText=text;measuredHudWidth=width;
                    measuredHudHeight=Mathf.Ceil(hudStyle.CalcHeight(content,width))+2f;
                }
                height=Math.Min(Screen.height-margin,Math.Max(height,measuredHudHeight));
            }
            var bounds=new Rect(Screen.width*.12f,Screen.height-margin-height,width,height);
            var previousColor=GUI.contentColor;
            try{
                GUI.contentColor=new Color(0,0,0,.86f);
                GUI.Label(new Rect(bounds.x+1,bounds.y+1,bounds.width,bounds.height),content,hudStyle);
                GUI.contentColor=Color.white;
                GUI.Label(bounds,content,hudStyle);
            }finally{GUI.contentColor=previousColor;}
        }
    }

    internal static bool TryGetHoldHudState(out bool hoveringHold,out bool holding,out float elapsed,out float duration)
    {
        if(LiveHull() && !Paused() && boiler?.Busy!=true && !chartFocused && !controls.ThirdPerson && !OnLadder){
            hoveringHold=cockpit.HoveringHoldTarget;
            holding=cockpit.HoldingAction;
            elapsed=cockpit.HoldElapsed;
            duration=cockpit.HoldRequired;
            return hoveringHold || holding;
        }
        hoveringHold=holding=false;elapsed=duration=0f;
        return false;
    }

    static bool NativeAimPointVisible()
    {
        var hud=InterfaceManager.GetPanel<Panel_HUD>();
        if(hud==null)return false;
        return Visible(hud.m_Sprite_Crosshair) || Visible(hud.m_Sprite_CrosshairClickHold) || Visible(hud.m_ProgressBar_Item);
        static bool Visible(UISprite? sprite)=>sprite!=null && sprite.isActiveAndEnabled && sprite.isVisible
            && sprite.CalculateFinalAlpha(Time.frameCount)>.45f;
    }
}
