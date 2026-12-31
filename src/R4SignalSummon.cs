using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Gear;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;
using UnityEngine.AddressableAssets;
using SceneManager=UnityEngine.SceneManagement.SceneManager;
using static TTAirship.AirshipAsset;

namespace TTAirship;

public sealed partial class Mod
{
    sealed record SignalApproach(FlareItem Flare,AirshipAsset Hull,Vector3 Start,Vector3 Landing,Quaternion Facing,
        SavedShip State,bool Initialize);
    static SignalApproach? pendingSignal,signalDescent;
    static AirshipAsset? standbyHull;
    static string standbySlot="";
    static int signalStartFrame;
    static float signalElapsed,nextSignalIssue;
    const int MaxSignalIssueFailures=4;
    static int signalIssueFailures;

    void InstallSignalFlare(HarmonyLib.Harmony harmony)
    {
        PatchOn(harmony,typeof(Panel_Loading),"OnDisable",nameof(WarmSignalAtLoad),null);
        PatchOn(harmony,typeof(GearItemData),"get_DisplayName",nameof(SignalName),null);
        PatchOn(harmony,typeof(GearItemData),"get_Description",nameof(SignalDescription),null);
        PatchOn(harmony,typeof(GearItem),"get_DisplayName",nameof(SignalGearName),null);
        PatchOn(harmony,typeof(GearItem),"get_Description",nameof(SignalGearDescription),null);
        PatchOn(harmony,typeof(ItemDescriptionPage),"UpdateGearItemDescription",null,nameof(ShowSignalDescription));
        PatchOn(harmony,typeof(ItemDescriptionPage),"UpdateDecorationItemDescription",nameof(ForgetSignalDescription),null);
        PatchOn(harmony,typeof(Utils),"GetInventoryIconTextureFromPrefabName",nameof(SignalIconPrefabName),null);
        PatchOn(harmony,typeof(Panel_ActionsRadial),"GetGearItemsForRadial",nameof(IncludeSignalInLightWheel),null);
        var wakeGift=new HarmonyMethod(typeof(Mod),nameof(InventoryOpenedForSignal));
        foreach(var method in AccessTools.GetDeclaredMethods(typeof(Panel_Inventory))
            .Where(m=>m.Name==nameof(Panel_Inventory.Enable) && m.GetParameters().FirstOrDefault()?.ParameterType==typeof(bool)))
            harmony.Patch(method,postfix:wakeGift);
        // The first-person path schedules animation callbacks. Its effects and completion
        // can run in different frames from the original interaction.
        PatchOn(harmony,typeof(FlareItem),"IgniteDelayed",nameof(BeforeSignalIgnite),null);
        PatchOn(harmony,typeof(FlareItem),"OnIgniteComplete",null,nameof(AfterSignalAnimation));
        PatchOn(harmony,typeof(FlareItem),"CancelIgnite",null,nameof(CancelSignal));
        harmony.Patch(R4GearCompat.ResolveHarmonyTarget(typeof(FlareItem),nameof(FlareItem.Ignite),new[]{typeof(string)}),
            prefix:new HarmonyMethod(typeof(Mod),nameof(BeforeSignalIgnite)),
            postfix:new HarmonyMethod(typeof(Mod),nameof(AfterSignalBurn)));
    }
    static void SignalIconPrefabName(ref string __0)
    {
        if(SignalFlare.HasSignalName(__0))__0="GEAR_FlareA";
    }
    static void IncludeSignalInLightWheel(Panel_ActionsRadial __instance,ref Il2CppStringArray __0)
    {
        if(__0==null || __0.Pointer!=__instance.m_LightSourceRadialOrder?.Pointer)return;
        var inventory=GameManager.GetInventoryComponent();
        if(inventory?.m_Items==null)return;
        foreach(var row in inventory.m_Items){
            if(row==null || !SignalFlare.IsSignal(row.m_GearItem))continue;
            var order=SignalFlare.LightWheelOrder(__0.ToArray(),__instance.m_MaximumRadialOnScreenLimit,row.m_GearItemName);
            if(order!=null)__0=new Il2CppStringArray(order);
            break;
        }
    }
    static ItemDescriptionPage? signalDescriptionPage;
    static void ForgetSignalDescription(ItemDescriptionPage __instance)
    {
        if(signalDescriptionPage==__instance)signalDescriptionPage=null;
    }
    static void ShowSignalDescription(ItemDescriptionPage __instance,GearItem __0)
    {
        if(!SignalFlare.IsSignal(__0)){
            ForgetSignalDescription(__instance);
            return;
        }
        signalDescriptionPage=__instance;
        __instance.m_ItemNameLabel.text=SignalFlare.DisplayName;
        __instance.m_ItemDescLabel.text=SignalFlare.Description;
    }
    internal static void RefreshSignalLanguage()
    {
        if(signalDescriptionPage!=null){
            signalDescriptionPage.m_ItemNameLabel.text=SignalFlare.DisplayName;
            signalDescriptionPage.m_ItemDescLabel.text=SignalFlare.Description;
        }
        nextAirwayHint=0;
        approachHint="";
    }
    static bool SignalGearName(GearItem __instance,ref string __result)
    {
        if(!SignalFlare.IsSignal(__instance))return true;
        __result=SignalFlare.DisplayName;return false;
    }
    static bool SignalGearDescription(GearItem __instance,ref string __result)
    {
        if(!SignalFlare.IsSignal(__instance))return true;
        __result=SignalFlare.Description;return false;
    }
    static bool SignalName(GearItemData __instance,ref string __result)=>SignalFlare.Text(__instance,SignalFlare.DisplayName,ref __result);
    static bool SignalDescription(GearItemData __instance,ref string __result)=>SignalFlare.Text(__instance,SignalFlare.Description,ref __result);
    static void TryRegisterSignal()
    {
        try{R14Catalog.RegisterSignal();}
        catch(Exception ex){MelonLogger.Warning($"暂未登记飞艇信号棒：{ex.Message}");}
    }
    // Fit the inactive hull during loading. Its contents join the world when deployed.
    static void WarmSignalAtLoad()
    {
        if(!ready || faulted || GameManager.IsMainMenuActive() || GameManager.IsStoryMode() ||
           GameManager.GetPlayerManagerComponent()==null || SaveGameSystem.IsRestoreInProgress())return;
        string slot=SaveGameSystem.GetCurrentSaveName(),region=GameManager.m_ActiveScene;
        if(string.IsNullOrEmpty(slot) || string.IsNullOrEmpty(region))return;
        try{
            var state=loaded && voyageSlot==slot?voyage:R4VoyageStore.Load(slot,region,loadingExistingSlot);
            WarmSignalHull(state,slot,region);
        }catch(Exception ex){MelonLogger.Warning($"飞艇预载延至进入地区：{ex.Message}");}
    }
    static void WarmSignalHull(R4VoyageState state,string slot,string region)
    {
        if(state.Passage==null && state.SavedHullIn(region) is {} parked){
            if(ship==null)R14Furnishing.PrepareCabin(StandbyHull(slot,parked.InteriorVersion==14),parked);
            else ReleaseStandbyHull();
            return;
        }
        if(state.Passage!=null || (state.SignalUsed && state.Vessel==null)){
            ReleaseStandbyHull();return;
        }
        var hull=StandbyHull(slot,state.Vessel==null || state.Vessel.InteriorVersion==14);
        hull.Sound.Prepare(hull);
        _=hull.TailWind;
        _=hull.ChimneySteam;
        R4CabinShape.Prepare(hull.Data);
        R14Furnishing.PrepareCabin(hull,state.Vessel);
    }
    static AirshipAsset StandbyHull(string slot,bool furnished)
    {
        if(standbyHull?.Root!=null && standbySlot==slot && standbyHull.Furnished==furnished)return standbyHull;
        ReleaseStandbyHull();
        standbyHull=new AirshipAsset(furnished);
        UnityEngine.Object.DontDestroyOnLoad(standbyHull.Root);
        standbySlot=slot;
        BuildLandingProbes(standbyHull);
        return standbyHull;
    }
    static void ReleaseStandbyHull()
    {
        standbyHull?.Dispose();standbyHull=null;standbySlot="";
    }
    static AirshipAsset UseStandbyHull(AirshipAsset hull)
    {
        if(standbyHull==hull){
            SceneManager.MoveGameObjectToScene(hull.Root,SceneManager.GetActiveScene());
            standbyHull=null;standbySlot="";
        }
        return hull;
    }
    static void IssueSignal()
    {
        if(!voyage.NeedsSignal || signalIssueFailures>=MaxSignalIssueFailures || Time.unscaledTime<nextSignalIssue)return;
        nextSignalIssue=Time.unscaledTime+3;
        Inventory? inventory=null;
        GearItem? gear=null;
        try{
            inventory=GameManager.GetInventoryComponent();
            if(inventory?.m_Items==null || !inventory.m_StartHasBeenCalled || GameManager.GetPlayerManagerComponent().PlayerIsDead())return;
            foreach(var row in inventory.m_Items){
                var saved=row?.m_GearItem;
                if(!SignalFlare.IsSignal(saved))continue;
                voyage.SignalIssued=true;
                return;
            }
            R14Catalog.RegisterSignal();
            gear=GearItem.InstantiateGearItem(new AssetReference(SignalFlare.Address));
            if(!SignalFlare.IsSignal(gear))throw new InvalidDataException("无法实例化专用信号棒。");
            gear!.name=SignalFlare.Name;
            gear.SkipSpawnChanceRollInitialDecayAndAutoEvolve();
            gear.m_CurrentHP=gear.GearItemData.MaxHP;
            inventory.AddGear(gear,true);
            voyage.SignalIssued=gear.m_InPlayerInventory;
            if(!voyage.SignalIssued)throw new IOException("背包尚未接受飞艇信号棒。");
        }catch(Exception ex){
            if(gear!=null){
                try{
                    if(gear.m_InPlayerInventory){voyage.SignalIssued=true;return;}
                    // AddGear callbacks can fail after insertion but before setting the gear flag.
                    if(inventory?.m_Items!=null)
                        foreach(var row in inventory.m_Items)
                            if(row?.m_GearItem==gear){voyage.SignalIssued=true;return;}
                    GearManager.DestroyGearObject(gear);
                }catch(Exception cleanup){MelonLogger.Warning($"清理未交付的飞艇信号棒失败：{cleanup.Message}");}
            }
            signalIssueFailures++;
            if(signalIssueFailures==1)MelonLogger.Warning($"飞艇信号棒稍后重新发放：{ex.Message}");
            if(signalIssueFailures>=MaxSignalIssueFailures)
                MelonLogger.Warning($"已暂停发放飞艇信号棒，重新打开背包或进入地区时再试：{ex.Message}");
            else nextSignalIssue=Time.unscaledTime+3*signalIssueFailures;
        }
    }
    static void InventoryOpenedForSignal(bool __0)
    {
        if(__0 && signalIssueFailures>=MaxSignalIssueFailures){signalIssueFailures=0;nextSignalIssue=0;}
    }

    static bool BeforeSignalIgnite(FlareItem __instance)
    {
        if(!__instance.IsFresh() || pendingSignal?.Flare==__instance || signalDescent?.Flare==__instance)return true;
        var held=GameManager.GetPlayerManagerComponent()?.m_ItemInHands;
        if(held==null || held.m_FlareItem!=__instance || !SignalFlare.IsSignal(held))return true;
        return PrepareSignal(__instance);
    }
    static bool PrepareSignal(FlareItem flare)
    {
        if(!loaded || !ready || faulted)return false;
        try{
            if(signalDescent!=null){Notice(L10n.Pick("飞艇正在降落，请等待落稳。","Your airship is landing. Wait for it to touch down."));return false;}
            if(!WorldReady() || voyage.Passage!=null || scene!=GameManager.m_ActiveScene)return false;
            if(R4TraderMoving.BlocksSignalSummon(out var busyTrader)){Notice(busyTrader);return false;}
            if(aboard || GameManager.GetWeatherComponent().IsIndoorScene() ||
                siInterior?.Invoke(null,null) is string interior && interior.Length>0){
                Notice(L10n.Pick("请到室外空旷平坦的地面点燃信号棒。","Light the signal flare outdoors on open, level ground."));return false;
            }
            var previous=ship;
            // An existing save keeps its own furnished hull, including its boiler and cargo.
            var state=previous!=null?Snapshot():voyage.Vessel??new SavedShip{Model="R4-steam",Plant=new(),InteriorVersion=14,
                InteriorPending=R14Interior.NewShipItems(AirshipOptions.StarterTools())};
            if(previous!=null && !ReadyToTravelWithCargo(state,out var waiting)){Notice(waiting);return false;}
            if(previous==null && string.IsNullOrEmpty(voyage.Region) && state.Cargo.Any(NeedsNativeRegion)){
                Notice(L10n.Pick("飞艇上有旧存档遗留的待交接物资，请先回到飞艇停靠地区登艇一次；信号棒已保留。",
                    "Your airship has older cargo waiting in its parked region — board it there once first. Your signal flare was kept."));return false;
            }
            var hull=previous??StandbyHull(voyageSlot,state.InteriorVersion==14);
            probingSignalLanding=true;
            ship=hull;
            float priorLadder=hull.GetRigValue("boarding.ladder");
            float priorTilt=hull.GetRigValue("thrust.tilt");
            float priorRudder=hull.GetRigValue("tail.rudder");
            float priorElevator=hull.GetRigValue("tail.elevator");
            var priorDoor=hull.CaptureDoorState();
            var priorPos=hull.Root.transform.position;
            var priorRot=hull.Root.transform.rotation;
            try{
                BuildLandingProbes();
                hull.SetRig("boarding.ladder",0);
                hull.SetRig("thrust.tilt",0);
                hull.SetRig("tail.rudder",0);
                hull.SetRig("tail.elevator",0);
                hull.UpdateRig();
                hull.OpenDoor(true,instant:true);
                var feet=Feet();
                if(!SurfaceBelow(feet+Vector3.up,3f,out var ground,forClimber:true)){Notice(L10n.Pick("请站在空旷平地上点燃信号棒。","Stand on open, level ground to light the flare."));return false;}
                float baseYaw=fps!.transform.eulerAngles.y;
                var door=(V(hull.Data.DoorBounds[0])+V(hull.Data.DoorBounds[1]))*.5f;
                float minProbeY=landingProbes.Min(v=>v.y);
                var sky=ground.point+Vector3.up*1000;
                bool anyHullFit=false,foundSpot=false,idealFound=false;
                Vector3 landing=default;
                Quaternion q=Quaternion.identity;
                int bestScore=-1;
                var baseRot=Quaternion.Euler(0,baseYaw,0);
                foreach(var shift in new[]{Vector2.zero,new Vector2(4f,0f),new Vector2(-4f,0f),new Vector2(0f,4f),new Vector2(0f,-4f)}){
                    var lateral=baseRot*new Vector3(shift.x,0f,shift.y);
                    foreach(float yawOffset in new[]{0f,25f,-25f,55f,-55f,90f,-90f,180f}){
                        hull.SetRig("boarding.ladder",0);
                        hull.UpdateRig();
                        hull.OpenDoor(true,instant:true);
                        var candRot=Quaternion.Euler(0,baseYaw+yawOffset,0);
                        var cand=ground.point+lateral+candRot*(Vector3.right*5-door);
                        cand.y=ground.point.y-minProbeY+3.6f;
                        if(!ClearPose(cand,candRot,Vector3.zero) || !SettleSpawn(ref cand,candRot,5.2f))continue;
                        if(!state.DoorOpen){
                            hull.Root.transform.SetPositionAndRotation(cand,candRot);
                            hull.OpenDoor(false,instant:true);
                            Physics.SyncTransforms();
                            if(!ClearPose(cand,candRot,Vector3.zero))continue;
                            hull.OpenDoor(true,instant:false);
                            hull.AdvanceDoor(1f,ClearBox,out bool doorBlocked);
                            if(doorBlocked)continue;
                            hull.OpenDoor(false,instant:true);
                            Physics.SyncTransforms();
                        }
                        if(!ClearPose(cand+Vector3.up*2.5f,candRot,Vector3.up*2.5f))continue;
                        anyHullFit=true;
                        var stepFoot=cand+candRot*new Vector3(-5.91f,.30f,14.245f);
                        bool groundReach=SurfaceBelow(stepFoot,3.95f,out var stepHit,forClimber:true)
                            ? !IsHazardousLandingSpot(stepHit.point)
                            : cand.y-ground.point.y<=3.35f && !IsHazardousLandingSpot(ground.point);
                        if(!groundReach)continue;
                        bool sillLevel=SurfaceBelow(cand+candRot*new Vector3(-5.20f,.45f,14.245f),.85f,out _,forClimber:true);
                        hull.OpenDoor(true,instant:true);
                        hull.Root.transform.SetPositionAndRotation(cand,candRot);
                        Physics.SyncTransforms();
                        bool platformClear=hull.AdvanceLadder(0,PlatformOut,ClearBox)>=PlatformOut-.001f;
                        hull.SetRig("boarding.ladder",0);
                        hull.UpdateRig();
                        if(!platformClear && !(sillLevel && !state.LadderDown))continue;
                        bool skyClear=ClearPose(cand+Vector3.up*28f,candRot,Vector3.up*28f);
                        if(platformClear && skyClear){
                            landing=cand;
                            q=candRot;
                            foundSpot=idealFound=true;
                            break;
                        }
                        int score=(skyClear?2:0)+(platformClear?1:0);
                        if(score>bestScore){
                            bestScore=score;
                            landing=cand;
                            q=candRot;
                            foundSpot=true;
                        }
                    }
                    if(idealFound)break;
                }
                if(!foundSpot){
                    Notice(anyHullFit
                        ? L10n.Pick("这里地形落差太大或门口受阻，梯子无法展开，信号棒已保留。","The terrain drop or obstacle near the doorway blocks the boarding ladder. You still have your flare.")
                        : L10n.Pick("这里放不下飞艇。请换一块空旷平地，信号棒已保留。","There is no room for the airship here. Try another open, level spot. You still have your flare."));
                    return false;
                }
                if(previous==null && hull.PreparedFurniture.Count==0)R14Furnishing.PrepareCabin(hull,state);
                pendingSignal=new(flare,hull,sky,landing,q,state,previous==null);
                return true;
            }finally{
                probingSignalLanding=false;
                ship=previous;
                if(previous!=null){
                    hull.Root.transform.SetPositionAndRotation(priorPos,priorRot);
                    hull.SetRig("boarding.ladder",priorLadder);
                    hull.SetRig("thrust.tilt",priorTilt);
                    hull.SetRig("tail.rudder",priorRudder);
                    hull.SetRig("tail.elevator",priorElevator);
                    hull.UpdateRig();
                    hull.RestoreDoorState(priorDoor);
                    Physics.SyncTransforms();
                }else{
                    hull.SetRig("boarding.ladder",0);
                    hull.SetRig("thrust.tilt",0);
                    hull.SetRig("tail.rudder",0);
                    hull.SetRig("tail.elevator",0);
                    hull.UpdateRig();
                    hull.OpenDoor(state.DoorOpen,instant:true);
                    Physics.SyncTransforms();
                }
            }
        }catch(Exception ex){
            MelonLogger.Error(ex);Notice(L10n.Pick("未能准备飞艇降落，信号棒已保留。","The airship could not land. You still have your flare."));return false;
        }
    }

    static void CancelSignal(FlareItem __instance)
    {
        if(pendingSignal?.Flare==__instance && !__instance.IsBurning())ClearPendingSignal();
    }
    static void ClearPendingSignal()
    {
        pendingSignal=null;
    }
    static void AfterSignalBurn(FlareItem __instance)
    {
        if(pendingSignal?.Flare==__instance && __instance.IsBurning())StartSignalDescent();
    }
    static void AfterSignalAnimation(FlareItem __instance)
    {
        if(pendingSignal?.Flare==__instance)StartSignalDescent();
    }
    static void StartSignalDescent()
    {
        var plan=pendingSignal!;
        pendingSignal=null;
        heldSignal=null;
        var pm=GameManager.GetPlayerManagerComponent();
        var hand=pm!=null?pm.m_ItemInHands:null;
        lastSignalHand=hand!=null && hand.m_FlareItem==plan.Flare?hand:null;
        string previousShipRegion=voyage.Region;
        var state=plan.Initialize?plan.State:Snapshot();
        if(plan.Initialize)PreserveRemoteCargo(state,previousShipRegion);
        else if(!CommitCargoForTravel(state,out var why)){
            SignalFlare.MakeFresh(plan.Flare);lastSignalHand=null;Notice(why);return;
        }
        plan.Hull.UpdateWildlifeNavBlockers(false,false);
        ResetHazardShieldState();
        UseStandbyHull(plan.Hull);
        state.Position=A(plan.Landing);state.Yaw=plan.Facing.eulerAngles.y;state.Pitch=0;
        state.Aboard=state.ResumeBlockedSeat=false;state.ClimbedLadder=null;state.LadderPosition=0;
        state.Plant??=new();
        if(plan.Initialize && state.SavedAtHours.HasValue)
            state.SignalLandingHours??=WorldHours();
        else
            state.Plant.StopForSignalLanding();
        ship=plan.Hull;voyage.Park(scene,state);state.SuppressedAirways=null;
        var landingCenter=new System.Numerics.Vector3(plan.Landing.x,plan.Landing.y,plan.Landing.z);
        foreach(var gate in R4AirRoutes.AllFrom(scene))
            if(R4AirRoutes.Contains(gate,landingCenter))voyage.SuppressAirway(gate.Id);
        voyage.SignalIssued=voyage.SignalUsed=true;signalDescent=plan;signalElapsed=0;
        controls.Stop();cockpit.Release();ship.Fixtures.ReleaseWindowGlow();chimneySteam?.Clear();audio?.SetPaused(true);
        ladderDown=state.LadderDown;ladderPosition=0;actualAirspeed=actualVertical=actualTurn=0;
        ship.SetRig("boarding.ladder",0);ship.SetRig("thrust.tilt",0);ship.SetRig("tail.rudder",0);ship.SetRig("tail.elevator",0);ship.UpdateRig();
        ship.Root.transform.SetPositionAndRotation(plan.Start,plan.Facing);ship.Root.SetActive(true);
        if(plan.Initialize){
            maxRadius=ship.MaxRadius;
            R4CabinShape.Prepare(ship.Data);
            StartInterior(state.InteriorPending??Array.Empty<int>());
            LoadCargo(state,previousShipRegion);
            ship.Sound.Prepare(ship);
        }else{
            fireboxPosition=state.Plant.FireboxAngle;fillPosition=state.Plant.FillLid;
            ship.Fixtures.UpdateAtmosphere(null,1f,0f,outsideFlightObstacle);
            ship.Sound.Start(ship,state.Plant);
        }
        ship.Sound.SignalWind(0,0,start:true);
        CarryDeckItems();Physics.SyncTransforms();
        signalStartFrame=Time.frameCount;
        CompleteCargoHandoff();
        Notice(L10n.Pick("信号已点燃，飞艇正在降落。","Signal flare lit. Your airship is descending.")+ConsumeCargoDepartureNote());
    }

    static bool TickSignal()
    {
        IssueSignal();
        ObserveHeldSignal();
        if(signalDescent is not {} descent)return false;
        bool paused=R4WorldSimulation.ShouldPauseSignalDescent(SampleWorldSimulation());
        descent.Hull.Sound.SetPaused(paused);
        if(paused || Time.frameCount==signalStartFrame)return true;
        // A stalled frame must not jump through seconds of visible descent.
        float dt=Time.unscaledDeltaTime;
        signalElapsed+=Math.Min(dt,.5f);
        var hull=descent.Hull.Root.transform;
        var previous=hull.position;
        hull.position=Vector3.Lerp(descent.Landing,descent.Start,SignalFlare.HeightFraction(signalElapsed));
        float speed=dt>0?(hull.position-previous).magnitude/dt:0f;
        descent.Hull.Sound.SignalWind(signalElapsed,speed);
        CarryDeckItems();Physics.SyncTransforms();
        if(signalElapsed<SignalFlare.DescentSeconds)return true;
        // The slot stores the landing point throughout the animation, including if the player leaves the map.
        if(descent.Initialize)StartSystems(descent.State);
        else{
            ResetInstruments();ResetFlightImpact();nextLadderGroundProbe=retryBoardingAfter=0;boardingBlocked=false;
            ApplyRig(0);Physics.SyncTransforms();descent.Hull.Sound.Start(descent.Hull,plant);
        }
        R4AboardFireAndParticles.SyncAuroraPositionsNow();
        signalDescent=null;
        Notice(L10n.Pick("飞艇已落稳，可以登艇。","Your airship has landed. You can board now."));return true;
    }
    static GearItem? lastSignalHand;
    static FlareItem? heldSignal;
    static void ObserveHeldSignal()
    {
        var held=GameManager.GetPlayerManagerComponent().m_ItemInHands;
        // Also catch a native burn just before a throw or a switch of hands.
        if(pendingSignal is {} pending && pending.Flare!=null && pending.Flare.IsBurning()){
            StartSignalDescent();return;
        }
        if(heldSignal!=null && heldSignal.IsBurning()){
            if(PrepareSignal(heldSignal)){StartSignalDescent();return;}
            SignalFlare.MakeFresh(heldSignal);
        }
        if(held!=lastSignalHand){
            lastSignalHand=held;
            var flare=held!=null?held.m_FlareItem:null;
            // A lit flare can be picked up, equipped again or restored from a save.
            // Only an ignition that began with a fresh stick in hand is a new signal.
            heldSignal=flare!=null && flare.IsFresh() && SignalFlare.IsSignal(held)?flare:null;
            if(pendingSignal!=null && pendingSignal.Flare!=heldSignal)ClearPendingSignal();
        }
    }
    static void ResetSignalScene()
    {
        ClearPendingSignal();heldSignal=null;lastSignalHand=null;signalDescent=null;nextSignalIssue=0;signalIssueFailures=0;
    }
}
