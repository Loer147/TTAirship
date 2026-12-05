using System.Text.Json;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using static TTAirship.AirshipAsset;

namespace TTAirship;

public sealed partial class Mod
{
    static bool loadingExistingSlot,awaitingLatePlacement;
    static string voyageSlot="";
    static SlotData? sealedSlot;
    static float retryVoyageLoad;
    static R4VoyageState voyage=new();
    static bool cargoSaveAuthoritative,issuedTravel,cargoRestorePending,departureSealed;
    static string nativePlacedRegion="",approachHint="";
    static float nextAirwayHint;
    static int stablePlacementFrames,regionFrame,nativePlacementSerial;
    static SavedShip? buildingArrival;
    static R4AirRoutes.Endpoint[] airways=Array.Empty<R4AirRoutes.Endpoint>();
    static R4AirRoutes.Endpoint? deferredGate;
    static float nextGateRetry;
    static string deferredReason="";

    void InstallVoyages()
    {
        var save=AccessTools.Method(typeof(SaveGameSystem),"SaveSceneData");
        HarmonyInstance.Patch(save,prefix:new HarmonyMethod(typeof(Mod),nameof(BeforeVoyageSave)){priority=HarmonyLib.Priority.First},
            finalizer:new HarmonyMethod(typeof(Mod),nameof(EndVoyageSave)){priority=HarmonyLib.Priority.Last});
        Patch(typeof(Panel_Loading),nameof(Panel_Loading.Enable),nameof(BeforeLoadingScreenCloses),null);
        Patch(typeof(SaveGameSystem),nameof(SaveGameSystem.RestoreGlobalDataPostSceneRestore),null,nameof(RestoreParkedShipDuringLoad));
        Patch(typeof(PlayerManager),"TeleportPlayerAfterSceneLoad",nameof(BeforeNativePlayerPlacement),nameof(NativePlayerPlaced));
        Patch(typeof(PlayerManager),"StickPlayerToGround",nameof(RememberLateRider),nameof(AfterNativeGround));
        Patch(typeof(PlayerManager),"StickPlayerToGroundAfterLoad",nameof(RememberLateRider),nameof(AfterNativeGround));
        Patch(typeof(LoadScene),"OnTriggerEnter",nameof(AllowGroundGate),null);
        Patch(typeof(LoadingZone),"OnTriggerEnter",nameof(AllowGroundGate),null);
        Patch(typeof(LoadingZone),"OnTriggerStay",nameof(AllowGroundGate),null);
    }

    static bool AllowGroundGate(Collider __0)=>!ready || faulted || !aboard || !IsPlayer(__0) || !RidingHull();

    static bool RidingHull()
    {
        if(!aboard || ship?.Root==null || player==null || capsule==null)return false;
        if(controls.Seated || OnLadder)return true;
        var feet=Feet();
        var local=ship.Root.transform.InverseTransformPoint(feet);
        var min=V(ship.Data.Bounds[0]);var max=V(ship.Data.Bounds[1]);
        if(local.x<min.x-1 || local.x>max.x+1 || local.y<min.y-1 || local.y>max.y+1 ||
           local.z<min.z-1 || local.z>max.z+1)return false;
        float nearest=float.PositiveInfinity;
        bool riding=true;
        foreach(var hit in Physics.RaycastAll(feet+Vector3.up*.16f,Vector3.down,.40f,~0,QueryTriggerInteraction.Ignore)){
            if(hit.collider==null || IsPlayer(hit.collider) || hit.normal.y<.4f || hit.distance>=nearest)continue;
            nearest=hit.distance;riding=ship.Owns(hit.collider)||DeckOwns(hit.collider.transform);
        }
        return riding;
    }
    sealed record RiderPose(AirshipAsset Hull,Vector3 Local,Vector2 Angle);
    static void BeforeLoadingScreenCloses(bool __0)
    {
        if(!__0)RestoreParkedShipDuringLoad();
    }
    static void RestoreParkedShipDuringLoad()
    {
        if(!loadingExistingSlot || scene.Length!=0 || !ready || faulted || GameManager.IsMainMenuActive() || GameManager.IsStoryMode())return;
        string region=GameManager.m_ActiveScene;
        if(string.IsNullOrEmpty(region))return;
        try{
            if(!loaded)LoadVoyage();
            if(!loaded || voyage.Passage!=null || voyage.SavedHullIn(region) is not {} saved)return;
            // Geometry can be built under the loading screen before a player or camera exists.
            StandbyHull(voyageSlot,saved.InteriorVersion==14);
            if(SaveGameSystem.IsRestoreInProgress() || Il2Cpp.SceneManager.IsLoading() ||
               GameManager.GetPlayerManagerComponent()==null || GameManager.GetPlayerObject()==null ||
               GameManager.GetVpFPSCamera()?.GetCameraComponent()==null ||
               GameManager.GetTimeOfDayComponent()==null || GameManager.GetWeatherComponent()==null)return;
            BindPlayer();
            if(player!=null && motor!=null && capsule!=null)EnterVoyageRegion();
        }catch(IOException ex) when(scene.Length==0){
            MelonLogger.Warning($"正在等待读取飞艇存档：{ex.Message}");
        }catch(Exception ex){Fail(ex);}
    }
    static void BeforeNativePlayerPlacement(out RiderPose? __state)
    {
        RestoreParkedShipDuringLoad();
        RememberLateRider(out __state);
    }
    static void RememberLateRider(out RiderPose? __state)
    {
        __state=awaitingLatePlacement && aboard && LiveHull() && player!=null && fps!=null
            ?new(ship!,ship!.Root.transform.InverseTransformPoint(player.position),fps.Angle):null;
    }
    static void ReturnLateRider(RiderPose? pose)
    {
        if(pose==null || !awaitingLatePlacement || !aboard || ship!=pose.Hull || !LiveHull())return;
        motor!.SetPosition(pose.Hull.Root.transform.TransformPoint(pose.Local));
        fps!.Angle=pose.Angle;
        if(controls.Seated)GameManager.GetPlayerManagerComponent().SetControlMode(PlayerControlMode.Locked);
        Physics.SyncTransforms();
    }
    static void AfterNativeGround(RiderPose? __state)=>ReturnLateRider(__state);
    static void NativePlayerPlaced(RiderPose? __state)
    {
        nativePlacedRegion=GameManager.m_ActiveScene;nativePlacementSerial++;ReturnLateRider(__state);
    }
    static void CapturePlacementMarker(out int __state)
    {
        __state=nativePlacementSerial;
        if(!SignalFlare.Registered)TryRegisterSignal();
    }
    static bool LiveHull()=>ready && !faulted && ship?.Root!=null && signalDescent==null && scene==GameManager.m_ActiveScene && voyage.Passage==null;
    static string RegionName(string region)
    {
        var endpoints=R4AirRoutes.From(region);
        if(endpoints.Length==0)return region;
        return endpoints[0].Id==R4AirRoutes.FerryId?L10n.Pick("巨釜岛港口","Port Remnant"):R4AirRoutes.Peer(endpoints[0]).DisplayName;
    }

    static void LoadVoyage()
    {
        voyageSlot=SaveGameSystem.GetCurrentSaveName();
        if(string.IsNullOrEmpty(voyageSlot))return;
        voyage=R4VoyageStore.Load(voyageSlot,GameManager.m_ActiveScene,loadingExistingSlot);
        RestoreCargoLedger(voyage.CargoLedger);
        loaded=true;
    }

    static SlotData WriteVoyage(bool parkedOnly=false,SlotData? slot=null)
    {
        voyage.CargoLedger=SnapshotCargoLedger();
        var record=parkedOnly?voyage.ParkedCheckpoint():voyage;
        return R4VoyageStore.Write(voyageSlot,slot,JsonSerializer.Serialize(record));
    }

    static void BeforeVoyageSave(SlotData __0,out bool __state)
    {
        __state=cargoSaveAuthoritative;cargoSaveAuthoritative=false;
        if(!ready || !loaded || voyageSlot!=SaveGameSystem.GetCurrentSaveName())return;
        try{
            bool fadingAtSource=issuedTravel && !departureSealed && voyage.Passage!=null && scene==voyage.Region;
            if(signalDescent!=null && !cargoRestorePending && ship!=null && scene==GameManager.m_ActiveScene && voyage.Vessel is {} landing){
                // Keep the landing coordinates, but save and mask the actual onboard objects.
                landing.Cargo=SnapshotCargo();
                landing.InteriorPending=InteriorPending();
            }else if(signalDescent==null && !cargoRestorePending && (fadingAtSource || voyage.Passage==null) &&
               ship?.Root!=null && scene==GameManager.m_ActiveScene){
                if(!faulted)voyage.Park(scene,fadingAtSource?CaptureDepartureState(voyage.Passage!,RidingHull()):Snapshot());
                else if(voyage.ParkedIn(scene) is {} parked){
                    parked.Aboard=false;parked.ResumeBlockedSeat=false;parked.ClimbedLadder=null;
                    parked.Cargo=SnapshotFaultCargo();
                }
            }
            // The source save happens inside the native load, after SealDeparture wrote this manifest.
            if(!departureSealed || !issuedTravel || sealedSlot?.Pointer!=__0.Pointer)
                WriteVoyage(fadingAtSource,__0);
            SetSavedCargoMask(voyage.ParkedIn(scene));
            cargoSaveAuthoritative=true;
        }catch(Exception ex){MelonLogger.Error(ex);Notice(L10n.Pick("飞艇本次保存失败。货物仍由游戏保存，请查看日志。","The airship could not be saved. The game still handles cargo saving. See the log for details."));}
    }

    static void EndVoyageSave(bool __state)=>cargoSaveAuthoritative=__state;

    static void ResetVoyage()
    {
        loadingExistingSlot=awaitingLatePlacement=false;voyageSlot="";sealedSlot=null;retryVoyageLoad=0;
        R4NativeTravel.Cancel();R4IronRoad.Reset();voyage=new();RestoreCargoLedger(null);
        airways=Array.Empty<R4AirRoutes.Endpoint>();approachHint=nativePlacedRegion="";
        issuedTravel=cargoSaveAuthoritative=cargoRestorePending=departureSealed=false;nextArrivalPosition=null;nextAirwayHint=0;
        buildingArrival=null;
        ClearDeferredGate();
    }

    static void EnterVoyageRegion()
    {
        if(scene.Length>0 && voyage.Passage==null && voyage.ParkedIn(scene) is {} parked)parked.Aboard=false;
        DisposeShip();buildingArrival=null;cargoRestorePending=false;
        scene=GameManager.m_ActiveScene;regionFrame=Time.frameCount;stablePlacementFrames=0;
        BindPlayer();
        EnterCargoRegion(scene);
        R4IronRoad.Reset();
        airways=R4AirRoutes.From(scene);approachHint="";nextArrivalPosition=null;
        ClearDeferredGate();
        if(voyage.Passage!=null)return;
        voyage.AdoptMoored(scene);
        // Covers new games and transitions that do not dismiss a native loading panel.
        try{WarmSignalHull(voyage,voyageSlot,scene);}
        catch(Exception ex){MelonLogger.Warning($"飞艇预载稍后重试：{ex.Message}");}
        if(voyage.ParkedIn(scene) is {} state){
            Restore(state);
            // Preserve the saved deck pose through the native teleport and delayed ground snap.
            awaitingLatePlacement=state.Aboard;
        }
        else if(voyage.Vessel!=null)voyage.Vessel.Aboard=false;
    }

    static void CheckAirway(Vector3 current)
    {
        if(voyage.Passage!=null)return;
        if(deferredGate?.Id==R4AirRoutes.FerryId && !airways.Contains(deferredGate))ClearDeferredGate();
        if(airways.Length==0){approachHint="";return;}
        var center=N(current);
        var suppressed=voyage.Vessel?.SuppressedAirways;
        if(suppressed is {Count:>0}){
            foreach(var gate in airways)
                if(suppressed.Contains(gate.Id) && !R4AirRoutes.Contains(gate,center))suppressed.Remove(gate.Id);
            if(suppressed.Count==0)voyage.Vessel!.SuppressedAirways=null;
        }
        if(!aboard){approachHint="";ClearDeferredGate();return;}
        if(deferredGate!=null && !R4AirRoutes.Contains(deferredGate,center))ClearDeferredGate();
        var nearest=R4AirRoutes.Nearest(airways,center,suppressed,out float distanceSquared);
        if(Time.unscaledTime>=nextAirwayHint){
            nextAirwayHint=Time.unscaledTime+.2f;
            approachHint=nearest!=null && distanceSquared<=240*240
                ? string.Format(L10n.Pick("航线　{0}　{1} 米","Route to {0}  ·  {1} m"),nearest.DisplayName,Mathf.CeilToInt(MathF.Sqrt(distanceSquared))) : "";
        }
        var endpoint=deferredGate ?? (distanceSquared<=R4AirRoutes.TriggerRadius*R4AirRoutes.TriggerRadius?nearest:null);
        if(endpoint==null)return;
        if(deferredGate!=null && Time.unscaledTime<nextGateRetry)return;
        if(!RidingHull()){ClearDeferredGate();return;}
        boiler?.ClosePanels();
        CloseMapForPassage();
        if(Paused())return;
        DepartAirway(endpoint,R4AirRoutes.LateralOffset(endpoint,center));
    }

    static float Bearing(Vector3 forward)=>Mathf.Atan2(forward.x,forward.z)*Mathf.Rad2Deg;

    static void ClearDeferredGate(){deferredGate=null;deferredReason="";}
    static void DeferGate(R4AirRoutes.Endpoint endpoint,string reason)
    {
        if(deferredGate!=endpoint || deferredReason!=reason)Notice(reason+L10n.Pick(" 留在出口即可自动重试。"," Stay at the exit to try again automatically."));
        deferredGate=endpoint;deferredReason=reason;nextGateRetry=Time.unscaledTime+1;
    }

    static void DepartAirway(R4AirRoutes.Endpoint endpoint,float lateral)
    {
        var hull=ship!.Root.transform;
        try{
            string slot=R4NativeTravel.CheckDeparture(endpoint);
            if(R4NativeTravel.WaitingReason() is {} waiting){DeferGate(endpoint,waiting);return;}
            var passage=new R4Passage{Id=endpoint.Id,Destination=endpoint.Destination,Lateral=lateral,Height=hull.position.y-endpoint.Gate.Y,
                HeadingOffset=Mathf.DeltaAngle(Bearing(U(endpoint.Outward)),hull.eulerAngles.y)};
            var state=CaptureDepartureState(passage,true);
            if(!ReadyToTravelWithCargo(state,out string why)){DeferGate(endpoint,why);return;}
            if(chartFocused)CloseChartFocus();
            voyage.Begin(scene,state,passage);
            issuedTravel=true;departureSealed=false;nativePlacedRegion="";approachHint="";cockpit.Release();
            RestoreWeaponMask();RestoreDeckAntialiasing();ship.Fixtures.ReleaseWindowGlow();
            R4NativeTravel.Start(endpoint,R4AirRoutes.DestinationSpawn(endpoint),slot,()=>SealDeparture(passage),
                reason=>DepartureFailed(endpoint,reason));
            if(voyage.Passage!=null && deferredGate==null)Notice(string.Format(L10n.Pick("飞往{0}。","Flying to {0}."),endpoint.DisplayName));
        }catch(Exception ex){DepartureFailed(endpoint,ex.Message);}
    }

    static SavedShip CaptureDepartureState(R4Passage passage,bool riding)
    {
        var state=Snapshot();
        if(!riding){
            state.Aboard=state.ResumeBlockedSeat=false;state.ClimbedLadder=null;
            return state;
        }
        var hull=ship!.Root.transform;
        state.PlayerLocal=A(hull.InverseTransformPoint(player!.position));
        state.ResumeBlockedSeat=passage.Seated=controls.Seated;
        passage.StandingYaw=Mathf.DeltaAngle(hull.eulerAngles.y,fps!.Angle.x);passage.StandingPitch=fps.Angle.y;
        passage.ThirdPerson=controls.ThirdPerson;passage.LookYaw=lookYaw;passage.LookPitch=lookPitch;
        passage.OrbitYaw=orbitYaw;passage.OrbitPitch=orbitPitch;passage.OrbitZoom=orbitZoom;
        return state;
    }

    static string? SealDeparture(R4Passage passage)
    {
        if(voyage.Passage!=passage || scene!=voyage.Region || scene!=GameManager.m_ActiveScene)
            throw new InvalidOperationException(L10n.Pick("出发地区已改变。","The departure region has changed."));
        // Native inventory and fire can change during CameraFade. Commit their
        // latest state on the same main-thread callback that requests the new scene.
        if(!RidingHull())throw new InvalidOperationException(L10n.Pick("人物已离艇。","You are no longer aboard."));
        boiler?.ClosePanels();
        CloseMapForPassage();
        var state=CaptureDepartureState(passage,true);
        if(!ReadyToTravelWithCargo(state,out string why))return why;
        voyage.Park(scene,state);
        try{sealedSlot=WriteVoyage();}
        catch(IOException ex){return L10n.Pick("飞艇暂时无法保存出发记录。","The airship's departure cannot be saved yet. ")+ex.Message;}
        departureSealed=true;
        return null;
    }

    static void DepartureFailed(R4AirRoutes.Endpoint endpoint,string reason)
    {
        issuedTravel=departureSealed=false;sealedSlot=null;
        if(scene!=endpoint.Scene || scene!=GameManager.m_ActiveScene)return;
        if(voyage.Passage is {} cancelled){
            voyage.Passage=null;
            try{
                if(!faulted && ship?.Root!=null)
                    voyage.Park(scene,CaptureDepartureState(cancelled,RidingHull()));
                WriteVoyage();
            }catch(Exception ex){MelonLogger.Error(ex);}
        }
        DeferGate(endpoint,reason);
    }

    // Returns true while the flight controller must stay frozen. On a cold reload
    // the native slot decides which half of an interrupted crossing survived.
    static bool HandlePassage()
    {
        if(awaitingLatePlacement){
            if(!NativePlacementComplete())return true;
            awaitingLatePlacement=false;
            if(controls.Seated)GameManager.GetPlayerManagerComponent().SetControlMode(PlayerControlMode.Locked);
        }
        if(voyage.Passage is not {} passage)return false;
        var source=voyage.Vessel??throw new InvalidDataException("转场记录缺少飞艇。");
        bool atSource=scene==voyage.Region;
        if(atSource && issuedTravel)return true;
        if(!atSource && scene!=passage.Destination){
            issuedTravel=false;voyage.Passage=null;source.Aboard=false;SaveAfterPassage();return false;
        }
        if(Time.frameCount<=regionFrame)return true;
        // The native update schedules another ground snap eight frames after it
        // teleports the player. Restoring a standing rider before that loses them.
        if(!NativePlacementComplete())return true;
        if(atSource){
            if(ship==null){Restore(source);RestorePilotView(passage);}
            source.SuppressedAirways?.Remove(passage.Id);
            voyage.Passage=null;SaveAfterPassage();return false;
        }
        ship??=new AirshipAsset(source.InteriorVersion==14);
        if(!TryArrivalPose(passage,source,out var position))return true;
        // Never mutate the recoverable source manifest while its destination is being built.
        var arriving=JsonSerializer.Deserialize<SavedShip>(JsonSerializer.Serialize(source))!;
        arriving.Position=A(position);arriving.Yaw=arrivalYaw;arriving.Aboard=true;arriving.ResumeBlockedSeat=passage.Seated;
        buildingArrival=arriving;
        Restore(arriving);
        RestorePilotView(passage);
        voyage.Land(scene,arriving);buildingArrival=null;issuedTravel=departureSealed=false;sealedSlot=null;
        Notice(string.Format(L10n.Pick("已飞入{0}。","Entered {0}."),RegionName(scene)));SaveAfterPassage();return false;
    }

    static void SaveAfterPassage()
    {
        try{WriteVoyage();}
        catch(Exception ex){MelonLogger.Warning($"飞艇抵达记录将在下次游戏保存时补写：{ex.Message}");}
    }

    static bool NativePlacementComplete()
    {
        var pm=GameManager.GetPlayerManagerComponent();
        if(pm==null || pm.m_DoTeleportAfterSceneLoad || pm.m_TeleportPending || pm.m_StickPlayerToGroundDelay>=0){
            stablePlacementFrames=0;return false;
        }
        return nativePlacedRegion==scene || (!Paused() && ++stablePlacementFrames>8);
    }

    static void RestorePilotView(R4Passage p)
    {
        if(!controls.Seated){fps!.Angle=new Vector2(ship!.Root.transform.eulerAngles.y+p.StandingYaw,p.StandingPitch);return;}
        if(controls.ThirdPerson!=p.ThirdPerson)controls.ToggleView();
        lookYaw=p.LookYaw;lookPitch=p.LookPitch;orbitYaw=p.OrbitYaw;orbitPitch=p.OrbitPitch;
        if(p.OrbitZoom>0)orbitZoom=p.OrbitZoom;
        UpdateCamera();
    }

}
