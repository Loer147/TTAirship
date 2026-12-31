using Il2Cpp;
using Il2CppTLD.IntBackedUnit;
using Il2CppTLD.Gear;
using HarmonyLib;
using Il2CppInterop.Runtime;
using MelonLoader;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UObject=UnityEngine.Object;

namespace TTAirship;

internal sealed partial class BoilerStation : IDisposable
{
    const string StoveKey="Assets/Prefabs/Interactive/INTERACTIVE_PotBellyStove.prefab";
    const string FallbackStoveKey="Assets/Prefabs/Interactive/INTERACTIVE_StoveMetalA.prefab";
    const string WaterKey="GEAR_WaterSupplyPotable";
    const int MaxAutoStoveAttempts=4;
    const int MaxAutoWaterAttempts=4;
    static string AddSnow=>L10n.Pick("加入融化的雪","Add meltwater");
    static string FillWithSnow=>L10n.Pick("取雪加满","Fill tank from snow");
    static string PourCarried=>L10n.Pick("倒入随身水","Pour carried water");
    static string PourAllCarried=>L10n.Pick("随身水全倒","Pour all carried");
    static string SnowProgress=>L10n.Pick("收集积雪并加入储水箱","Collecting snow for the water tank");
    const float SnowMinutesPerLitre=2;
    const float RelightTemperature=250f;
    readonly Transform parent;
    readonly Vector3 flamePosition;
    readonly SteamPlant plant;
    readonly Func<bool> grounded;
    readonly Action<bool> pouring;
    readonly Action pourOnce;
    AsyncOperationHandle<GameObject>? stoveAsset;
    AsyncOperationHandle<GameObject>? waterAsset;
    GameObject? holder;
    WoodStove? stove;
    Fire? fire;
    int stoveAttempts,waterAttempts;
    float nextStoveRetryAt,nextWaterRetryAt;
    bool stoveExhausted,disposed;
    string? pendingFire;
    R4PendingFuel? pendingFuel;
    FireSaveDataProxy? dampedFire;
    float pendingHeat;
    enum MenuRequest { None, Fire, Snow }
    enum PickerMode { None, Snow, CarriedWater }
    Panel_Confirmation? repairPanel;
    Panel_Confirmation.ConfirmationRequest? repairRequest;
    bool servicingBrakes;
    int repairStock;
    string repairText="";
    int openingRepairFrame=-1;
    static BoilerStation? active;
    static bool pickerPatchWarned,firePanelPatchWarned;
    MenuRequest requestedMenu;
    PickerMode pickerMode;
    int requestFrame;
    float requestTime;
    Vector3 requestLocation;

    Panel_PickWater? picker;
    UILabel? confirmLabel,allLabel;
    string? defaultConfirmLabel,defaultAllLabel,defaultTitle,defaultDescription;
    float nextLabelRefresh;
    Vector3 lastGroundPosition;
    Quaternion lastGroundRotation;
    float recheckGroundAt;
    bool wasGrounded;
    Panel_GenericProgressBar? snowPanel;
    OnExitDelegate? snowCallback;
    float queuedLitres,queuedSnowTime,requestedLitres,creditedLitres;
    double startedMinutes;
    bool snowActive;
    bool fireMenu;
    int fireMenuFrame;

    internal BoilerStation(Transform parent,Vector3 localFirePosition,SteamPlant plant,Func<bool> grounded,Action<bool> pouring,Action? pourOnce=null)
    {
        this.parent=parent;flamePosition=localFirePosition;this.plant=plant;
        this.grounded=grounded;this.pouring=pouring;this.pourOnce=pourOnce??(()=>{});
        stoveAttempts=1;
        stoveAsset=Addressables.LoadAssetAsync<GameObject>(StoveKey);
        waterAttempts=1;
        waterAsset=Addressables.LoadAssetAsync<GameObject>(WaterKey);
        active=this;
    }

    internal static void PatchPanels(HarmonyLib.Harmony harmony)
    {
        PatchOil(harmony);
        harmony.Patch(AccessTools.Method(typeof(Panel_Confirmation),"ShowCurrentConfirmation"),
            postfix:new HarmonyMethod(typeof(BoilerStation),nameof(ShowRepairDetails)));
        harmony.Patch(AccessTools.Method(typeof(Panel_Confirmation),nameof(Panel_Confirmation.OnConfirm)),
            prefix:new HarmonyMethod(typeof(BoilerStation),nameof(AllowRepairConfirmation)));
        harmony.Patch(AccessTools.Method(typeof(Panel_FireStart),nameof(Panel_FireStart.OnStartFire)),
            prefix:new HarmonyMethod(typeof(BoilerStation),nameof(AllowIgnition)));
        harmony.Patch(AccessTools.Method(typeof(Fire),"GetWeatherAdjustedElapsedDuration"),
            postfix:new HarmonyMethod(typeof(BoilerStation),nameof(BoilerFuelElapsed)));
        var restoreLimit=new HarmonyMethod(typeof(BoilerStation),nameof(RestoreFuelLimit));
        var feedLimit=new HarmonyMethod(typeof(BoilerStation),nameof(AllowBoilerPanelFuel));
        foreach(string method in new[]{nameof(Panel_FeedFire.FilterItemFuelSource),nameof(Panel_FeedFire.OnFeedFire)})
            harmony.Patch(AccessTools.Method(typeof(Panel_FeedFire),method),prefix:feedLimit,finalizer:restoreLimit);
        harmony.Patch(AccessTools.Method(typeof(Fire),nameof(Fire.AddFuel)),
            prefix:new HarmonyMethod(typeof(BoilerStation),nameof(AllowBoilerFuel)),finalizer:restoreLimit);
        harmony.Patch(AccessTools.Method(typeof(Panel_PickWater),"Refresh"),
            postfix:new HarmonyMethod(typeof(BoilerStation),nameof(AfterPickerRefresh)));
        harmony.Patch(AccessTools.Method(typeof(Panel_PickWater),nameof(Panel_PickWater.Enable)),
            finalizer:new HarmonyMethod(typeof(BoilerStation),nameof(IsolatePickerEnableError)));
        harmony.Patch(AccessTools.Method(typeof(ButtonLegendContainer),"UpdateButton"),
            prefix:new HarmonyMethod(typeof(BoilerStation),nameof(BoilerLegend)));
    }

    sealed record FuelLimit(FireManager Manager,float Hours);

    static FuelLimit? LiftFuelLimit()
    {
        var manager=GameManager.GetFireManagerComponent();
        if(manager==null)return null;
        var original=new FuelLimit(manager,manager.m_MaxDurationHoursOfFire);
        manager.m_MaxDurationHoursOfFire=float.MaxValue/4096f;
        return original;
    }

    static void AllowBoilerPanelFuel(Panel_FeedFire __instance,out FuelLimit? __state)
        =>__state=active?.stove!=null && __instance.m_FireplaceInteraction==active.stove ? LiftFuelLimit() : null;

    static void AllowBoilerFuel(Fire __instance,out FuelLimit? __state)
        =>__state=active?.fire!=null && __instance.Pointer==active.fire.Pointer ? LiftFuelLimit() : null;

    static void RestoreFuelLimit(FuelLimit? __state)
    {
        if(__state!=null){
            __state.Manager.m_MaxDurationHoursOfFire=__state.Hours;
            active?.IsolateDonorFire(refreshTemperature:true);
        }
    }

    // Fire.Update asks for this increment before checking whether the fire has
    // entered embers. Applying a refund in LateUpdate can arrive after burnout.
    static void BoilerFuelElapsed(Fire __instance,float __0,ref float __result)
    {
        if(active?.fire==null || __instance.Pointer!=active.fire.Pointer || __instance.GetFireState()!=FireState.FullBurn)return;
        float seconds=GameManager.GetTimeOfDayComponent().GetTODSeconds(__0);
        __result=(float)SteamPlant.FireClockSeconds(__instance.GetRemainingLifeTimeSeconds(),seconds,active.plant.DraftFuelMultiplier);
    }

    static bool AllowIgnition(Panel_FireStart __instance)
    {
        if(active?.stove==null || __instance.m_FireplaceInteraction!=active.stove || active.plant.BoilerLitres>0)return true;
        Notice(L10n.Pick("锅炉里还没有水，请打开给水阀，从水箱向锅炉注水。","The boiler is empty. Open the feedwater valve to fill it from the tank."));return false;
    }

    static void AfterPickerRefresh(Panel_PickWater __instance)
    {
        if(active?.picker==__instance && active.confirmLabel!=null)active.LabelPicker();
    }

    static Exception? IsolatePickerEnableError(Panel_PickWater __instance,bool __0,Exception? __exception)
    {
        if(__exception==null || active?.picker!=__instance || __instance.IsEnabled()!=__0)return __exception;
        if(!pickerPatchWarned){
            pickerPatchWarned=true;
            MelonLogger.Warning($"TTAirship: isolated third-party exception in Panel_PickWater.Enable({__0}): {__exception}");
        }
        return null;
    }

    static void BoilerLegend(ButtonLegendContainer __instance,ref string localizationKey,int priority,ref bool localize)
    {
        var legend=active?.picker?.m_ButtonLegendContainer;
        if(legend!=null && __instance.Pointer==legend.Pointer && priority is 1 or 2){
            localizationKey=active!.pickerMode==PickerMode.CarriedWater
                ? (priority==1?PourCarried:PourAllCarried)
                : (priority==1?AddSnow:FillWithSnow);
            localize=false;
            return;
        }
        if(active?.repairRequest is not {} request || active.repairPanel is not {} panel ||
            panel.GetCurrentConfirmationRequest()?.Pointer!=request.Pointer ||
            panel.m_CurrentGroup?.m_ButtonLegendContainer?.Pointer!=__instance.Pointer)return;
        switch(localizationKey){
            case "GAMEPLAY_Repair":localizationKey=L10n.Pick("修理","Repair");break;
            case "GAMEPLAY_Cancel":localizationKey=L10n.Pick("取消","Cancel");break;
            case "GAMEPLAY_ButtonBack":localizationKey=L10n.Pick("返回","Back");break;
            default:return;
        }
        localize=false;
    }

    internal bool Burning => RemainingBurnMinutes>0;
    internal bool FuelBanked => dampedFire!=null;
    internal float Heat => !Burning ? 0 : pendingFire!=null ? pendingHeat : Mathf.Clamp(fire!.GetCurrentTempIncrease(),0,80);
    internal bool Busy => picker!=null || queuedLitres>0 || snowActive || fireMenu || repairRequest!=null;
    internal bool IsCollectingSnow => snowActive && snowPanel!=null && snowPanel.IsEnabled() && !snowPanel.IsFadingOutStatusBars();
    internal double RawFuelMinutes => pendingFuel?.RawMinutes ?? (dampedFire!=null
        ? Math.Max(0,dampedFire.m_MaxOnTODSecondsProxy-dampedFire.m_ElapsedOnTODSecondsProxy)/60d
        : fire!=null && fire.GetFireState()==FireState.FullBurn
        ? Math.Max(0,fire.GetRemainingLifeTimeSeconds())/60d : 0d);
    internal float RemainingBurnMinutes => plant.FireDamped || FuelBanked ? 0f : (float)(RawFuelMinutes/plant.DraftFuelMultiplier);
    internal string HoverWater
    {
        get {
            string text=SnowGrounded()
                ? L10n.Pick("锅炉水箱 · 收集积雪","Boiler supply tank · Collect snow")
                : L10n.Pick("锅炉水箱 · 未落稳，倒入随身储水","Boiler supply tank · Not landed — pour carried water");
            return plant.FillLid>0f ? text+L10n.Pick("　右键合盖"," · RMB to close") : text;
        }
    }
    internal string HoverFire
    {
        get {
            string closeHint=plant.FireboxAngle>0f ? L10n.Pick("　右键关门"," · RMB to close") : "";
            string temperature=$"{L10n.Pick("炉温","Firebox temperature")} {plant.Temperature:0} °C";
            if((FuelBanked || plant.FireDamped) && RawFuelMinutes>0){
                long stock=(long)Math.Ceiling(RawFuelMinutes);
                string status=plant.Temperature>=RelightTemperature?L10n.Pick("余火可复燃","embers can be rekindled"):L10n.Pick("需重新点火","needs relighting");
                return (AirshipOptions.English
                    ? $"Firebox · {status} · {temperature} · Banked fuel: {stock/60} h {stock%60:00} min at the base burn rate"
                    : $"炉膛 · {status}　{temperature}　存料 {stock/60}小时{stock%60:00}分（基础耗速）")+closeHint;
            }
            if(fire!=null && fire.IsEmbers())return L10n.Pick("炉膛 · 余烬　","Firebox · Embers · ")+temperature+closeHint;
            if(!Burning)return L10n.Pick("炉膛 · 未点火　","Firebox · Unlit · ")+temperature+closeHint;
            int minutes=Mathf.CeilToInt(RemainingBurnMinutes);
            return (AirshipOptions.English
                ? $"Firebox · {temperature} · Burn time left: {minutes/60} h {minutes%60:00} min"
                : $"炉膛　{temperature}　剩余燃烧 {minutes/60}小时{minutes%60:00}分")+closeHint;
        }
    }
    static void Notice(string message)=>HUDMessage.AddMessage(message);

    static T? GetOrLoadPanel<T>() where T : Panel_Base
        => InterfaceManager.GetPanel<T>() ?? InterfaceManager.LoadPanel(Il2CppType.Of<T>())?.TryCast<T>();

    void InstallStove()
    {
        if(disposed || (stove!=null && fire!=null) || stoveExhausted)return;
        if(stoveAsset is not {} sa || !sa.IsValid()){
            if(Time.unscaledTime<nextStoveRetryAt)return;
            if(stoveAttempts>=MaxAutoStoveAttempts){stoveExhausted=true;return;}
            string key=stoveAttempts<2 ? StoveKey : FallbackStoveKey;
            stoveAttempts++;
            try{stoveAsset=Addressables.LoadAssetAsync<GameObject>(key);}
            catch(Exception ex){
                stoveAsset=null;
                nextStoveRetryAt=Time.unscaledTime+(stoveAttempts<=1?.5f:2f);
                MelonLogger.Warning($"TTAirship: stove preload attempt {stoveAttempts} ({key}) failed: {ex.Message}");
                if(stoveAttempts>=MaxAutoStoveAttempts)stoveExhausted=true;
            }
            return;
        }
        if(!sa.IsDone)return;
        if(sa.Status!=AsyncOperationStatus.Succeeded || sa.Result==null) {
            MelonLogger.Warning($"TTAirship: stove donor attempt {stoveAttempts} unavailable; will retry if allowed.");
            try{Addressables.Release(sa);}catch{}
            stoveAsset=null;
            if(stoveAttempts>=MaxAutoStoveAttempts)stoveExhausted=true;
            else nextStoveRetryAt=Time.unscaledTime+(stoveAttempts<=1?.5f:2f);
            return;
        }
        try{InstallStoveDonor(sa.Result);}
        catch(Exception ex){
            RemoveStoveDonor();
            try{Addressables.Release(sa);}catch{}
            stoveAsset=null;
            MelonLogger.Warning($"TTAirship: could not set up boiler firebox (attempt {stoveAttempts}): {ex}");
            if(stoveAttempts>=MaxAutoStoveAttempts)stoveExhausted=true;
            else nextStoveRetryAt=Time.unscaledTime+(stoveAttempts<=1?.5f:2f);
        }
    }

    void InstallStoveDonor(GameObject stovePrefab)
    {
        // Configure the entire donor before Awake. Its native Fire, HeatSource,
        // lights, particles, audio and camera markers all refer to their own clone.
        holder=new GameObject("飞艇锅炉 · 原版炉膛");
        holder.SetActive(false);
        holder.transform.SetParent(parent,false);
        var donor=UObject.Instantiate(stovePrefab,holder.transform,false);
        stove=donor.GetComponent<WoodStove>();
        fire=donor.GetComponentInChildren<Fire>(true);
        if(stove==null||fire==null)throw new InvalidDataException("原版炉灶缺少 WoodStove 或 Fire。");
        // Donor fuel camera faces -Z; the R4 front and its operator face one another on +Z.
        holder.transform.localRotation=Quaternion.Euler(0,180,0);
        var flame=fire.transform.Find("FX_Stage4_Full")??fire.transform;
        holder.transform.localPosition=flamePosition-holder.transform.localRotation*holder.transform.InverseTransformPoint(flame.position);
        foreach(var lod in donor.GetComponentsInChildren<LODGroup>(true))lod.enabled=false;
        foreach(var light in fire.GetComponentsInChildren<Light>(true))
            light.cullingMask &= ~(1 << R4CabinWindows.LightingLayer);
        foreach(var lt in donor.GetComponentsInChildren<LightTracking>(true))
            if(lt!=null)lt.m_StaticPosition=false;
        foreach(var mesh in donor.GetComponentsInChildren<MeshRenderer>(true))mesh.enabled=false;
        foreach(var col in donor.GetComponentsInChildren<Collider>(true))col.enabled=false;
        foreach(var rb in donor.GetComponentsInChildren<Rigidbody>(true)){rb.isKinematic=true;rb.detectCollisions=false;}
        foreach(string name in new[]{"PlacePoints","GearPlacePoint","GearExclusionCollider","PotBellyStove_LOD0"})
            donor.transform.Find(name)?.gameObject.SetActive(false);
        foreach(var gp in donor.GetComponentsInChildren<GearPlacePoint>(true))
            if(gp!=null)gp.gameObject.SetActive(false);
        stove.m_StoveOpenSound="";stove.m_StoveCloseSound="";
        fire.m_StartLit=false;fire.m_ChimneyExpected=false;fire.m_UseClosestChimney=false;
        fire.m_BreakdownEnabled=false;fire.m_SkipSerialization=true;
        // The vanilla stove leaves sparks, the flame core and embers at the world
        // position where they were emitted. Configure every stage before its first emission.
        foreach(var component in fire.gameObject.GetComponentsInChildren(Il2CppType.Of<ParticleSystem>(),true)){
            var main=component.Cast<ParticleSystem>().main;
            main.simulationSpace=ParticleSystemSimulationSpace.Local;
        }
        // The stove already shelters combustion. Four of its visual stages
        // independently sample the outdoor wind and push sparks or embers.
        foreach(var component in fire.gameObject.GetComponentsInChildren(Il2CppType.Of<ParticleWindForce>(),true)){
            var pwf=component.Cast<ParticleWindForce>();
            pwf.enabled=false;
            if(pwf.GetComponent<ParticleSystem>() is {} ps && ps!=null){
                var ext=ps.externalForces;
                ext.enabled=false;
            }
        }
        holder.SetActive(true);
        IsolateDonorFire();
    }

    // Keep the hidden donor stove out of vanilla FireManager / HeatSourceManager
    // lists so it cannot leak heat outdoors, bypass darkness checks, or auto-cook
    // floor items, while Fire.Update / HeatSource.Update / Panel_FeedFire stay live.
    void IsolateDonorFire(bool refreshTemperature=false)
    {
        if(fire==null)return;
        bool detached=false;
        if(FireManager.m_Fires!=null && FireManager.m_Fires.Contains(fire)){
            FireManager.RemoveFire(fire);
            detached=true;
        }
        if(fire.m_HeatSource is {} hs && hs!=null){
            if(!hs.m_MaskTempIncrease){
                hs.m_MaskTempIncrease=true;
                detached=true;
            }
            var hsm=GameManager.GetHeatSourceManagerComponent();
            if(hsm!=null && hsm.m_HeatSources!=null && hsm.m_HeatSources.Contains(hs)){
                hsm.RemoveHeatSource(hs);
                detached=true;
            }
        }
        if(refreshTemperature && detached && GameManager.GetWeatherComponent() is {} weather && weather!=null && weather.m_HasCalculatedTemperature)
            weather.CalculateCurrentTemperature();
    }

    internal void InteractFire()
    {
        if((stove==null || fire==null) && stoveExhausted && !disposed){
            stoveExhausted=false;
            stoveAttempts=Math.Min(stoveAttempts,MaxAutoStoveAttempts-2);
            nextStoveRetryAt=0f;
            InstallStove();
        }
        Request(MenuRequest.Fire);
    }

    internal void CollectSnow()=>Request(MenuRequest.Snow);
    internal void CancelFireRequest(){if(requestedMenu==MenuRequest.Fire)requestedMenu=MenuRequest.None;}
    internal void CancelSnowRequest(){if(requestedMenu==MenuRequest.Snow)requestedMenu=MenuRequest.None;}

    void Request(MenuRequest request)
    {
        if(Busy || disposed)return;
        requestedMenu=request;
        requestFrame=Time.frameCount;
        requestTime=Time.unscaledTime;
        requestLocation=parent.InverseTransformPoint(GameManager.GetPlayerTransform().position);
    }

    void OpenRequestedMenu()
    {
        // Leave the opening click with the lid instead of also submitting a newly shown panel.
        if(requestedMenu==MenuRequest.None || Busy || Time.frameCount==requestFrame)return;
        var player=GameManager.GetPlayerTransform();
        if(player==null || (parent.InverseTransformPoint(player.position)-requestLocation).sqrMagnitude>2.25f ||
           Input.GetKeyDown(KeyCode.Escape)){requestedMenu=MenuRequest.None;return;}
        if(GameManager.m_IsPaused || !InputManager.GetApplicationHasFocus() || InterfaceManager.IsOverlayActiveImmediate())return;
        if(requestedMenu==MenuRequest.Fire)OpenFire();else OpenWater();
    }

    void OpenFire()
    {
        if(stoveExhausted && (stove==null || fire==null)){
            requestedMenu=MenuRequest.None;
            Notice(L10n.Pick("锅炉炉膛暂未就绪，请稍后再试（若持续无法打开，可能受到其他炉火模组影响）。",
                "The boiler firebox is not ready yet. Try again shortly (if this persists, another fire mod may be interfering)."));
            return;
        }
        // Loading continues even if this particular click times out. A stalled
        // native panel or delayed fire must not open unexpectedly minutes later.
        if(Time.unscaledTime-requestTime>=10f){
            requestedMenu=MenuRequest.None;
            Notice(L10n.Pick("炉膛暂未就绪，请稍后再试。","The firebox is not ready yet. Try again in a moment."));return;
        }
        if(fire==null || !fire.m_StartHasBeenCalled || pendingFire!=null)return;
        Panel_FeedFire? feedPanel=null;
        Panel_FireStart? startPanel=null;
        try {
            if(fire.CanFeedFire()) {
                feedPanel=GetOrLoadPanel<Panel_FeedFire>();
                if(feedPanel==null){requestedMenu=MenuRequest.None;Notice(L10n.Pick("无法打开炉膛面板。","The firebox panel could not be opened."));return;}
                requestedMenu=MenuRequest.None;fireMenuFrame=Time.frameCount;fireMenu=true;
                feedPanel.SetFireplaceInteraction(stove);
                feedPanel.ShowFeedFire(0,new Action(()=>fireMenu=false));
            } else {
                startPanel=GetOrLoadPanel<Panel_FireStart>();
                if(startPanel==null){requestedMenu=MenuRequest.None;Notice(L10n.Pick("无法打开炉膛面板。","The firebox panel could not be opened."));return;}
                if(FuelBanked && !PrepareBankedChoice())return;
                requestedMenu=MenuRequest.None;fireMenuFrame=Time.frameCount;fireMenu=true;
                startPanel.SetFireplaceInteraction(stove,false);
                if(FuelBanked)startPanel.m_SelectedFuelIndex=0;
                startPanel.ShowStartFire(0,new Action(()=>fireMenu=false));
            }
        } catch(Exception ex) {
            bool opened=(feedPanel!=null && (feedPanel.IsEnabled()||feedPanel.m_EnablePending)) ||
                        (startPanel!=null && (startPanel.IsEnabled()||startPanel.m_EnablePending));
            if(!firePanelPatchWarned){
                firePanelPatchWarned=true;
                MelonLogger.Warning($"TTAirship: isolated exception opening boiler firebox panel: {ex}");
            }
            if(opened){
                fireMenu=true;
            }else{
                requestedMenu=MenuRequest.None;fireMenu=false;
                try{if(feedPanel!=null && feedPanel.m_FireplaceInteraction==stove)feedPanel.m_FireplaceInteraction=null;}catch{}
                try{if(startPanel!=null && startPanel.m_FireplaceInteraction==stove)startPanel.m_FireplaceInteraction=null;}catch{}
                Notice(L10n.Pick("打开炉膛面板时受到其他模组干扰，已安全取消。","Opening the firebox panel was interrupted by another mod and cancelled safely."));
            }
        }
    }

    WaterSupply? ResolveTransferWaterSupply(WaterSupply? preferred=null)
    {
        if(preferred!=null)return preferred;
        if(waterAsset is {} wa && wa.IsValid()){
            if(wa.IsDone){
                if(wa.Status==AsyncOperationStatus.Succeeded && wa.Result!=null && wa.Result.GetComponent<WaterSupply>() is {} assetSupply){
                    return assetSupply;
                }else{
                    MelonLogger.Warning($"TTAirship: water supply preload attempt {waterAttempts} failed; falling back or retrying.");
                    try{Addressables.Release(wa);}catch{}
                    waterAsset=null;
                }
            }
        }
        if((waterAsset is not {} current || !current.IsValid()) && waterAttempts<MaxAutoWaterAttempts && Time.unscaledTime>=nextWaterRetryAt){
            waterAttempts++;
            nextWaterRetryAt=Time.unscaledTime+1f;
            try{waterAsset=Addressables.LoadAssetAsync<GameObject>(WaterKey);}
            catch(Exception ex){
                waterAsset=null;
                MelonLogger.Warning($"TTAirship: water supply retry {waterAttempts} failed: {ex.Message}");
            }
        }
        var inv=GameManager.GetInventoryComponent();
        return inv?.m_WaterSupplyPotable?.m_WaterSupply ?? inv?.m_WaterSupplyNotPotable?.m_WaterSupply;
    }

    void OpenWater()
    {
        var panel=GetOrLoadPanel<Panel_PickWater>();
        if(panel==null){
            requestedMenu=MenuRequest.None;
            Notice(L10n.Pick("无法打开取水面板。","The water transfer panel could not be opened."));
            return;
        }
        if(panel.IsEnabled()){
            if(Time.unscaledTime-requestTime>=10f)requestedMenu=MenuRequest.None;
            return;
        }
        float room=Mathf.Max(0,SteamPlant.TankCapacity-plant.TankLitres);
        bool groundedNow=SnowGrounded(true);
        if(groundedNow){
            // GenericTransfer asks for a quantity and calls us; native inventory and
            // WaterSource methods are never involved. The donor supplies its icon.
            var supply=ResolveTransferWaterSupply();
            if(supply==null){
                if(waterAsset is {} pendingWater && pendingWater.IsValid() && !pendingWater.IsDone && Time.unscaledTime-requestTime<10f)return;
                requestedMenu=MenuRequest.None;
                Notice(L10n.Pick("储水箱暂未就绪，请稍后再试。","The water tank is not ready yet. Try again in a moment."));
                return;
            }
            requestedMenu=MenuRequest.None;
            pickerMode=PickerMode.Snow;
            picker=panel;
            try {
                panel.SetWaterSupplyForGenericTransfer(supply,ItemLiquidVolume.FromLiters(room),
                    new Action<ItemLiquidVolume>(volume=>{
                        if(disposed || picker==null)return;
                        queuedLitres=Mathf.Clamp(volume.ToQuantity(1),0,Mathf.Max(0,SteamPlant.TankCapacity-plant.TankLitres));
                        queuedSnowTime=Time.unscaledTime;
                        ReleasePicker();
                    }));
                panel.Enable(true);
                CaptureAndLabelPicker(panel);
            } catch(Exception ex) {
                ReleasePicker();
                if(panel.IsEnabled())try{panel.Enable(false);}catch{}
                MelonLogger.Warning($"TTAirship: failed to open snow picker cleanly: {ex}");
                Notice(L10n.Pick("打开取水面板时受到其他模组影响，已安全取消。","Opening the water panel was interrupted by another mod and cancelled safely."));
            }
            return;
        }
        requestedMenu=MenuRequest.None;
        var roomVol=ItemLiquidVolume.FromLiters(room);
        if(room<=.0005f || roomVol<=ItemLiquidVolume.Zero){
            Notice(L10n.Pick("锅炉储水箱已满（当前未落稳，无法收集积雪）。","The boiler water tank is already full (not landed — cannot collect snow)."));return;
        }
        ReadCarriedWater(out var raw,out var rawVol,out var potable,out var potableVol);
        var carriedTotal=rawVol+potableVol;
        if(carriedTotal<=ItemLiquidVolume.Zero){
            Notice(L10n.Pick("飞艇未落稳无法取雪，且背包中没有可倒入的随身储水。","Cannot collect snow before landing, and you have no carried water in your pack to pour."));return;
        }
        var maxTransfer=ItemLiquidVolume.Min(carriedTotal,roomVol);
        if(maxTransfer<=ItemLiquidVolume.Zero){
            Notice(L10n.Pick("锅炉储水箱已满（当前未落稳，无法收集积雪）。","The boiler water tank is already full (not landed — cannot collect snow)."));return;
        }
        var iconSupply=ResolveTransferWaterSupply(rawVol>ItemLiquidVolume.Zero?raw:potable);
        if(iconSupply==null){
            Notice(L10n.Pick("储水箱暂未就绪，请稍后再试。","The water tank is not ready yet. Try again in a moment."));return;
        }
        pickerMode=PickerMode.CarriedWater;
        picker=panel;
        try {
            panel.SetWaterSupplyForGenericTransfer(iconSupply,maxTransfer,
                new Action<ItemLiquidVolume>(volume=>{
                    if(disposed || picker==null)return;
                    ReleasePicker();
                    PourCarriedWater(volume);
                }));
            if(maxTransfer<Panel_PickWater.s_DeltaLiters && panel.m_numLiters<=ItemLiquidVolume.Zero){
                panel.m_numLiters=maxTransfer;
                panel.Refresh();
            }
            panel.Enable(true);
            CaptureAndLabelPicker(panel);
        } catch(Exception ex) {
            ReleasePicker();
            if(panel.IsEnabled())try{panel.Enable(false);}catch{}
            MelonLogger.Warning($"TTAirship: failed to open carried-water picker cleanly: {ex}");
            Notice(L10n.Pick("打开取水面板时受到其他模组影响，已安全取消。","Opening the water panel was interrupted by another mod and cancelled safely."));
        }
    }

    void CaptureAndLabelPicker(Panel_PickWater panel)
    {
        confirmLabel=panel.m_Execute_Button?.GetComponentInChildren<UILabel>(true);
        allLabel=panel.m_ExecuteAll_Button?.GetComponentInChildren<UILabel>(true);
        defaultConfirmLabel=confirmLabel?.text;
        defaultAllLabel=allLabel?.text;
        defaultTitle=panel.m_Label_Title.text;
        defaultDescription=panel.m_Label_Description.text;
        LabelPicker();
    }

    static IEnumerable<WaterSupply> EnumerateCarriedSupplies()
    {
        var inv=GameManager.GetInventoryComponent();
        if(inv==null)yield break;
        var seen=new HashSet<IntPtr>();
        if(inv.m_Items!=null){
            foreach(var entry in inv.m_Items){
                if(entry==null)continue;
                var gi=entry.m_GearItem;
                if(gi==null || gi.IsWornOut())continue;
                var ws=gi.m_WaterSupply;
                if(ws==null || !seen.Add(ws.Pointer))continue;
                yield return ws;
            }
        }
        foreach(var gi in new[]{inv.m_WaterSupplyNotPotable,inv.m_WaterSupplyPotable}){
            if(gi==null || gi.IsWornOut())continue;
            var ws=gi.m_WaterSupply;
            if(ws!=null && seen.Add(ws.Pointer))yield return ws;
        }
    }

    static void ReadCarriedWater(out WaterSupply? raw,out ItemLiquidVolume rawVol,out WaterSupply? potable,out ItemLiquidVolume potableVol)
    {
        raw=null;potable=null;
        rawVol=ItemLiquidVolume.Zero;potableVol=ItemLiquidVolume.Zero;
        foreach(var ws in EnumerateCarriedSupplies()){
            var vol=ws.m_VolumeInLiters;
            if(vol<=ItemLiquidVolume.Zero)continue;
            if(ws.m_WaterQuality==LiquidQuality.NonPotable){
                raw??=ws;rawVol+=vol;
            }else if(ws.m_WaterQuality==LiquidQuality.Potable){
                potable??=ws;potableVol+=vol;
            }
        }
    }

    static ItemLiquidVolume DeductCarriedQuality(LiquidQuality quality,ItemLiquidVolume wanted)
    {
        var pm=GameManager.GetPlayerManagerComponent();
        if(pm==null || wanted<=ItemLiquidVolume.Zero)return ItemLiquidVolume.Zero;
        var list=new List<WaterSupply>();
        foreach(var ws in EnumerateCarriedSupplies())
            if(ws.m_WaterQuality==quality && ws.m_VolumeInLiters>ItemLiquidVolume.Zero)list.Add(ws);
        var used=ItemLiquidVolume.Zero;
        foreach(var ws in list){
            if(ws==null)continue;
            var remaining=wanted-used;
            if(remaining<=ItemLiquidVolume.Zero)break;
            var before=ws.m_VolumeInLiters;
            if(before<=ItemLiquidVolume.Zero)continue;
            var take=ItemLiquidVolume.Min(before,remaining);
            pm.RemoveWater(ws,take);
            var after=ws!=null?ItemLiquidVolume.Max(ItemLiquidVolume.Zero,ws.m_VolumeInLiters):ItemLiquidVolume.Zero;
            if(before>after)used+=before-after;
        }
        return used;
    }

    void PourCarriedWater(ItemLiquidVolume requested)
    {
        if(requested<=ItemLiquidVolume.Zero)return;
        float room=Mathf.Max(0,SteamPlant.TankCapacity-plant.TankLitres);
        var roomVol=ItemLiquidVolume.FromLiters(room);
        var target=ItemLiquidVolume.Min(requested,roomVol);
        if(target<=ItemLiquidVolume.Zero){
            Notice(L10n.Pick("锅炉储水箱已满（当前未落稳，无法收集积雪）。","The boiler water tank is already full (not landed — cannot collect snow)."));return;
        }
        var rawUsed=DeductCarriedQuality(LiquidQuality.NonPotable,target);
        var remaining=target-rawUsed;
        var potableUsed=remaining>ItemLiquidVolume.Zero?DeductCarriedQuality(LiquidQuality.Potable,remaining):ItemLiquidVolume.Zero;
        float added=Mathf.Min(room,(rawUsed+potableUsed).ToQuantity(1));
        if(added<=0f)return;
        plant.AddTankWater(added);
        pourOnce();
        Notice(FormatCarriedWaterNotice(rawUsed.ToQuantity(1),potableUsed.ToQuantity(1),added,plant.TankLitres,SteamPlant.TankCapacity));
    }

    internal static (long RawUnits,long PotableUnits) AllocateCarriedUnits(long requestedUnits,long roomUnits,long rawUnits,long potableUnits)
    {
        long target=Math.Min(Math.Max(0,requestedUnits),Math.Max(0,roomUnits));
        long useRaw=Math.Min(target,Math.Max(0,rawUnits));
        long usePotable=Math.Min(target-useRaw,Math.Max(0,potableUnits));
        return (useRaw,usePotable);
    }

    internal static string FormatCarriedWaterDescription(float selectedLitres,float rawLitres,float potableLitres,float tankLitres,float tankCapacity)
    {
        string tank=AirshipOptions.English?$"{tankLitres:0.##}/{tankCapacity:0.##} L":$"{tankLitres:0.##}/{tankCapacity:0.##} 升";
        if(rawLitres>.0005f && potableLitres>.0005f){
            if(selectedLitres>.0005f){
                float useRaw=Mathf.Min(selectedLitres,rawLitres);
                float usePotable=Mathf.Max(0f,selectedLitres-useRaw);
                return AirshipOptions.English
                    ? $"Not landed · Carried water: {useRaw:0.##} L raw + {usePotable:0.##} L potable · Tank {tank}"
                    : $"无法取雪 · 随身水优先扣生水 {useRaw:0.##} + 饮用水 {usePotable:0.##} 升 · 水箱 {tank}";
            }
            return AirshipOptions.English
                ? $"Not landed · Carried: {rawLitres:0.##} L raw / {potableLitres:0.##} L potable (raw first) · Tank {tank}"
                : $"无法取雪 · 随身水（生水 {rawLitres:0.##} / 饮用水 {potableLitres:0.##} 升，优先生水）· 水箱 {tank}";
        }
        if(rawLitres>.0005f)
            return AirshipOptions.English
                ? $"Cannot collect snow · Uses carried non-potable water ({rawLitres:0.##} L carried) · Tank {tank}"
                : $"当前无法取雪 · 消耗随身非饮用水（持有 {rawLitres:0.##} 升）· 水箱 {tank}";
        return AirshipOptions.English
            ? $"Cannot collect snow · Uses carried potable water ({potableLitres:0.##} L carried) · Tank {tank}"
            : $"当前无法取雪 · 消耗随身饮用水（持有 {potableLitres:0.##} 升）· 水箱 {tank}";
    }

    internal static string FormatCarriedWaterNotice(float rawLitres,float potableLitres,float addedLitres,float tankLitres,float tankCapacity)
    {
        string tank=AirshipOptions.English?$"{tankLitres:0.##} / {tankCapacity:0.##} L":$"{tankLitres:0.##} / {tankCapacity:0.##} 升";
        if(rawLitres>.0005f && potableLitres>.0005f)
            return AirshipOptions.English
                ? $"Poured {addedLitres:0.##} L carried water ({rawLitres:0.##} L non-potable + {potableLitres:0.##} L potable). Tank: {tank}."
                : $"已从背包倒入随身水 {addedLitres:0.##} 升（非饮用水 {rawLitres:0.##} 升 + 饮用水 {potableLitres:0.##} 升），水箱 {tank}。";
        if(rawLitres>.0005f)
            return AirshipOptions.English
                ? $"Poured {addedLitres:0.##} L carried non-potable water. Tank: {tank}."
                : $"已从背包倒入非饮用水 {addedLitres:0.##} 升，水箱 {tank}。";
        return AirshipOptions.English
            ? $"Poured {addedLitres:0.##} L carried potable water. Tank: {tank}."
            : $"已从背包倒入饮用水 {addedLitres:0.##} 升，水箱 {tank}。";
    }

    void LabelPicker()
    {
        if(picker==null)return;
        if(pickerMode==PickerMode.CarriedWater){
            picker.m_Label_Title.text=L10n.Pick("未落稳 · 倒入随身储水","Not landed · Pour carried water");
            ReadCarriedWater(out _,out var rawVol,out _,out var potableVol);
            float rawLitres=rawVol.ToQuantity(1),potableLitres=potableVol.ToQuantity(1);
            float maxAllowed=Mathf.Min(Mathf.Max(0,SteamPlant.TankCapacity-plant.TankLitres),rawLitres+potableLitres);
            float selected=Mathf.Clamp(picker.m_numLiters.ToQuantity(1),0,maxAllowed);
            picker.m_Label_Description.text=FormatCarriedWaterDescription(selected,rawLitres,potableLitres,plant.TankLitres,SteamPlant.TankCapacity);
            if(confirmLabel!=null)confirmLabel.text=PourCarried;
            if(allLabel!=null)allLabel.text=PourAllCarried;
            nextLabelRefresh=Time.unscaledTime+.1f;
            return;
        }
        picker.m_Label_Title.text=L10n.Pick("收集积雪","Collect snow");
        float litres=picker.m_numLiters.ToQuantity(1);
        var stock=$"{L10n.Pick("储水箱","Water tank")} {plant.TankLitres:0.##} / {SteamPlant.TankCapacity:0.##}{L10n.Pick(" 升"," L")}";
        picker.m_Label_Description.text=stock+(plant.TankLitres>=SteamPlant.TankCapacity
            ? L10n.Pick("　水箱已满"," · Tank full")
            : AirshipOptions.English ? $" · Collection time: {litres*SnowMinutesPerLitre:0.##} in-game min" : $"　取雪用时 {litres*SnowMinutesPerLitre:0.##} 游戏分钟");
        if(confirmLabel!=null)confirmLabel.text=AddSnow;
        if(allLabel!=null)allLabel.text=FillWithSnow;
        nextLabelRefresh=Time.unscaledTime+.1f;
    }

    void ReleasePicker()
    {
        var panel=picker;
        picker=null;
        pickerMode=PickerMode.None;
        var savedTitle=defaultTitle;var savedDesc=defaultDescription;
        var savedConfirm=confirmLabel;var savedConfirmText=defaultConfirmLabel;
        var savedAll=allLabel;var savedAllText=defaultAllLabel;
        confirmLabel=null;allLabel=null;defaultConfirmLabel=null;defaultAllLabel=null;defaultTitle=null;defaultDescription=null;
        if(panel==null)return;
        try {
            if(savedTitle!=null && panel.m_Label_Title!=null)panel.m_Label_Title.text=savedTitle;
            if(savedDesc!=null && panel.m_Label_Description!=null)panel.m_Label_Description.text=savedDesc;
            if(savedConfirm!=null && savedConfirmText!=null)savedConfirm.text=savedConfirmText;
            if(savedAll!=null && savedAllText!=null)savedAll.text=savedAllText;
            // Refresh rebuilds the two native gamepad legends from the restored button
            // captions and requires m_WaterSupply to remain non-null while m_GearIcon exists.
            if(!disposed && panel.m_WaterSupply!=null)panel.Refresh();
        } catch(Exception ex) {
            MelonLogger.Warning($"TTAirship: picker cleanup refresh skipped: {ex.Message}");
        } finally {
            try{panel.m_OnGenericTransferWater=null;panel.m_WaterSupply=null;}catch{}
        }
    }

    static double WorldMinutes()=>GameManager.GetTimeOfDayComponent().GetHoursPlayedNotPaused()*60d;

    bool SnowGrounded(bool force=false)
    {
        // A stationary hull need not repeat an entire landing sweep every UI frame.
        var pos=parent.position;var rot=parent.rotation;
        if(force || Time.unscaledTime>=recheckGroundAt ||
           (pos-lastGroundPosition).sqrMagnitude>.0001f || Quaternion.Angle(rot,lastGroundRotation)>.05f) {
            wasGrounded=grounded();lastGroundPosition=pos;lastGroundRotation=rot;recheckGroundAt=Time.unscaledTime+.5f;
        }
        return wasGrounded;
    }

    void CreditSnow(bool complete)
    {
        if(!snowActive || !SnowGrounded())return;
        float earned=complete ? requestedLitres :
            Mathf.Clamp((float)((WorldMinutes()-startedMinutes)/SnowMinutesPerLitre),0,requestedLitres);
        if(earned<=creditedLitres)return;
        plant.AddTankWater(earned-creditedLitres);
        creditedLitres=earned;
    }

    internal static float SnowRealSeconds(float litres)
    {
        if(litres<=1f)return Mathf.Max(.5f,2f*litres);
        return Mathf.Lerp(2f,12f,Mathf.Clamp01((litres-1f)/(SteamPlant.TankCapacity-1f)));
    }

    void StartSnow()
    {
        float litres=Mathf.Min(queuedLitres,SteamPlant.TankCapacity-plant.TankLitres);
        if(!SnowGrounded(true) || litres<=0){queuedLitres=0;return;}
        var panel=GetOrLoadPanel<Panel_GenericProgressBar>();
        if(panel==null){
            queuedLitres=0;
            Notice(L10n.Pick("无法打开取雪进度条。","Could not open the snow collection progress bar."));
            return;
        }
        if(panel.IsEnabled()){
            if(Time.unscaledTime-queuedSnowTime>=5f)queuedLitres=0;
            return;
        }
        queuedLitres=0;
        requestedLitres=litres;creditedLitres=0;startedMinutes=WorldMinutes();
        snowActive=true;snowPanel=panel;
        snowCallback=(OnExitDelegate)new Action<bool,bool,float>((success,cancel,unused)=>{
            if(disposed || !snowActive)return;
            try{if(SnowGrounded(true))CreditSnow(success && !cancel);}
            finally{snowActive=false;snowPanel=null;snowCallback=null;pouring(false);}
        });
        try {
            float minutes=litres*SnowMinutesPerLitre;
            R4GearCompat.LaunchProgressBar(panel,SnowProgress,SnowRealSeconds(litres),minutes,0,"","",true,false,snowCallback);
            if(snowActive)pouring(true);
        } catch(Exception ex) {
            snowActive=false;snowPanel=null;snowCallback=null;
            try{pouring(false);}catch{}
            MelonLogger.Warning($"TTAirship: isolated exception starting snow progress bar: {ex}");
            Notice(L10n.Pick("打开取雪进度时受到其他模组影响，已安全取消。","Snow collection was interrupted by another mod and cancelled safely."));
        }
    }

    internal void Repair()=>OpenRepair(false);
    internal void RepairBrakes()=>OpenRepair(true);

    // The native dialog owns all input immediately. Only its submit action needs
    // to ignore the mouse press that opened it, including that press's release.
    bool OpeningRepairClick()
    {
        if(openingRepairFrame<0)return false;
        if(Time.frameCount==openingRepairFrame)return true;
        if(!Input.GetMouseButtonDown(0) && (Input.GetMouseButton(0) || Input.GetMouseButtonUp(0)))return true;
        openingRepairFrame=-1;
        return false;
    }

    static bool AllowRepairConfirmation(Panel_Confirmation __instance)=>
        active?.repairRequest is not {} request || active.repairPanel!=__instance ||
        __instance.GetCurrentConfirmationRequest()?.Pointer!=request.Pointer || !active.OpeningRepairClick();

    static void ShowRepairDetails(Panel_Confirmation __instance)
    {
        var station=active;
        if(station?.repairRequest is {} request && __instance==station.repairPanel &&
           __instance.GetCurrentConfirmationRequest()?.Pointer==request.Pointer &&
           __instance.m_CurrentGroup is {} group && group.m_MessageLabel is {} label){
            if(!label.gameObject.activeSelf)label.gameObject.SetActive(true);
            if(!label.enabled)label.enabled=true;
            if(label.text!=station.repairText)label.text=station.repairText;
            if(request.m_ButtonLayout==Panel_Confirmation.ButtonLayout.Button_2){
                if(group.m_2ButtonLayout_LabelConfirm is {} confirm)confirm.text=L10n.Pick("修理","Repair");
                if(group.m_2ButtonLayout_LabelCancel is {} cancel)cancel.text=L10n.Pick("取消","Cancel");
            }else if(group.m_1ButtonLayout_LabelConfirm is {} back)back.text=L10n.Pick("返回","Back");
        }
    }

    const string Scrap="GEAR_ScrapMetal";
    static string RepairDescription(bool brakes,float health,float efficiency,int count)
    {
        string name=brakes?L10n.Pick("刹车检修","Brake service"):L10n.Pick("锅炉检修","Boiler service");
        string condition=health>=100?L10n.Pick("耐久已满（100%）","Condition: 100% (fully repaired)")
            : $"{L10n.Pick("耐久","Condition")} {RepairPercent(health)}% → {RepairPercent(Math.Min(health+SteamPlant.RepairPerMetal,100))}%";
        if(!brakes && efficiency<1f)
            condition+=efficiency==0f?L10n.Pick(" · 当前停止供汽"," · Steam supply stopped"):
                $"{L10n.Pick(" · 当前动力保留 "," · Available shaft power ")}{Math.Min(99.9f,efficiency*100f):0.#}%";
        string stock=AirshipOptions.English?$"Scrap Metal: 1 required · {count} carried":$"废金属  需要 1  ·  持有 {count}";
        return $"{name}\n{condition}\n{stock}"+(health<100 && count==0?L10n.Pick("\n材料不足","\nInsufficient materials"):"");
    }

    internal void RefreshLanguage()
    {
        if(repairRequest!=null && repairPanel!=null){
            repairText=RepairDescription(servicingBrakes,servicingBrakes?plant.BrakeIntegrity:plant.Integrity,plant.DriveEfficiency,repairStock);
            if(repairPanel.GetCurrentConfirmationRequest()?.Pointer==repairRequest.Pointer)repairPanel.UpdateButtons();
            ShowRepairDetails(repairPanel);
        }
        if(picker!=null)picker.Refresh();
        if(snowActive && snowPanel?.m_ProgressBarNameLabel is {} progress)progress.text=SnowProgress;
        if(fireMenu && FuelBanked){
            bankedDuration=FuelDuration(RawFuelMinutes);
            var start=InterfaceManager.GetPanel<Panel_FireStart>();
            if(start!=null && start.m_FireplaceInteraction==stove && start.IsEnabled())ShowRelightDuration(start);
        }
    }

    void OpenRepair(bool brakes)
    {
        if(Busy || disposed)return;
        requestedMenu=MenuRequest.None;
        var panel=GetOrLoadPanel<Panel_Confirmation>();
        if(panel==null){Notice(L10n.Pick("无法打开检修面板。","The service panel could not be opened."));return;}
        var inventory=GameManager.GetInventoryComponent();
        if(inventory==null){Notice(L10n.Pick("无法读取背包，检修已取消。","Inventory unavailable. Repair cancelled."));return;}
        int count=inventory.GetNumGearWithName(Scrap);
        float health=brakes?plant.BrakeIntegrity:plant.Integrity;
        bool canRepair=health<100 && count>0;
        servicingBrakes=brakes;repairStock=count;
        repairText=RepairDescription(brakes,health,plant.DriveEfficiency,count);
        var request=new Panel_Confirmation.ConfirmationRequest{
            m_ConfirmationType=Panel_Confirmation.ConfirmationType.Confirm,
            m_Background=Panel_Confirmation.Background.Transperent,
            // The native panel hides its title only for a null ID.
            m_TitleLocID=null,m_MessageLocID="GAMEPLAY_Repair",
            m_ButtonLayout=canRepair?Panel_Confirmation.ButtonLayout.Button_2:Panel_Confirmation.ButtonLayout.Button_1,
            m_ButtonPromptLocId1=canRepair?"GAMEPLAY_Repair":"GAMEPLAY_ButtonBack",m_ButtonPromptLocId2="GAMEPLAY_Cancel"
        };
        if(canRepair)request.m_ConfirmCallback=(Panel_Confirmation.CallbackDelegate)new Action(()=>{
            if(disposed || repairRequest?.Pointer!=request.Pointer)return;
            repairRequest=null;repairPanel=null;
            ConfirmRepair(brakes);
        });
        openingRepairFrame=Time.frameCount;
        repairRequest=request;repairPanel=panel;
        try{panel.QueueConfirmation(request);ShowRepairDetails(panel);}
        catch(Exception ex){
            repairRequest=null;repairPanel=null;
            MelonLogger.Warning($"TTAirship: isolated exception opening repair confirmation: {ex}");
            Notice(L10n.Pick("打开检修窗口时受到其他模组影响，已安全取消。","Opening the repair window was interrupted by another mod and cancelled safely."));
        }
    }

    void ConfirmRepair(bool brakes)
    {
        string name=brakes?L10n.Pick("刹车耐久度","Brake condition"):L10n.Pick("锅炉机械完整度","Boiler integrity");
        if((brakes?plant.BrakeIntegrity:plant.Integrity)>=100){Notice(name+L10n.Pick("已满。"," is already at 100%."));return;}
        var inventory=GameManager.GetInventoryComponent();
        if(inventory==null){Notice(L10n.Pick("无法读取背包，检修已取消。","Inventory unavailable. Repair cancelled."));return;}
        int before=inventory.GetNumGearWithName(Scrap);
        if(before<=0){Notice(brakes?L10n.Pick("检修刹车需要一份废金属。","Brake repair requires one piece of Scrap Metal.")
            :L10n.Pick("检修锅炉需要一份废金属。","Boiler repair requires one piece of Scrap Metal."));return;}
        inventory.RemoveGearFromInventory(Scrap,1,false);
        if(inventory.GetNumGearWithName(Scrap)>=before){Notice(L10n.Pick("未能使用废金属。","The Scrap Metal could not be used."));return;}
        if(brakes)plant.RepairBrakes();else plant.Repair();
        string percent=RepairPercent(brakes?plant.BrakeIntegrity:plant.Integrity);
        Notice(AirshipOptions.English?$"Used one piece of Scrap Metal. {name}: {percent}%." : $"已消耗一份废金属，{name} {percent}%。");
    }

    internal void Tick(double nowMinutes)
    {
        if(disposed)return;
        if(repairRequest!=null)OpeningRepairClick();
        if(repairRequest!=null && (repairPanel==null || repairPanel.m_ConfirmationRequests?.Contains(repairRequest)!=true)){
            repairRequest=null;repairPanel=null;
        }
        InstallStove();
        SyncPendingFuel(nowMinutes);
        if(pendingFire!=null && fire!=null && fire.m_StartHasBeenCalled) {
            RestoreNativeFire(PendingSnapshot());
            pendingFire=null;pendingFuel=null;
        }
        UpdateDampedFire(nowMinutes);
        IsolateDonorFire(refreshTemperature:true);
        OpenRequestedMenu();
        if(fireMenu && Time.frameCount-fireMenuFrame>2) {
            var start=InterfaceManager.GetPanel<Panel_FireStart>();
            var feed=InterfaceManager.GetPanel<Panel_FeedFire>();
            if(!(start!=null && (start.IsEnabled()||start.IsEnablePending())) &&
               !(feed!=null && (feed.IsEnabled()||feed.m_EnablePending)) &&
               !Fire.IsStartingFireUIInProgress())fireMenu=false;
        }
        if(picker!=null) {
            if(!picker.IsEnabled())ReleasePicker();
            else if(pickerMode==PickerMode.Snow && !SnowGrounded())picker.OnCancel();
            else if(Time.unscaledTime>=nextLabelRefresh)LabelPicker();
        }
        if(queuedLitres>0)StartSnow();
        if(snowActive) {
            if(snowPanel==null || !snowPanel.IsEnabled() || snowPanel.IsFadingOutStatusBars() ||
               (snowCallback!=null && snowPanel.m_handler?.Pointer!=snowCallback.Pointer)) {
                try{if(SnowGrounded(true))CreditSnow(false);}
                finally{snowActive=false;snowPanel=null;snowCallback=null;pouring(false);}
            }
            else if(!SnowGrounded())snowPanel.Cancel();
            else CreditSnow(false);
        }
    }

    void RestoreNativeFire(string json)
    {
        var native=fire!;
        var t=native.transform;var pos=t.localPosition;var rot=t.localRotation;
        try{native.m_SkipSerialization=false;native.Deserialize(json);}
        finally{native.m_SkipSerialization=true;t.localPosition=pos;t.localRotation=rot;IsolateDonorFire(refreshTemperature:true);}
    }

    void UpdateDampedFire(double nowMinutes)
    {
        if(fire==null || !fire.m_StartHasBeenCalled || pendingFire!=null)return;
        if(plant.FireDamped){
            if(dampedFire!=null || fire.GetFireState()!=FireState.FullBurn || fire.GetRemainingLifeTimeSeconds()<=0)return;
            var snapshot=Utils.DeserializeObject<FireSaveDataProxy>(SaveFire()!);
            if(snapshot==null)throw new InvalidDataException("无法记录锅炉余料。");
            fire.TurnOffImmediate();
            fire.m_HeatSource?.TurnOffImmediate();
            dampedFire=snapshot;
        }else if(dampedFire!=null && plant.Temperature>=RelightTemperature){
            dampedFire.m_HoursPlayed=(float)(nowMinutes/60d);
            RestoreNativeFire(Utils.SerializeObject(dampedFire));
            dampedFire=null;
        }
    }

    internal string? SaveFire()
    {
        CreditSnow(false);
        if(pendingFire!=null)return PendingSnapshot();
        if(dampedFire!=null){
            dampedFire.m_HoursPlayed=(float)(WorldMinutes()/60d);
            return Utils.SerializeObject(dampedFire);
        }
        if(fire==null || !fire.m_StartHasBeenCalled)return null;
        try{fire.m_SkipSerialization=false;return fire.Serialize();}
        finally{fire.m_SkipSerialization=true;}
    }
    internal void SyncPendingFuel(double nowMinutes)
    {
        if(pendingFuel==null)return;
        pendingFuel.Advance(nowMinutes,plant.DraftFuelMultiplier);
        if(plant.FireDamped && pendingFuel.RawMinutes>0 && pendingFire!=null){
            var snapshot=Utils.DeserializeObject<FireSaveDataProxy>(pendingFire);
            if(snapshot?.m_FireStateProxy==FireState.FullBurn)BankSavedFuel(snapshot,pendingFuel.RawMinutes);
        }
    }

    void BankSavedFuel(FireSaveDataProxy snapshot,double minutes)
    {
        snapshot.m_ElapsedOnTODSecondsProxy=snapshot.m_MaxOnTODSecondsProxy-(float)(minutes*60d);
        dampedFire=minutes>0?snapshot:null;
        pendingFire=null;
        pendingFuel=null;
    }

    string PendingSnapshot()
    {
        string json=pendingFire!;
        double correction=pendingFuel!.AdjustmentSeconds;
        if(correction==0)return json;
        var snapshot=Utils.DeserializeObject<FireSaveDataProxy>(json);
        if(snapshot==null || snapshot.m_FireStateProxy!=FireState.FullBurn)return json;
        // Native Deserialize adds its own wall-clock interval to the saved fuel
        // clock before testing burnout. Supply the signed difference so the net
        // increment matches the live fire; keep ember time and native stats.
        snapshot.m_ElapsedOnTODSecondsProxy+=(float)correction;
        return Utils.SerializeObject(snapshot);
    }

    internal double RestoreFire(string? json,bool banked,double? savedRaw,float legacyEta,float heat,double? savedHours,double nowHours)
    {
        pendingFuel=null;dampedFire=null;pendingHeat=0;
        pendingFire=string.IsNullOrWhiteSpace(json)?null:json;
        if(pendingFire==null)return 0;
        var snapshot=Utils.DeserializeObject<FireSaveDataProxy>(pendingFire);
        double savedMinute=(savedHours??nowHours)*60d;
        double nativeMinute=snapshot==null?savedMinute:snapshot.m_HoursPlayed*60d;
        double? nativeRaw=snapshot==null?null:snapshot.m_FireStateProxy==FireState.FullBurn
            ? Math.Max(0,snapshot.m_MaxOnTODSecondsProxy-snapshot.m_ElapsedOnTODSecondsProxy)/60d : 0;
        // Older saves kept a FullBurn snapshot for a closed firebox, without a banked flag.
        if((banked || plant.FireDamped) && snapshot?.m_FireStateProxy==FireState.FullBurn){
            BankSavedFuel(snapshot,savedRaw??nativeRaw!.Value);
            return 0d;
        }
        pendingFuel=new R4PendingFuel(savedRaw,nativeRaw,legacyEta,plant.Air,nativeMinute,savedMinute,plant.DraftFuelMultiplier);
        pendingHeat=heat;
        SyncPendingFuel(nowHours*60d);
        return plant.FireDamped ? 0d : pendingFuel.InitialMinutes/plant.DraftFuelMultiplier;
    }

    internal void ClosePanels()
    {
        requestedMenu=MenuRequest.None;
        queuedLitres=0;
        if(repairPanel!=null && repairRequest!=null){
            try{
                if(repairPanel.GetCurrentConfirmationRequest()?.Pointer==repairRequest.Pointer)repairPanel.OnCancel();
                else repairPanel.m_ConfirmationRequests?.Remove(repairRequest);
            }catch(Exception ex){MelonLogger.Warning($"TTAirship: isolated exception closing repair confirmation: {ex.Message}");}
            finally{repairRequest=null;repairPanel=null;}
        }else{
            repairRequest=null;repairPanel=null;
        }
        if(picker!=null) {
            var panel=picker;
            try{if(panel.IsEnabled())panel.Enable(false);}
            catch(Exception ex){MelonLogger.Warning($"TTAirship: isolated exception closing water picker: {ex.Message}");}
            finally{if(picker==panel)ReleasePicker();}
        }
        if(snowActive) {
            try{
                if(!disposed)try{CreditSnow(false);}catch{}
                if(snowPanel!=null && !GameManager.IsMainMenuActive())try{snowPanel.Cancel();}catch{}
            }finally{
                snowActive=false;snowPanel=null;snowCallback=null;
                try{pouring(false);}catch{}
            }
        }
        try{
            if(!GameManager.IsMainMenuActive() && fire!=null && fire.m_FireStartingState==FireStartingState.Igniting && Fire.IsStartingFireUIInProgress()){
                var bar=InterfaceManager.GetPanel<Panel_GenericProgressBar>();
                if(bar!=null)bar.Cancel();
            }
        }catch(Exception ex){MelonLogger.Warning($"TTAirship: isolated exception cancelling fire progress bar: {ex.Message}");}
        if(fireMenu && stove!=null && !GameManager.IsMainMenuActive()) {
            try{
                var start=InterfaceManager.GetPanel<Panel_FireStart>();
                if(start!=null && start.m_FireplaceInteraction==stove && (start.IsEnabled()||start.IsEnablePending()))start.OnCancel();
            }catch(Exception ex){MelonLogger.Warning($"TTAirship: isolated exception closing start-fire panel: {ex.Message}");}
            try{
                var feed=InterfaceManager.GetPanel<Panel_FeedFire>();
                if(feed!=null && feed.m_FireplaceInteraction==stove && (feed.IsEnabled()||feed.m_EnablePending))feed.OnCancel();
            }catch(Exception ex){MelonLogger.Warning($"TTAirship: isolated exception closing feed-fire panel: {ex.Message}");}
        }
        fireMenu=false;
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        try{ClosePanels();}catch(Exception ex){MelonLoader.MelonLogger.Warning($"清理锅炉面板时发生错误：{ex.Message}");}
        finally{
            if(active==this)active=null;
            if(fuelShelf!=null)UObject.Destroy(fuelShelf);
            if(stickAsset is {} stick && stick.IsValid())Addressables.Release(stick);
            RemoveStoveDonor();
            if(stoveAsset is {} sa && sa.IsValid())Addressables.Release(sa);
            stoveAsset=null;
            if(waterAsset is {} wa && wa.IsValid())Addressables.Release(wa);
            waterAsset=null;
        }
    }

    void RemoveStoveDonor()
    {
        IsolateDonorFire();
        if(stove!=null)FireManager.m_WoodStoves?.Remove(stove);
        if(holder!=null){holder.SetActive(false);UObject.Destroy(holder);}
        stove=null;fire=null;holder=null;
    }

    // A nearly repaired machine must not display the next operating threshold early.
    static string RepairPercent(float value)=>(MathF.Floor(value*10f)/10f).ToString("0.#");
}
