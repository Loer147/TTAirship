extern alias Il2Cpp;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime;
using Il2CppTLD.Gear;
using Il2CppTLD.IntBackedUnit;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UObject=UnityEngine.Object;
using GearEntries=Il2Cpp::Il2CppSystem.Collections.Generic.List<Il2CppTLD.Gear.GearItemObject>;

namespace TTAirship;

internal sealed partial class BoilerStation
{
    const float OilDose=.25f;
    GearItem? oilChoice;
    GearItem? bankedChoice;
    string bankedDuration="";
    AsyncOperationHandle<GameObject>? stickAsset;
    GameObject? fuelShelf;
    GearEntries? feedItems;
    float ignitionLitres;

    static void PatchOil(HarmonyLib.Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(Panel_FireStart),"RefreshList"),
            postfix:new HarmonyMethod(typeof(BoilerStation),nameof(OfferStartOil)));
        harmony.Patch(AccessTools.Method(typeof(StartFireSelectionRow),"Update"),
            postfix:new HarmonyMethod(typeof(BoilerStation),nameof(LabelStartOil)));
        harmony.Patch(AccessTools.Method(typeof(Panel_FireStart),"RefreshEstimatedDurationLabel"),
            postfix:new HarmonyMethod(typeof(BoilerStation),nameof(ShowRelightDuration)));
        harmony.Patch(AccessTools.Method(typeof(Panel_FeedFire),"RefreshFuelSources"),
            prefix:new HarmonyMethod(typeof(BoilerStation),nameof(OfferFeedOil)),
            finalizer:new HarmonyMethod(typeof(BoilerStation),nameof(RestoreInventoryList)));
        harmony.Patch(AccessTools.Method(typeof(Fire),nameof(Fire.PlayerBeginCreate)),
            prefix:new HarmonyMethod(typeof(BoilerStation),nameof(RememberIgnitionDose)));
        harmony.Patch(AccessTools.Method(typeof(Fire),"ExitFireStarting"),
            prefix:new HarmonyMethod(typeof(BoilerStation),nameof(FinishOilIgnition)),
            postfix:new HarmonyMethod(typeof(BoilerStation),nameof(RestoreFuelAfterIgnition)));
        harmony.Patch(AccessTools.Method(typeof(Fire),nameof(Fire.AddFuel)),
            prefix:new HarmonyMethod(typeof(BoilerStation),nameof(PourFeedOil)));
        harmony.Patch(AccessTools.Method(typeof(PlayerManager),nameof(PlayerManager.ConsumeUnitFromInventory)),
            prefix:new HarmonyMethod(typeof(BoilerStation),nameof(KeepOilChoice)));
    }

    static BoilerStation? Owner(FireplaceInteraction? fireplace)=>
        active?.stove!=null && active.stove==fireplace ? active : null;

    static float Portion(float litres)=>Math.Clamp(litres,0f,OilDose);

    GearItem MakeFuelChoice(GameObject prefab)
    {
        if(fuelShelf==null){
            fuelShelf=new GameObject("锅炉燃料选项");
            fuelShelf.SetActive(false);
            fuelShelf.transform.SetParent(parent,false);
        }
        var go=UObject.Instantiate(prefab,fuelShelf.transform,false);
        go.name=prefab.name;
        var gear=go.GetComponent<GearItem>();
        gear.m_FuelSourceItem=go.GetComponent<FuelSourceItem>()??go.AddComponent<FuelSourceItem>();
        gear.m_DisableSerialization=true;
        gear.m_CurrentHP=gear.GearItemData.MaxHP;
        gear.m_InsideContainer=true;
        return gear;
    }

    bool PrepareBankedChoice()
    {
        if(bankedChoice==null){
            var handle=stickAsset??=Addressables.LoadAssetAsync<GameObject>("GEAR_Stick");
            if(!handle.IsDone)return false;
            if(handle.Status!=AsyncOperationStatus.Succeeded || handle.Result==null)return true;
            bankedChoice=MakeFuelChoice(handle.Result);
            bankedChoice.m_FuelSourceItem.m_FireStartSkillModifier=0f;
        }
        bankedChoice.m_FuelSourceItem.m_BurnDurationHours=(float)(RawFuelMinutes/60d);
        bankedChoice.m_FuelSourceItem.m_HeatIncrease=dampedFire!.m_FuelHeatIncrease;
        bankedDuration=FuelDuration(RawFuelMinutes);
        return true;
    }

    static string FuelDuration(double rawMinutes)
    {
        long minutes=(long)Math.Ceiling(rawMinutes);
        return AirshipOptions.English ? $"{minutes/60} h {minutes%60:00} min" : $"{minutes/60}小时{minutes%60:00}分";
    }

    GearItem? OilOption()
    {
        var oil=LiquidType.GetWhaleOil();
        if(oil==null)return null;
        float litres=Portion(GameManager.GetPlayerManagerComponent().GetTotalLiters(oil).ToQuantity(1));
        if(litres<=0)return null;
        if(oilChoice==null){
            var prefab=oil.DefaultContainer?.PrefabReference?.GetOrLoadTypedAsset();
            if(prefab==null)return null;
            oilChoice=MakeFuelChoice(prefab.gameObject);
            oilChoice.SetLocalizationOverride(oil.LiquidName.m_LocalizationID,oil.LiquidDescription.m_LocalizationID);
            oilChoice.m_FuelSourceItem.m_HeatInnerRadius=2f;
            oilChoice.m_FuelSourceItem.m_HeatOuterRadius=4f;
            // This object represents one pour. Its liquid is always held in the player's real containers.
            if(oilChoice.m_LiquidItem!=null){
                oilChoice.m_LiquidItem.m_Liquid=ItemLiquidVolume.FromLiters(0);
                oilChoice.m_LiquidItem=null;
            }
        }
        if(ignitionLitres<=0)SetOilAmount(litres);
        return oilChoice;
    }

    void SetOilAmount(float litres)
    {
        var source=oilChoice!.m_FuelSourceItem;
        source.m_BurnDurationHours=litres*2f;
        source.m_HeatIncrease=litres*16f;
    }

    static void OfferStartOil(Panel_FireStart __instance,FireStartMaterialType __2)
    {
        if(__2!=FireStartMaterialType.FuelSource || Owner(__instance.m_FireplaceInteraction) is not {} station)return;
        var list=__instance.m_FuelList;
        var stock=station.FuelBanked?station.bankedChoice:null;
        if(stock!=null && !list.Contains(stock))list.Insert(0,stock);
        var oil=station.OilOption();
        if(oil!=null && !list.Contains(oil))list.Add(oil);
        if(__instance.m_SelectedFuelIndex>=list.Count)__instance.m_SelectedFuelIndex=Math.Max(0,list.Count-1);
        if(oil==null && stock==null)return;
        var row=__instance.m_SelectFuel;
        row.m_ButtonIncrease.SetActive(list.Count>1);
        row.m_ButtonDecrease.SetActive(list.Count>1);
    }

    static void LabelStartOil(StartFireSelectionRow __instance)
    {
        if(active?.bankedChoice!=null && __instance.m_GearItem==active.bankedChoice){
            __instance.m_LabelName.text=L10n.Pick("炉内余料","Banked fuel");
            __instance.m_LabelItemCount.text=active.bankedDuration;
            return;
        }
        if(active?.oilChoice==null || __instance.m_GearItem!=active.oilChoice)return;
        var oil=LiquidType.GetWhaleOil();
        __instance.m_TextureGear.mainTexture=oil.GetInventoryIcon();
        __instance.m_LabelName.text=L10n.Pick("鲸油","Whale Oil");
        __instance.m_LabelItemCount.text=$"{active.oilChoice.m_FuelSourceItem.m_BurnDurationHours*.5f:0.###} L";
    }

    static void ShowRelightDuration(Panel_FireStart __instance)
    {
        var station=Owner(__instance.m_FireplaceInteraction);
        if(station?.FuelBanked!=true)return;
        int i=__instance.m_SelectedFuelIndex;
        var fuels=__instance.m_FuelList;
        if(i<0 || i>=fuels.Count || fuels[i] is not {} fuel)return;
        double minutes=station.RawFuelMinutes;
        if(fuel!=station.bankedChoice)
            minutes+=60d*fuel.m_FuelSourceItem.GetModifiedBurnDurationHours(fuel.GetNormalizedCondition());
        if(!station.plant.FireDamped)minutes/=station.plant.DraftFuelMultiplier;
        __instance.m_Label_EstimatedDuration.text=FuelDuration(minutes);
    }

    // This panel enumerates Inventory.m_Items directly and builds its own grouped, selectable rows.
    // Give that single synchronous read a separate list; never add a GearItem to the inventory.
    sealed record FeedView(Inventory Inventory,GearEntries Original);

    static void OfferFeedOil(Panel_FeedFire __instance,out FeedView? __state)
    {
        __state=null;
        var station=Owner(__instance.m_FireplaceInteraction);
        if(station?.OilOption() is not {} oil)return;
        var inventory=GameManager.GetInventoryComponent();
        var items=inventory.m_Items;
        var view=station.feedItems??=new GearEntries(items.Count+1);
        if(items.Pointer==view.Pointer)return;
        view.Clear();
        view.AddRange(items.Cast<Il2Cpp::Il2CppSystem.Collections.Generic.IEnumerable<GearItemObject>>());
        view.Add(new GearItemObject(oil));
        __state=new(inventory,items);
        inventory.m_Items=view;
    }

    static void RestoreInventoryList(FeedView? __state)
    {
        if(__state!=null)__state.Inventory.m_Items=__state.Original;
    }

    // Remove liquid through each container, keeping the empty gear and its identity.
    static float DrawOil(float requested)
    {
        var oil=LiquidType.GetWhaleOil();
        float target=Portion(requested),used=0;
        if(oil==null || target<=0)return 0;
        foreach(var entry in GameManager.GetInventoryComponent().m_Items){
            var gear=entry.m_GearItem;
            if(gear==null || gear==active?.oilChoice)continue;
            var container=gear.GetComponent(Il2CppType.Of<ILiquidContainer>())?.Cast<ILiquidContainer>();
            if(container==null || container.LiquidType!=oil)continue;
            float before=container.GetVolumeLitres().ToQuantity(1);
            if(before<=0)continue;
            container.RemoveLiquid(ItemLiquidVolume.FromLiters(Math.Min(before,target-used)),out _);
            used+=Math.Max(0,before-container.GetVolumeLitres().ToQuantity(1));
            if(target-used<.0005f)break;
        }
        return Math.Min(target,used);
    }

    static void RememberIgnitionDose(Fire __instance,FuelSourceItem __3)
    {
        if(active?.oilChoice!=null && active.fire==__instance && active.oilChoice.m_FuelSourceItem==__3)
            active.ignitionLitres=__3.m_BurnDurationHours*.5f;
    }

    static void FinishOilIgnition(Fire __instance,ref bool __0,bool __1)
    {
        if(active==null || active.fire!=__instance)return;
        if(__1)__0=false;
        if(active.ignitionLitres<=0)return;
        float requested=active.ignitionLitres;
        active.ignitionLitres=0;
        if(!__0)return;
        float used=DrawOil(requested);
        if(used<=0){__0=false;return;}
        active.SetOilAmount(used);
        // The native ignition animation has already initialized the planned duration in Fire.TurnOn.
        if(used<requested)__instance.m_MaxOnTODSeconds*=used/requested;
    }

    static void RestoreFuelAfterIgnition(Fire __instance,bool __0,bool __1)
    {
        var station=active;
        if(!__0 || __1 || station?.dampedFire is not {} stock || station.fire!=__instance ||
            __instance.GetFireState()!=FireState.FullBurn)return;
        // Native TurnOn already credited the selected fuel (including its skill bonus).
        // A stock selection represents the existing seconds, so it earns no second bonus.
        bool usedStock=station.bankedChoice!=null && __instance.m_FuelUsedToStart==station.bankedChoice.m_FuelSourceItem;
        float seconds=Math.Max(0f,stock.m_MaxOnTODSecondsProxy-stock.m_ElapsedOnTODSecondsProxy);
        __instance.m_MaxOnTODSeconds=(usedStock?__instance.m_ElapsedOnTODSeconds:__instance.m_MaxOnTODSeconds)+seconds;
        float heat=Math.Min(80f,(usedStock?0f:__instance.m_FuelHeatIncrease)+stock.m_FuelHeatIncrease);
        __instance.m_FuelHeatIncrease=heat;
        if(__instance.m_HeatSource is {} source)source.m_MaxTempIncrease=heat;
        station.dampedFire=null;
    }

    static bool PourFeedOil(Fire __instance,GearItem __0)
    {
        if(active?.oilChoice==null || active.fire!=__instance || active.oilChoice!=__0)return true;
        float used=DrawOil(OilDose);
        if(used<=0)return false;
        active.SetOilAmount(used);
        return true;
    }

    static bool KeepOilChoice(GameObject __0)=>
        (active?.oilChoice==null || active.oilChoice.gameObject!=__0) &&
        (active?.bankedChoice==null || active.bankedChoice.gameObject!=__0);
}
