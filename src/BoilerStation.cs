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
    enum PickerMode { None, Snow, CarriedWater }
    Panel_Confirmation? repairPanel;
    Panel_Confirmation.ConfirmationRequest? repairRequest;
    bool servicingBrakes;
    int repairStock;
    string repairText="";
    int openingRepairFrame=-1;
    static BoilerStation? active;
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
    float queuedLitres,requestedLitres,creditedLitres;
    double startedMinutes;
    bool snowActive;
    bool fireMenu;
    int fireMenuFrame;

    internal BoilerStation(Transform parent,Vector3 localFirePosition,SteamPlant plant,Func<bool> grounded,Action<bool> pouring,Action? pourOnce=null)
    {
        this.parent=parent;flamePosition=localFirePosition;this.plant=plant;
        this.grounded=grounded;this.pouring=pouring;this.pourOnce=pourOnce??(()=>{});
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
    internal double RawFuelMinutes => pendingFuel?.RawMinutes ?? (dampedFire!=null
        ? Math.Max(0,dampedFire.m_MaxOnTODSecondsProxy-dampedFire.m_ElapsedOnTODSecondsProxy)/60d
        : fire!=null && fire.GetFireState()==FireState.FullBurn
        ? Math.Max(0,fire.GetRemainingLifeTimeSeconds())/60d : 0d);
    internal float RemainingBurnMinutes => plant.FireDamped || FuelBanked ? 0f : (float)(RawFuelMinutes/plant.DraftFuelMultiplier);
    internal string HoverWater=>SnowGrounded()
        ? L10n.Pick("锅炉水箱 · 收集积雪","Boiler supply tank · Collect snow")
        : L10n.Pick("锅炉水箱 · 未落稳，倒入随身储水","Boiler supply tank · Not landed — pour carried water");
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
        if(requestedMenu==MenuRequest.Fire)OpenFire();else OpenWater();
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

    void OpenWater()
    {
        if(!waterAsset.IsDone)return;
        if(waterAsset.Status!=AsyncOperationStatus.Succeeded || waterAsset.Result==null) {
            requestedMenu=MenuRequest.None;Notice(L10n.Pick("原版取水资源未能加载。","The game's water supply could not be loaded."));return;
        }
        var panel=InterfaceManager.GetPanel<Panel_PickWater>();
        if(panel==null || panel.IsEnabled())return;
        requestedMenu=MenuRequest.None;
        float room=Mathf.Max(0,SteamPlant.TankCapacity-plant.TankLitres);
        bool groundedNow=SnowGrounded(true);
        if(groundedNow){
            // GenericTransfer asks for a quantity and calls us; native inventory and
            // WaterSource methods are never involved. The prefab supplies its icon.
            var supply=waterAsset.Result.GetComponent<WaterSupply>();
            if(supply==null){Notice(L10n.Pick("原版水资源不可用。","The game's water supply is unavailable."));return;}
            pickerMode=PickerMode.Snow;
            picker=panel;
            try {
                panel.SetWaterSupplyForGenericTransfer(supply,ItemLiquidVolume.FromLiters(room),
                    new Action<ItemLiquidVolume>(volume=>{
                        if(disposed || picker==null)return;
                        queuedLitres=Mathf.Clamp(volume.ToQuantity(1),0,Mathf.Max(0,SteamPlant.TankCapacity-plant.TankLitres));
                        ReleasePicker();
                    }));
                panel.Enable(true);
                CaptureAndLabelPicker(panel);
            } catch {ReleasePicker();throw;}
            return;
        }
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
        var iconSupply=(rawVol>ItemLiquidVolume.Zero?raw:potable)??waterAsset.Result.GetComponent<WaterSupply>();
        if(iconSupply==null){Notice(L10n.Pick("原版水资源不可用。","The game's water supply is unavailable."));return;}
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
        } catch {ReleasePicker();throw;}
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
        pickerMode=PickerMode.None;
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

    internal static float SnowRealSeconds(float litres)
    {
        if(litres<=1f)return Mathf.Max(.5f,2f*litres);
        return Mathf.Lerp(2f,12f,Mathf.Clamp01((litres-1f)/(SteamPlant.TankCapacity-1f)));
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
            R4GearCompat.LaunchProgressBar(panel,SnowProgress,SnowRealSeconds(litres),minutes,0,"","",true,false,snowCallback);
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
            else if(pickerMode==PickerMode.Snow && !SnowGrounded())picker.OnCancel();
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
