using System.Collections;
using System.Reflection;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace TTAirship;

// SCPlus writes its carryable records after the native scene save. A removed
// marker at the authored object's original coordinates is required on return.
public sealed partial class Mod
{
    static FieldInfo? scList,scName,scScene,scPosition,scInstance,scDuped,scState,scData,scProxyName,scProxyScene,scProxyPosition;
    static MethodInfo? getScComponent;
    static HashSet<int>? scTombstones;

    static void InstallScCargo(HarmonyLib.Harmony h)
    {
        var component=Type.GetType("SCPlus.SCPlusCarryable, SafehouseCustomizationPlus");
        if(component==null)return;
        var manager=component.Assembly.GetType("SCPlus.CarryableManager",true)!;
        var proxy=component.Assembly.GetType("SCPlus.CarryableSaveDataProxy",true)!;
        static FieldInfo F(Type type,string field)=>AccessTools.Field(type,field)??throw new MissingFieldException(type.FullName,field);
        scList=F(manager,"carryables");scName=F(component,"objectName");scScene=F(component,"nativeScene");scPosition=F(component,"originalPos");
        scInstance=F(component,"isInstance");scDuped=F(component,"isDuped");scState=F(proxy,"state");scData=F(proxy,"dataToSave");
        scProxyName=F(proxy,"name");scProxyScene=F(proxy,"nativeScene");scProxyPosition=F(proxy,"originalPos");
        getScComponent=typeof(GameObject).GetMethods().Single(m=>m.Name=="GetComponent" && m.IsGenericMethodDefinition && m.GetParameters().Length==0)
            .MakeGenericMethod(component);
        h.Patch(AccessTools.Method(manager,"SerializeAll",new[]{typeof(bool)}),prefix:new HarmonyMethod(typeof(Mod),nameof(BeginScCargoSave)),
            finalizer:new HarmonyMethod(typeof(Mod),nameof(EndScCargoSave)));
        h.Patch(AccessTools.Method(component,"ToProxy",new[]{typeof(bool)}),postfix:new HarmonyMethod(typeof(Mod),nameof(MarkScCargoRemoved)));
    }
    static bool IsScInstance(GameObject root)=>getScComponent?.Invoke(root,null) is Component c &&
        c!=null && scInstance?.GetValue(c) is true;

    static bool MatchesScOrigin(GameObject root,R4CargoKey key)
    {
        if(key.ScName==null || key.ScOrigin is not {Length:3} p || getScComponent?.Invoke(root,null) is not Component c || c==null ||
            scDuped?.GetValue(c) is true)
            return false;
        return (string?)scName!.GetValue(c)==key.ScName && (string?)scScene!.GetValue(c)==key.ScNativeScene
            && ((Vector3)scPosition!.GetValue(c)!-new Vector3(p[0],p[1],p[2])).sqrMagnitude<.0001f;
    }
    // SCPlus's legacy scene proxy did not store the decoration root GUID.
    // Some forge colliders don't cover their origin, so use its own registry.
    static GameObject? FindLegacyScAt(string expected,Vector3 at,Quaternion rotation)
    {
        if(scList?.GetValue(null) is not IList list)return null;
        GameObject? match=null;
        foreach(var entry in list){
            if(entry is not Component c || c==null || !c.gameObject.activeInHierarchy)continue;
            var root=c.gameObject;
            if(!R4CargoIdentity.TryDescribe(root,false,out var key) || key.Kind!="decoration" || key.Name!=expected ||
                (root.transform.position-at).sqrMagnitude>.035f*.035f || Quaternion.Angle(root.transform.rotation,rotation)>3f)continue;
            if(match!=null && match!=root)return null;
            match=root;
        }
        return match;
    }

    sealed record ScCargoScope(IList Previous,HashSet<int>? EarlierTombstones);
    static void BeginScCargoSave(bool __0,out ScCargoScope? __state)
    {
        __state=null;
        var masked=ShipSaveRoots().Select(r=>r.GetInstanceID()).ToHashSet();
        if(masked.Count==0 || scList?.GetValue(null) is not IList live)return;
        var filtered=(IList)Activator.CreateInstance(live.GetType())!;
        var tombstones=new HashSet<int>();
        foreach(var entry in live){
            if(entry is not Component c || c==null || !masked.Contains(c.gameObject.GetInstanceID())){
                filtered.Add(entry);continue;
            }
            string? authored=(string?)scScene!.GetValue(c);
            if(__0 || scDuped?.GetValue(c) is true || string.IsNullOrEmpty(authored) ||
                authored!=cargoRegion && !authored.StartsWith(cargoRegion+"_",StringComparison.Ordinal))continue;
            filtered.Add(entry);tombstones.Add(c.gameObject.GetInstanceID());
        }
        __state=new(live,scTombstones);scList.SetValue(null,filtered);scTombstones=tombstones;
    }

    static Exception? EndScCargoSave(Exception? __exception,ScCargoScope? __state)
    {
        if(__state!=null){scList!.SetValue(null,__state.Previous);scTombstones=__state.EarlierTombstones;}
        return __exception;
    }
    static void MarkScCargoRemoved(Component __instance,object __result)
    {
        if(scTombstones==null || !scTombstones.Contains(__instance.gameObject.GetInstanceID()))return;
        scState!.SetValue(__result,Enum.ToObject(scState.FieldType,1)); // SCPlus.CarryableState.Removed
        scProxyName!.SetValue(__result,scName!.GetValue(__instance));scProxyScene!.SetValue(__result,scScene!.GetValue(__instance));
        scProxyPosition!.SetValue(__result,scPosition!.GetValue(__instance));scData!.SetValue(__result,"");
    }
}
