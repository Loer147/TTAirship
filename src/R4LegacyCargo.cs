extern alias Il2Cpp;
using System.Text.Json;
using System.Text.Json.Nodes;
using Il2Cpp;
using Il2CppInterop.Runtime;
using Il2CppTLD.Gameplay;
using Il2CppTLD.OptionalContent;
using Il2CppTLD.PDID;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using static TTAirship.AirshipAsset;

namespace TTAirship;

public sealed partial class Mod
{
    static R4LegacyCargo? legacyRecovery;
}

// Built only for an old manifest whose original still hasn't appeared after scene hydration.
internal sealed class R4LegacyCargo
{
    internal enum Result { Restored,Pending,Removed }
    readonly R4CargoPose[] history;
    readonly SceneSaveGameFormat? sceneData;
    readonly ContainerSaveData[] containers;
    readonly Dictionary<string,string> gear=new(StringComparer.Ordinal);
    readonly Dictionary<string,CustomSpawnedItemSaveData> boxes=new(StringComparer.Ordinal);
    Dictionary<string,List<string>>? prefabKeys;

    internal R4LegacyCargo(string slot,string region,bool readArchive)
    {
        history=readArchive?R4VoyageStore.HistoricalCargo(slot,region).ToArray():Array.Empty<R4CargoPose>();
        string name=GameManager.m_SceneTransitionData?.m_SceneSaveFilenameCurrent??region;
        if(!SaveGameSlots.HasFilenameInSlot(slot,name))name=region;
        if(SaveGameSlots.HasFilenameInSlot(slot,name)){
            if(!SaveGameSlots.TryLoadDataFromSlot<SceneSaveGameFormat>(slot,name,out var data) || data==null)
                throw new R4CargoPayload.CatalogBusy("正在等待原版地区存档。");
            sceneData=data;
        }
        containers=string.IsNullOrEmpty(sceneData?.m_ContainerManagerSerialized)?Array.Empty<ContainerSaveData>():
            Utils.DeserializeObject<ContainerSaveList>(sceneData.m_ContainerManagerSerialized).m_SerializedContainers?.ToArray()??Array.Empty<ContainerSaveData>();
        if(!string.IsNullOrEmpty(sceneData?.m_GearManagerSerialized)){
            var items=Utils.DeserializeObject<GearSaveList>(sceneData.m_GearManagerSerialized).m_SerializedItems;
            if(items!=null)foreach(var row in items){
                if(string.IsNullOrEmpty(row?.m_SearializedGear))continue;
                var data=Utils.DeserializeObject<GearItemSaveDataProxy>(row.m_SearializedGear);
                if(!string.IsNullOrEmpty(data.m_ObjectGuidSerialized))gear[data.m_ObjectGuidSerialized]=row.m_SearializedGear;
            }
        }
        if(!string.IsNullOrEmpty(sceneData?.m_CustomSpawnedItemManagerSerialized)){
            using var json=JsonDocument.Parse(sceneData.m_CustomSpawnedItemManagerSerialized);
            if(json.RootElement.ValueKind==JsonValueKind.Array)foreach(var entry in json.RootElement.EnumerateArray()){
                var box=Utils.DeserializeObject<CustomSpawnedItemSaveData>(entry.GetRawText());
                if(!string.IsNullOrEmpty(box?.m_Guid))boxes[box.m_Guid]=box;
            }
        }
    }

    internal static bool OwnedElsewhere(R4CargoKey key)
    {
        if(string.IsNullOrEmpty(key.Id))return false;
        if(PdidTable.GetGameObject(key.Id)!=null || R4CargoIdentity.RegisteredFurniture(key.Id)!=null)return true;
        var spawned=CustomSpawnedItemManager.s_Items;
        if(spawned!=null)foreach(var item in spawned)if(item!=null && item.Guid==key.Id)return true;
        return false;
    }

    internal bool HasNativeRecordAt(R4CargoPose pose)
    {
        var key=pose.Key;
        if(string.IsNullOrEmpty(key.Id) || StoredInContainer(key.Id))return false;
        var expected=V(pose.LastWorld);
        bool Here(Vector3 point)=>(point-expected).sqrMagnitude<=.35f*.35f;
        if(key.Kind=="gear" && gear.TryGetValue(key.Id,out var body))
            return Here(Utils.DeserializeObject<GearItemSaveDataProxy>(body).m_Position);
        if(key.Kind=="decoration-box" && boxes.TryGetValue(key.Id,out var box))return Here(box.m_Position);
        if(key.Kind=="placeable" && sceneData?.m_PlacementListSerialized is {} places)
            foreach(var item in places)if(item.m_Guid==key.Id)
                return item.m_State==PlacementState.Active && item.m_Serialized!=null && Here(item.m_Serialized.m_Position);
        return false;
    }

    internal Result Recover(R4CargoPose pose,Transform hull,out GameObject? root)
    {
        root=null;
        var key=pose.Key;
        var old=V(pose.LastWorld);
        var pos=hull.TransformPoint(V(pose.Position));
        var rot=hull.rotation*new Quaternion(pose.Rotation[0],pose.Rotation[1],pose.Rotation[2],pose.Rotation[3]);
        if(OptionalContentManager.Instance?.IsReadyToBeUsed!=true)return Result.Pending;
        PlaceableInfoSaveData? place=null;
        if(key.Kind=="placeable" && key.Id.Length>0 && sceneData?.m_PlacementListSerialized is {} placements)
            foreach(var row in placements)if(row.m_Guid==key.Id){place=row;break;}
        // A native placement explicitly removed or taken off the deck must stay removed.
        if(place?.m_State==PlacementState.OnPlayer || StoredInContainer(key.Id))return Result.Removed;
        if(place?.m_State!=PlacementState.Active)place=null;
        if(place?.m_Serialized!=null && (place.m_Serialized.m_Position-old).sqrMagnitude>.35f*.35f)return Result.Removed;

        var originalGear=key.Kind=="gear"?gear.GetValueOrDefault(key.Id):null;
        if(originalGear!=null && (Utils.DeserializeObject<GearItemSaveDataProxy>(originalGear).m_Position-old).sqrMagnitude>.35f*.35f)
            return Result.Removed;
        var box=key.Kind=="decoration-box"?boxes.GetValueOrDefault(key.Id):null;
        if(box!=null && (box.m_Position-old).sqrMagnitude>.35f*.35f)return Result.Removed;
        var older=history.FirstOrDefault(r=>r.Key.Kind==key.Kind && r.Key.Name==key.Name &&
            (key.Id.Length>0?r.Key.Id==key.Id:(V(r.LastWorld)-old).sqrMagnitude<.035f*.035f));
        if((pose.Payload??older?.Payload) is {} saved){
            // Capture failure leaves the previous ship snapshot intact. The native scene
            // then saves the current inventory, including legitimately empty drawers.
            if(originalGear!=null)saved.Body=originalGear;
            if(place?.m_Serialized!=null)saved.Body=Utils.SerializeObject(place.m_Serialized);
            if(box!=null)saved.Body=Utils.SerializeObject(box);
            foreach(var part in saved.Parts.Where(p=>p.Kind=="container")){
                var oldBin=Utils.DeserializeObject<ContainerSaveDataProxy>(part.Data);
                var name=part.Path.Length==0?key.Name:Uri.UnescapeDataString(part.Path.Split('/')[^1].Split('#')[0]);
                var row=FindBin(part.Id,part.Path.Length==0?key.Id:null,name,oldBin.m_Position);
                if(!string.IsNullOrEmpty(row?.m_SearializedContainer))
                    ReplaceBinContents(part,row.m_SearializedContainer);
            }
            if(key.Id.Length>0){pose.Payload=saved;pose.PreferNative=false;return Result.Pending;}
            if(older?.Key is {} numbered && numbered.Id.Length>0){
                if(OwnedElsewhere(numbered) || StoredInContainer(numbered.Id))return Result.Removed;
                root=saved.Restore(numbered,pos,rot);return Result.Restored;
            }
        }
        string? address=place?.m_Serialized?.m_Addressable?.AssetGUID??box?.m_Address?.AssetGUID;
        GameObject? created=null;
        try{
            if(key.InteriorId>0 && key.InteriorId<=R14Interior.Art.Value.Items.Length){
                created=R14Furnishing.Create(key.InteriorId,pos,rot,false);
                if(originalGear!=null){
                    var data=Utils.DeserializeObject<GearItemSaveDataProxy>(originalGear);
                    data.m_Position=pos;data.m_Rotation=rot;R4GearCompat.DeserializeGear(created.GetComponent<GearItem>(),data,false);
                }
            }else if(originalGear!=null){
                var state=Utils.DeserializeObject<GearItemSaveDataProxy>(originalGear);
                state.m_Position=pos;state.m_Rotation=rot;
                created=R4GearCompat.InstantiateAndDeserialize(key.Name,state)?.gameObject
                    ??throw new InvalidDataException("原版物品快照尚未恢复 "+key.Name);
            }else if(box!=null){
                created=CustomSpawnedItemManager.SpawnBigItem(box.m_Address)?.gameObject
                    ??throw new InvalidDataException("原版货箱尚未恢复 "+key.Name);
                box.m_Position=pos;box.m_Rotation=rot;created.GetComponent<CustomSpawnedItem>().Deserialize(box);
            }else{
                if(key.Kind=="gear")created=GearItem.InstantiateGearItem(key.Name)?.gameObject;
                if(created==null && string.IsNullOrEmpty(address)){
                    address=FindPrefab(key,null,ref prefabKeys);
                }
                if(created==null && string.IsNullOrEmpty(address)){
                    if(R4CargoPayload.ScState.LegacyDefinition(key,out var sc)){
                        created=sc.Create(pos,rot);sc.Apply(created);
                    }else{
                        MelonLogger.Msg($"旧飞艇货单已清理：游戏中找不到 {key.Name}。");return Result.Removed;
                    }
                }
                if(created==null){
                    created=Addressables.InstantiateAsync(address,pos,rot,null).WaitForCompletion()
                        ??throw new IOException("物品资源尚未加载 "+key.Name);
                }
            }
            if(key.Kind=="decoration" && !string.IsNullOrEmpty(address))R14Furnishing.RestoreDecoration(created,address,key.Name,key.InteriorId);
            if(!Supports(created,key.Kind))throw new InvalidDataException("原型与旧货单类型不符 "+key.Name);
            if(!string.IsNullOrEmpty(address) && created.GetComponent<DecorationItem>() is {} decor &&
               string.IsNullOrEmpty(decor.GetDecorationPrefab()?.AssetGUID))decor.m_DecorationPrefab=new(address);
            string id=key.Id.Length>0?key.Id:Guid.NewGuid().ToString("D");
            switch(key.Kind){
                case "placeable":
                    var furniture=created.GetComponent<Placeable>();
                    var data=place?.m_Serialized??furniture.Serialize();
                    data.m_Position=pos;data.m_Rotation=rot;data.m_ActiveSelf=true;
                    if(furniture.m_Guid!=id)PlaceableManager.Remove(furniture);
                    R4GearCompat.DeserializePlaceable(furniture,id,data);
                    if(PlaceableManager.GetPlacementState(furniture)==PlacementState.Unregistered)PlaceableManager.Add(furniture);
                    PlaceableManager.SetActive(furniture,true);break;
                case "decoration-box":created.GetComponent<CustomSpawnedItem>().Guid=id;break;
                default:
                    ObjectGuid.MaybeAttachObjectGuidAddOrReplace(created,id);
                    if(created.GetComponent<GearItem>() is {} g)g.m_ObjectGuid=created.GetComponent<ObjectGuid>();
                    break;
            }
            created.transform.SetPositionAndRotation(pos,rot);
            if(key.InteriorId==0)created.name=key.Name;
            else if(created.name!=key.Name)key.Name=created.name;
            RestoreBins(created,pose,box);
            root=created;
            MelonLogger.Msg($"已按旧飞艇货单补回 {key.Name}。");
            return Result.Restored;
        }catch{
            if(created!=null){created.SetActive(false);if(!Addressables.ReleaseInstance(created))UnityEngine.Object.Destroy(created);}
            throw;
        }
    }

    ContainerSaveData? FindBin(string? partId,string? rootId,string name,Vector3 at)
    {
        foreach(var bin in containers)
            if(!string.IsNullOrEmpty(bin.m_Guid) && (bin.m_Guid==partId || bin.m_Guid==rootId))return bin;
        var near=containers.Where(c=>c.m_PrefabName==name && (c.m_Position-at).sqrMagnitude<=.035f*.035f).Take(2).ToArray();
        return near.Length==1?near[0]:null;
    }

    static void ReplaceBinContents(R4CargoPayload.Part part,string current)
    {
        if(part.Decorations is not {Count:>0} older){part.Data=current;return;}
        // Keep full decoration state only for items that vanilla still lists in this box.
        var data=JsonNode.Parse(current)!.AsObject();
        var keep=new List<R4CargoPayload.PackedDecoration>();
        if(data["m_SerializedDecorationItems"] is JsonArray members){
            for(int i=members.Count-1;i>=0;i--){
                var id=(string?)members[i]?["m_GUID"];
                if(!string.IsNullOrEmpty(id) && older.Find(d=>d.Key.Id==id) is {} item){
                    keep.Add(item);members.RemoveAt(i);
                }
            }
        }
        part.Decorations=keep.Count==0?null:keep;
        part.Data=data.ToJsonString();
    }

    bool StoredInContainer(string id)
    {
        if(id.Length==0)return false;
        foreach(var row in containers){
            var json=row.m_SearializedContainer;
            if(json==null || !json.Contains(id,StringComparison.Ordinal))continue;
            var data=Utils.DeserializeObject<ContainerSaveDataProxy>(json);
            if(data.m_SerializedDecorationItems!=null)
                foreach(var d in data.m_SerializedDecorationItems)if(d.m_GUID==id)return true;
            if(data.m_SerializedItems!=null)
                foreach(var g in data.m_SerializedItems)
                    if(g.m_SerializedGear?.Contains(id,StringComparison.Ordinal)==true &&
                       Utils.DeserializeObject<GearItemSaveDataProxy>(g.m_SerializedGear).m_ObjectGuidSerialized==id)return true;
        }
        return false;
    }

    void RestoreBins(GameObject root,R4CargoPose pose,CustomSpawnedItemSaveData? box)
    {
        foreach(var spawn in root.GetComponentsInChildren<PrefabSpawn>(true))spawn.m_SpawnComplete=true;
        var old=V(pose.LastWorld);
        var q=pose.LastRotation;var facing=new Quaternion(q[0],q[1],q[2],q[3]);
        foreach(var bin in root.GetComponentsInChildren<Container>(true)){
            if(!R4CargoPayload.OwnedComponent(root,bin))continue;
            var id=ObjectGuid.MaybeGetGuidFromGameObject(bin.gameObject);
            var relative=Quaternion.Inverse(root.transform.rotation)*(bin.transform.position-root.transform.position);
            var at=old+facing*relative;
            var record=FindBin(box==null?null:id,bin.gameObject==root?pose.Key.Id:null,bin.name,at);
            bin.DestroyAllGear();
            if(bin.m_DecorationItems!=null)foreach(var child in bin.m_DecorationItems.ToArray())
                if(child!=null)bin.DestroyDecoration(child);
            bin.m_GearToInstantiate?.Clear();
            bin.m_StartInspected=bin.m_Inspected=bin.m_RolledSpawnChance=true;bin.m_NotPopulated=false;
            if(!string.IsNullOrEmpty(record?.m_SearializedContainer)){
                var data=Utils.DeserializeObject<ContainerSaveDataProxy>(record.m_SearializedContainer);
                data.m_Position=bin.transform.position;data.m_Rotation=bin.transform.rotation;
                data.m_NotPopulated=false;data.m_RolledSpawnChanceProxy=true;
                R4GearCompat.DeserializeContainer(bin,Utils.SerializeObject(data),new());
            }
        }
    }

    static bool Supports(GameObject go,string kind)=>kind switch {
        "gear"=>go.GetComponent<GearItem>()!=null,"placeable"=>go.GetComponent<Placeable>()!=null,
        "decoration"=>go.GetComponent<DecorationItem>()!=null || go.GetComponent<GearItem>()==null && go.GetComponent<Placeable>()==null,
        "decoration-box"=>go.GetComponent<DropppedDecorationStorageCustomSpawnedItem>()!=null,_=>false};

    internal static string? FindPrefab(R4CargoKey key,string? savedAddress,ref Dictionary<string,List<string>>? prefabKeys,
        Func<GameObject,bool>? compatible=null,string? nativeAddress=null)
    {
        if(OptionalContentManager.Instance?.IsReadyToBeUsed!=true)throw new R4CargoPayload.CatalogBusy("游戏物品目录尚未就绪。");
        bool unresolved=false;
        bool Matches(string address){
            var handle=Addressables.LoadAssetAsync<GameObject>(address);
            try{
                var model=handle.WaitForCompletion()??throw new IOException("物品资源尚未加载 "+key.Name);
                if(!Supports(model,key.Kind))return false;
                if(compatible==null || compatible(model))return true;
                unresolved=true;return false;
            }finally{Addressables.Release(handle);}
        }
        foreach(var address in new[]{savedAddress,nativeAddress,key.Name,key.ScName}.Where(s=>!string.IsNullOrEmpty(s)).Distinct()){
            var lookup=Addressables.LoadResourceLocationsAsync(address!,Il2CppType.Of<GameObject>());
            try{
                var hits=lookup.WaitForCompletion()??throw new IOException("游戏物品目录尚未就绪。");
                if(lookup.Status!=UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded)
                    throw new IOException("游戏物品目录查询失败。");
                int count=hits.Cast<Il2Cpp::Il2CppSystem.Collections.Generic.ICollection<UnityEngine.ResourceManagement.ResourceLocations.IResourceLocation>>().Count;
                if((count>0 && compatible==null) || (count==1 && Matches(address!)))return address;
                if(count>1)unresolved=true;
            }finally{Addressables.Release(lookup);}
        }
        prefabKeys??=ReadPrefabKeys();
        string? match=null;
        foreach(var name in new[]{key.Name,key.ScName}.Where(s=>!string.IsNullOrEmpty(s)).Distinct()){
            if(!prefabKeys.TryGetValue(name!,out var keys))continue;
            foreach(string address in keys){
                if(!Matches(address))continue;
                if(compatible==null)return address;
                if(match!=null && match!=address)throw new R4CargoPayload.CatalogConflict("同名家具存在多个相符原型，保留原记录。");
                match=address;
            }
        }
        if(match==null && unresolved)throw new R4CargoPayload.CatalogConflict("能找到同名家具，但当前版本的组件不匹配，保留原记录。");
        return match;
    }

    static Dictionary<string,List<string>> ReadPrefabKeys()
    {
        var result=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
        var entries=Addressables.ResourceLocators.GetEnumerator();
        var cursor=entries.Cast<Il2Cpp::Il2CppSystem.Collections.IEnumerator>();
        while(cursor.MoveNext()){
            var locator=entries.Current;
            var map=locator.TryCast<ResourceLocationMap>();
            if(map==null)continue;
            foreach(var pair in map.Locations){
                string key=pair.Key.ToString();
                if(!Guid.TryParseExact(key,"N",out _))continue;
                var locations=pair.Value;
                int count=locations.Cast<Il2Cpp::Il2CppSystem.Collections.Generic.ICollection<UnityEngine.ResourceManagement.ResourceLocations.IResourceLocation>>().Count;
                for(int i=0;i<count;i++){
                    var loc=locations[i];
                    if(!loc.InternalId.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase))continue;
                    string name=Path.GetFileNameWithoutExtension(loc.InternalId);
                    if(!result.TryGetValue(name,out var keys))result[name]=keys=new();
                    if(!keys.Contains(key))keys.Add(key);
                }
            }
        }
        if(result.Count==0)throw new IOException("游戏物品目录尚未就绪。");
        return result;
    }
}
