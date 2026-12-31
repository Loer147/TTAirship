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
    static bool deferredForOpenOverlay,deferredForTraderInteraction;

    void InstallVaultGuard()
    {
        var save=R4GearCompat.ResolveHarmonyTarget(typeof(SaveGameSystem),"SaveSceneData");
        HarmonyInstance.Patch(save,prefix:new HarmonyMethod(typeof(Mod),nameof(BeforeVoyageSave)){priority=HarmonyLib.Priority.First},
            finalizer:new HarmonyMethod(typeof(Mod),nameof(EndVoyageSave)){priority=HarmonyLib.Priority.Last});
        foreach(var sig in new[]{new[]{typeof(string),typeof(int)},new[]{typeof(SaveSlotInfo)}})
            HarmonyInstance.Patch(R4GearCompat.ResolveHarmonyTarget(typeof(GameManager),"LoadSaveGameSlot",sig),
                prefix:new HarmonyMethod(typeof(Mod),nameof(CapturePlacementMarker)),postfix:new HarmonyMethod(typeof(Mod),nameof(LoadedGame)));
    }

    void InstallVoyagesCore()
    {
        PatchCore(typeof(Panel_Loading),nameof(Panel_Loading.Enable),nameof(BeforeLoadingScreenCloses),null);
        PatchCore(typeof(SaveGameSystem),nameof(SaveGameSystem.RestoreGlobalDataPostSceneRestore),null,nameof(RestoreParkedShipDuringLoad));
        PatchCore(typeof(PlayerManager),"TeleportPlayerAfterSceneLoad",nameof(BeforeNativePlayerPlacement),nameof(NativePlayerPlaced));
        PatchCore(typeof(PlayerManager),"StickPlayerToGround",nameof(RememberLateRider),nameof(AfterNativeGround));
        PatchCore(typeof(PlayerManager),"StickPlayerToGroundAfterLoad",nameof(RememberLateRider),nameof(AfterNativeGround));
        PatchCore(typeof(LoadScene),"OnTriggerEnter",nameof(AllowGroundGate),null);
        PatchCore(typeof(LoadingZone),"OnTriggerEnter",nameof(AllowGroundGate),null);
        PatchCore(typeof(LoadingZone),"OnTriggerStay",nameof(AllowGroundGate),null);
    }

    static GameObject? activeSceneSentinel;
    static bool sceneSentinelArmed;
    internal static bool ActiveSceneUnloaded=>sceneSentinelArmed && activeSceneSentinel==null;

    static void ArmActiveSceneSentinel()
    {
        if(activeSceneSentinel!=null)UnityEngine.Object.Destroy(activeSceneSentinel);
        // HideInHierarchy ONLY (never DontSave / HideAndDontSave): Unity preserves
        // DontSave objects across LoadScene, which would defeat unload detection.
        activeSceneSentinel=new GameObject("TTAirship_SceneSentinel"){hideFlags=HideFlags.HideInHierarchy};
        if(ship?.Root!=null && !string.IsNullOrEmpty(ship.Root.scene.name) &&
           activeSceneSentinel.scene.name!=ship.Root.scene.name)
            UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(activeSceneSentinel,ship.Root.scene);
        sceneSentinelArmed=true;
    }

    static void ClearActiveSceneSentinel()
    {
        if(activeSceneSentinel!=null)UnityEngine.Object.Destroy(activeSceneSentinel);
        activeSceneSentinel=null;
        sceneSentinelArmed=false;
    }

    static void HandleUnloadedPrimarySceneIfNeeded()
    {
        if(!ActiveSceneUnloaded)return;
        scene="";
        nativePlacedRegion="";
        EnterCargoRegion("");
        sceneSentinelArmed=false;
        activeSceneSentinel=null;
    }

    static bool AllowGroundGate(Collider __0)=>!ready || faulted || vaultReadOnlyMode || !aboard || !IsPlayer(__0) || !RidingHull();

    static bool RidingHull()
    {
        if(!aboard || ship?.Root==null || player==null || capsule==null)return false;
        if(controls.Seated || OnLadder)return true;
        // Ground triggers and flight exits can run before the next regular boarding check.
        // A cabin jump keeps its rider. Outside, the actual platform or furniture must be below.
        return R4CabinShape.Contains(LocalFeet()+Vector3.up*.25f) || HasShipSupport(1.8f);
    }
    sealed record RiderPose(AirshipAsset Hull,Vector3 Local,Vector2 Angle);
    static void BeforeLoadingScreenCloses(bool __0)
    {
        if(!__0)RestoreParkedShipDuringLoad();
    }
    static void RestoreParkedShipDuringLoad()
    {
        HandleUnloadedPrimarySceneIfNeeded();
        if(!loadingExistingSlot || scene.Length!=0 || !ready || faulted || vaultReadOnlyMode || GameManager.IsMainMenuActive() || GameManager.IsStoryMode())return;
        string region=GameManager.m_ActiveScene;
        if(string.IsNullOrEmpty(region))return;
        try{
            if(!loaded)LoadVoyage();
            if(!loaded || voyage.Passage!=null || voyage.SavedHullIn(region) is not {} saved)return;
            // Geometry can be built under the loading screen before a player or camera exists.
            StandbyHull(voyageSlot,saved.InteriorVersion==14);
            var fpsCam=GameManager.GetVpFPSCamera();
            if(SaveGameSystem.IsRestoreInProgress() || Il2Cpp.SceneManager.IsLoading() ||
               GameManager.GetPlayerManagerComponent()==null || GameManager.GetPlayerObject()==null ||
               fpsCam==null || fpsCam.GetCameraComponent()==null ||
               GameManager.GetTimeOfDayComponent()==null || GameManager.GetWeatherComponent()==null)return;
            EnterVoyageRegion();
        }catch(IOException ex) when(scene.Length==0){
            MelonLogger.Warning($"正在等待读取飞艇存档：{ex.Message}");
        }catch(Exception ex){Fail(ex);}
    }
    static void BeforeNativePlayerPlacement(out RiderPose? __state)
    {
        HandleUnloadedPrimarySceneIfNeeded();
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
        if(controls.Seated && seatOwner!=null)seatOwner.SetControlMode(PlayerControlMode.Locked);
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
        if(!vaultReadOnlyMode && !SignalFlare.Registered)TryRegisterSignal();
    }
    static bool LiveHull()=>ready && !faulted && ship?.Root!=null && signalDescent==null && scene==GameManager.m_ActiveScene && voyage.Passage==null;
    static (string Slot,string Scene,R4VoyageState State)? peekedVoyageState;
    static partial void CheckSavedParkedCabinCuring(Vector3 worldPos,ref bool inSavedCabin)
    {
        if(GameManager.IsMainMenuActive() || GameManager.IsStoryMode())return;
        string active=GameManager.m_ActiveScene;
        if(string.IsNullOrEmpty(active))return;
        R4VoyageState? source=null;
        if(loaded){
            source=voyage;
        }else{
            string slot=SaveGameSystem.GetCurrentSaveName();
            if(string.IsNullOrEmpty(slot))return;
            if(peekedVoyageState is {} cached && cached.Slot==slot && cached.Scene==active){
                source=cached.State;
            }else{
                try{
                    source=R4VoyageStore.Load(slot,active,loadingExistingSlot);
                    peekedVoyageState=(slot,active,source);
                }catch(IOException){return;}
            }
        }
        if(source==null || source.Passage!=null)return;
        if(source.SavedHullIn(active) is not {} saved || saved.Position is not {Length:3})return;
        var data=AirshipAsset.PeekData(saved.InteriorVersion==14);
        R4CabinShape.Prepare(data);
        var hullRot=Quaternion.Euler(-saved.Pitch,saved.Yaw,0f);
        var local=Quaternion.Inverse(hullRot)*(worldPos-V(saved.Position));
        if(R4CabinShape.ContainsCabinCargo(local))inSavedCabin=true;
    }
    static string RegionName(string region)
    {
        var endpoints=R4AirRoutes.AllFrom(region);
        if(endpoints.Length==0)return region;
        return R4AirRoutes.Peer(endpoints[0]).DisplayName;
    }

    static void LoadVoyage()
    {
        peekedVoyageState=null;
        voyageSlot=SaveGameSystem.GetCurrentSaveName();
        if(string.IsNullOrEmpty(voyageSlot))return;
        voyage=R4VoyageStore.Load(voyageSlot,GameManager.m_ActiveScene,loadingExistingSlot);
        RestoreCargoLedger(voyage.CargoLedger);
        NormalizeLegacyDummyPotCargo(voyage.Vessel);
        var upgradedIds=new HashSet<string>(StringComparer.Ordinal);
        UpgradeLegacyCatalogPlaceables(voyage.Vessel,upgradedIds);
        foreach(var list in voyage.Legacy.Values)
            foreach(var moored in list){
                NormalizeLegacyDummyPotCargo(moored);
                UpgradeLegacyCatalogPlaceables(moored,upgradedIds);
            }
        UpgradeLegacyCatalogLedger(upgradedIds);
        loaded=true;
    }

    static void BeforeVoyageSave(SlotData __0,out bool __state)
    {
        __state=cargoSaveAuthoritative;cargoSaveAuthoritative=false;
        if(!ready)return;
        if(vaultReadOnlyMode){
            HandleVaultReadOnlySave(__0);
            return;
        }
        if(!loaded || voyageSlot!=SaveGameSystem.GetCurrentSaveName())return;
        try{
            bool liveScene=!ActiveSceneUnloaded && scene==GameManager.m_ActiveScene && cargoRegion==GameManager.m_ActiveScene;
            bool atDeparture=issuedTravel && voyage.Passage!=null && GameManager.m_ActiveScene==voyage.Region;
            bool fadingAtSource=atDeparture && !departureSealed;
            if(liveScene && signalDescent!=null && !cargoRestorePending && ship!=null && voyage.Vessel is {} landing){
                // Keep the landing coordinates, but save and mask the actual onboard objects.
                landing.Cargo=SnapshotCargo();
                landing.InteriorPending=InteriorPending();
            }else if(liveScene && signalDescent==null && !cargoRestorePending && (fadingAtSource || voyage.Passage==null) &&
               ship?.Root!=null){
                if(!faulted)voyage.Park(scene,fadingAtSource?CaptureDepartureState(voyage.Passage!,RidingHull()):Snapshot());
                else if(voyage.ParkedIn(scene) is {} parked){
                    parked.Aboard=false;parked.ResumeBlockedSeat=false;parked.ClimbedLadder=null;
                    parked.Cargo=SnapshotFaultCargo();
                }
            }
            // A region transition saves to the game's temporary slot. A player save
            // supplies its own slot. Keep the voyage and native scene in the same one.
            voyage.CargoLedger=SnapshotCargoLedger();
            var record=atDeparture?voyage.ParkedCheckpoint():voyage;
            R4VoyageStore.Write(voyageSlot,__0,JsonSerializer.Serialize(record));
            if(liveScene){
                SetSavedCargoMask(voyage.ParkedIn(scene));
                cargoSaveAuthoritative=true;
                PrepareSaveMaskSentinel();
            }
        }catch(Exception ex){MelonLogger.Error(ex);Notice(L10n.Pick("这次存档未能一并保存飞艇（背包与地面物品不受影响），请稍后再存一次。","The airship couldn't be saved this time (your backpack and ground items are safe). Please save again shortly."));}
    }

    static Exception? EndVoyageSave(Exception? __exception,bool __state)
    {
        try{
            if(__exception==null && cargoSaveAuthoritative && !vaultReadOnlyMode)VerifySaveMaskSentinel();
        }finally{
            cargoSaveAuthoritative=__state;
            ResetSaveMaskSentinel();
        }
        return __exception;
    }

    static void ResetVoyage()
    {
        ClearActiveSceneSentinel();
        peekedVoyageState=null;
        ReleaseMapLocation();
        loadingExistingSlot=awaitingLatePlacement=false;voyageSlot="";retryVoyageLoad=0;
        R4NativeTravel.Cancel();R4IronRoad.Reset();voyage=new();RestoreCargoLedger(null);
        airways=Array.Empty<R4AirRoutes.Endpoint>();approachHint=nativePlacedRegion="";
        issuedTravel=cargoSaveAuthoritative=cargoRestorePending=departureSealed=false;nextArrivalPosition=null;nextAirwayHint=0;
        buildingArrival=null;
        ClearDeferredGate();
    }

    static void EnterVoyageRegion()
    {
        if(!BindPlayer() || fps!.GetCameraComponent()==null)return;
        if(scene.Length>0 && voyage.Passage==null && voyage.ParkedIn(scene) is {} parked)parked.Aboard=false;
        ReleaseMapLocation();
        DisposeShip();buildingArrival=null;cargoRestorePending=false;
        scene=GameManager.m_ActiveScene;regionFrame=Time.frameCount;stablePlacementFrames=0;
        EnterCargoRegion(scene);
        ArmActiveSceneSentinel();
        R4IronRoad.Reset();
        R4IronRoad.Refresh(scene);
        airways=R4AirRoutes.From(scene);approachHint="";ResetArrivalSearch();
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
        if(deferredGate!=null && !airways.Contains(deferredGate))ClearDeferredGate();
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
        if(deferredGate!=null && Time.unscaledTime<nextGateRetry){
            if(deferredForOpenOverlay && !InterfaceManager.IsOverlayActiveImmediate()){
                deferredForOpenOverlay=false;
                nextGateRetry=0;
            }else if(deferredForTraderInteraction && !R4TraderMoving.BlocksRegionCrossing(out _)){
                deferredForTraderInteraction=false;
                nextGateRetry=0;
            }else return;
        }else{
            if(deferredForOpenOverlay && !InterfaceManager.IsOverlayActiveImmediate())
                deferredForOpenOverlay=false;
            if(deferredForTraderInteraction && !R4TraderMoving.BlocksRegionCrossing(out _))
                deferredForTraderInteraction=false;
        }
        if(!RidingHull()){ClearDeferredGate();return;}
        switch(R4WorldSimulation.EvaluateAirwayGate(SampleWorldSimulation())){
            case AirwayOverlayDecision.WaitSilently:
                return;
            case AirwayOverlayDecision.DeferForOpenMenu:
                deferredForOpenOverlay=true;
                DeferGate(endpoint,L10n.Pick("即将跨区航行，请先关闭当前界面。","Approaching region crossing — close the current menu first."));
                return;
        }
        deferredForOpenOverlay=false;
        DepartAirway(endpoint,R4AirRoutes.LateralOffset(endpoint,center));
    }

    static bool HoldingAtAirwayForOverlay()
        => deferredGate!=null && RidingHull() &&
           ((deferredForOpenOverlay && InterfaceManager.IsOverlayActiveImmediate()) ||
            (deferredForTraderInteraction && R4TraderMoving.BlocksRegionCrossing(out _)));

    static float Bearing(Vector3 forward)=>Mathf.Atan2(forward.x,forward.z)*Mathf.Rad2Deg;

    static void ClearDeferredGate(){deferredGate=null;deferredReason="";deferredForOpenOverlay=false;deferredForTraderInteraction=false;}
    static void DeferGate(R4AirRoutes.Endpoint endpoint,string reason,bool retry=true)
    {
        bool wasRetrying=!float.IsPositiveInfinity(nextGateRetry);
        if(deferredGate!=endpoint || deferredReason!=reason || retry!=wasRetrying){
            var hint=retry ? L10n.Pick(" 留在出口即可自动重试。"," Stay at the exit to try again automatically.")
                           : L10n.Pick(" 处理后驶出出口范围，再驶入即可重试。"," Once resolved, leave the crossing area and fly back in to try again.");
            Notice(reason+hint);
        }
        deferredGate=endpoint;deferredReason=reason;
        nextGateRetry=retry ? Time.unscaledTime+1 : float.PositiveInfinity;
    }

    static void DepartAirway(R4AirRoutes.Endpoint endpoint,float lateral)
    {
        var hull=ship!.Root.transform;
        try{
            string slot;
            try{slot=R4NativeTravel.CheckDeparture(endpoint);}
            catch(InvalidOperationException ex){DeferGate(endpoint,ex.Message,retry:false);return;}
            var pm=GameManager.GetPlayerManagerComponent();
            if(pm!=null && (pm.m_ObjectToPlace!=null || pm.m_InspectModeActive || pm.IsInDecalPlacementMode())){
                DeferGate(endpoint,L10n.Pick("请先完成或取消手头物品的摆放、喷漆或检视。","Finish or cancel placing, spray-painting, or inspecting the current item first."));
                return;
            }
            if(R4TraderMoving.BlocksRegionCrossing(out string traderWait)){
                deferredForTraderInteraction=true;
                DeferGate(endpoint,traderWait);
                return;
            }
            deferredForTraderInteraction=false;
            var safehouse=GameManager.GetSafehouseManager();
            if(safehouse!=null && safehouse.IsCustomizing()){
                if(!safehouse.TryStopCustomizing() || safehouse.IsCustomizing()){
                    DeferGate(endpoint,L10n.Pick("请先按 Y 退出安全屋装修模式。","Press Y to exit safehouse customization before crossing."));
                    return;
                }
            }
            if(R4NativeTravel.WaitingReason() is {} waiting){DeferGate(endpoint,waiting);return;}
            boiler?.ClosePanels();
            if(!CloseMapForPassage())return;
            var passage=new R4Passage{Id=endpoint.Id,Destination=endpoint.Destination,Lateral=lateral,Height=hull.position.y-endpoint.Gate.Y,
                HeadingOffset=Mathf.DeltaAngle(Bearing(U(endpoint.Outward)),hull.eulerAngles.y)};
            var state=CaptureDepartureState(passage,true);
            if(!ReadyToTravelWithCargo(state,out string why,out bool retry)){DeferGate(endpoint,why,retry);return;}
            if(chartFocused)CloseChartFocus();
            voyage.Begin(scene,state,passage);
            issuedTravel=true;departureSealed=false;nativePlacedRegion="";approachHint="";cockpit.Release();
            RestoreWeaponMask();RestoreDeckAntialiasing();ship.Fixtures.ReleaseWindowGlow();chimneySteam?.Clear();audio?.SetPaused(true);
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
        if(!CloseMapForPassage())return L10n.Pick("请先关闭地图。","Close the map before crossing.");
        var state=CaptureDepartureState(passage,true);
        if(!CommitCargoForTravel(state,out string why))return why;
        voyage.Park(scene,state);
        departureSealed=true;
        return null;
    }

    static void DepartureFailed(R4AirRoutes.Endpoint endpoint,string reason)
    {
        issuedTravel=departureSealed=false;
        if(scene!=endpoint.Scene || scene!=GameManager.m_ActiveScene)return;
        CancelCargoHandoff();
        if(voyage.Passage is {} cancelled){
            voyage.Passage=null;
            try{
                if(!faulted && ship?.Root!=null)
                    voyage.Park(scene,CaptureDepartureState(cancelled,RidingHull()));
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
            if(controls.Seated && seatOwner!=null)seatOwner.SetControlMode(PlayerControlMode.Locked);
        }
        if(voyage.Passage is not {} passage)return false;
        var source=voyage.Vessel??throw new InvalidDataException("转场记录缺少飞艇。");
        bool atSource=scene==voyage.Region;
        if(atSource && issuedTravel)return true;
        if(!atSource && scene!=passage.Destination){
            issuedTravel=false;voyage.Passage=null;source.Aboard=false;return false;
        }
        if(Time.frameCount<=regionFrame)return true;
        // The native update schedules another ground snap eight frames after it
        // teleports the player. Restoring a standing rider before that loses them.
        if(!NativePlacementComplete())return true;
        if(atSource){
            if(ship==null){Restore(source);RestorePilotView(passage);}
            source.SuppressedAirways?.Remove(passage.Id);
            voyage.Passage=null;return false;
        }
        ship??=new AirshipAsset(source.InteriorVersion==14);
        if(!TryArrivalPose(passage,source,out var position))return true;
        // Never mutate the recoverable source manifest while its destination is being built.
        var arriving=JsonSerializer.Deserialize<SavedShip>(JsonSerializer.Serialize(source))!;
        arriving.Position=A(position);arriving.Yaw=arrivalYaw;arriving.Pitch=0f;arriving.Aboard=true;arriving.ResumeBlockedSeat=passage.Seated;
        arriving.Plant?.SettleForAirwayArrival();
        buildingArrival=arriving;
        Restore(arriving);
        RestorePilotView(passage);
        voyage.Land(scene,arriving);CompleteCargoHandoff();buildingArrival=null;issuedTravel=departureSealed=false;
        Notice(string.Format(L10n.Pick("已飞入{0}。","Entered {0}."),RegionName(scene))+ConsumeCargoDepartureNote());return false;
    }

    static bool NativePlacementComplete()
    {
        var pm=GameManager.GetPlayerManagerComponent();
        if(pm==null || fps==null || fps.GetCameraComponent()==null ||
           pm.m_DoTeleportAfterSceneLoad || pm.m_TeleportPending || pm.m_StickPlayerToGroundDelay>=0){
            stablePlacementFrames=0;return false;
        }
        return (scene.Length>0 && nativePlacedRegion==scene) || (!Paused() && ++stablePlacementFrames>8);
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
