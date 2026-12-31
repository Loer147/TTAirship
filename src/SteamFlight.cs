using Il2Cpp;
using UnityEngine;
using static TTAirship.AirshipAsset;

namespace TTAirship;

public sealed partial class Mod
{
    static readonly R4Controls cockpit=new();
    static SteamPlant plant=new();
    static BoilerStation? boiler;
    static AirshipSound? audio;
    static R4CabinEnvironment? cabinEnvironment;
    static R4CabinSnow? cabinSnow;
    static R4CabinFog? cabinFog;
    static R4TailWind? tailWind;
    static R4ChimneySteam? chimneySteam;
    static bool bedroomOpen,bathroomOpen,ladderDown;
    static bool cockpitLight,hallLight,bedroomLight,bathroomLight,corridorLight,searchlights;
    static R4InteriorDoor? bedroomDoor,bathroomDoor;
    static float bedroomPosition,bathroomPosition,ladderPosition,fireboxPosition,fillPosition;
    static readonly R4Altimeter altimeter=new();
    static readonly R4GaugeReadings gauges=new();
    static readonly R4Presentation gaugeDisplay=new("飞行仪表"),fixtureDisplay=new("舱内灯具和温度计"),
        buttonDisplay=new("驾驶台按钮"),chartDisplay=new("航图"),fogDisplay=new("舱内雾"),
        soundInputs=new("声音环境取样"),cabinClimate=new("舱内环境"),wildlifeGuard=new("野兽阻挡"),boilerLoop=new("锅炉轮询");
    static float actualVertical,actualAirspeed,actualTurn,groundHeight;
    static float heatAtLastTick,burnMinutesAtLastTick,nextHeightSample;
    static double lastHours;
    static float retryDoorAfter,nextTiltBlockNotice,nextDoorBlockNotice;
    static Vector3 stoppedDoorAt;
    static Quaternion stoppedDoorRotation;
    static readonly string[] deviceAxes={
        "throttle.l","throttle.r","gear.l","gear.r","yoke.turn","yoke.push_pull","tail.rudder","tail.elevator","thrust.tilt","ballonet.mode",
        "rpm.l","rpm.r","prop.phase.l","prop.phase.r","engine.crank","controls.link","boiler.air","boiler.feed","boiler.supply","boiler.relief",
        "steam_pressure","fire_temperature","water_level","fuel_level","engine_load","boiler_integrity","gas_charge","buoyancy",
        "warning.pressure","warning.boiler","warning.mechanical","warning.power"
    };
    static Vector3 SeatSlide()=>Vector3.back*plant.SeatOffset;
    static float NosePitch(Quaternion rotation)=>Mathf.Asin(Mathf.Clamp((rotation*Vector3.forward).y,-1,1))*Mathf.Rad2Deg;
    static double WorldHours()=>GameManager.GetTimeOfDayComponent()?.GetHoursPlayedNotPaused()??0;
    static bool HardPause()=>GameManager.m_IsPaused||Time.timeScale<=0||!InputManager.GetApplicationHasFocus()||uConsole.m_On||modMenuOpen?.GetValue(null) is true;
    static bool SystemMenuOpen()=>InterfaceManager.IsPanelEnabled<Panel_PauseMenu>()
        || InterfaceManager.IsPanelEnabled<Panel_OptionsMenu>()
        || InterfaceManager.IsPanelEnabled<Panel_Map>()
        || InterfaceManager.IsMainMenuEnabled();
    static bool AcceleratedProgressBarActive()
        => InterfaceManager.GetPanel<Panel_GenericProgressBar>() is {} bar && bar!=null
           && bar.IsEnabled() && !bar.IsFadingOutStatusBars() && bar.m_TimeAccelerated;
    static bool AccelTimePopupActive()
        => InterfaceManager.GetPanel<Panel_HUD>() is {} hud && hud!=null
           && hud.m_AccelTimePopup is {} accel && accel!=null && accel.IsActive();
    static R4SimulationInput SampleWorldSimulation()=>new(
        SignalDescentActive: signalDescent!=null,
        AwaitingLatePlacement: awaitingLatePlacement,
        PlayerDead: GameManager.GetPlayerManagerComponent()?.PlayerIsDead()==true,
        HardPaused: HardPause(),
        SystemMenuOpen: SystemMenuOpen(),
        PilotMapOpen: PilotMapOpen(),
        OverlayActive: InterfaceManager.IsOverlayActiveImmediate(),
        BoilerBusy: boiler?.Busy==true,
        BoilerCollectingSnow: boiler?.IsCollectingSnow==true,
        FireStartingInProgress: Fire.IsStartingFireUIInProgress(),
        TimeLapseActive: GameManager.GetTimeOfDayComponent() is {} tod && tod!=null && tod.IsTimeLapseActive(),
        Sleeping: GameManager.GetRestComponent() is {} rest && rest!=null && rest.IsSleeping(),
        PassingTime: GameManager.GetPassTime() is {} pt && pt!=null && pt.IsPassingTime(),
        AcceleratedProgressBarActive: AcceleratedProgressBarActive(),
        AccelTimePopupActive: AccelTimePopupActive(),
        HoldingAtAirwayForOverlay: HoldingAtAirwayForOverlay());
    static bool FlightRunning()=>R4WorldSimulation.ShouldRunFlight(SampleWorldSimulation());
    static void StartSystems(SavedShip saved)
    {
        plant=saved.Plant??new SteamPlant();
        plant.NormalizeAfterLoad();
        plant.FuelDurationScale=AirshipOptions.BoilerFuelMultiplier;
        plant.HeatRetentionScale=AirshipOptions.CabinHeatRetention;
        ship!.Navigation.FilterMask=saved.ChartFilterMask;
        R4CabinEnvironment.SampleOutside(plant);
        cockpitLight=saved.CockpitLight;hallLight=saved.HallLight;bedroomLight=saved.BedroomLight;bathroomLight=saved.BathroomLight;
        corridorLight=saved.CorridorLight;
        searchlights=saved.Searchlights;
        bedroomOpen=saved.BedroomOpen;bathroomOpen=saved.BathroomOpen;
        doorOpen=saved.DoorOpen;ship!.OpenDoor(doorOpen,instant:true);ladderDown=saved.LadderDown;
        plant.DoorOpenFraction=ship.DoorOpenFraction;
        nextLadderGroundProbe=retryBoardingAfter=retryDoorAfter=nextTiltBlockNotice=nextDoorBlockNotice=0;boardingBlocked=false;ladderLimit=1;
        bedroomPosition=Mathf.Clamp01(saved.BedroomPosition);bathroomPosition=Mathf.Clamp01(saved.BathroomPosition);
        bedroomDoor=new R4InteriorDoor(ship.Data,"bedroom.door","COL_MOV_BedroomDoor");
        bathroomDoor=new R4InteriorDoor(ship.Data,"bathroom.door","COL_MOV_WashroomDoor");
        ladderPosition=AdvanceBoarding(0,Mathf.Clamp01(saved.LadderPosition));
        fireboxPosition=saved.FireboxPosition;fillPosition=saved.FillPosition;
        lastHours=WorldHours();
        double away=saved.SavedAtHours.HasValue?Math.Max(0,(lastHours-saved.SavedAtHours.Value)*60):0;
        BuildLandingProbes();
        ResetInstruments();
        R4CabinShape.Prepare(ship.Data);
        try{cabinFog=new R4CabinFog(ship.Root.transform,ship.Data);}catch(Exception error){fogDisplay.Failed(error);}
        cabinEnvironment=new R4CabinEnvironment(ship.Root.transform,plant);
        try{cabinSnow=new R4CabinSnow(ship.Root.transform);}catch(Exception error){snowDisplay.Failed(error);}
        tailWind=ship.TailWind;
        chimneySteam=ship.ChimneySteam;
        nextWindSample=0;sampledWind=Vector3.zero;
        audio=ship.Sound;
        boiler=new BoilerStation(ship.Root.transform,new Vector3(0,.58f,13.10f),plant,Grounded,audio.Pour,audio.PourOnce);
        double burnAtDeparture=boiler.RestoreFire(saved.Fire,saved.FuelBanked,saved.RawFuelMinutesAtSave,
            saved.BurnMinutesAtSave,saved.HeatAtSave,saved.SavedAtHours,lastHours);
        if(saved.SignalLandingHours is double recalled){
            // The boiler in another region ran under its original load until the signal.
            double before=Math.Clamp((recalled-(saved.SavedAtHours??lastHours))*60d,0d,away);
            AdvanceAway(before,burnAtDeparture);
            plant.StopForSignalLanding();
            saved.SignalLandingHours=null;
            away-=before;
            burnAtDeparture=Math.Max(0d,burnAtDeparture-before);
        }
        AdvanceAway(away,burnAtDeparture);
        burnMinutesAtLastTick=boiler.RemainingBurnMinutes;
        heatAtLastTick=boiler.Heat;
        actualAirspeed=plant.Read("airspeed");actualVertical=plant.VerticalSpeed;actualTurn=plant.TurnRate;
        ApplyRig(0);
        Physics.SyncTransforms();
        audio.Start(ship,plant);

        void AdvanceAway(double minutes,double burnMinutes)
        {
            if(minutes>0)plant.AdvanceParked(minutes,burnMinutes,saved.HeatAtSave,
                GameManager.GetTimeOfDayComponent().GetRealTimeSecondsUnscaled((float)(minutes/60)));
        }
    }
    static void StopSystems()
    {
        ResetFlightImpact();
        ResetHornScare();
        cockpit.Release();
        cabinEnvironment?.Dispose();cabinEnvironment=null;
        try{cabinSnow?.Dispose();}catch(Exception error){snowDisplay.Failed(error);}
        cabinSnow=null;
        try{cabinFog?.Dispose();}catch(Exception error){fogDisplay.Failed(error);}
        cabinFog=null;
        tailWind=null;
        chimneySteam?.Clear();chimneySteam=null;
        nextWindSample=0;sampledWind=Vector3.zero;
        boiler?.Dispose();boiler=null;
        ship?.Fixtures.ClearIllumination();
        audio=null;
    }
    static void Aim()
    {
        Camera? aimCam;
        if (controls.Seated) aimCam = seatCamera;
        else if (aboard) aimCam = fps != null ? fps.GetCameraComponent() : null;
        else {
            var mainCam = GameManager.GetMainCamera();
            aimCam = mainCam != null ? mainCam : (fps != null ? fps.GetCameraComponent() : null);
        }
        cockpit.Aim(ship!, aimCam, player, aboard, controls.Seated, controls.ThirdPerson);
    }
    static void ReadCockpit()
    {
        if(chartFocused){ReadChartFocus();return;}
        if(Time.frameCount==chartExitFrame)return;
        if(OnLadder){ReadLadder();return;}
        if(controls.Seated && Input.GetKeyDown(KeyCode.Space)){CaptureSpaceExit();Stand();return;}
        if(controls.Seated && Input.GetKeyDown(KeyCode.C)){cockpit.Release();instrumentFocus.Leave();orbitClearance.CancelRotation();controls.ToggleView();UpdateCamera();}
        if(!controls.Seated && StandingNativeInteractionActive()){cockpit.Release();return;}
        if(controls.Seated){
            int height=(Input.GetKey(KeyCode.Z)?1:0)-(Input.GetKey(KeyCode.X)?1:0);
            if(height!=0)plant.SeatHeight=Mathf.Clamp(plant.SeatHeight+height*Mathf.Min(.1f,Time.unscaledDeltaTime)*.18f,-.15f,SteamPlant.MaximumSeatHeight);
        }
        if(controls.Seated && controls.ThirdPerson){
            orbitClearance.Rotate(ref orbitYaw,ref orbitPitch,Input.GetAxis("Mouse X")*2,
                -Input.GetAxis("Mouse Y")*2,Mathf.Min(.1f,Time.unscaledDeltaTime));
            orbitZoom=Mathf.Clamp(orbitZoom*Mathf.Exp(-Input.mouseScrollDelta.y*.12f),.6f,2.5f);
        }else if(controls.Seated){
            if(PilotHasView() && GameManager.GetCameraGlobalRT()?.m_OverrideCamera==null)
                instrumentFocus.Advance(Input.GetMouseButton(1) && !UpdateChartDismiss(),Mathf.Min(.1f,Time.unscaledDeltaTime));
            else instrumentFocus.Leave();
            float sensitivity=2f/instrumentFocus.Magnification;
            lookYaw=Mathf.Clamp(lookYaw+Input.GetAxis("Mouse X")*sensitivity,-120,120);
            lookPitch=Mathf.Clamp(lookPitch-Input.GetAxis("Mouse Y")*sensitivity,-80,85);
        }
        if(controls.Seated)UpdateCamera();
        Aim();
        float previousSeat=plant.SeatOffset;
        if(cockpit.Update(plant,controls.Seated,controls.ThirdPerson,DispatchAction,Notice))clickFrame=Time.frameCount;
        if(controls.Seated && previousSeat!=plant.SeatOffset)
            player!.position+=ship!.Root.transform.TransformVector(Vector3.back*(plant.SeatOffset-previousSeat));
    }
    static void DispatchAction(string action)
    {
        clickFrame=Time.frameCount;
        switch(action){
            case "controls.link": audio?.Action(action,plant.LinkedControls);break;
            case "brake.repair": boiler?.RepairBrakes();break;
            case "light.cockpit": ToggleRoomLight(action,ref cockpitLight);break;
            case "light.hall": ToggleRoomLight(action,ref hallLight);break;
            case "light.bedroom": ToggleRoomLight(action,ref bedroomLight);break;
            case "light.bathroom": ToggleRoomLight(action,ref bathroomLight);break;
            case "light.corridor": ToggleRoomLight(action,ref corridorLight);break;
            case "controls.searchlight": searchlights=!searchlights;audio?.Action(action,searchlights);break;
            case string mapAction when mapAction.StartsWith("map.",StringComparison.Ordinal):
                OpenChartFocus(mapAction);break;
            case "door": ToggleBoardingDoor();break;
            case "chair": if(aboard&&!controls.Seated)Sit(showControls:true);break;
            case "bedroom.door": ToggleRoomDoor(bedroomDoor!,ref bedroomOpen,bedroomPosition,"bedroom_door");break;
            case "bathroom.door": ToggleRoomDoor(bathroomDoor!,ref bathroomOpen,bathroomPosition,"bathroom_door");break;
            case "boarding.ladder": BeginClimb(true);break;
            case "boarding.toggle": ToggleBoardingLadder();break;
            case "boiler.ladder": BeginClimb(false);break;
            case "boiler.firebox":
            case "boiler.fire":
                if(plant.FireboxAngle==0){plant.SetControl("boiler.firebox",10);audio?.Action("firebox",true);}
                boiler!.InteractFire();break;
            case "boiler.fill_lid":
            case "boiler.water":
                if(plant.FillLid==0){plant.SetControl("boiler.fill_lid",100);audio?.Action("fill_lid",true);}
                boiler!.CollectSnow();break;
            case "boiler.firebox.close":
                boiler!.CancelFireRequest();
                if(plant.FireboxAngle>0){plant.SetControl("boiler.firebox",0);audio?.Action("firebox",false);}break;
            case "boiler.fill_lid.close":
                boiler!.CancelSnowRequest();
                if(plant.FillLid>0){plant.SetControl("boiler.fill_lid",0);audio?.Action("fill_lid",false);}break;
            case "boiler.repair": boiler!.Repair();break;
        }
    }
    static void ToggleRoomLight(string action,ref bool on)
    {
        on=!on;
        audio?.Action(action,on);
    }

    static partial void CheckOtherInteriorActive(ref bool active)
        => active = (siInterior?.Invoke(null,null) is string interior && interior.Length>0)
            || GameManager.GetWeatherComponent()?.IsIndoorScene()==true;

    static void TickSystems()
    {
        if(boiler==null||ship==null)return;
        if(cabinClimate.Ready)try{
            cabinEnvironment?.Update(capsule,climbing==Ladder.Outside,aboard,siInterior?.Invoke(null,null) is string interior && interior.Length>0);
        }catch(Exception error){cabinClimate.Failed(error);}
        if(cabinEnvironment!=null && soundInputs.Ready)try{
            var ear=controls.Seated?(controls.ThirdPerson?null:seatCamera):fps?.GetCameraComponent();
            bool roomClosed=false;
            if(ear!=null){
                var p=ship.Root.transform.InverseTransformPoint(ear.transform.position);
                roomClosed=R4MachineMix.RoomDoorAt(p.x,p.z,ship.Furnished) switch {
                    "bedroom.door"=>bedroomPosition<=.001f, "bathroom.door"=>bathroomPosition<=.001f, _=>false
                };
            }
            cabinEnvironment.UpdateOcclusion(ship.DoorOpenFraction>0,ear,roomClosed);
        }catch(Exception error){soundInputs.Failed(error);cabinEnvironment.LeaveOcclusion();}
        if(wildlifeGuard.Ready)try{UpdateWildlifeNavBlockersState();}
        catch(Exception error){wildlifeGuard.Failed(error);}
        plant.FuelDurationScale=AirshipOptions.BoilerFuelMultiplier;
        plant.HeatRetentionScale=AirshipOptions.CabinHeatRetention;
        plant.DoorOpenFraction=ship.DoorOpenFraction;
        double now=WorldHours(),minutes=Math.Max(0,(now-lastHours)*60);
        if(cabinClimate.Ready)try{R4CabinEnvironment.SampleOutside(plant);}
        catch(Exception error){cabinClimate.Failed(error);}
        if(boilerLoop.Ready)try{boiler.Tick(now*60d);}
        catch(Exception error){boilerLoop.Failed(error);}
        SettleBoilerClock(now);
        bool burning=burnMinutesAtLastTick>0;
        float fireHeat=heatAtLastTick;
        var sim=SampleWorldSimulation();
        bool running=R4WorldSimulation.ShouldRunFlight(in sim);
        float dt=running?Mathf.Min(.1f,Time.deltaTime):0;
        if(dt>0){
            float curTilt=ship.GetRigValue("thrust.tilt");
            if(plant.Tilt!=curTilt){
                plant.Tilt=ship.AdvanceTilt(curTilt,plant.Tilt,ClearBox,out bool tiltBlocked);
                if(tiltBlocked && Time.realtimeSinceStartup>=nextTiltBlockNotice){
                    nextTiltBlockNotice=Time.realtimeSinceStartup+1.5f;
                    Notice(L10n.Pick("螺旋桨外侧有障碍物挡住，无法继续倾转。","An obstacle outside is blocking the propellers from tilting further."));
                }
            }
        }
        plant.Advance(0,dt,burning,fireHeat,cockpit.YokeHeld);
        if(dt>0){
            if(!doorOpen || ship.ClosingDoor)ship.AnimateDoor(dt);
            else if(ship.DoorOpenFraction<1f){
                var hullTransform=ship.Root.transform;
                bool doorWaiting=Time.realtimeSinceStartup<retryDoorAfter &&
                    (hullTransform.position-stoppedDoorAt).sqrMagnitude<.01f &&
                    Quaternion.Angle(hullTransform.rotation,stoppedDoorRotation)<.5f;
                if(!doorWaiting){
                    ship.AdvanceDoor(dt,ClearBox,out bool doorBlocked);
                    if(doorBlocked){
                        retryDoorAfter=Time.realtimeSinceStartup+1f;
                        stoppedDoorAt=hullTransform.position;
                        stoppedDoorRotation=hullTransform.rotation;
                        if(Time.realtimeSinceStartup>=nextDoorBlockNotice){
                            nextDoorBlockNotice=Time.realtimeSinceStartup+1.5f;
                            Notice(L10n.Pick("舱门外侧有障碍物挡住，无法完全推开。","An obstacle outside is blocking the cabin door."));
                        }
                    }else retryDoorAfter=0;
                }
            }
        }
        ApplyRig(dt);
        ship.Fixtures.UpdateIllumination(ship.Root!=null?ship.Root.transform:null,
            player!=null?(Vector3?)player.position:null,
            aboard && climbing!=Ladder.Outside,
            bedroomPosition>.1f,bathroomPosition>.1f,ship.Furnished);
        if(audio is {Active:true} && soundInputs.Ready)try{
            audio.Tick(plant,controls.Seated&&controls.ThirdPerson,
                R4WorldSimulation.ShouldSuspendAirshipAudio(in sim),
                burning,fireHeat,minutes,(running?actualAirspeed:0f)/3.6f);
            audio.SetHorn(cockpit.HoldingHorn);
        }catch(Exception error){soundInputs.Failed(error);audio.SetPaused(true);}
        bool hornBlowing=cockpit.HoldingHorn && !R4WorldSimulation.ShouldSuspendAirshipAudio(in sim);
        if(hornScareDisplay.Ready)try{TickHornScare(hornBlowing);}
        catch(Exception error){hornScareDisplay.Failed(error);}
    }
    // Advance only thermal time here. A save can arrive after a control change
    // but before the next frame, or while the native fire is still loading.
    static void SettleBoilerClock(double now)
    {
        if(boiler==null)return;
        boiler.SyncPendingFuel(now*60d);
        double elapsed=Math.Max(0,(now-lastHours)*60d);
        double hot=Math.Min(elapsed,burnMinutesAtLastTick);
        if(hot>0)plant.Advance(hot,0,true,heatAtLastTick,false);
        float remaining=boiler.RemainingBurnMinutes;
        float heat=boiler.Heat;
        plant.Advance(elapsed-hot,0,burnMinutesAtLastTick<=0 && remaining>0,heat,false);
        burnMinutesAtLastTick=remaining;
        heatAtLastTick=heat;
        lastHours=now;
    }
    static void ApplyRig(float dt)
    {
        var asset=ship!;
        float displaySeconds=dt>0 ? Time.deltaTime : 0;
        if(fixtureDisplay.Ready)try{
            float thermometer=gauges.Read("cabin_temperature",plant.CabinTemperature??float.NaN,displaySeconds);
            asset.Fixtures.Update(cockpitLight,hallLight,bedroomLight,bathroomLight,corridorLight,searchlights,thermometer,CollisionLampLevel);
        }catch(Exception error){fixtureDisplay.Failed(error);}
        if(buttonDisplay.Ready)try{asset.Fixtures.MoveButtons(cockpit.HoldingHorn,searchlights,Time.unscaledDeltaTime);}
        catch(Exception error){buttonDisplay.Failed(error);}
        if(chartDisplay.Ready)try{asset.Navigation.Tick(controls.Seated);}catch(Exception error){chartDisplay.Failed(error);}
        if(dt>0){
            float oldRudder=plant.Rudder;
            float clampedRudder=asset.AdvanceRudder(asset.GetRigValue("tail.rudder"),oldRudder,ClearBox);
            if(clampedRudder!=oldRudder){
                if((oldRudder-clampedRudder)*plant.RudderRate>0f)plant.RudderRate=0f;
                plant.Rudder=clampedRudder;
            }
            float oldElevator=plant.Elevator;
            float clampedElevator=asset.AdvanceElevator(asset.GetRigValue("tail.elevator"),oldElevator,ClearBox);
            if(clampedElevator!=oldElevator){
                if((oldElevator-clampedElevator)*plant.ElevatorRate>0f)plant.ElevatorRate=0f;
                plant.Elevator=clampedElevator;
            }
        }
        foreach(var key in deviceAxes)asset.SetRig(key,gauges.Read(key,plant.Read(key),displaySeconds));
        if(dt>0 && (bedroomPosition!=(bedroomOpen?1:0) || bathroomPosition!=(bathroomOpen?1:0))){
            var body=RoomDoorBody();
            StepRoomDoor(bedroomDoor!,ref bedroomOpen,ref bedroomPosition,dt,"bedroom_door",body);
            StepRoomDoor(bathroomDoor!,ref bathroomOpen,ref bathroomPosition,dt*1.3f,"bathroom_door",body);
        }
        if(dt>0)ladderPosition=AdvanceBoarding(ladderPosition,Mathf.MoveTowards(ladderPosition,BoardingTarget(),dt*.5f));
        fireboxPosition=Mathf.MoveTowards(fireboxPosition,plant.FireboxAngle,dt*18);
        fillPosition=Mathf.MoveTowards(fillPosition,plant.FillLid,dt*125);
        asset.SetRig("boiler.firebox",fireboxPosition);asset.SetRig("boiler.fill_lid",fillPosition);
        asset.SetRig("bedroom.door",bedroomPosition);asset.SetRig("bathroom.door",bathroomPosition);
        asset.SetRig("boarding.ladder",ladderPosition);asset.SetRig("seat.slide",plant.SeatOffset/.8f);
        if(gaugeDisplay.Ready)try{UpdateFlightGauges(asset,dt,displaySeconds);}
        catch(Exception error){gaugeDisplay.Failed(error);}
        asset.UpdateRig();
    }
    static void UpdateFlightGauges(AirshipAsset asset,float dt,float displaySeconds)
    {
        var t=asset.Root.transform;
        if(dt>0)asset.SetRig("altitude",altimeter.Advance(MeasureClearance(asset),Time.deltaTime));
        asset.SetRig("heading",gauges.Read("heading",Mathf.Repeat(t.eulerAngles.y,360),displaySeconds));
        asset.SetRig("airspeed",gauges.Read("airspeed",actualAirspeed,displaySeconds));
        asset.SetRig("vertical_speed",gauges.Read("vertical_speed",actualVertical,displaySeconds));
        asset.SetRig("pitch",gauges.Read("pitch",NosePitch(t.rotation),displaySeconds));
        asset.SetRig("turn_rate",gauges.Read("turn_rate",actualTurn,displaySeconds));
    }
    static void ResetInstruments()
    {
        gauges.Reset();
        nextHeightSample=0;
        var asset=ship!;
        try{asset.SetRig("altitude",altimeter.Reset(MeasureClearance(asset)));}
        catch(Exception error){gaugeDisplay.Failed(error);}
    }
    static float MeasureClearance(AirshipAsset asset)
    {
        var belly=asset.Root.transform.TransformPoint(new Vector3(0,asset.Data.Bounds[0][1],0));
        if(Time.realtimeSinceStartup>=nextHeightSample){
            groundHeight=SurfaceBelow(belly+Vector3.up*2,R4RigDriver.AltimeterRange+2.5f,out var hit,0)
                ? hit.point.y : float.NaN;
            nextHeightSample=Time.realtimeSinceStartup+.25f;
        }
        return belly.y-groundHeight;
    }
    static bool SurfaceBelow(Vector3 origin,float distance,out RaycastHit closest,float minNormalY=.4f,bool forClimber=false)
    {
        int mask=forClimber ? AirshipAsset.ObstacleMask | (1<<26) : AirshipAsset.ObstacleMask;
        int count=Physics.RaycastNonAlloc(origin,Vector3.down,lookHits,distance,mask,QueryTriggerInteraction.Ignore);
        var hits=count==lookHits.Length?Physics.RaycastAll(origin,Vector3.down,distance,mask,QueryTriggerInteraction.Ignore):lookHits;
        if(count==lookHits.Length)count=hits.Length;
        closest=default;float best=float.PositiveInfinity;
        for(int i=0;i<count;i++){
            var h=hits[i];
            bool ok=forClimber ? (External(h.collider)&&CollidesWithPlayer(h.collider)) : ExternalFlightObstacle(h.collider);
            if(h.distance<best&&h.normal.y>minNormalY&&ok){closest=h;best=h.distance;}
        }
        return best<float.PositiveInfinity;
    }
    static bool SettleSpawn(ref Vector3 p,Quaternion rotation,float limit=128)
    {
        // Sweep down from the clear spawn pose, then bisect the first contact.
        float clear=0,blocked=Mathf.Min(1,limit);
        while(ClearPose(p-Vector3.up*blocked,rotation,Vector3.down*(blocked-clear))){
            if(blocked>=limit)return false;
            clear=blocked;blocked=Mathf.Min(limit,blocked*2);
        }
        while(blocked-clear>.008f){
            float mid=(clear+blocked)*.5f;
            if(ClearPose(p-Vector3.up*mid,rotation,Vector3.down*(mid-clear)))clear=mid;
            else blocked=mid;
        }
        var candidate=p-Vector3.up*Mathf.Max(0,clear-.012f);
        if(!HasHullSupport(candidate,rotation))return false;
        p=candidate;
        return true;
    }
    const float MaxSnowGroundClearance=2.65f, MinNearSnowSpanZ=5f;
    const int MinNearSnowHits=4;

    static bool Grounded()
    {
        if(ship==null||plant.ForwardSpeed*plant.ForwardSpeed+plant.SideSpeed*plant.SideSpeed>.12f*.12f||
            Mathf.Abs(actualVertical)>.10f||Mathf.Abs(actualTurn)>.3f)return false;
        var t=ship.Root.transform;
        var pos=t.position;var rot=t.rotation;
        // Require actual downward support; hovering freely in mid-air cannot qualify.
        if(ClearPose(pos-Vector3.up*.10f,rot,Vector3.down*.10f))return false;
        // The lower exterior skin is the support. A rotor or a door brushing
        // a wall cannot qualify as landing, even if it stopped a flight sweep.
        foreach(var probe in landingProbes){
            var p=pos+rot*probe;
            if(SurfaceBelow(p+Vector3.up*.16f,.33f,out _))return true;
        }
        return HasNearSnowGround(pos,rot);
    }
    static bool HasNearSnowGround(Vector3 position,Quaternion rotation)
    {
        if(ship==null || landingProbes.Length==0)return false;
        float keelY=ship.Data.Bounds[0][1];
        return SupportsNearSnowGround(landingProbes,keelY,position,rotation,
            (origin,distance)=>SurfaceBelow(origin,distance,out _,minNormalY:.45f,forClimber:true));
    }
    internal static bool SupportsNearSnowGround(Vector3[] probes,float keelY,Vector3 position,Quaternion rotation,Func<Vector3,float,bool> hasGroundBelow)
    {
        int hits=0;
        float minZ=float.PositiveInfinity,maxZ=float.NegativeInfinity;
        foreach(var probe in probes){
            float drop=Mathf.Max(.33f,Mathf.Max(0f,probe.y-keelY)+.16f+MaxSnowGroundClearance);
            var p=position+rotation*probe;
            if(!hasGroundBelow(p+Vector3.up*.16f,drop))continue;
            hits++;
            if(probe.z<minZ)minZ=probe.z;
            if(probe.z>maxZ)maxZ=probe.z;
            if(hits>=MinNearSnowHits && maxZ-minZ>=MinNearSnowSpanZ)return true;
        }
        return false;
    }
    static bool HasHullSupport(Vector3 position,Quaternion rotation)
    {
        if(ClearPose(position-Vector3.up*.10f, rotation,Vector3.down*.10f))return false;
        foreach(var probe in landingProbes){
            var p=position+rotation*probe;
            if(SurfaceBelow(p+Vector3.up*.16f,.33f,out _))return true;
        }
        return HasNearSnowGround(position,rotation);
    }
    static Vector3[] landingProbes=Array.Empty<Vector3>();
    static AssetData? landingProbeData;
    static void BuildLandingProbes(AirshipAsset? hull=null)
    {
        var s=hull??ship!;
        if(ReferenceEquals(landingProbeData,s.Data))return;
        var pivots=s.Data.Nodes.ToDictionary(n=>n.Name,n=>V(n.Pivot),StringComparer.Ordinal);
        // Only the bottom of each occupied X/Z cell can touch the ground on approach.
        landingProbes=s.Data.Blockers.Where(b=>b.Node is "COL_EXT_HullSkin" or "COL_EXT_TailFin_Lower")
            .Select(b=>(pivots.TryGetValue(b.Node,out var p)?p:Vector3.zero)+V(b.Center)-Vector3.up*(b.Size[1]*.5f))
            .Where(v=>v.y<.3f)
            .GroupBy(v=>(Mathf.RoundToInt(v.x/1.1f),Mathf.RoundToInt(v.z/1.1f)))
            .Select(g=>g.OrderBy(v=>v.y).First()).OrderBy(v=>v.y).ToArray();
        landingProbeData=s.Data;
    }
}
