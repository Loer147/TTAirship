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
        internal Transform? PendingLeader;
        internal Vector3 PendingLocalPosition;
        internal Quaternion PendingLocalRotation=Quaternion.identity;
        internal OptionalCargo(GameObject root,OptionalPart part){Root=root;Parts=part;}
    }
    static readonly Dictionary<int,OptionalCargo> optionalCargo=new();
    static Func<List<GameObject>>? optionalMembers;
    static FieldInfo? groupLeader,riderOwner,riderList,riderTransform;
    static Action? clearOptionalContact;
    static Action<Transform>? followOptionalGroup,followOptionalRiders;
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
            // Optional per-frame sync helpers: failures here must not disable group ownership hooks.
            try{
                clearOptionalContact=assembly.GetType("PerfectPlacement.Contact",false) is {} contactType
                    ?AccessTools.Method(contactType,"Clear",Type.EmptyTypes)?.CreateDelegate<Action>():null;
            }catch{clearOptionalContact=null;}
            try{
                followOptionalGroup=AccessTools.Method(group,"Follow",new[]{typeof(Transform)})?.CreateDelegate<Action<Transform>>();
            }catch{followOptionalGroup=null;}
            try{
                followOptionalRiders=AccessTools.Method(riders,"Follow",new[]{typeof(Transform)})?.CreateDelegate<Action<Transform>>();
            }catch{followOptionalRiders=null;}
        }catch(Exception e){
            // Other airship hooks share this owner. Remove only this adapter.
            foreach(var (target,patch) in applied){
                try{h.Unpatch(target,patch);}catch(Exception rollback){MelonLogger.Warning(rollback.Message);}
            }
            optionalMembers=null;groupLeader=null;riderOwner=null;riderList=null;riderTransform=null;
            clearOptionalContact=null;followOptionalGroup=null;followOptionalRiders=null;
            MelonLogger.Warning("飞艇未接入当前 PerfectPlacement 组合接口："+e.Message);
        }
    }

    static void ClearOptionalPlacementContact()
    {
        if(clearOptionalContact==null)return;
        try{clearOptionalContact();}
        catch{clearOptionalContact=null;}
    }

    static void FollowOptionalPlacement(Transform? primary)
    {
        if(primary==null)return;
        if(followOptionalGroup!=null && groupLeader?.GetValue(null) is Transform gl && gl==primary){
            try{followOptionalGroup(primary);}
            catch{followOptionalGroup=null;}
        }
        if(followOptionalRiders!=null && riderOwner?.GetValue(null) is Transform ro && ro==primary){
            try{followOptionalRiders(primary);}
            catch{followOptionalRiders=null;}
        }
        if(optionalCargo.Count!=0){
            foreach(var entry in optionalCargo.Values){
                if(entry.PendingLeader==primary && entry.Root!=null && entry.Root.activeInHierarchy){
                    entry.Root.transform.SetPositionAndRotation(
                        primary.TransformPoint(entry.PendingLocalPosition),
                        primary.rotation*entry.PendingLocalRotation);
                }
            }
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
        if(!optionalCargo.TryGetValue(id,out var item))return;
        if((item.Parts&part)==0 && !(cancelled && item.PendingLeader!=null))return;
        item.Parts&=~part;
        if(item.Parts!=0)return;
        if(!cancelled && ship!=null && item.Root!=null){
            var pm=Il2Cpp.GameManager.GetPlayerManagerComponent();
            if(pm!=null && pm.m_PendingMeshPlacement && !pm.m_PlacedMesh && pm.m_ObjectToPlace is {} primary && primary!=item.Root){
                // PerfectPlacement commits riders/groups at AttemptToPlaceMesh, 0.25s before
                // PlaceMeshInWorld commits the primary support into deckItems. Hold relative poses
                // across the pending climb and settle bottom-to-top on ExitMeshPlacement.
                var pt=primary.transform;
                var rt=item.Root.transform;
                item.PendingLeader=pt;
                item.PendingLocalPosition=pt.InverseTransformPoint(rt.position);
                item.PendingLocalRotation=Quaternion.Inverse(pt.rotation)*rt.rotation;
                return;
            }
        }
        optionalCargo.Remove(id);
        if(ship==null || item.Root==null)return;
        if(cancelled)CargoRestoreOrLift(item.Root);
        else CargoWorldPlacement(item.Root);
    }

    static void SettlePendingOptionalCargo(GameObject? primaryRoot,bool placed)
    {
        if(optionalCargo.Count==0)return;
        var deferred=optionalCargo
            .Where(pair=>pair.Value.Parts==0 && pair.Value.PendingLeader!=null &&
                (primaryRoot==null || pair.Value.PendingLeader==primaryRoot.transform))
            .ToList();
        if(deferred.Count==0)return;
        if(placed && ship!=null){
            foreach(var (_,entry) in deferred){
                if(entry.PendingLeader!=null && entry.Root!=null && entry.Root.activeInHierarchy){
                    entry.Root.transform.SetPositionAndRotation(
                        entry.PendingLeader.TransformPoint(entry.PendingLocalPosition),
                        entry.PendingLeader.rotation*entry.PendingLocalRotation);
                }
            }
            Physics.SyncTransforms();
            deferred.Sort((a,b)=>(a.Value.Root!=null?a.Value.Root.transform.position.y:float.NegativeInfinity)
                .CompareTo(b.Value.Root!=null?b.Value.Root.transform.position.y:float.NegativeInfinity));
            foreach(var (id,entry) in deferred){
                optionalCargo.Remove(id);
                if(entry.Root==null)continue;
                CargoWorldPlacement(entry.Root);
                Physics.SyncTransforms();
            }
            return;
        }
        foreach(var (id,entry) in deferred){
            optionalCargo.Remove(id);
            if(ship!=null && entry.Root!=null)CargoRestoreOrLift(entry.Root);
        }
    }

    static void FinishOptionalParts(OptionalPart part,bool cancelled)
    {
        if(optionalCargo.Count==0)return;
        if(!cancelled && ship!=null)Physics.SyncTransforms();
        foreach(int id in optionalCargo.Keys.ToArray())FinishOptionalPart(id,part,cancelled);
    }

    static void CargoGroupLetGo(GameObject __0,bool __result)
    {
        if(!__result || __0==null || optionalCargo.Count==0)return;
        var item=R4CargoIdentity.Root(__0);
        if(item==null)return;
        if(ship!=null)Physics.SyncTransforms();
        FinishOptionalPart(item.GetInstanceID(),OptionalPart.Group,false);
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
            if(current.Parts==0){
                optionalCargo.Remove(pair.Key);
                if(current.Root!=null){
                    if(!placed)CargoRestoreOrLift(current.Root);
                    else{Physics.SyncTransforms();CargoWorldPlacement(current.Root);}
                }
            }else{
                FinishOptionalPart(pair.Key,OptionalPart.Group|OptionalPart.Furniture,!placed);
            }
        }
    }
}
