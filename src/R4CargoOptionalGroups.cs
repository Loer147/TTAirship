using System.Collections;
using System.Reflection;
using HarmonyLib;
using MelonLoader;
using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    [Flags] enum OptionalPart {Group=1,Furniture=2}
    sealed class OptionalCargo
    {
        internal readonly GameObject Root;
        internal OptionalPart Parts;
        internal OptionalCargo(GameObject root,OptionalPart part){Root=root;Parts=part;}
    }
    static readonly Dictionary<int,OptionalCargo> optionalCargo=new();
    static Func<List<GameObject>>? optionalMembers;
    static FieldInfo? groupLeader,riderOwner,riderList,riderTransform;
    static int groupCommitDepth;
    static bool groupNeedsSettling;

    static void InstallOptionalCargoGroups(HarmonyLib.Harmony h,Assembly assembly)
    {
        var applied=new List<(MethodInfo Original,MethodInfo Patch)>();
        try{
            var group=assembly.GetType("PerfectPlacement.Group",true)!;
            var riders=assembly.GetType("PerfectPlacement.FurnitureRiders",true)!;
            var rider=assembly.GetType("PerfectPlacement.FurnitureRiders+Rider",true)!;
            var members=AccessTools.Method(group,"Carried",Type.EmptyTypes).CreateDelegate<Func<List<GameObject>>>();
            var leader=AccessTools.Field(group,"leader")??throw new MissingFieldException(group.FullName,"leader");
            var owner=AccessTools.Field(riders,"furniture")??throw new MissingFieldException(riders.FullName,"furniture");
            var list=AccessTools.Field(riders,"Riders")??throw new MissingFieldException(riders.FullName,"Riders");
            var transform=AccessTools.Field(rider,"T")??throw new MissingFieldException(rider.FullName,"T");
            if(!leader.IsStatic || !owner.IsStatic || leader.FieldType!=typeof(Transform) || owner.FieldType!=typeof(Transform) ||
                !list.IsStatic || !typeof(IEnumerable).IsAssignableFrom(list.FieldType) || transform.FieldType!=typeof(Transform))
                throw new MissingMemberException("FurnitureRiders");
            void Patch(Type type,string method,Type[] args,string name,int kind){
                var target=AccessTools.Method(type,method,args)??throw new MissingMethodException(type.FullName,method);
                var patch=AccessTools.Method(typeof(Mod),name);
                applied.Add((target,patch));
                var spec=new HarmonyMethod(patch);
                h.Patch(target,prefix:kind==0?spec:null,postfix:kind==1?spec:null,finalizer:kind==2?spec:null);
            }
            // All three insertion paths call private AddMember. Subscribe to
            // the non-inlined operations after the whole member list is built.
            Patch(group,"Collect",new[]{typeof(GameObject)},nameof(CargoGroupGrew),1);
            Patch(group,"Gather",new[]{typeof(Il2Cpp.PlayerManager)},nameof(CargoGroupGrew),1);
            Patch(group,"TakeColumnAbove",new[]{typeof(Transform)},nameof(CargoGroupGrew),1);
            Patch(group,"LetGo",new[]{typeof(GameObject)},nameof(CargoGroupLetGo),1);
            Patch(group,"Clear",new[]{typeof(bool)},nameof(CargoGroupCleared),1);
            Patch(group,"CommitGroup",Type.EmptyTypes,nameof(CargoCommitBegan),0);
            Patch(group,"CommitGroup",Type.EmptyTypes,nameof(CargoCommitEnded),2);
            Patch(riders,"End",new[]{typeof(bool)},nameof(CargoRidersEnded),1);
            optionalMembers=members;groupLeader=leader;riderOwner=owner;riderList=list;riderTransform=transform;
        }catch(Exception e){
            // Other airship hooks share this owner. Remove only this adapter.
            foreach(var (target,patch) in applied){
                try{h.Unpatch(target,patch);}catch(Exception rollback){MelonLogger.Warning(rollback.Message);}
            }
            optionalMembers=null;groupLeader=null;riderOwner=null;riderList=null;riderTransform=null;
            MelonLogger.Warning("飞艇未接入当前 PerfectPlacement 组合接口："+e.Message);
        }
    }

    static void ResetOptionalCargoGroups()
    {
        optionalCargo.Clear();groupCommitDepth=0;groupNeedsSettling=false;
    }

    static bool OptionalCargoHeld(GameObject root)
        =>optionalCargo.Count!=0 && root!=null && optionalCargo.ContainsKey(root.GetInstanceID());

    static void BeginOptionalPart(GameObject root,OptionalPart part)
    {
        if(ship==null || root==null || CargoInNativeUse(root))return;
        var item=R4CargoIdentity.Root(root);
        if(item==null || (item!=root && CargoInNativeUse(item)))return;
        int id=item.GetInstanceID();
        if(optionalCargo.TryGetValue(id,out var existing)){existing.Parts|=part;return;}
        optionalCargo[id]=new(item,part);
        CargoPlacementStarted(item);
    }

    static void CargoGroupGrew()
    {
        if(ship==null || optionalMembers==null)return;
        var primary=Il2Cpp.GameManager.GetPlayerManagerComponent()?.m_ObjectToPlace;
        if(primary==null || groupLeader?.GetValue(null) is not Transform leader || leader!=primary.transform)return;
        foreach(var root in optionalMembers())BeginOptionalPart(root,OptionalPart.Group);
    }

    static void StartOptionalFurnitureRiders(GameObject? primary)
    {
        if(ship==null || primary==null || riderOwner?.GetValue(null) is not Transform owner || owner!=primary.transform ||
            riderTransform==null || riderList?.GetValue(null) is not IEnumerable list)return;
        foreach(var rider in list)
            if(riderTransform.GetValue(rider) is Transform t && t!=null && t.gameObject!=primary)
                BeginOptionalPart(t.gameObject,OptionalPart.Furniture);
    }

    static void FinishOptionalPart(int id,OptionalPart part,bool cancelled)
    {
        if(!optionalCargo.TryGetValue(id,out var item) || (item.Parts&part)==0)return;
        item.Parts&=~part;
        if(item.Parts!=0)return;
        optionalCargo.Remove(id);
        if(ship==null || item.Root==null)return;
        if(cancelled)CargoRestoreOrLift(item.Root);
        else CargoWorldPlacement(item.Root);
    }

    static void FinishOptionalParts(OptionalPart part,bool cancelled)
    {
        if(optionalCargo.Count==0)return;
        foreach(int id in optionalCargo.Keys.ToArray())FinishOptionalPart(id,part,cancelled);
    }

    static void CargoGroupLetGo(GameObject __0,bool __result)
    {
        if(!__result || __0==null || optionalCargo.Count==0)return;
        var item=R4CargoIdentity.Root(__0);
        if(item!=null)FinishOptionalPart(item.GetInstanceID(),OptionalPart.Group,false);
    }

    static void CargoGroupCleared(bool __0)
    {
        if(!__0 && groupCommitDepth>0){groupNeedsSettling=true;return;}
        FinishOptionalParts(OptionalPart.Group,__0);
    }

    static void CargoCommitBegan()=>groupCommitDepth++;
    static void CargoCommitEnded()
    {
        groupCommitDepth=Math.Max(0,groupCommitDepth-1);
        if(groupCommitDepth!=0 || !groupNeedsSettling)return;
        // CommitGroup clears Members before SettleEach writes the final pose.
        groupNeedsSettling=false;
        FinishOptionalParts(OptionalPart.Group,false);
    }

    static void CargoRidersEnded(bool __0)=>FinishOptionalParts(OptionalPart.Furniture,__0);

    static void FinishOrphanedOptionalCargo(bool placed)
    {
        if(optionalCargo.Count!=0 && ship!=null)
            MelonCoroutines.Start(AfterOptionalExit(ship,optionalCargo.ToArray(),placed));
    }

    // Native exit may nest inside the optional mod's final settling call. Give
    // its synchronous callbacks the rest of this frame. If it was unloaded,
    // the native outcome still releases each original, still-pending member.
    static IEnumerator AfterOptionalExit(AirshipAsset owner,KeyValuePair<int,OptionalCargo>[] previous,bool placed)
    {
        yield return null;
        if(!ReferenceEquals(ship,owner))yield break;
        foreach(var pair in previous){
            if(!optionalCargo.TryGetValue(pair.Key,out var current) || !ReferenceEquals(current,pair.Value))continue;
            FinishOptionalPart(pair.Key,OptionalPart.Group|OptionalPart.Furniture,!placed);
        }
    }
}
