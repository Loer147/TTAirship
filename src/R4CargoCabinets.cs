extern alias Il2Cpp;
using Il2Cpp;
using Il2CppTLD.Gameplay;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;
using NativeGearList = Il2Cpp::Il2CppSystem.Collections.Generic.List<Il2Cpp.GearItem>;

namespace TTAirship;

internal sealed partial class R4CargoPayload
{
    internal sealed class CatalogBusy : IOException {internal CatalogBusy(string message):base(message){}}
    internal sealed class CatalogConflict : IOException {internal CatalogConflict(string message):base(message){}}
    internal sealed class RetryBudget
    {
        int failures;
        internal bool Paused=>failures>=3;
        internal void Failed(Exception ex){
            if(ex is CatalogConflict)failures=3;
            else if(ex is not CatalogBusy)failures++;
        }
    }
    sealed record WaitingDecoration(PackedDecoration Row,GameObject? Original){
        internal readonly RetryBudget Retry=new();
    }
    sealed record WaitingBin(Container Owner,List<WaitingDecoration> Rows);
    static readonly Dictionary<int,WaitingBin> waitingBins=new();
    static Dictionary<string,List<string>>? cabinetPrefabs;
    internal static bool HasWaitingBins=>waitingBins.Count!=0;
    internal static void ClearWaitingBins(){waitingBins.Clear();cabinetPrefabs=null;}
    internal static bool ContainsWaitingBin(GameObject? root)=>root!=null && HasWaitingBins &&
        waitingBins.Values.Any(b=>b.Owner!=null && (b.Owner.gameObject==root || b.Owner.transform.IsChildOf(root.transform)));

    static bool StillIn(Container bin,GameObject child)=>child!=null && child.GetComponent<DecorationItem>() is {} decoration &&
        bin.m_DecorationItems?.Contains(decoration)==true;

    static void AddPendingToSnapshot(Part part,Container bin)
    {
        if(!waitingBins.TryGetValue(bin.GetInstanceID(),out var waiting) || waiting.Owner!=bin)return;
        foreach(var entry in waiting.Rows)
            if(entry.Original is null || StillIn(bin,entry.Original))(part.Decorations??=new()).Add(entry.Row);
    }

    static bool PendingMemberOf(Container bin,DecorationItem child,string id)=>
        waitingBins.TryGetValue(bin.GetInstanceID(),out var waiting) && waiting.Owner==bin &&
        waiting.Rows.Any(r=>r.Row.Key.Id==id && r.Original==child.gameObject);

    static void RestoreContainer(Container bin,Part part,Vector3 pos,Quaternion rot)
    {
        // A different component on the same piece of furniture may still be retrying.
        if(part.RestoredContainer==bin && bin!=null)return;
        if(bin==null)throw new InvalidDataException("找不到原有货柜组件。");
        var data=Utils.DeserializeObject<ContainerSaveDataProxy>(part.Data);
        data.m_Position=pos;data.m_Rotation=rot;
        var previous=new Dictionary<string,GameObject>(StringComparer.Ordinal);
        try{
            if(bin.m_DecorationItems!=null)foreach(var decoration in bin.m_DecorationItems.ToArray()){
                if(decoration==null)continue;
                if(R4CargoIdentity.TryReadKeyForRemoval(decoration.gameObject,out var key) &&
                    part.Decorations?.Any(row=>row.Key.Id==key.Id)==true){
                    previous.Add(key.Id,decoration.gameObject);
                    bin.RemoveDecorationItem(decoration);
                }else bin.DestroyDecoration(decoration);
            }
            bin.DestroyAllGear();
            R4GearCompat.DeserializeContainer(bin,Required(Utils.SerializeObject(data),bin.name),new NativeGearList());
        }finally{
            foreach(var child in previous.Values)if(child!=null && !StillIn(bin,child))
                bin.AddDecorationItem(child.GetComponent<DecorationItem>());
        }
        part.RestoredContainer=bin;
        waitingBins.Remove(bin.GetInstanceID());
        if(part.Decorations is not {Count:>0})return;
        var rows=part.Decorations.Select(row=>new WaitingDecoration(row,previous.GetValueOrDefault(row.Key.Id))).ToList();
        var waiting=new WaitingBin(bin,rows);
        waitingBins[bin.GetInstanceID()]=waiting;
        RetryBin(waiting);
    }

    internal static void RetryBins()
    {
        foreach(var pair in waitingBins.ToArray()){
            if(pair.Value.Owner==null)waitingBins.Remove(pair.Key);
            else RetryBin(pair.Value);
        }
    }

    static void RetryBin(WaitingBin waiting)
    {
        var bin=waiting.Owner;
        for(int i=0;i<waiting.Rows.Count;){
            var entry=waiting.Rows[i];
            if(entry.Retry.Paused){i++;continue;}
            try{
                // The player may have moved a native copy out of this cabinet while
                // it was waiting. Once taken, the old cabinet no longer owns it.
                if(entry.Original is null || StillIn(bin,entry.Original))
                    RestoreMember(bin,entry,waiting.Rows);
                waiting.Rows.RemoveAt(i);
            }catch(Exception ex){entry.Retry.Failed(ex);i++;Mod.ReportCargoProblem(entry.Row.Key,ex);}
        }
        if(waiting.Rows.Count==0)waitingBins.Remove(bin.GetInstanceID());
    }

    static void RestoreMember(Container bin,WaitingDecoration entry,List<WaitingDecoration> waiting)
    {
        var row=entry.Row;
        if(row.Key.Kind=="container-spawn"){
            bin.m_GearToInstantiate.Add(row.Key.Name);
            return;
        }
        var pos=bin.transform.position;var rot=bin.transform.rotation;
        var child=entry.Original;
        bool reuse=child!=null;
        bool absentSc=row.Item.ScPlus is {} sc && !ScState.HasDefinition(sc.Name);
        // If a plugin was removed, its own factory cannot run. A matching
        // base-game prefab can still carry the native drawers, sockets and state.
        if(absentSc && !ResolveMember(row,child)){
            UnpackMissing(row,waiting);return;
        }
        if(reuse)bin.RemoveDecorationItem(child!.GetComponent<DecorationItem>());
        bool adding=false;
        try{
            if(reuse && (R14Furnishing.LegacyFurniture(row.Key,row.Item) || R14Furnishing.IsOldFittedModel(child!,row.Key))){
                var pose=new R4CargoPose{Key=row.Key,Payload=row.Item,Position=new[]{pos.x,pos.y,pos.z},Rotation=new[]{rot.x,rot.y,rot.z,rot.w}};
                R14Furnishing.UpgradeFittedPose(pose);
                var facing=new Quaternion(pose.Rotation[0],pose.Rotation[1],pose.Rotation[2],pose.Rotation[3]);
                child=R14Furnishing.ReplaceFittedModel(child!,pose,AirshipAsset.V(pose.Position),facing);
            }else if(reuse)row.Item.ApplyToExisting(child!,row.Key,pos,rot);
            else{
                try{child=row.Item.Restore(row.Key,pos,rot);}
                catch when(row.Key.InteriorId==0 && row.Item.ScPlus==null &&
                           row.Key.Kind is "decoration" or "placeable" or "decoration-box" &&
                           !R4LegacyCargo.OwnedElsewhere(row.Key)){
                    string original=row.Item.Address,originalBody=row.Item.Body;
                    if(!ResolveMember(row,null)){UnpackMissing(row,waiting);return;}
                    if(original==row.Item.Address && originalBody==row.Item.Body)throw;
                    child=row.Item.Restore(row.Key,pos,rot);
                }
            }
            adding=true;
            if(row.Key.Kind=="gear")bin.AddGear(child!.GetComponent<GearItem>());
            else{
                var decoration=child!.GetComponent<DecorationItem>()??throw new InvalidDataException("柜内装饰缺少交互组件 "+row.Key.Name);
                if(row.Key.InteriorId>0 && !decoration.m_AllowInInventory){
                    decoration.m_AllowInInventory=true;
                    if(string.IsNullOrEmpty(decoration.m_IconReference?.AssetGUID))
                        decoration.m_IconReference=new("6b2377a17bd75f04da5ad3fcfef48d35");
                }
                bin.AddDecorationItem(decoration);
            }
            child.SetActive(false);
        }catch{
            if(child!=null){
                if(adding && (StillIn(bin,child) || (bin.m_Items!=null && bin.m_Items.ToArray().Any(i=>i!=null && i.m_GearItem!=null && i.m_GearItem.gameObject==child))))return;
                if(reuse && !StillIn(bin,child))bin.AddDecorationItem(child.GetComponent<DecorationItem>());
                if(!reuse && !StillIn(bin,child))DiscardCreated(child);
            }
            throw;
        }
    }

    static bool ResolveMember(PackedDecoration row,GameObject? existing)
    {
        if(row.Key.InteriorId>0)return true;
        var item=row.Item;
        var place=row.Key.Kind=="placeable"?Utils.DeserializeObject<PlaceableSaveData>(item.Body):null;
        var box=row.Key.Kind=="decoration-box"?Utils.DeserializeObject<CustomSpawnedItemSaveData>(item.Body):null;
        var original=place?.m_Addressable?.AssetGUID??box?.m_Address?.AssetGUID;
        string? address=R4LegacyCargo.FindPrefab(row.Key,item.Address,ref cabinetPrefabs,item.MatchesCabinetParts,original);
        if(address==null){
            if(existing==null)return false;
            address=DecorationAddress(existing);
            if(string.IsNullOrEmpty(address))throw new IOException("柜内已有原件，等待可保存的家具资源。");
        }
        if(place!=null){
            place.m_Addressable=new(address);item.Body=Required(Utils.SerializeObject(place),row.Key.Name);
        }else if(box!=null){
            box.m_Address=new(address);item.Body=Required(Utils.SerializeObject(box),row.Key.Name);
        }
        item.Address=address;item.ScPlus=null;
        row.Key.ScName=row.Key.ScNativeScene=null;row.Key.ScOrigin=null;
        return true;
    }

    bool MatchesCabinetParts(GameObject prefab)
    {
        foreach(var part in Parts){
            GameObject node;
            try{node=Resolve(prefab.transform,part.Path).gameObject;}
            catch(InvalidDataException){return false;}
            bool found=part.Kind switch{
                "container"=>node.GetComponent<Container>()!=null,
                "slot"=>node.GetComponent<GearPlacePoint>()!=null,
                "cooking"=>node.GetComponent<CookingPotItem>()!=null,
                "cure"=>node.GetComponent<CuringStorage>()!=null,
                "photo"=>node.GetComponent<FramedPhoto>()!=null,
                "fire"=>node.GetComponent<Fire>()!=null,
                "water"=>node.GetComponent<WaterSource>()!=null,
                "open"=>node.GetComponent<OpenClose>()!=null,
                "breakdown"=>node.GetComponent<BreakDown>()!=null,
                "lock"=>node.GetComponent<Lock>()!=null,
                "smash"=>node.GetComponent<SmashableItem>()!=null,
                "harvest"=>node.GetComponent<Harvestable>()!=null,
                "broken"=>node.GetComponent<BrokenDecorationInteraction>()!=null,
                _=>false
            };
            if(!found)return false;
        }
        return true;
    }

    static void UnpackMissing(PackedDecoration missing,List<WaitingDecoration> waiting)
    {
        var contents=ContentsOfMissing(missing);
        waiting.AddRange(contents.Select(row=>new WaitingDecoration(row,null)));
        MelonLogger.Msg($"已从柜内清理缺少游戏资源的摆设 {missing.Key.Name}，保留 {contents.Count} 条内含物资记录。");
    }

    static List<PackedDecoration> ContentsOfMissing(PackedDecoration missing)
    {
        // Prepare the whole transfer before replacing its owner.
        var contents=new List<PackedDecoration>();
        foreach(var part in missing.Item.Parts){
            if(part.Attached!=null)contents.Add(part.Attached);
            if(part.Decorations!=null)contents.AddRange(part.Decorations);
            if(part.Kind!="container")continue;
            var data=Utils.DeserializeObject<ContainerSaveDataProxy>(part.Data);
            if(data.m_SerializedItems!=null)foreach(var gear in data.m_SerializedItems){
                var body=Required(gear.m_SerializedGear,gear.m_PrefabName);
                var state=Utils.DeserializeObject<GearItemSaveDataProxy>(body);
                contents.Add(new(){Key=new(){Kind="gear",Name=gear.m_PrefabName,
                    Id=string.IsNullOrEmpty(state.m_ObjectGuidSerialized)?Guid.NewGuid().ToString("D"):state.m_ObjectGuidSerialized},
                    Item=new(){Body=body}});
            }
            if(data.m_SerializedDecorationItems!=null)foreach(var child in data.m_SerializedDecorationItems){
                var saved=child.m_PlaceableSaveData;
                contents.Add(new(){Key=new(){Kind="placeable",Id=child.m_GUID,Name=saved.m_Name},
                    Item=new(){Body=Required(Utils.SerializeObject(saved),saved.m_Name),Address=saved.m_Addressable?.AssetGUID??"",
                        Scale=new[]{saved.m_Scale.x,saved.m_Scale.y,saved.m_Scale.z},Active=saved.m_ActiveSelf}});
            }
            if(data.m_GearToInstantiateSerialized!=null)foreach(string spawn in data.m_GearToInstantiateSerialized)
                contents.Add(new(){Key=new(){Kind="container-spawn",Name=spawn,Id=Guid.NewGuid().ToString("D")}});
        }
        return contents;
    }
}
