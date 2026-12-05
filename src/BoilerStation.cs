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
    const string WaterKey="GEAR_WaterSupplyPotable";
    static string AddSnow=>L10n.Pick("加入融化的雪","Add meltwater");
    static string FillWithSnow=>L10n.Pick("取雪加满","Fill tank from snow");
    static string SnowProgress=>L10n.Pick("收集积雪并加入储水箱","Collecting snow for the water tank");
    const float SnowMinutesPerLitre=2;
    const float RelightTemperature=250f;
    readonly Transform parent;
    readonly Vector3 flamePosition;
    readonly SteamPlant plant;
    readonly Func<bool> grounded;
    readonly Action<bool> pouring;
    readonly AsyncOperationHandle<GameObject> stoveAsset;
    readonly AsyncOperationHandle<GameObject> waterAsset;
    GameObject? holder;
    WoodStove? stove;
    Fire? fire;
    bool attempted,disposed;
    string? pendingFire;
    R4PendingFuel? pendingFuel;
    FireSaveDataProxy? dampedFire;
    float pendingHeat;
    enum MenuRequest { None, Fire, Snow }
    Panel_Confirmation? repairPanel;
    Panel_Confirmation.ConfirmationRequest? repairRequest;
    bool servicingBrakes;
    int repairStock;
    string repairText="";
    int openingRepairFrame=-1;
    static BoilerStation? active;
    MenuRequest requestedMenu;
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
    float queuedLitres,requestedLitres,creditedLitres;
    double startedMinutes;
    bool snowActive;
    bool fireMenu;
    int fireMenuFrame;

    internal BoilerStation(Transform parent,Vector3 localFirePosition,SteamPlant plant,Func<bool> grounded,Action<bool> pouring)
    {
        this.parent=parent;flamePosition=localFirePosition;this.plant=plant;
        this.grounded=grounded;this.pouring=pouring;
        stoveAsset=Addressables.LoadAssetAsync<GameObject>(StoveKey);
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
        if(__state!=null)__state.Manager.m_MaxDurationHoursOfFire=__state.Hours;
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

    static void BoilerLegend(ButtonLegendContainer __instance,ref string localizationKey,int priority,ref bool localize)
    {
        var legend=active?.picker?.m_ButtonLegendContainer;
        if(legend!=null && __instance.Pointer==legend.Pointer && priority is 1 or 2){
            localizationKey=priority==1?AddSnow:FillWithSnow;localize=false;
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
    internal double RawFuelMinutes => pendingFuel?.RawMinutes ?? (dampedFire!=null
        ? Math.Max(0,dampedFire.m_MaxOnTODSecondsProxy-dampedFire.m_ElapsedOnTODSecondsProxy)/60d
        : fire!=null && fire.GetFireState()==FireState.FullBurn
        ? Math.Max(0,fire.GetRemainingLifeTimeSeconds())/60d : 0d);
    internal float RemainingBurnMinutes => plant.FireDamped || FuelBanked ? 0f : (float)(RawFuelMinutes/plant.DraftFuelMultiplier);
    internal string HoverFire
    {
        get {
            string temperature=$"{L10n.Pick("炉温","Firebox temperature")} {plant.Temperature:0} °C";
            if((FuelBanked || plant.FireDamped) && RawFuelMinutes>0){
                long stock=(long)Math.Ceiling(RawFuelMinutes);
                string status=plant.Temperature>=RelightTemperature?L10n.Pick("余火可复燃","embers can be rekindled"):L10n.Pick("需重新点火","needs relighting");
                return AirshipOptions.English
                    ? $"Firebox · {status} · {temperature} · Banked fuel: {stock/60} h {stock%60:00} min at the base burn rate"
                    : $"炉膛 · {status}　{temperature}　存料 {stock/60}小时{stock%60:00}分（基础耗速）";
            }
            if(fire!=null && fire.IsEmbers())return L10n.Pick("炉膛 · 余烬　","Firebox · Embers · ")+temperature;
            if(!Burning)return L10n.Pick("炉膛 · 未点火　","Firebox · Unlit · ")+temperature;
            int minutes=Mathf.CeilToInt(RemainingBurnMinutes);
            return AirshipOptions.English
                ? $"Firebox · {temperature} · Burn time left: {minutes/60} h {minutes%60:00} min"
                : $"炉膛　{temperature}　剩余燃烧 {minutes/60}小时{minutes%60:00}分";
        }
    }
    static void Notice(string message)=>HUDMessage.AddMessage(message);

    void InstallStove()
    {
        if(attempted || disposed)return;
        bool valid=stoveAsset.IsValid();
        if(valid && !stoveAsset.IsDone)return;
        attempted=true;
        if(!valid || stoveAsset.Status!=AsyncOperationStatus.Succeeded || stoveAsset.Result==null) {
            MelonLogger.Error("TTAirship: original potbelly stove prefab unavailable.");return;
        }
        try{InstallStoveDonor();}
        catch(Exception ex){
            RemoveStoveDonor();
            MelonLogger.Warning($"TTAirship: could not set up the boiler firebox. {ex}");
        }
    }

    void InstallStoveDonor()
    {
        // Configure the entire donor before Awake. Its native Fire, HeatSource,
        // lights, particles, audio and camera markers all refer to their own clone.
        holder=new GameObject("飞艇锅炉 · 原版炉膛");
        holder.SetActive(false);
        holder.transform.SetParent(parent,false);
        var donor=UObject.Instantiate(stoveAsset.Result,holder.transform,false);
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
        foreach(var mesh in donor.GetComponentsInChildren<MeshRenderer>(true))mesh.enabled=false;
        foreach(var col in donor.GetComponentsInChildren<Collider>(true))col.enabled=false;
        foreach(var rb in donor.GetComponentsInChildren<Rigidbody>(true)){rb.isKinematic=true;rb.detectCollisions=false;}
        foreach(string name in new[]{"PlacePoints","GearPlacePoint","GearExclusionCollider","PotBellyStove_LOD0"})
            donor.transform.Find(name)?.gameObject.SetActive(false);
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
        foreach(var component in fire.gameObject.GetComponentsInChildren(Il2CppType.Of<ParticleWindForce>(),true))
            component.Cast<ParticleWindForce>().enabled=false;
        holder.SetActive(true);
    }

    internal void InteractFire()=>Request(MenuRequest.Fire);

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
        if(requestedMenu==MenuRequest.Fire)OpenFire();else OpenSnow();
    }

    void OpenFire()
    {
        if(attempted && (stove==null || fire==null)){
            requestedMenu=MenuRequest.None;Notice(L10n.Pick("原版炉膛资源未能加载。","The game's firebox could not be loaded."));return;
        }
        // Loading continues even if this particular click times out. A stalled
        // native panel or delayed fire must not open unexpectedly minutes later.
        if(Time.unscaledTime-requestTime>=10f){
            requestedMenu=MenuRequest.None;
            Notice(L10n.Pick("炉膛暂未就绪，请稍后再试。","The firebox is not ready yet. Try again in a moment."));return;
        }
        if(fire==null || !fire.m_StartHasBeenCalled || pendingFire!=null)return;
        if(fire.CanFeedFire()) {
            var panel=InterfaceManager.GetPanel<Panel_FeedFire>();
            if(panel==null)return;
            requestedMenu=MenuRequest.None;fireMenuFrame=Time.frameCount;fireMenu=true;
            panel.SetFireplaceInteraction(stove);
            panel.ShowFeedFire(0,new Action(()=>fireMenu=false));
        } else {
            var panel=InterfaceManager.GetPanel<Panel_FireStart>();
            if(panel==null)return;
            if(FuelBanked && !PrepareBankedChoice())return;
            requestedMenu=MenuRequest.None;fireMenuFrame=Time.frameCount;fireMenu=true;
            panel.SetFireplaceInteraction(stove,false);
            if(FuelBanked)panel.m_SelectedFuelIndex=0;
            panel.ShowStartFire(0,new Action(()=>fireMenu=false));
        }
    }

    void OpenSnow()
    {
        if(!waterAsset.IsDone)return;
        if(waterAsset.Status!=AsyncOperationStatus.Succeeded || waterAsset.Result==null) {
            requestedMenu=MenuRequest.None;Notice(L10n.Pick("原版取水资源未能加载。","The game's water supply could not be loaded."));return;
        }
        var panel=InterfaceManager.GetPanel<Panel_PickWater>();
        if(panel==null || panel.IsEnabled())return;
        requestedMenu=MenuRequest.None;
        if(!SnowGrounded(true)){Notice(L10n.Pick("飞艇落稳后才能取雪。","Land the airship before collecting snow."));return;}
        float room=Mathf.Max(0,SteamPlant.TankCapacity-plant.TankLitres);
        // GenericTransfer asks for a quantity and calls us; native inventory and
        // WaterSource methods are never involved. The prefab supplies its icon.
        var supply=waterAsset.Result.GetComponent<WaterSupply>();
        if(supply==null){Notice(L10n.Pick("原版水资源不可用。","The game's water supply is unavailable."));return;}
        picker=panel;
        try {
            panel.SetWaterSupplyForGenericTransfer(supply,ItemLiquidVolume.FromLiters(room),
                new Action<ItemLiquidVolume>(volume=>{
                    if(disposed || picker==null)return;
                    queuedLitres=Mathf.Clamp(volume.ToQuantity(1),0,room);
                    ReleasePicker();
                }));
            panel.Enable(true);
            confirmLabel=panel.m_Execute_Button?.GetComponentInChildren<UILabel>(true);
            allLabel=panel.m_ExecuteAll_Button?.GetComponentInChildren<UILabel>(true);
            defaultConfirmLabel=confirmLabel?.text;
            defaultAllLabel=allLabel?.text;
            defaultTitle=panel.m_Label_Title.text;
            defaultDescription=panel.m_Label_Description.text;
            LabelPicker();
        } catch {ReleasePicker();throw;}
    }

    void LabelPicker()
    {
        if(picker==null)return;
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
        if(picker!=null) {
            picker.m_OnGenericTransferWater=null;
            if(defaultTitle!=null)picker.m_Label_Title.text=defaultTitle;
            if(defaultDescription!=null)picker.m_Label_Description.text=defaultDescription;
        }
        if(confirmLabel!=null && defaultConfirmLabel!=null)confirmLabel.text=defaultConfirmLabel;
        if(allLabel!=null && defaultAllLabel!=null)allLabel.text=defaultAllLabel;
        var panel=picker;picker=null;
        confirmLabel=null;allLabel=null;defaultConfirmLabel=null;defaultAllLabel=null;defaultTitle=null;defaultDescription=null;
        // Refresh rebuilds the two native gamepad legends from the restored button
        // captions. The panel is still configured for its original GenericTransfer.
        if(panel!=null)panel.Refresh();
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

    void StartSnow()
    {
        float litres=Mathf.Min(queuedLitres,SteamPlant.TankCapacity-plant.TankLitres);
        if(!SnowGrounded(true) || litres<=0){queuedLitres=0;return;}
        var panel=InterfaceManager.GetPanel<Panel_GenericProgressBar>();
        if(panel==null || panel.IsEnabled())return;
        queuedLitres=0;
        requestedLitres=litres;creditedLitres=0;startedMinutes=WorldMinutes();
        snowActive=true;snowPanel=panel;
        snowCallback=(OnExitDelegate)new Action<bool,bool,float>((success,cancel,unused)=>{
            if(disposed || !snowActive)return;
            try{if(SnowGrounded(true))CreditSnow(success && !cancel);}
            finally{snowActive=false;snowPanel=null;pouring(false);}
        });
        try {
            float minutes=litres*SnowMinutesPerLitre;
            panel.Launch(SnowProgress,Mathf.Max(.25f,minutes*.25f),minutes,0,"","",true,false,snowCallback);
            if(snowActive)pouring(true);
        } catch {snowActive=false;snowPanel=null;throw;}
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
        var panel=InterfaceManager.GetPanel<Panel_Confirmation>();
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
        catch{repairRequest=null;repairPanel=null;throw;}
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
            else if(!SnowGrounded())picker.OnCancel();
            else if(Time.unscaledTime>=nextLabelRefresh)LabelPicker();
        }
        if(queuedLitres>0)StartSnow();
        if(snowActive) {
            if(!SnowGrounded())snowPanel?.Cancel();
            else CreditSnow(false);
        }
    }

    void RestoreNativeFire(string json)
    {
        var native=fire!;
        var t=native.transform;var pos=t.localPosition;var rot=t.localRotation;
        try{native.m_SkipSerialization=false;native.Deserialize(json);}
        finally{native.m_SkipSerialization=true;t.localPosition=pos;t.localRotation=rot;}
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
            if(repairPanel.GetCurrentConfirmationRequest()?.Pointer==repairRequest.Pointer)repairPanel.OnCancel();
            else repairPanel.m_ConfirmationRequests?.Remove(repairRequest);
        }
        repairRequest=null;repairPanel=null;
        if(picker!=null) {
            var panel=picker;ReleasePicker();if(panel.IsEnabled())panel.Enable(false);
        }
        if(snowActive) {
            if(!disposed)CreditSnow(false);
            snowActive=false;snowPanel?.Cancel();snowPanel=null;pouring(false);
        }
        if(!GameManager.IsMainMenuActive() && fire!=null && fire.m_FireStartingState==FireStartingState.Igniting && Fire.IsStartingFireUIInProgress())
            InterfaceManager.GetPanel<Panel_GenericProgressBar>()?.Cancel();
        if(fireMenu && stove!=null && !GameManager.IsMainMenuActive()) {
            var start=InterfaceManager.GetPanel<Panel_FireStart>();
            if(start!=null && start.m_FireplaceInteraction==stove && (start.IsEnabled()||start.IsEnablePending()))start.OnCancel();
            var feed=InterfaceManager.GetPanel<Panel_FeedFire>();
            if(feed!=null && feed.m_FireplaceInteraction==stove && (feed.IsEnabled()||feed.m_EnablePending))feed.OnCancel();
        }
        fireMenu=false;
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        ClosePanels();
        if(active==this)active=null;
        if(fuelShelf!=null)UObject.Destroy(fuelShelf);
        if(stickAsset is {} stick && stick.IsValid())Addressables.Release(stick);
        RemoveStoveDonor();
        if(stoveAsset.IsValid())Addressables.Release(stoveAsset);
        if(waterAsset.IsValid())Addressables.Release(waterAsset);
    }

    void RemoveStoveDonor()
    {
        if(stove!=null)FireManager.m_WoodStoves?.Remove(stove);
        if(holder!=null){holder.SetActive(false);UObject.Destroy(holder);}
        stove=null;fire=null;holder=null;
    }

    // A nearly repaired machine must not display the next operating threshold early.
    static string RepairPercent(float value)=>(MathF.Floor(value*10f)/10f).ToString("0.#");
}
