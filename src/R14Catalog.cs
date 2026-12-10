extern alias Il2Cpp;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UObject=UnityEngine.Object;

namespace TTAirship;

// Inventory and container saves refer to an addressable prefab. The ID rebuilds
// the full model of a composed decoration, including its children and placement rules.
internal static class R14Catalog
{
    const string Prefix="74ab17d414c14f54a078b271";
    const string ProviderId="TTAirship.R14.Furniture";
    internal static string Address(int id)=>Prefix+id.ToString("x8");
    static Transform? library;
    static BundledAssetProvider? provider;
    static readonly Dictionary<int,GameObject> models=new();
    internal static void InstallCore(HarmonyLib.Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(BundledAssetProvider),nameof(BundledAssetProvider.Provide)),
            prefix:new HarmonyMethod(typeof(R14Catalog),nameof(Provide)));
    }
    internal static void InstallSignalAndNames(HarmonyLib.Harmony harmony)
    {
        harmony.Patch(AccessTools.Method(typeof(global::Il2Cpp.Localization),nameof(global::Il2Cpp.Localization.Get),new[]{typeof(string)}),
            prefix:new HarmonyMethod(typeof(R14Catalog),nameof(Localize)));
        SignalFlareRecipe.Install(harmony);
    }
    // Native decoration and gear interfaces may resolve a stored ID directly.
    static bool Localize(string __0,ref string __result)
    {
        if(string.IsNullOrEmpty(__0))return true;
        if(__0.StartsWith("TTAirship.",StringComparison.Ordinal)){
            if(R14FurnitureNames.TryLocalize(__0,out var name)){__result=name;return false;}
        }else if(__0[0]!='飞' && __0[0]!='在')return true;
        if(!SignalFlare.TryLocalize(__0,out var signal))return true;
        __result=signal;
        return false;
    }
    internal static void Register()
    {
        // No cabin mesh or texture is loaded at startup.
        const int count=175;
        if(provider!=null)return;
        var source=new BundledAssetProvider();
        source.Initialize(ProviderId,null);
        var map=new ResourceLocationMap("TTAirship.R14",count);
        var deps=new Il2CppReferenceArray<IResourceLocation>(0);
        for(int id=1;id<=count;id++){
            string key=Address(id);
            var location=new ResourceLocationBase(key,key,source.ProviderId,
                Il2CppType.Of<GameObject>(),deps);
            map.Add(key,location.Cast<IResourceLocation>());
        }
        var providers=Addressables.ResourceManager.ResourceProviders;
        var entry=source.Cast<IResourceProvider>();
        var locator=map.Cast<IResourceLocator>();
        try{
            providers.Insert(0,entry);
            Addressables.AddResourceLocator(locator,null,null);
        }catch{
            try{Addressables.RemoveResourceLocator(locator);}
            finally{
                int index=providers.IndexOf(entry);
                if(index>=0)providers.RemoveAt(index);
            }
            throw;
        }
        provider=source;
    }
    internal static GameObject Model(int id)
    {
        if(library==null){
            var container=new GameObject("TTAirship furniture templates");
            container.SetActive(false);UObject.DontDestroyOnLoad(container);library=container.transform;
        }
        if(!models.TryGetValue(id,out var go) || go==null)
            models[id]=go=R14Furnishing.Template(id,library);
        return go;
    }
    static bool Provide(BundledAssetProvider __instance,ProvideHandle __0)
    {
        if(__instance.Pointer!=provider?.Pointer)return true;
        string key=__0.Location.InternalId;
        if(key==SignalFlare.Address){
            try{__0.Complete<GameObject>(SignalFlare.Prefab(__0.GetDependency<GameObject>(0),__0.GetDependency<Texture2D>(1)),true,null);}
            catch(Exception ex){MelonLoader.MelonLogger.Error(ex);__0.Complete<GameObject>(null!,false,new Il2Cpp::Il2CppSystem.Exception(ex.Message));}
            return false;
        }
        if(key.Length!=32 || !key.StartsWith(Prefix,StringComparison.Ordinal))return true;
        int id=Convert.ToInt32(key[Prefix.Length..],16);
        try{
            __0.Complete<GameObject>(Model(id),true,null);
        }catch(Exception ex){
            MelonLoader.MelonLogger.Error("R14 furniture template "+id+": "+ex);
            __0.Complete<GameObject>(null!,false,new Il2Cpp::Il2CppSystem.Exception(ex.Message));
        }
        return false;
    }

    internal static void RegisterSignal()
    {
        if(provider==null)Register();
        SignalFlare.Register(provider!.ProviderId);
    }
}
