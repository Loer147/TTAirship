extern alias Il2Cpp;
using Il2Cpp;
using Il2CppTLD.Gear;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;
using UObject=UnityEngine.Object;

namespace TTAirship;

internal static class SignalFlare
{
    internal const string Name="GEAR_TTAirshipSignalFlare";
    internal const string Address="48e5c7d2203c4608965fd349e07239fb";
    const string NameKey="TTAirship.SignalFlare.Name", DescriptionKey="TTAirship.SignalFlare.Description";
    const string ChineseName="飞艇召唤信号棒";
    const string ChineseDescription="在室外开阔平地上点燃，你的飞艇就会在附近降落。每根可用一次。若与飞艇失散，可在工作台用一根普通红色信号棒制作新的召唤信号棒。";
    internal static string DisplayName=>L10n.Pick(ChineseName,"Airship Signal Flare");
    internal static string Description=>L10n.Pick(ChineseDescription,
        "Light this single-use flare on open, level ground outdoors and your airship will land nearby. If you lose your airship, make another signal flare at a workbench using one ordinary red flare.");
    internal const float DescentSeconds=20f;
    const string DonorIcon="ico_GearItem__FlareA";
    internal static bool Registered {get;private set;}
    static GameObject? template;

    internal static void Register(string provider)
    {
        if(Registered)return;
        var locations=Addressables.LoadResourceLocationsAsync("GEAR_FlareA",Il2CppType.Of<GameObject>());
        var iconLocations=Addressables.LoadResourceLocationsAsync(DonorIcon,Il2CppType.Of<Texture2D>());
        try{
            var list=locations.WaitForCompletion();
            var icons=iconLocations.WaitForCompletion();
            if(list==null || list.Cast<Il2Cpp::Il2CppSystem.Collections.Generic.ICollection<IResourceLocation>>().Count==0 ||
               icons==null || icons.Cast<Il2Cpp::Il2CppSystem.Collections.Generic.ICollection<IResourceLocation>>().Count==0)
                throw new IOException("原版红色照明棒及图标尚未加载。");
            var location=new ResourceLocationBase(Address,Address,provider,Il2CppType.Of<GameObject>(),
                new Il2CppReferenceArray<IResourceLocation>(new[]{list[0],icons[0]})).Cast<IResourceLocation>();
            var map=new ResourceLocationMap(Name,3);
            map.Add(Address,location);map.Add(Name,location);
            map.Add("ico_GearItem__TTAirshipSignalFlare",icons[0]);
            Addressables.AddResourceLocator(map.Cast<IResourceLocator>(),null,null);
            Registered=true;
        }finally{Addressables.Release(iconLocations);Addressables.Release(locations);}
    }

    internal static GameObject Prefab(GameObject donor,Texture2D texture)
    {
        if(template!=null)return template;
        // The native first-person component and flare effects remain on the clone.
        // Its new gear data and permanent address distinguish it in every native save.
        var shelf=new GameObject("TTAirship signal template");
        shelf.SetActive(false);UObject.DontDestroyOnLoad(shelf);
        try{
            var go=UObject.Instantiate(donor,shelf.transform,false);
            go.name=Name;
            var gear=go.GetComponent<GearItem>();
            var data=UObject.Instantiate(gear.GearItemData);
            data.name=Name+"Data";data.m_PrefabReference=new(Address);
            data.m_LocalizedName=new(){m_LocalizationID=NameKey};
            data.m_LocalizedDescription=new(){m_LocalizationID=DescriptionKey};
            var icon=ScriptableObject.CreateInstance<GearItemInventoryIconSimpleData>();
            icon.m_Icon=texture;data.m_IconData=icon;
            gear.m_GearItemData=data;
            if(go.GetComponent<StackableItem>() is {} stack){UObject.DestroyImmediate(stack);gear.m_StackableItem=null;}
            go.SetActive(true);template=go;return go;
        }catch{UObject.Destroy(shelf);throw;}
    }

    internal static bool TryLocalize(string id,out string value)
    {
        switch(id){
            case NameKey or ChineseName: value=DisplayName;return true;
            case DescriptionKey or ChineseDescription or "在室外开阔的平地上点燃，飞艇就会在附近降落。只能使用一次。":
                value=Description;return true;
            default: value="";return false;
        }
    }

    internal static bool Text(GearItemData data,string value,ref string result)
    {
        if(data==null || data.m_PrefabReference?.AssetGUID!=Address)return true;
        result=value;
        return false;
    }
    internal static float HeightFraction(float seconds)
    {
        float remaining=1-Math.Clamp(seconds/DescentSeconds,0,1);
        return remaining*remaining*remaining;
    }
    internal static bool HasSignalName(string? name)=>name==Name || name==Name+"(Clone)";
    internal static string[]? LightWheelOrder(string[] order,int visibleSlots,string key)
    {
        if(visibleSlots<=0 || string.IsNullOrEmpty(key) || order.Contains(key))return null;
        int red=Array.FindIndex(order,name=>name is "GEAR_FlareA" or "FlareA");
        int visible=Math.Min(order.Length,visibleSlots);
        int empty=Array.FindIndex(order,0,visible,string.IsNullOrEmpty);
        if(empty>=0){order[empty]=key;return order;}
        // Extra entries are handled by the stock wheel's overflow selection.
        int slot=visible<visibleSlots?visible:Math.Min(red+1,visibleSlots-1);
        var result=order.ToList();
        result.Insert(slot,key);
        return result.ToArray();
    }
    internal static bool IsSignal(GearItem? gear)=>gear!=null && (HasSignalName(gear.name) ||
        gear.GearItemData?.m_PrefabReference?.AssetGUID==Address);

    internal static void MakeFresh(FlareItem flare)
    {
        if(flare.IsBurning() || flare.IsPaused())flare.ForceBurnout();
        flare.m_IgitePending=flare.m_IgniteAfterDelay=false;
        flare.m_ElapsedBurnMinutes=0;
        flare.SetState(FlareState.Fresh);
    }
}
