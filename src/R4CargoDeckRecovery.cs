using Il2Cpp;
using Il2CppTLD.Placement;
using UnityEngine;

namespace TTAirship;

internal sealed partial class R4CargoPayload
{
    internal R4CargoPayload ForDeck(R4CargoKey key)
    {
        var copy=(R4CargoPayload)MemberwiseClone();
        copy.Active=true;
        if(key.Kind=="placeable"){
            var data=Utils.DeserializeObject<PlaceableSaveData>(Body);
            data.m_ActiveSelf=true;
            copy.Body=Required(Utils.SerializeObject(data),key.Name);
        }
        return copy;
    }

    internal static bool NativeCanKeep(GameObject root,R4CargoKey key)
    {
        // Drop ownership only for simple, independently serialized game objects.
        // A cargo snapshot can hold extra drawers, sockets, cooking progress or plugin state.
        if(key.InteriorId!=0 || key.Id.Length==0 || !root.activeInHierarchy ||
           root.GetComponentInChildren<Container>(true)!=null || root.GetComponentInChildren<GearPlacePoint>(true)!=null ||
           root.GetComponentInChildren<CookingPotItem>(true)!=null || root.GetComponentInChildren<Fire>(true)!=null ||
           root.GetComponentInChildren<CuringStorage>(true)!=null || root.GetComponentInChildren<FramedPhoto>(true)!=null ||
           key.ScName!=null)return false;
        try{
            if(key.Kind=="gear" && root.GetComponent<GearItem>() is {} gear &&
               !gear.m_DisableSerialization && !gear.m_InPlayerInventory && !gear.IsInsideContainer()){
                var body=gear.SerializeToString();
                return !string.IsNullOrEmpty(body) && Utils.DeserializeObject<GearItemSaveDataProxy>(body)?.m_ObjectGuidSerialized==key.Id;
            }
            if(key.Kind=="placeable" && root.GetComponent<Placeable>() is {} place &&
               R4CargoIdentity.RegisteredFurniture(key.Id)==place && PlaceableManager.GetPlacementState(place)==PlacementState.Active &&
               ScState.Read(root)==null){
                var native=place.Serialize();
                return native!=null && !string.IsNullOrEmpty(native.m_Addressable?.AssetGUID);
            }
        }catch{return false;}
        return false;
    }

    internal static GameObject? RestoreDeckItem(R4CargoPose pose,GameObject? existing,Vector3 position,Quaternion rotation)
    {
        var row=new PackedDecoration{Key=pose.Key,Item=pose.Payload!};
        if(row.Key.Kind=="container-spawn")
            return RecoverInBox(pose,new(){row},position,rotation);
        if(row.Key.InteriorId==0 && row.Item.ScPlus is {} sc && !ScState.HasDefinition(sc.Name)){
            if(existing==null && R4LegacyCargo.OwnedElsewhere(row.Key))
                throw new IOException("家具身份仍由原版物品占用。");
            if(!ResolveMember(row,existing))
                return RecoverInBox(pose,ContentsOfMissing(row),position,rotation);
        }
        if(existing!=null){
            if(R14Furnishing.IsOldFittedModel(existing,row.Key))
                return R14Furnishing.ReplaceFittedModel(existing,pose,position,rotation);
            row.Item.ApplyToExisting(existing,row.Key,position,rotation);
            return existing;
        }
        try{return row.Item.Restore(row.Key,position,rotation);}
        catch when(row.Key.InteriorId==0 && row.Item.ScPlus==null &&
            row.Key.Kind is "decoration" or "placeable" or "decoration-box" && !R4LegacyCargo.OwnedElsewhere(row.Key)){
            var oldAddress=row.Item.Address;var oldBody=row.Item.Body;
            if(!ResolveMember(row,null))return RecoverInBox(pose,ContentsOfMissing(row),position,rotation);
            if(oldAddress==row.Item.Address && oldBody==row.Item.Body)throw;
            return row.Item.Restore(row.Key,position,rotation);
        }
    }

    // Use the same movable metal box as the cabin fittings. Replace the saved row
    // only after the box has taken ownership of every item, including pending rows.
    static GameObject? RecoverInBox(R4CargoPose pose,List<PackedDecoration> rows,Vector3 position,Quaternion rotation)
    {
        if(rows.Count==0)return null;
        const int metalBox=156;
        var box=R14Furnishing.Create(metalBox,position,rotation,true);
        try{
            if(!R4CargoIdentity.TryDescribe(box,true,out var boxKey))
                throw new InvalidDataException("暂时无法登记收存物资的金属箱。");
            var bin=box.GetComponentInChildren<Container>(true)??throw new InvalidDataException("金属箱尚无储物组件。");
            bin.DestroyAllGear();
            if(bin.m_DecorationItems!=null)foreach(var item in bin.m_DecorationItems.ToArray())
                if(item!=null)bin.DestroyDecoration(item);
            bin.m_GearToInstantiate?.Clear();
            bin.m_StartInspected=bin.m_Inspected=bin.m_RolledSpawnChance=true;bin.m_NotPopulated=false;
            var saved=Capture(box,boxKey);
            var part=saved.Parts.Single(p=>p.Kind=="container" && p.Path==PathOf(box.transform,bin.transform));
            part.Decorations=rows;
            RestoreContainer(bin,part,bin.transform.position,bin.transform.rotation);
            pose.Key=boxKey;pose.Payload=saved;pose.OriginalMount=false;
            return box;
        }catch{DiscardCreated(box);throw;}
    }

    // When the player deliberately takes a cabinet, leave unresolved contents aboard.
    // Persist each saved member before allowing the container to leave the ship.
    internal static bool ReleaseWaitingCabinet(GameObject root,Func<PackedDecoration,Vector3,Action> keepAboard)
    {
        foreach(var pair in waitingBins.ToArray()){
            var bin=pair.Value.Owner;
            if(bin==null || bin.gameObject!=root && !bin.transform.IsChildOf(root.transform))continue;
            var members=pair.Value.Rows;
            for(int i=members.Count-1;i>=0;i--){
                var entry=members[i];
                if(entry.Original is not null && !StillIn(bin,entry.Original)){members.RemoveAt(i);continue;}
                var undo=keepAboard(entry.Row,bin.transform.position);
                if(entry.Original!=null){
                    try{bin.DestroyDecoration(entry.Original.GetComponent<DecorationItem>());}
                    catch when(!StillIn(bin,entry.Original)){}
                    catch{undo();throw;}
                    if(StillIn(bin,entry.Original)){undo();return false;}
                }
                members.RemoveAt(i);
            }
            waitingBins.Remove(pair.Key);
        }
        return true;
    }
}
