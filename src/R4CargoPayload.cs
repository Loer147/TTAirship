extern alias Il2Cpp;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Il2Cpp;
using Il2CppTLD.Gameplay;
using Il2CppTLD.PDID;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;
using UnityEngine.AddressableAssets;
using NativeGearList = Il2Cpp::Il2CppSystem.Collections.Generic.List<Il2Cpp.GearItem>;
using UObject = UnityEngine.Object;

namespace TTAirship;

// The scene materializes these objects while the hull is present. The save belongs to the hull.
internal sealed partial class R4CargoPayload
{
    public string Body {get;set;}="";
    public string Address {get;set;}="";
    public float[] Scale {get;set;}=new[]{1f,1f,1f};
    public bool Active {get;set;}=true;
    public List<Part> Parts {get;set;}=new();
    public ScState? ScPlus {get;set;}

    public sealed class Part
    {
        public string Kind {get;set;}="";
        public string Path {get;set;}="";
        public string Id {get;set;}="";
        public string Data {get;set;}="";
        public List<PackedDecoration>? Decorations {get;set;}
        public PackedDecoration? Attached {get;set;}
        internal Container? RestoredContainer;
    }

    public sealed class PackedDecoration
    {
        public R4CargoKey Key {get;set;}=new();
        public R4CargoPayload Item {get;set;}=new();
    }

    internal static bool IsLiveSlotOccupant(GearItem? gear)
    {
        if(gear==null || gear.gameObject==null || gear.m_InPlayerInventory || gear.IsInsideContainer() ||
           gear.m_IsInSatchel || gear.IsMarkedForNextUpdateDestroy())
            return false;
        if(gear.m_CookingPotItem is {} dummy && dummy.IsDummyPot()){
            if(!dummy.gameObject.activeInHierarchy)return false;
            var food=dummy.m_GearItemBeingCooked;
            if(food==null)return !string.IsNullOrEmpty(dummy.m_GearItemGUIDFromDeserialize);
            return food.gameObject!=null && !food.m_InPlayerInventory && !food.IsInsideContainer() &&
                !food.m_IsInSatchel && !food.IsMarkedForNextUpdateDestroy();
        }
        return gear.gameObject.activeInHierarchy;
    }

    internal static R4CargoPayload Capture(GameObject root,R4CargoKey key)
        => Capture(root,key,new HashSet<int>());

    static R4CargoPayload Capture(GameObject root,R4CargoKey key,HashSet<int> ancestors)
    {
        if(!ancestors.Add(root.GetInstanceID()))throw new InvalidDataException("柜内装饰出现循环包含");
        try {
            var scale=root.transform.localScale;
            var copy=new R4CargoPayload {Scale=new[]{scale.x,scale.y,scale.z}, Active=root.activeSelf,
                ScPlus=key.InteriorId==0 && root.GetComponent<DecorationItem>()!=null?ScState.Read(root):null};
            // Give a hidden ingredient its stable ID before the pot serializes that reference.
            copy.Collect<CookingPotItem>(root,"cooking",_=>"cooking",(part,pot)=>CaptureCooking(part,pot,ancestors));
            switch(key.Kind){
                case "gear":
                    var gear=root.GetComponent<GearItem>();
                    copy.Body=Required(gear.SerializeToString(),key.Name);
                    copy.Address=gear.GearItemData?.m_PrefabReference?.AssetGUID??"";
                    break;
                case "placeable":
                    var furniture=root.GetComponent<Placeable>().Serialize();
                    copy.Body=Required(Utils.SerializeObject(furniture),key.Name);
                    copy.Address=furniture.m_Addressable?.AssetGUID??"";
                    if(key.InteriorId==0 && string.IsNullOrEmpty(copy.Address) && copy.ScPlus==null)
                        copy.Address=Required(DecorationAddress(root),key.Name+" 缺少家具预制件");
                    break;
                case "decoration-box":
                    var box=root.GetComponent<DropppedDecorationStorageCustomSpawnedItem>().Serialize();
                    copy.Body=Required(Utils.SerializeObject(box),key.Name);
                    copy.Address=Required(box.m_Address?.AssetGUID,key.Name);
                    break;
                case "decoration":
                    if(key.InteriorId==0 && copy.ScPlus==null)copy.Address=Required(DecorationAddress(root),key.Name);
                    break;
                default: throw new InvalidDataException("未知艇载物资类型 "+key.Kind);
            }
            copy.Collect<Container>(root,"container",c=>c.Serialize(),(part,c)=>CaptureContents(part,c,ancestors));
            copy.Collect<GearPlacePoint>(root,"slot",_=>"slot",(part,point)=>{
                var gear=point.GetPlacedGear();
                if(!IsLiveSlotOccupant(gear))return;
                if(gear.m_CookingPotItem is {} dummy && (dummy.IsDummyPot() || gear.m_DisableSerialization)){
                    var food=dummy.m_GearItemBeingCooked;
                    if(food==null){
                        if(!string.IsNullOrEmpty(dummy.m_GearItemGUIDFromDeserialize))
                            throw new InvalidDataException("等待炉眼食材恢复");
                        return;
                    }
                    if(!R4CargoIdentity.TryReadKeyForRemoval(food.gameObject,out var foodKey) || foodKey.Kind!="gear")
                        throw new InvalidDataException("无法保存炉眼食材 "+food.name);
                    if(string.IsNullOrEmpty(foodKey.Id)){
                        foodKey.Id=Guid.NewGuid().ToString("D");
                        ObjectGuid.MaybeAttachObjectGuidAddOrReplace(food.gameObject,foodKey.Id);
                    }
                    food.m_ObjectGuid=food.GetComponent<ObjectGuid>();
                    if(food.m_ObjectGuid==null || ObjectGuid.MaybeGetGuidFromGameObject(food.gameObject)!=foodKey.Id)
                        throw new InvalidDataException("炉眼食材的存档身份未登记 "+food.name);
                    var dummyJson=dummy.Serialize();
                    if(!string.IsNullOrEmpty(dummyJson))part.Data="dummy:"+dummyJson;
                    var capturedFood=Capture(food.gameObject,foodKey,ancestors);
                    capturedFood.Active=true;
                    part.Attached=new(){Key=foodKey,Item=capturedFood};
                    return;
                }
                if(!R4CargoIdentity.TryDescribe(gear.gameObject,true,out var childKey) || childKey.Kind!="gear")
                    throw new InvalidDataException("无法保存设备槽中的物品 "+gear.name);
                part.Attached=new(){Key=childKey,Item=Capture(gear.gameObject,childKey,ancestors)};
            });
            copy.Collect<CuringStorage>(root,"cure",c=>c.enabled?NativeJson(c.SerializeCuringStorage()):null);
            copy.Collect<FramedPhoto>(root,"photo",c=>NativeJson(c.Serialize()));
            copy.Collect<Fire>(root,"fire",c=>c.Serialize());
            copy.Collect<WaterSource>(root,"water",c=>c.Serialize());
            copy.Collect<OpenClose>(root,"open",c=>c.Serialize());
            copy.Collect<BreakDown>(root,"breakdown",c=>c.Serialize());
            copy.Collect<Lock>(root,"lock",c=>c.Serialize());
            copy.Collect<SmashableItem>(root,"smash",c=>c.Serialize());
            copy.Collect<Harvestable>(root,"harvest",c=>c.Serialize());
            copy.Collect<BrokenDecorationInteraction>(root,"broken",c=>c.m_State.ToString());
            return copy;
        } finally {ancestors.Remove(root.GetInstanceID());}
    }

    internal static string EffectivePlaceableAddress(R4CargoPayload? payload)
    {
        if(payload==null)return "";
        if(!string.IsNullOrEmpty(payload.Address))return payload.Address;
        if(!string.IsNullOrEmpty(payload.Body)){
            try{return Utils.DeserializeObject<PlaceableSaveData>(payload.Body)?.m_Addressable?.AssetGUID??"";}
            catch{return "";}
        }
        return "";
    }

    internal static bool HasStoredCargoContents(R4CargoPayload? payload)
    {
        if(payload==null)return true;
        if(!string.IsNullOrEmpty(payload.Body)){
            try{if(Utils.DeserializeObject<PlaceableSaveData>(payload.Body)?.m_InProgress!=null)return true;}
            catch{return true;}
        }
        foreach(var part in payload.Parts){
            if(part.Attached!=null || part.Decorations is {Count:>0} || part.Kind=="fire")return true;
            if(part.Kind=="container"){
                if(string.IsNullOrEmpty(part.Data))continue;
                try{
                    var data=Utils.DeserializeObject<ContainerSaveDataProxy>(part.Data);
                    if(data==null || data.m_SerializedItems is {Count:>0} ||
                       data.m_SerializedDecorationItems is {Count:>0} || data.m_GearToInstantiateSerialized is {Count:>0})
                        return true;
                }catch{return true;}
            }else if(part.Kind=="cure"){
                if(string.IsNullOrEmpty(part.Data))continue;
                try{
                    var state=Utils.DeserializeObject<CuringStorageState>(part.Data);
                    if(state==null || state.m_CuringItems is {Count:>0} || state.m_SaltStorage.m_Units>0)return true;
                }catch{return true;}
            }
        }
        return false;
    }

    internal static bool HasCustomPhoto(R4CargoPayload? payload)
    {
        if(payload==null)return false;
        foreach(var part in payload.Parts){
            if(part.Kind!="photo" || string.IsNullOrEmpty(part.Data))continue;
            try{if(!string.IsNullOrEmpty(Utils.DeserializeObject<FramedPhotoState>(part.Data)?.m_PhotoID))return true;}
            catch{}
        }
        return false;
    }

    internal static bool LiveObjectHasStoredContents(GameObject? root)
    {
        if(root==null || ContainsWaitingBin(root))return true;
        try{
            if(root.GetComponent<Placeable>() is {} pl && pl!=null && pl.Serialize()?.m_InProgress!=null)return true;
            foreach(var g in root.GetComponentsInChildren<GearItem>(true))if(g!=null && g.gameObject!=root)return true;
            foreach(var p in root.GetComponentsInChildren<Placeable>(true))if(p!=null && p.gameObject!=root)return true;
            foreach(var d in root.GetComponentsInChildren<DecorationItem>(true))
                if(d!=null && d.gameObject!=root && !OwnedComponent(root,d))return true;
            foreach(var pot in root.GetComponentsInChildren<CookingPotItem>(true))
                if(pot!=null && OwnedComponent(root,pot) &&
                   (pot.m_GearItemBeingCooked!=null || !string.IsNullOrEmpty(pot.m_GearItemGUIDFromDeserialize)))return true;
            foreach(var bin in root.GetComponentsInChildren<Container>(true))
                if(bin!=null && OwnedComponent(root,bin) &&
                   (bin.m_Items is {Count:>0} || bin.m_DecorationItems is {Count:>0} || bin.m_GearToInstantiate is {Count:>0}))return true;
            foreach(var pt in root.GetComponentsInChildren<GearPlacePoint>(true))
                if(pt!=null && OwnedComponent(root,pt) && IsLiveSlotOccupant(pt.GetPlacedGear()))return true;
            foreach(var cs in root.GetComponentsInChildren<CuringStorage>(true))
                if(cs!=null && OwnedComponent(root,cs) && cs.enabled &&
                   (cs.m_State?.m_CuringItems is {Count:>0} || (cs.m_State!=null && cs.m_State.m_SaltStorage.m_Units>0) ||
                    cs.m_AddedSalt is {Count:>0} || cs.m_NewItems is {Count:>0}))return true;
            foreach(var fp in root.GetComponentsInChildren<FramedPhoto>(true))
                if(fp!=null && OwnedComponent(root,fp) && !string.IsNullOrEmpty(fp.m_State?.m_PhotoID))return true;
            foreach(var f in root.GetComponentsInChildren<Fire>(true))
                if(f!=null && OwnedComponent(root,f))return true;
            return false;
        }catch{return true;}
    }

    static string Required(string? data,string name)=>!string.IsNullOrEmpty(data)?data:
        throw new InvalidDataException("无法序列化或重建艇载物资 "+name);
    static string? NativeJson(Il2Cpp::Il2CppSystem.Object? state)=>state==null?null:Utils.SerializeObject(state);
    static string DecorationAddress(GameObject root)=>root.GetComponent<DecorationItem>()?.GetDecorationPrefab()?.AssetGUID??"";

    // Use the prefab hierarchy, with an ordinal for like-named siblings. A runtime item
    // set on a cabinet (or inside a drawer) is saved by its own owner.
    internal static string PathOf(Transform root,Transform child)
    {
        var elements=new Stack<string>();
        for(var node=child;node!=root;node=node.parent){
            var parent=node.parent;
            if(parent==null)throw new InvalidDataException("部件已离开家具");
            int ordinal=0;
            for(int i=0;i<node.GetSiblingIndex();i++)if(parent.GetChild(i).name==node.name)ordinal++;
            elements.Push(Uri.EscapeDataString(node.name)+"#"+ordinal);
        }
        return string.Join("/",elements);
    }
    internal static bool OwnedComponent(GameObject root,Component component)
    {
        for(var t=component.transform;t!=root.transform;t=t.parent){
            if(t==null)return false;
            if(t.GetComponent<GearItem>()!=null || t.GetComponent<Placeable>()!=null ||
               t.GetComponent<DropppedDecorationStorageCustomSpawnedItem>()!=null)return false;
            if(t.GetComponent<DecorationItem>() is {} d &&
               (d.DecorationParent!=null || t.parent?.GetComponentInParent<Container>()?.m_DecorationItems?.Contains(d)==true))
                return false;
        }
        return true;
    }
    void Collect<T>(GameObject root,string kind,Func<T,string?> serialize,Action<Part,T>? extra=null) where T:Component
    {
        foreach(var c in root.GetComponentsInChildren<T>(true)){
            if(!OwnedComponent(root,c))continue;
            var data=serialize(c);
            if(string.IsNullOrEmpty(data)){
                if(kind=="container")throw new InvalidDataException("货柜快照为空 "+c.name);
                continue;
            }
            var part=new Part {Kind=kind,Path=PathOf(root.transform,c.transform),
                Id=ObjectGuid.MaybeGetGuidFromGameObject(c.gameObject)??"", Data=data};
            if(Parts.Any(p=>p.Path==part.Path&&p.Kind==kind))throw new InvalidDataException("同一节点含多份 "+kind+" 组件");
            extra?.Invoke(part,c);
            Parts.Add(part);
        }
    }

    static void CaptureContents(Part part,Container container,HashSet<int> ancestors)
    {
        AddPendingToSnapshot(part,container);
        if(container.m_DecorationItems==null || container.m_DecorationItems.Count==0)return;
        var state=Utils.DeserializeObject<ContainerSaveDataProxy>(part.Data);
        foreach(var decoration in container.m_DecorationItems){
            if(decoration==null)continue;
            var go=decoration.gameObject;
            // 2.60 Container.Serialize takes the GUID from Placeable.m_Guid, even when
            // the cargo root's primary identity is supplied by another component.
            var nativePlacement=go.GetComponent<Placeable>();
            string? nativeGuid=nativePlacement?.m_Guid;
            if(!R4CargoIdentity.TryReadKeyForRemoval(go,out var key))
                throw new InvalidDataException("读不到柜内装饰身份 "+go.name);
            if(string.IsNullOrEmpty(key.Id)){
                key.Id=Guid.NewGuid().ToString("D");
                ObjectGuid.MaybeAttachObjectGuidAddOrReplace(go,key.Id);
                if(nativePlacement!=null && key.Kind=="placeable")nativePlacement.m_Guid=key.Id;
            }
            bool awaiting=PendingMemberOf(container,decoration,key.Id);
            if(!awaiting && part.Decorations?.Any(row=>row.Key.Id==key.Id)==true)
                throw new InvalidDataException("同一货柜的装饰身份重复 "+key.Id);
            if(!awaiting)
                (part.Decorations??=new()).Add(new(){Key=key,Item=Capture(go,key,ancestors)});
            // Native container decorations only store a placement proxy. This record
            // replaces that one entry with its full state (including salted food/photos).
            var list=state.m_SerializedDecorationItems;
            if(nativePlacement!=null && list!=null)for(int i=0;i<list.Count;i++){
                if(!string.Equals(list[i]?.m_GUID??"",nativeGuid??"",StringComparison.Ordinal))continue;
                list.RemoveAt(i);break;
            }
        }
        part.Data=Required(Utils.SerializeObject(state),container.name);
    }

    internal GameObject Restore(R4CargoKey key,Vector3 pos,Quaternion rot,GearPlacePoint? socket=null)
    {
        if(string.IsNullOrWhiteSpace(key.Id))throw new InvalidDataException("艇载物资缺少稳定身份 "+key.Name);
        var originalPosition=pos;
        if(R14Furnishing.LegacyFurniture(key,this)){
            var pose=new R4CargoPose{Key=key,Payload=this,Position=new[]{pos.x,pos.y,pos.z},Rotation=new[]{rot.x,rot.y,rot.z,rot.w}};
            R14Furnishing.UpgradeFittedPose(pose);
            pos=AirshipAsset.V(pose.Position);
            rot=new Quaternion(pose.Rotation[0],pose.Rotation[1],pose.Rotation[2],pose.Rotation[3]);
        }
        var existing=R4CargoIdentity.TryFindSaved(key);
        if(existing==null && R14Furnishing.UsesCatalogPlaceable(key.InteriorId) && !string.IsNullOrEmpty(key.Id)){
            var legacyExisting=PdidTable.GetGameObject(key.Id);
            if(legacyExisting!=null && legacyExisting.activeInHierarchy &&
               legacyExisting==R4CargoIdentity.Root(legacyExisting) &&
               legacyExisting.GetComponent<Placeable>()==null &&
               (legacyExisting.transform.position-originalPosition).sqrMagnitude<=.25f){
                var decor=legacyExisting.GetComponent<DecorationItem>();
                bool stored=decor!=null && (GameManager.GetInventoryComponent()?.DecorationInInventory(decor)==true ||
                    legacyExisting.GetComponentInParent<Container>()?.m_DecorationItems?.Contains(decor)==true);
                if(!stored)existing=legacyExisting;
            }
        }
        if(existing!=null){
            if((existing.transform.position-originalPosition).sqrMagnitude>.25f)
                throw new InvalidDataException("同一物资仍在另一位置 "+key.Name);
            if(R14Furnishing.IsOldFittedModel(existing,key))
                return R14Furnishing.ReplaceFittedModel(existing,new(){Key=key,Payload=this},pos,rot);
            ApplyToExisting(existing,key,pos,rot,socket);
            return existing;
        }
        if(key.Kind=="placeable" && R4CargoIdentity.HasCompetingPlaceableRecord(key.Id))
            throw new InvalidDataException("家具身份已被背包、容器或场景占用 "+key.Name);
        if(PdidTable.GetGameObject(key.Id)!=null){
            if(key.InteriorId>0)Mod.EvictStrayScGhostForRestore(key);
            if(PdidTable.GetGameObject(key.Id)!=null)
                throw new InvalidDataException("需先释放原有物资身份 "+key.Name);
        }

        GameObject? created=null;
        try {
            if(key.InteriorId!=0){
                created=R14Furnishing.Create(key.InteriorId,pos,rot,false,Mod.TakePreparedFurniture(key.InteriorId,key.Id));
                ApplyToExisting(created,key,pos,rot,socket);
                return created;
            }
            switch(key.Kind){
                case "gear": created=RestoreGearObject(key,pos,rot,socket);break;
                case "placeable": created=RestorePlaceableObject(key,pos,rot);break;
                case "decoration-box": created=RestoreDecorationBoxObject(key,pos,rot);break;
                case "decoration": created=RestoreDecorationObject(pos,rot);break;
                default: throw new InvalidDataException("未知艇载物资类型 "+key.Kind);
            }
            if(created==null)throw new InvalidDataException("找不到艇载物资原型 "+key.Name);
            Finish(created,key,pos,rot);
            return created;
        } catch {
            if(created!=null)DiscardCreated(created);
            throw;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    GameObject? RestoreGearObject(R4CargoKey key,Vector3 pos,Quaternion rot,GearPlacePoint? socket)
    {
        var gear=GearData(pos,rot,socket);
        var instance=string.IsNullOrEmpty(Address)
            ?R4GearCompat.InstantiateAndDeserialize(key.Name,gear)
            :R4GearCompat.InstantiateAndDeserialize(new AssetReference(Address),gear);
        return instance?.gameObject;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    GameObject? RestorePlaceableObject(R4CargoKey key,Vector3 pos,Quaternion rot)
    {
        var furniture=Utils.DeserializeObject<PlaceableSaveData>(Body);
        furniture.m_Position=pos;furniture.m_Rotation=rot;
        // Unity scene furniture can have the decoration's address on a different component.
        if(furniture.m_Addressable==null || string.IsNullOrEmpty(furniture.m_Addressable.AssetGUID)){
            var go=ScPlus!=null?ScPlus.Create(pos,rot):Instantiate(Address,pos,rot);
            ApplyFurniture(go,key,furniture);
            return go;
        }
        Placeable? created;
        bool prevDeserializing=PlaceableManager.s_IsDeserializing;
        PlaceableManager.s_IsDeserializing=true;
        try{
            created=R4GearCompat.FindOrCreatePlaceable(key.Id,furniture);
        }finally{
            PlaceableManager.s_IsDeserializing=prevDeserializing;
        }
        if(created==null)return null;
        CompletePlaceableRegistration(created,key.Id,furniture.m_ActiveSelf);
        return created.gameObject;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    GameObject? RestoreDecorationBoxObject(R4CargoKey key,Vector3 pos,Quaternion rot)
    {
        var box=Utils.DeserializeObject<CustomSpawnedItemSaveData>(Body);
        box.m_Position=pos;box.m_Rotation=rot;
        var custom=CustomSpawnedItemManager.SpawnBigItem(box.m_Address);
        var go=custom?.gameObject;
        if(go!=null){box.m_Guid=key.Id;custom!.Deserialize(box);}
        return go;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    GameObject RestoreDecorationObject(Vector3 pos,Quaternion rot)
        =>ScPlus!=null?ScPlus.Create(pos,rot):Instantiate(Address,pos,rot);

    static void DiscardCreated(GameObject root)
    {
        root.SetActive(false);
        if(!Addressables.ReleaseInstance(root))UObject.Destroy(root);
    }

    static GameObject Instantiate(string address,Vector3 pos,Quaternion rot)
    {
        var handle=new AssetReference(Required(address,"装饰预制件")).InstantiateAsync(pos,rot,null);
        return handle.WaitForCompletion()??throw new InvalidDataException("无法实例化 "+address);
    }
    static void RemoveStrayPlaceableHandles(Placeable p,string keepId)
    {
        var registry=PlaceableManager.s_Placeables;
        if(registry==null)return;
        List<string>? stale=null;
        foreach(var k in registry.Keys){
            if(string.IsNullOrEmpty(k) || k==keepId)continue;
            if(registry[k]?.m_Handle==p)(stale??=new()).Add(k);
        }
        if(stale!=null)foreach(var k in stale)registry.Remove(k);
    }

    internal static void PurgePlaceableRegistration(Placeable p,string targetId)
    {
        var registry=PlaceableManager.s_Placeables;
        if(!string.IsNullOrEmpty(p.m_Guid) && p.m_Guid!=targetId){
            string tempGuid=p.m_Guid;
            if(registry!=null && registry.ContainsKey(tempGuid) && registry[tempGuid]?.m_Handle==p)
                registry.Remove(tempGuid);
            p.m_Guid="";
        }
        RemoveStrayPlaceableHandles(p,targetId);
    }

    internal static void CompletePlaceableRegistration(Placeable p,string targetId,bool active)
    {
        RemoveStrayPlaceableHandles(p,targetId);
        p.m_Invalidated=false;
        p.m_Guid=targetId;
        if(ObjectGuid.MaybeGetGuidFromGameObject(p.gameObject)!=targetId)
            ObjectGuid.MaybeAttachObjectGuidAddOrReplace(p.gameObject,targetId);
        var registry=PlaceableManager.s_Placeables;
        if(registry!=null && registry.ContainsKey(targetId)){
            var info=registry[targetId];
            if(info!=null && (info.m_State==PlacementState.OnPlayer || (info.m_Handle!=null && info.m_Handle!=p)))
                throw new InvalidDataException("家具身份已被背包、容器或场景占用 "+targetId);
            if(info==null || info.m_Handle!=p || (info.m_State!=PlacementState.Active && info.m_State!=PlacementState.Inactive))
                registry.Remove(targetId);
        }
        if(R4CargoIdentity.ReadPlacementState(p,out bool mine)==PlacementState.Unregistered || !mine){
            PlaceableManager.Add(p);
            if(!active)PlaceableManager.SetActive(p,false);
        }else{
            PlaceableManager.SetActive(p,active);
        }
    }

    static void ApplyFurniture(GameObject go,R4CargoKey key,PlaceableSaveData data)
    {
        var p=go.GetComponent<Placeable>()??throw new InvalidDataException("家具预制件缺少 Placeable "+key.Name);
        if(R4CargoIdentity.HasCompetingPlaceableRecord(key.Id,p))
            throw new InvalidDataException("家具身份已被背包、容器或场景占用 "+key.Name);
        PurgePlaceableRegistration(p,key.Id);
        p.m_Invalidated=false;R4GearCompat.DeserializePlaceable(p,key.Id,data);
        CompletePlaceableRegistration(p,key.Id,data.m_ActiveSelf);
    }

    internal void ApplyToExisting(GameObject root,R4CargoKey key,Vector3 pos,Quaternion rot,GearPlacePoint? socket=null)
    {
        switch(key.Kind){
            case "gear": ApplyExistingGear(root,pos,rot,socket);break;
            case "placeable": ApplyExistingPlaceable(root,key,pos,rot);break;
            case "decoration-box": ApplyExistingDecorationBox(root,pos,rot);break;
        }
        Finish(root,key,pos,rot);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void ApplyExistingGear(GameObject root,Vector3 pos,Quaternion rot,GearPlacePoint? socket)
        =>R4GearCompat.DeserializeGear(root.GetComponent<GearItem>(),GearData(pos,rot,socket),false);

    [MethodImpl(MethodImplOptions.NoInlining)]
    void ApplyExistingPlaceable(GameObject root,R4CargoKey key,Vector3 pos,Quaternion rot)
    {
        var furniture=Utils.DeserializeObject<PlaceableSaveData>(Body);
        furniture.m_Position=pos;furniture.m_Rotation=rot;ApplyFurniture(root,key,furniture);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void ApplyExistingDecorationBox(GameObject root,Vector3 pos,Quaternion rot)
    {
        var box=Utils.DeserializeObject<CustomSpawnedItemSaveData>(Body);
        box.m_Position=pos;box.m_Rotation=rot;root.GetComponent<DropppedDecorationStorageCustomSpawnedItem>().Deserialize(box);
    }
    void Finish(GameObject root,R4CargoKey key,Vector3 pos,Quaternion rot)
    {
        if(key.Kind=="decoration" && Address.Length>0)R14Furnishing.RestoreDecoration(root,Address,key.Name,key.InteriorId);
        else if(key.InteriorId>0 && R14Interior.HasLayout(key.InteriorId) && R14Furnishing.EffectiveWallFlag(R14Interior.Get(key.InteriorId)))
            R14Furnishing.RestoreDecoration(root,Address.Length>0?Address:R14Interior.Get(key.InteriorId).Address,key.Name,key.InteriorId);
        if(key.InteriorId>0 && R14VanillaMigration.TryGet(key.InteriorId,out var mig) && mig!=null &&
           mig.ClearNewContainer && !Parts.Any(p=>p.Kind=="container"))
            R14Furnishing.ClearEmptyNewContainer(root);
        root.transform.SetPositionAndRotation(pos,rot);
        root.transform.localScale=new Vector3(Scale[0],Scale[1],Scale[2]);
        root.name=key.Name;
        root.SetActive(Active);
        if(key.Kind is "gear" or "decoration"){
            if(ObjectGuid.MaybeGetGuidFromGameObject(root)!=key.Id)ObjectGuid.MaybeAttachObjectGuidAddOrReplace(root,key.Id);
            if(key.Kind=="gear"){
                var gi=root.GetComponent<GearItem>();
                gi.m_ObjectGuid=root.GetComponent<ObjectGuid>();
                if(Active)gi.ToggleColliders(true);
            }
        }
        ScPlus?.Apply(root);
        // Validate every destination before applying any container contents.
        // The old vanity carried a hidden kitchen donor's broken decorative door.
        // Its four separate storage paths still resolve on the residential vanity.
        var targets=Parts.Where(p=>!(key.InteriorId==91 && p.Kind=="broken" && p.Path=="OBJ_KitchenCabinetDoorA#0"))
            .Select(part=>(part,target:Resolve(root.transform,part.Path))).ToArray();
        // Restore fire fuel and time before a pot's native deserializer reads its fire.
        foreach(var (part,target) in targets.Where(t=>t.part.Kind=="fire"))RestorePart(part,target.gameObject);
        foreach(var (part,target) in targets.Where(t=>t.part.Kind!="fire")){
            if(key.InteriorId==2 && part.Kind=="broken")part.Data=nameof(BrokenDecorationState.Repaired);
            RestorePart(part,target.gameObject);
        }
        root.transform.SetPositionAndRotation(pos,rot);
    }
    static Transform Resolve(Transform root,string path)
    {
        if(path.Length==0)return root;
        foreach(var segment in path.Split('/')){
            int hash=segment.LastIndexOf('#');
            string name=Uri.UnescapeDataString(segment[..hash]);int index=int.Parse(segment[(hash+1)..]);
            Transform? match=null;
            for(int i=0;i<root.childCount;i++){
                var candidate=root.GetChild(i);
                if(candidate.name==name && index--==0){match=candidate;break;}
            }
            root=match??throw new InvalidDataException("家具子部件缺失 "+path);
        }
        return root;
    }

    static readonly HashSet<string> cosmeticPartWarnings=new(StringComparer.Ordinal);
    internal static Action<string> DiagnosticWarning=msg=>MelonLogger.Warning(msg);
    internal static bool IsCosmeticPart(string kind)=>kind is "photo" or "open" or "smash" or "broken";
    internal static void ReportCosmeticPartSkip(string objectName,string kind,Exception ex)
    {
        string token=kind+"/"+ex.GetType().FullName+"/"+ex.Message;
        if(cosmeticPartWarnings.Add(token))
            DiagnosticWarning($"飞艇部件外观状态恢复已跳过（不影响主体家具与容器物资）：{objectName} [{kind}] — {ex.GetType().Name}: {ex.Message}");
    }
    internal static void RunPartWithIsolation(string kind,string objectName,Action action)
    {
        if(IsCosmeticPart(kind)){
            try{action();}
            catch(Exception ex){ReportCosmeticPartSkip(objectName,kind,ex);}
            return;
        }
        action();
    }

    static void RestorePart(Part part,GameObject go)
    {
        var pose=go.transform;Vector3 pos=pose.position;Quaternion rot=pose.rotation;
        switch(part.Kind){
            case "container": RestoreContainerPart(part,go,pos,rot);break;
            case "slot": RestoreSlotPart(part,go);break;
            case "cooking": RestoreCookingPart(part,go);break;
            case "cure": RestoreCurePart(part,go);break;
            case "photo": RunPartWithIsolation(part.Kind,go.name,()=>RestorePhotoPart(part,go));break;
            case "open": RunPartWithIsolation(part.Kind,go.name,()=>RestoreOpenPart(part,go));break;
            case "lock": RestoreLockPart(part,go);break;
            case "fire": RestoreFirePart(part,go);break;
            case "water": RestoreWaterPart(part,go);break;
            case "breakdown": RestoreBreakdownPart(part,go);break;
            case "smash": RunPartWithIsolation(part.Kind,go.name,()=>RestoreSmashPart(part,go));break;
            case "harvest": RestoreHarvestPart(part,go);break;
            case "broken": RunPartWithIsolation(part.Kind,go.name,()=>RestoreBrokenPart(part,go));break;
            default:throw new InvalidDataException("未知家具状态 "+part.Kind);
        }
        pose.SetPositionAndRotation(pos,rot);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RestoreContainerPart(Part part,GameObject go,Vector3 pos,Quaternion rot)
    {
        bool prevCuringPose=Mod.hydratingCabinCuringPose;
        Mod.hydratingCabinCuringPose=false;
        try{RestoreContainer(go.GetComponent<Container>(),part,pos,rot);}
        finally{Mod.hydratingCabinCuringPose=prevCuringPose;}
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RestoreSlotPart(Part part,GameObject go)
        =>RestoreSlot(go.GetComponent<GearPlacePoint>(),part.Attached,part.Data);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RestoreCookingPart(Part part,GameObject go)
        =>RestoreCooking(go.GetComponent<CookingPotItem>(),part.Attached);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RestoreCurePart(Part part,GameObject go)
    {
        var curing=go.GetComponent<CuringStorage>();
        var salt=Utils.DeserializeObject<CuringStorageState>(part.Data);
        if(!string.IsNullOrEmpty(curing.m_State?.m_GUID))salt.m_GUID=curing.m_State.m_GUID;
        curing.DeserializeCuringStorage(salt);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RestorePhotoPart(Part part,GameObject go)
    {
        var frame=go.GetComponent<FramedPhoto>();
        var photo=Utils.DeserializeObject<FramedPhotoState>(part.Data);
        if(!string.IsNullOrEmpty(frame.m_State?.m_GUID))photo.m_GUID=frame.m_State.m_GUID;
        frame.Deserialize(photo);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RestoreOpenPart(Part part,GameObject go)
        =>go.GetComponent<OpenClose>().Deserialize(part.Data);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RestoreLockPart(Part part,GameObject go)
        =>go.GetComponent<Lock>().Deserialize(part.Data);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RestoreFirePart(Part part,GameObject go)
    {
        if(!string.IsNullOrEmpty(part.Id)){
            int layoutId=0;
            for(var t=go.transform;t!=null;t=t.parent){
                int id=R14Furnishing.LayoutId(t.gameObject);
                if(id>0){layoutId=id;break;}
            }
            if(layoutId>0 && PdidTable.GetGameObject(part.Id) is {} existing && existing!=go){
                Mod.EvictStrayScGhostForRestore(new R4CargoKey{Id=part.Id,InteriorId=layoutId,Name=go.name});
            }
            var owner=PdidTable.GetGameObject(part.Id);
            if(owner==null || owner==go){
                if(ObjectGuid.MaybeGetGuidFromGameObject(go)!=part.Id)
                    ObjectGuid.MaybeAttachObjectGuidAddOrReplace(go,part.Id);
            }
        }
        go.GetComponent<Fire>().Deserialize(part.Data);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RestoreWaterPart(Part part,GameObject go)
        =>go.GetComponent<WaterSource>().Deserialize(part.Data);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RestoreBreakdownPart(Part part,GameObject go)
    {
        var bd=go.GetComponent<BreakDown>();
        if(bd==null)return;
        bd.Deserialize(part.Data);bd.m_PostLoadBreakdown=false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RestoreSmashPart(Part part,GameObject go)
        =>go.GetComponent<SmashableItem>().Deserialize(part.Data);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RestoreHarvestPart(Part part,GameObject go)
        =>go.GetComponent<Harvestable>().Deserialize(part.Data);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RestoreBrokenPart(Part part,GameObject go)
        =>go.GetComponent<BrokenDecorationInteraction>().UpdateState(Enum.Parse<BrokenDecorationState>(part.Data));

    internal static void StabilizePlacedSlotGear(GearPlacePoint? point,GearItem? gear)
    {
        if(gear==null || gear.gameObject==null)return;
        var parent=gear.transform.parent;
        if(parent!=null && (point==null || !gear.transform.IsChildOf(point.transform))){
            var parentPot=parent.GetComponentInParent<CookingPotItem>();
            if(parentPot!=null){
                gear.transform.SetParent(null,true);
                if(parentPot.m_GearItemBeingCooked==gear)
                    parentPot.m_GearItemBeingCooked=null;
                if(parentPot.IsDummyPot() && (point==null || point.GetPlacedGear()?.m_CookingPotItem!=parentPot)){
                    Mod.DropDummyDeckTracking(parentPot.gameObject);
                    parentPot.gameObject.SetActive(false);
                    if(parentPot.GetComponent<GearItem>() is {} pgi && pgi!=null)GearManager.DestroyGearObject(pgi);
                    else UObject.Destroy(parentPot.gameObject);
                }
            }else if(Mod.IsForeignDeckParent(parent,point?.transform)){
                gear.transform.SetParent(null,true);
            }
        }
        Mod.FreezeCargoRigidbody(gear.gameObject,gear.GetComponent<Rigidbody>());
        if(gear.m_CookingPotItem is {} pot && pot!=null &&
           pot.m_GearItemBeingCooked is {} food && food!=null)
            Mod.FreezeCargoRigidbody(food.gameObject,food.GetComponent<Rigidbody>());
    }

    static void RestoreSlot(GearPlacePoint point,PackedDecoration? row,string slotData="")
    {
        var current=point.GetPlacedGear();
        bool isDummy=current!=null && (current.m_CookingPotItem?.IsDummyPot()==true || current.m_DisableSerialization);
        if(isDummy && current!.m_CookingPotItem is {} oldDummy){
            var currentFood=oldDummy.m_GearItemBeingCooked;
            if(row!=null && currentFood!=null && R4CargoIdentity.NativeId(currentFood.gameObject)==row.Key.Id){
                if(slotData.StartsWith("dummy:",StringComparison.Ordinal) && point.m_FireToAttach!=null && point.m_FireToAttach.IsBurning()){
                    row.Item.ApplyToExisting(currentFood.gameObject,row.Key,point.transform.position,point.transform.rotation,point);
                    if(currentFood.gameObject.activeSelf)currentFood.gameObject.SetActive(false);
                    ApplyDummyPotProgress(oldDummy,slotData);
                    StabilizePlacedSlotGear(point,current);
                    return;
                }
                if(currentFood.transform.IsChildOf(current.transform)){
                    currentFood.transform.SetParent(null,true);
                    currentFood.gameObject.SetActive(true);
                    currentFood.ToggleColliders(true);
                }
                oldDummy.m_GearItemBeingCooked=null;
            }else if(currentFood!=null && currentFood.transform.IsChildOf(current.transform)){
                oldDummy.m_GearItemBeingCooked=null;
                GearManager.DestroyGearObject(currentFood);
            }
        }
        if(current!=null && !isDummy && row!=null && R4CargoIdentity.NativeId(current.gameObject)==row.Key.Id){
            row.Item.ApplyToExisting(current.gameObject,row.Key,point.transform.position,point.transform.rotation,point);
            // Vanilla PlaceGear returns immediately for an occupied socket, including this pot.
            current.SetPlacePoint(point);
            point.UpdateAttachedFire(null,current);
            StabilizePlacedSlotGear(point,current);
            return;
        }
        if(current!=null){
            point.m_PlacedGear=null;current.SetPlacePoint(null);GearManager.DestroyGearObject(current);
        }
        if(row==null)return;
        var previous=R4CargoIdentity.TryFindSaved(row.Key);
        var go=row.Item.Restore(row.Key,point.transform.position,point.transform.rotation,point);
        if(!go.activeSelf)go.SetActive(true);
        var gearItem=go.GetComponent<GearItem>();
        StabilizePlacedSlotGear(point,gearItem);
        try {
            if(slotData.StartsWith("dummy:",StringComparison.Ordinal) && point.m_FireToAttach!=null && point.m_FireToAttach.IsBurning()){
                gearItem.transform.SetPositionAndRotation(point.transform.position,point.transform.rotation);
                point.ItemPlaced(null,gearItem);
                var placed=point.GetPlacedGear();
                var spawnedDummy=placed!=null?placed.m_CookingPotItem:null;
                if(spawnedDummy!=null && spawnedDummy.IsDummyPot())
                    ApplyDummyPotProgress(spawnedDummy,slotData);
                StabilizePlacedSlotGear(point,placed??gearItem);
            }else if(slotData.StartsWith("dummy:",StringComparison.Ordinal)){
                GearItem? cookedResult=null;
                TryResolveBurntOutDummyPot(point,gearItem,slotData,ref cookedResult);
                var targetGear=cookedResult!=null?cookedResult:gearItem;
                try{
                    point.PlaceGear(targetGear,true);
                    StabilizePlacedSlotGear(point,point.GetPlacedGear()??targetGear);
                    if(cookedResult!=null && cookedResult!=gearItem)GearManager.DestroyGearObject(gearItem);
                }catch{
                    if(cookedResult!=null && cookedResult!=gearItem)DiscardCreated(cookedResult.gameObject);
                    throw;
                }
            }else{
                point.PlaceGear(gearItem,true);
                StabilizePlacedSlotGear(point,point.GetPlacedGear()??gearItem);
            }
        }
        catch {if(go!=previous)DiscardCreated(go);throw;}
    }

    static partial void AdjustDummyPotProgress(CookingPotItem dummy,string slotData,CookingPotItemSaveDataProxy proxy,ref bool handled);
    static partial void TryResolveBurntOutDummyPot(GearPlacePoint point,GearItem rawGear,string slotData,ref GearItem? cookedResult);

    static void ApplyDummyPotProgress(CookingPotItem dummy,string slotData)
    {
        if(!slotData.StartsWith("dummy:",StringComparison.Ordinal))return;
        try{
            var proxy=Utils.DeserializeObject<CookingPotItemSaveDataProxy>(slotData["dummy:".Length..]);
            if(proxy!=null){
                bool handled=false;
                AdjustDummyPotProgress(dummy,slotData,proxy,ref handled);
                if(!handled){
                    dummy.m_CookingElapsedHours=proxy.m_CookingElapsedHours;
                    dummy.m_GracePeriodElapsedHours=proxy.m_GracePeriodElapsedHours;
                }
            }
        }catch{}
    }


    // SCPlus furniture can use an FBX/scene donor and a reconstruction delegate instead
    // of an addressable decoration. Call the installed mod's own definition when present.
    public sealed class ScState
    {
        public string Name {get;set;}="";
        public string NativeScene {get;set;}="";
        public float[] OriginalPosition {get;set;}=new float[3];
        public string GuidFire {get;set;}="";
        public int State {get;set;}
        public int ItemType {get;set;}
        public string Extra {get;set;}="";
        static readonly Type? Carryable=Type.GetType("SCPlus.SCPlusCarryable, SafehouseCustomizationPlus");
        static Type Plugin(string name)=>Carryable?.Assembly.GetType("SCPlus."+name,true)??throw new InvalidDataException("需要 SCPlus 恢复 "+name);
        static object? Field(object obj,string name)=>obj.GetType().GetField(name)!.GetValue(obj);
        static void Set(object obj,string name,object value)=>obj.GetType().GetField(name)!.SetValue(obj,value);
        static object? Component(GameObject go)=>Carryable==null?null:
            typeof(GameObject).GetMethods().First(m=>m.Name=="GetComponent"&&m.IsGenericMethodDefinition&&m.GetParameters().Length==0)
                .MakeGenericMethod(Carryable).Invoke(go,null);
        internal static ScState? Read(GameObject root)
        {
            var c=Component(root);
            if(c==null)return null;
            var p=Carryable!.GetMethod("ToProxy")!.Invoke(c,new object[]{false})!;
            var origin=(Vector3)Field(p,"originalPos")!;
            var type=Field(p,"type")!;
            var state=new ScState {Name=(string)Field(p,"name")!,NativeScene=(string)Field(p,"nativeScene")!,
                OriginalPosition=new[]{origin.x,origin.y,origin.z},State=Convert.ToInt32(Field(p,"state")),
                ItemType=Convert.ToInt32(type),GuidFire=(string?)Field(p,"guidFire")??""};
            // Native parts own fires, drawers and gear slots. The lantern fuel tank is plugin-specific.
            if(type.ToString()=="FuelLantern")state.Extra=(string?)Field(p,"dataToSave")??"";
            _=state.Definition();
            return state;
        }
        object Definition()=>((IDictionary)Plugin("CarryableData").GetField("carryablePrefabDefinition")!.GetValue(null)!)[Name]
            ??throw new InvalidDataException("SCPlus 找不到家具定义 "+Name);
        internal static bool HasDefinition(string name)
        {
            if(Carryable==null)return false;
            if(Plugin("CarryableData").GetField("carryablePrefabDefinition")!.GetValue(null) is not IDictionary definitions ||
                definitions.Count==0)throw new CatalogBusy("家具目录尚未就绪。");
            return definitions.Contains(name);
        }
        internal static bool LegacyDefinition(R4CargoKey key,out ScState state)
        {
            state=new();
            if(Carryable==null || key.Kind!="decoration")return false;
            if(Plugin("CarryableData").GetField("carryablePrefabDefinition")!.GetValue(null) is not IDictionary definitions ||
               definitions.Count==0)throw new CatalogBusy("家具目录尚未就绪。");
            string name=key.ScName??key.Name;
            if(definitions[name] is not {} def)return false;
            state=new(){Name=name,NativeScene=key.ScNativeScene??GameManager.m_ActiveScene,
                OriginalPosition=key.ScOrigin??new float[3],ItemType=Convert.ToInt32(Field(def,"type"))};
            return true;
        }
        internal GameObject Create(Vector3 pos,Quaternion rot)
        {
            var d=Definition();
            GameObject? go=null;
            try {
                if((bool)Field(d,"needsReconstruction")!)go=((Func<GameObject>)Field(d,"reconstructAction")!)();
                else {
                    string address=(bool)Field(d,"existingDecoration")!?Name:(string)Field(d,"assetPath")!;
                    if(string.IsNullOrEmpty(address)&&Name=="INTERACTIVE_SURVIVAL_TraderRadio"){
                        go=(GameObject?)Plugin("CarryableUniqueSetup").GetMethod("ReconstructTraderRadio")!.Invoke(null,null);
                    }else go=Instantiate(address,pos,rot);
                }
                if(go==null)throw new InvalidDataException("SCPlus 无法创建 "+Name);
                go.name=Name;go.transform.SetPositionAndRotation(pos,rot);
                var kind=Field(d,"type")?.ToString();
                if(kind=="FlareGunCase"){
                    foreach(var spawn in go.GetComponentsInChildren<PrefabSpawn>(true))spawn.m_SpawnComplete=true;
                }else if(kind=="MillingMachine" && go.GetComponent<MillingMachine>()==null){
                    var prepare=(IEnumerator)Plugin("CarryableUniqueSetup").GetMethod("PrepareMillingMachine")!.Invoke(null,new object[]{go})!;
                    MelonLoader.MelonCoroutines.Start(prepare);
                }else if(kind is "Container" or "AmmoWorkbench"){
                    // The plugin applies its own serialization to these containers when unloaded ashore.
                    foreach(var bin in go.GetComponentsInChildren<Container>(true))bin.m_DisableSerialization=true;
                }
                if(go.GetComponent<DecorationItem>()==null)
                    Plugin("DecorationHelper").GetMethod("MakeIntoDecoration")!.Invoke(null,new[]{(object)go,Field(d,"placeRules")});
                return go;
            } catch {if(go!=null){go.SetActive(false);UObject.Destroy(go);}throw;}
        }
        internal void Apply(GameObject go)
        {
            var c=Component(go);
            if(c==null){
                var di=go.GetComponent<DecorationItem>()??throw new InvalidDataException("SCPlus 家具缺少装饰组件 "+Name);
                c=Plugin("CarryableData").GetMethod("SetupCarryable")!.Invoke(null,new object[]{di,true})
                    ??throw new InvalidDataException("SCPlus 无法登记 "+Name);
            }
            var p=Activator.CreateInstance(Plugin("CarryableSaveDataProxy"))!;
            Set(p,"name",Name);Set(p,"nativeScene",NativeScene);Set(p,"currentScene",GameManager.m_ActiveScene);
            Set(p,"originalPos",new Vector3(OriginalPosition[0],OriginalPosition[1],OriginalPosition[2]));
            Set(p,"guidFire",GuidFire);Set(p,"type",Enum.ToObject(p.GetType().GetField("type")!.FieldType,ItemType));
            Set(p,"state",Enum.ToObject(p.GetType().GetField("state")!.FieldType,State));
            Carryable!.GetMethod("FromProxy")!.Invoke(c,new object[]{p,true,true,true});
            Set(c,"isInstance",true);
            Plugin("CarryableManager").GetMethod("Add")!.Invoke(null,new[]{c});
            if(Extra.Length>0)Carryable.GetMethod("RetrieveAdditionalData")!.Invoke(c,new object[]{Extra});
        }
    }
    static void CaptureCooking(Part part,CookingPotItem pot,HashSet<int> ancestors)
    {
        var food=pot.m_GearItemBeingCooked;
        if(food==null){
            if(!string.IsNullOrEmpty(pot.m_GearItemGUIDFromDeserialize))
                throw new InvalidDataException("等待锅中食材恢复");
            return; // Snow and water quantities are in the native gear snapshot.
        }
        // Hidden food is still owned by the pot, even when it isn't an active world drop.
        if(!R4CargoIdentity.TryReadKeyForRemoval(food.gameObject,out var key) || key.Kind!="gear")
            throw new InvalidDataException("无法保存锅中食材 "+food.name);
        if(string.IsNullOrEmpty(key.Id)){
            key.Id=Guid.NewGuid().ToString("D");
            ObjectGuid.MaybeAttachObjectGuidAddOrReplace(food.gameObject,key.Id);
        }
        food.m_ObjectGuid=food.GetComponent<ObjectGuid>();
        if(food.m_ObjectGuid==null || ObjectGuid.MaybeGetGuidFromGameObject(food.gameObject)!=key.Id)
            throw new InvalidDataException("锅中食材的存档身份未登记 "+food.name);
        part.Attached=new(){Key=key,Item=Capture(food.gameObject,key,ancestors)};
    }

    GearItemSaveDataProxy GearData(Vector3 pos,Quaternion rot,GearPlacePoint? socket)
    {
        var gear=Utils.DeserializeObject<GearItemSaveDataProxy>(Body);
        gear.m_Position=pos;gear.m_Rotation=rot;
        if(socket!=null && socket.m_FireToAttach is {} fire && fire!=null && !string.IsNullOrEmpty(gear.m_CookingPotItemSerialized)){
            var state=Utils.DeserializeObject<CookingPotItemSaveDataProxy>(gear.m_CookingPotItemSerialized);
            var id=ObjectGuid.MaybeGetGuidFromGameObject(fire.gameObject);
            if(string.IsNullOrEmpty(id)){
                id=Guid.NewGuid().ToString("D");
                ObjectGuid.MaybeAttachObjectGuidAddOrReplace(fire.gameObject,id);
            }
            state.m_FireBeingUsedGUID=id;
            gear.m_CookingPotItemSerialized=Required(Utils.SerializeObject(state),fire.name);
        }
        return gear;
    }

    static void RestoreCooking(CookingPotItem pot,PackedDecoration? row)
    {
        var previous=pot.m_GearItemBeingCooked;
        if(row==null){
            pot.m_GearItemBeingCooked=null;
            pot.m_GearItemGUIDFromDeserialize="";
            if(previous!=null && previous.transform.IsChildOf(pot.transform))GearManager.DestroyGearObject(previous);
            return;
        }
        var present=PdidTable.GetGameObject(row.Key.Id);
        bool reuse=present!=null && ((previous!=null && present==previous.gameObject) || present.transform.IsChildOf(pot.transform));
        if(present!=null && !reuse)throw new InvalidDataException("锅中食材身份已被占用 "+row.Key.Name);
        var t=pot.transform;
        GameObject? food=null;
        try {
            if(reuse){
                food=present;row.Item.ApplyToExisting(food!,row.Key,t.position,t.rotation);
            }else food=row.Item.Restore(row.Key,t.position,t.rotation);
            // Uses the game's load path to parent/hide the ingredient and update the pot mesh.
            pot.FindGearItemBeingCooked(row.Key.Id);
            var placedFood=pot.m_GearItemBeingCooked;
            if(placedFood==null || placedFood.gameObject!=food)
                throw new InvalidDataException("原版未找到锅中食材 "+row.Key.Name);
            pot.m_GearItemGUIDFromDeserialize="";
            if(previous!=null && previous.gameObject!=food && previous.transform.IsChildOf(t))
                GearManager.DestroyGearObject(previous);
        }catch{
            pot.m_GearItemBeingCooked=previous;
            if(!reuse && food!=null)DiscardCreated(food);
            throw;
        }
    }
}
