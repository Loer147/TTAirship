using Il2Cpp;
using Il2CppTLD.PDID;
using Il2CppTLD.Placement;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UObject=UnityEngine.Object;
using static TTAirship.AirshipAsset;

namespace TTAirship;

internal static partial class R14Furnishing
{
    const string Marker="TTAirship.R14.";
    static readonly Dictionary<string,GameObject> prefabs=new(StringComparer.Ordinal);
    internal static void RegisterTestPrefab(string guid,GameObject? prefab)
    {
        if(prefab==null)prefabs.Remove(guid);
        else prefabs[guid]=prefab;
    }
    static readonly Dictionary<int,Bounds> wallLocalBoundsCache=new();
    internal static bool TryGetCustomWallMount(GameObject root,out Vector3 localOutward,out float yawOffset,out Bounds localBounds)
    {
        localOutward=Vector3.forward;yawOffset=0f;localBounds=default;
        if(root==null)return false;
        int id=LayoutId(root);
        if(id<=0 || !R14Interior.HasLayout(id))return false;
        var item=R14Interior.Get(id);
        if(!item.Wall || item.Native)return false;
        if(!wallLocalBoundsCache.TryGetValue(id,out localBounds)){
            bool hasBounds=false;
            var art=R14Interior.Art.Value;
            foreach(var partId in item.Parts){
                if(!art.Meshes.TryGetValue(partId,out var part))continue;
                var verts=part.Vertices;
                for(int i=0;i+2<verts.Length;i+=3){
                    var pt=new Vector3(verts[i],verts[i+1],verts[i+2]);
                    if(!hasBounds){localBounds=new Bounds(pt,Vector3.zero);hasBounds=true;}
                    else localBounds.Encapsulate(pt);
                }
            }
            if(!hasBounds)return false;
            wallLocalBoundsCache[id]=localBounds;
        }
        (localOutward,yawOffset)=id switch {
            103=>(Vector3.left,90f),
            87=>(Vector3.right,-90f),
            82=>(Vector3.back,180f),
            _=>(Vector3.forward,0f)
        };
        return true;
    }
    // This base-game decoration supplies the native panel and inventory defaults.
    const string DecorationDefaultsAddress="75889da1c099f5f418de4621876bde66";
    const string FlatTelevision="OBJ_Television_Prefab";
    static bool LegacyTelevision(R4CargoKey key)=>key.InteriorId==50 && key.Kind=="placeable" &&
        key.Name is "OBJ_OldTelevision_Prefab" or "OBJ_TelevisionB_Prefab";
    static void UpgradeSavedTelevision(R4CargoPose pose,R4CargoPayload payload)
    {
        var key=pose.Key;
        var layout=R14Interior.Get(key.InteriorId);
        var data=Utils.DeserializeObject<PlaceableSaveData>(payload.Body);
        data.m_Addressable=new(layout.Address);
        data.m_Name=FlatTelevision;
        var oldRotation=new Quaternion(pose.Rotation[0],pose.Rotation[1],pose.Rotation[2],pose.Rotation[3]);
        if(key.Name=="OBJ_OldTelevision_Prefab" && pose.OriginalMount &&
           Vector3.Distance(V(pose.Position),V(layout.Position))<.03f &&
           Quaternion.Angle(oldRotation,Quaternion.Euler(0,180,0))<1f)oldRotation=Quaternion.identity;
        var facing=oldRotation*Quaternion.Euler(0,-90,0);
        pose.Rotation=new[]{facing.x,facing.y,facing.z,facing.w};
        var scale=payload.Scale;
        data.m_Scale=new Vector3(scale[2],scale[1],scale[0]);
        payload.Scale=new[]{scale[2],scale[1],scale[0]};
        key.Name=FlatTelevision;
        payload.Body=Utils.SerializeObject(data);
        payload.Address=layout.Address;
    }
    const string MetalBench="INTERACTIVE_WorkBench";
    const string OldBench="工作区 · 宽型工作台";
    sealed record PreviewRevert(string Guid,Vector3 FactoryBottom,Vector3 UnscaledBottomOffset,float YawDeltaDeg);
    static readonly Dictionary<int,PreviewRevert> PreviewReverted=new()
    {
        [7]=new("caf6add675bb2a749a689f3b03405a8d",new(3.8200f,1.1164f,2.9700f),new(0f,-.04952f,0f),0f),
        [9]=new("7e46a980a0dce3b468454869e73f55c2",new(4.1118f,2.2200f,2.7050f),new(0f,-.16394f,0f),0f),
        [11]=new("caf6add675bb2a749a689f3b03405a8d",new(4.0800f,2.5387f,2.3600f),new(0f,-.04952f,0f),0f),
        [28]=new("aedff28180a79c74382b8d2c459a003d",new(-4.1049f,2.2200f,4.0300f),new(0f,-.16394f,0f),0f),
        [35]=new("caf6add675bb2a749a689f3b03405a8d",new(3.0800f,.8893f,-.6600f),new(0f,-.04952f,0f),0f),
        [36]=new("bbe5d931602de69448fe795d47fdc792",new(2.8300f,.8891f,-.6800f),new(0f,-.01020f,0f),0f),
        [38]=new("bbe5d931602de69448fe795d47fdc792",new(3.2000f,.8876f,-1.3300f),new(0f,-.01020f,0f),0f),
        [46]=new("bbe5d931602de69448fe795d47fdc792",new(-1.6400f,.5697f,-.6800f),new(0f,-.01020f,0f),0f),
        [94]=new("bbe5d931602de69448fe795d47fdc792",new(-.2600f,2.1817f,-9.2500f),new(0f,-.01020f,0f),0f),
        [99]=new("354ebe9b5b8bb2249a40ab85277d4469",new(1.9400f,1.2400f,-12.4400f),new(-.02515f,.01474f,0f),180f),
        [101]=new("92efcb22cc638a74d983c6b3cf9d7a13",new(1.8900f,2.1828f,-9.1100f),new(0f,-.00014f,0f),0f),
        [105]=new("c66fb7d1171cbf543bcf5589f7a298a0",new(.8000f,1.2420f,-10.1800f),Vector3.zero,-90f),
        [106]=new("44d808e580ad1cd4aa7a4be129345424",new(2.7200f,1.2420f,-11.3800f),Vector3.zero,-90f),
        [119]=new("31712d3d8299ac647af1eaed3e3127d8",new(-.2400f,2.7650f,-12.4862f),new(0f,-.16519f,0f),0f),
        [136]=new("d0d128b7687337b44b894d6ea37fcae5",new(-4.2534f,2.1450f,-11.4200f),new(0f,-.38176f,.00441f),0f),
        [146]=new("aedff28180a79c74382b8d2c459a003d",new(-4.1049f,2.2700f,9.8300f),new(0f,-.16394f,0f),0f),
        [147]=new("aedff28180a79c74382b8d2c459a003d",new(4.1049f,2.2700f,10.9500f),new(0f,-.16394f,0f),0f),
    };
    internal static bool IsLegacyPreviewItem(R4CargoKey key,R4CargoPayload? payload)
        => key.Kind=="placeable" && PreviewReverted.TryGetValue(key.InteriorId,out var rev)
           && R14Interior.HasLayout(key.InteriorId)
           && !R14Interior.Get(key.InteriorId).Native
           && string.Equals(R4CargoPayload.EffectivePlaceableAddress(payload),rev.Guid,StringComparison.OrdinalIgnoreCase);

    internal static bool IsUntouchedLegacyPreviewItem(R4CargoPose pose)
    {
        if(!pose.OriginalMount || pose.Payload is not {} payload || !IsLegacyPreviewItem(pose.Key,payload))return false;
        var rev=PreviewReverted[pose.Key.InteriorId];
        var position=V(pose.Position);
        var rotation=new Quaternion(pose.Rotation[0],pose.Rotation[1],pose.Rotation[2],pose.Rotation[3]);
        var curScale=payload.Scale is {Length:3} ? V(payload.Scale) : Vector3.one;
        var bottom=position+rotation*Vector3.Scale(curScale,rev.UnscaledBottomOffset);
        return Vector3.Distance(bottom,rev.FactoryBottom)<.25f;
    }

    internal static bool IsLegacyCustomCatalog(R4CargoKey key,R4CargoPayload? payload)
        => key.Kind=="placeable" && key.InteriorId>0
           && R14VanillaMigration.TryGet(key.InteriorId,out _)
           && R14Interior.HasLayout(key.InteriorId)
           && R14Interior.Get(key.InteriorId).Native
           && !UsesCatalogPlaceable(key.InteriorId)
           && string.Equals(R4CargoPayload.EffectivePlaceableAddress(payload),
               R14Catalog.Address(key.InteriorId),StringComparison.OrdinalIgnoreCase);

    internal static bool IsUntouchedLegacyCustomCatalog(R4CargoPose pose,R14VanillaMigration.Entry mig)
    {
        if(!pose.OriginalMount || pose.Payload is not {} payload || !IsLegacyCustomCatalog(pose.Key,payload))return false;
        var position=V(pose.Position);
        var rotation=new Quaternion(pose.Rotation[0],pose.Rotation[1],pose.Rotation[2],pose.Rotation[3]);
        var oldScale=payload.Scale is {Length:3} ? V(payload.Scale) : Vector3.one;
        var oldBottom=position+rotation*Vector3.Scale(oldScale,mig.OldFootOffset);
        return Vector3.Distance(oldBottom,mig.OldPos)<.045f &&
               Quaternion.Angle(rotation,Quaternion.Euler(0f,mig.OldYaw,0f))<3f;
    }

    internal static bool LegacyFurniture(R4CargoKey key,R4CargoPayload payload)=>key.Kind=="placeable" &&
        (LegacyTelevision(key) || LegacyCrewCase(key) || key.InteriorId==156 && key.Name=="CONTAINER_LockBoxB" || key.InteriorId==19 &&
        (key.Name==OldBench || key.Name==MetalBench && payload.Scale.Length==3 &&
         Math.Abs(payload.Scale[0]/payload.Scale[1]-.60827f/.9f)<.01f &&
         Math.Abs(payload.Scale[2]/payload.Scale[1]-1.34506f/.9f)<.01f) ||
         IsLegacyCustomCatalog(key,payload) || IsLegacyPreviewItem(key,payload));

    internal static float EffectiveFactoryYaw(R14Interior.Item item)=>item.Id==92?item.Yaw+180f:item.Yaw;
    internal static bool EffectiveWallFlag(R14Interior.Item item)=>item.Wall || item.Id==92;

    internal static string TryGetPrefabName(string guid)
    {
        if(string.IsNullOrEmpty(guid))return "";
        try{return Prefab(guid).name;}
        catch{return "";}
    }

    internal static bool TryGetNativeFactoryOffset(R14Interior.Item item,Vector3? savedScale,out Vector3 offset)
    {
        offset=Vector3.zero;
        if(!item.Native || string.IsNullOrEmpty(item.Address))return false;
        try{
            var prefab=Prefab(item.Address);
            var b=item.Id==50
                ?prefab.transform.Find("OBJ_Television_LOD0").GetComponent<MeshFilter>().sharedMesh.bounds
                :ModelBounds(prefab);
            var size=V(item.Size);
            var scale=savedScale??(item.KeepNativeScale || item.Id is 19 or 50
                ?prefab.transform.localScale
                :new Vector3(size.x/Math.Max(.001f,b.size.x),size.y/Math.Max(.001f,b.size.y),size.z/Math.Max(.001f,b.size.z)));
            offset=Vector3.Scale(new Vector3(b.center.x,b.min.y,b.center.z),scale);
            return true;
        }catch{
            offset=Vector3.zero;
            return false;
        }
    }

    internal static void UpgradeFittedPose(R4CargoPose pose)
    {
        if(pose.Payload is not {} payload)return;
        var key=pose.Key;
        if(LegacyTelevision(key)){UpgradeSavedTelevision(pose,payload);return;}
        if(LegacyCrewCase(key)){UpgradeCrewCase(pose,payload);return;}
        var position=V(pose.Position);
        var rotation=new Quaternion(pose.Rotation[0],pose.Rotation[1],pose.Rotation[2],pose.Rotation[3]);
        if(key.InteriorId==92 && pose.OriginalMount){
            var medLayout=R14Interior.Get(92);
            var oldFactoryRot=Quaternion.Euler(0f,medLayout.Yaw,0f);
            if(Quaternion.Angle(rotation,oldFactoryRot)<2f){
                Vector3? savedScale=payload.Scale is {Length:3}?V(payload.Scale):null;
                if(!TryGetNativeFactoryOffset(medLayout,savedScale,out var nativeOffset))return;
                var bottomCenter=position+rotation*nativeOffset;
                if(Vector3.Distance(bottomCenter,V(medLayout.Position))<.045f){
                    var newRot=rotation*Quaternion.Euler(0f,180f,0f);
                    var newPos=bottomCenter-newRot*nativeOffset;
                    pose.Position=new[]{newPos.x,newPos.y,newPos.z};
                    pose.Rotation=new[]{newRot.x,newRot.y,newRot.z,newRot.w};
                }
            }
            return;
        }
        if(key.InteriorId is >=20 and <=23 && pose.OriginalMount && pose.SupportKey is {InteriorId:19,Name:OldBench} support){
            // The stock iron top sits 1.56 mm below the previous wooden top.
            pose.Position[1]-=.00156f;
            support.Name=MetalBench;
            position=V(pose.Position);
        }
        if(key.InteriorId==25 && pose.OriginalMount){
            if(Vector3.Distance(position,new Vector3(-3.3208f,0,3.6803f))<.005f &&
               Quaternion.Angle(rotation,Quaternion.Euler(0,90,0))<1f){
                pose.Position[0]-=.20f;
                return;
            }
            if(Quaternion.Angle(rotation,Quaternion.Euler(0,-90,0))>=1f)return;
            var shelf=new Vector3(-3.25f,.2775f,3.52f);
            var floor=new Vector3(-3.25f,0,3.59f);
            if(Vector3.Distance(position,shelf)<.035f || Vector3.Distance(position,floor)<.035f){
                // The cash-drawer handles face local +Z. Rotate their pivot
                // along with the body so the drawers open towards the stool.
                pose.Position=new[]{-3.5208f,0f,3.6803f};
                pose.Rotation=new[]{0f,.70710678f,0f,.70710678f};
                pose.SupportKey=null;pose.SupportPosition=null;
            }
            return;
        }
        if(!LegacyFurniture(key,payload))return;
        if(IsLegacyPreviewItem(key,payload)){
            var rev=PreviewReverted[key.InteriorId];
            payload.Parts.RemoveAll(p=>p.Kind=="breakdown");
            var catalogAddr=R14Catalog.Address(key.InteriorId);
            var revLayout=R14Interior.Get(key.InteriorId);
            var revBody=string.IsNullOrEmpty(payload.Body) ? null : Utils.DeserializeObject<PlaceableSaveData>(payload.Body);
            if(revBody!=null){
                revBody.m_Name=revLayout.Name;
                revBody.m_Addressable=new(catalogAddr);
                revBody.m_Scale=Vector3.one;
                payload.Body=Utils.SerializeObject(revBody);
            }
            var curScale=payload.Scale is {Length:3} ? V(payload.Scale) : Vector3.one;
            var bottom=position+rotation*Vector3.Scale(curScale,rev.UnscaledBottomOffset);
            bool untouched=pose.OriginalMount && Vector3.Distance(bottom,rev.FactoryBottom)<.25f;
            key.Name=revLayout.Name;
            payload.Address=catalogAddr;
            payload.Scale=new[]{1f,1f,1f};
            if(untouched){
                var rp=revLayout.Position;
                var rr=Quaternion.Euler(0f,EffectiveFactoryYaw(revLayout),0f);
                pose.Position=new[]{rp[0],rp[1],rp[2]};
                pose.Rotation=new[]{rr.x,rr.y,rr.z,rr.w};
            }else{
                var nr=rotation*Quaternion.Euler(0f,-rev.YawDeltaDeg,0f);
                pose.Position=new[]{bottom.x,bottom.y,bottom.z};
                pose.Rotation=new[]{nr.x,nr.y,nr.z,nr.w};
            }
            return;
        }
        if(IsLegacyCustomCatalog(key,payload) && R14VanillaMigration.TryGet(key.InteriorId,out var mig) && mig!=null){
            var migLayout=R14Interior.Get(key.InteriorId);
            var prefab=Prefab(migLayout.Address);
            var newName=prefab.name;
            var newScale=prefab.transform.localScale;
            var newOffset=TryGetNativeFactoryOffset(migLayout,newScale,out var off) ? off : Vector3.zero;
            var curScale=payload.Scale is {Length:3} ? V(payload.Scale) : Vector3.one;
            var oldBottom=position+rotation*Vector3.Scale(curScale,mig.OldFootOffset);
            Quaternion newRot;
            Vector3 newPos;
            if(IsUntouchedLegacyCustomCatalog(pose,mig)){
                newRot=Quaternion.Euler(0f,EffectiveFactoryYaw(migLayout),0f);
                newPos=V(migLayout.Position)-newRot*newOffset;
            }else{
                newRot=rotation*Quaternion.Euler(0f,mig.YawDeltaDeg,0f);
                newPos=oldBottom-newRot*newOffset;
            }
            var migBody=string.IsNullOrEmpty(payload.Body) ? null : Utils.DeserializeObject<PlaceableSaveData>(payload.Body);
            if(migBody!=null){
                migBody.m_Name=newName;
                migBody.m_Addressable=new(migLayout.Address);
                migBody.m_Scale=newScale;
                payload.Body=Utils.SerializeObject(migBody);
            }
            key.Name=newName;
            payload.Address=migLayout.Address;
            payload.Scale=new[]{newScale.x,newScale.y,newScale.z};
            pose.Position=new[]{newPos.x,newPos.y,newPos.z};
            pose.Rotation=new[]{newRot.x,newRot.y,newRot.z,newRot.w};
            return;
        }
        bool bench=key.InteriorId==19;
        var layout=R14Interior.Get(key.InteriorId);
        var oldScale=V(payload.Scale);
        // Translate from the previous mesh pivot to its bottom centre, also
        // when the player has carried the original away from the factory spot.
        Vector3 size;
        if(bench){
            var foot=new Vector3(0,-.7043032f,.0036874f);
            bool wooden=key.Name==OldBench;
            var bottom=wooden?position:position+rotation*Vector3.Scale(oldScale,foot);
            if(!wooden && pose.OriginalMount && Vector3.Distance(bottom,new Vector3(-3.4371f,0,4.07f))<.035f &&
                Quaternion.Angle(rotation,Quaternion.Euler(0,180,0))<1f){
                bottom=V(layout.Position);
                rotation=Quaternion.Euler(0,layout.Yaw,0);
            }
            size=Vector3.one*(wooden?oldScale.y*(.9f/.8945f):oldScale.y);
            position=bottom-rotation*Vector3.Scale(foot,size);
        }else{
            var bottom=position+rotation*Vector3.Scale(oldScale,new Vector3(0,0,.0010004f));
            size=Vector3.Scale(new Vector3(.42f/3.653441f,.19f/1.58536f,.31f/2.86111f),
                new Vector3(oldScale.x/.76304f,oldScale.y/.74302f,oldScale.z/.68802f));
            position=bottom-rotation*Vector3.Scale(new Vector3(.0000846f,0,0),size);
        }
        var body=Utils.DeserializeObject<PlaceableSaveData>(payload.Body);
        string name=bench?MetalBench:"CONTAINER_MetalBox";
        string address=layout.Address;
        body.m_Name=name;body.m_Addressable=new(address);body.m_Scale=size;
        var serialized=Utils.SerializeObject(body);
        if(bench){
            const string mount="R14_DrawerMount#0/";
            foreach(var part in payload.Parts.Where(p=>p.Path.StartsWith(mount,StringComparison.Ordinal)))
                part.Path=part.Path[mount.Length..];
        }else{
            RemoveCaseLock(payload,"");
        }
        key.Name=name;payload.Address=address;payload.Body=serialized;payload.Scale=new[]{size.x,size.y,size.z};
        pose.Position=new[]{position.x,position.y,position.z};
        pose.Rotation=new[]{rotation.x,rotation.y,rotation.z,rotation.w};
    }

    internal static bool UsesCatalogPlaceable(int id)=>id is 1 or 2;

    static string ItemAddress(R14Interior.Item item)
        =>!item.Native || UsesCatalogPlaceable(item.Id)?R14Catalog.Address(item.Id):item.Address;

    static bool IsOldCustomMigratedModel(GameObject go,int id)
    {
        if(id<=0 || !R14VanillaMigration.TryGet(id,out _) || !R14Interior.HasLayout(id) ||
           !R14Interior.Get(id).Native || UsesCatalogPlaceable(id))return false;
        if(go.GetComponent<Placeable>() is {} p && p!=null &&
           string.Equals(p.m_Addressable?.AssetGUID,R14Catalog.Address(id),StringComparison.OrdinalIgnoreCase))
            return true;
        if(go.transform.Find(Marker+id) is {} mark && mark!=null){
            for(int i=0;i<mark.childCount;i++)
                if(mark.GetChild(i).name.StartsWith("R14 ",StringComparison.Ordinal))return true;
        }
        return false;
    }

    static bool IsOldPreviewRevertedModel(GameObject go,int id)
        => PreviewReverted.TryGetValue(id,out var rev)
           && R14Interior.HasLayout(id) && !R14Interior.Get(id).Native
           && go.GetComponent<Placeable>() is {} p && p!=null
           && string.Equals(p.m_Addressable?.AssetGUID,rev.Guid,StringComparison.OrdinalIgnoreCase);

    internal static bool IsOldFittedModel(GameObject go,R4CargoKey key)
        =>(UsesCatalogPlaceable(key.InteriorId) && go.GetComponent<Placeable>()==null)
          || (key.InteriorId==19 && key.Name==MetalBench && go.transform.Find("OBJ_WorkBenchDrawer")==null)
          || (key.InteriorId==50 && key.Name==FlatTelevision && go.transform.Find("OBJ_Television_LOD0")==null)
          || (key.InteriorId==90 && go.GetComponentInChildren<WaterSource>(true)?.GetComponent<MeshCollider>()?.sharedMesh?.name
              !="R14 "+R14Interior.Get(90).Parts[0])
          || (key.InteriorId==91 && go.transform.Find("OBJ_KitchenCabinetDoorA")!=null)
          || (key.InteriorId is 142 or 145 or 153 or 156 && go.GetComponent<Lock>()!=null)
          || IsOldPreviewRevertedModel(go,key.InteriorId)
          || IsOldCustomMigratedModel(go,key.InteriorId);

    // A native scene load can materialize a saved object before the ship
    // restores it. Keep its original until the replacement has its inventory.
    internal static GameObject ReplaceFittedModel(GameObject old,R4CargoPose pose,Vector3 pos,Quaternion rot)
    {
        var replacement=Create(pose.Key.InteriorId,pos,rot,false,Mod.TakePreparedFurniture(pose.Key.InteriorId,pose.Key.Id));
        var original=old.GetComponent<Placeable>();
        var placement=replacement.GetComponent<Placeable>();
        var suspended=new List<(GameObject Node,ObjectGuid Comp,string Id)>();
        foreach(var og in old.GetComponentsInChildren<ObjectGuid>(true)){
            if(og==null)continue;
            var guid=ObjectGuid.MaybeGetGuidFromGameObject(og.gameObject);
            if(!string.IsNullOrEmpty(guid))suspended.Add((og.gameObject,og,guid));
        }
        try{
            foreach(var (_,comp,id) in suspended)Mod.SuspendObjectGuidForReplace(comp,id);
            if(original!=null)PlaceableManager.Remove(original);
            old.SetActive(false);
            pose.Payload!.ApplyToExisting(replacement,pose.Key,pos,rot);
        }catch{
            if(placement!=null)PlaceableManager.Remove(placement);
            replacement.SetActive(false);
            Mod.CleanupReplacedObject(replacement);
            UObject.Destroy(replacement);
            old.SetActive(true);
            foreach(var (node,_,id) in suspended)
                if(node!=null && PdidTable.GetGameObject(id)==null)ObjectGuid.MaybeAttachObjectGuidAddOrReplace(node,id);
            if(original!=null){PlaceableManager.Add(original);PlaceableManager.SetActive(original,true);}
            throw;
        }
        // A delayed OnDestroy must not unregister the replacement's GUIDs or leave SCPlus dangling.
        if(original!=null)original.m_Guid="";
        Mod.CleanupReplacedObject(old);
        UObject.Destroy(old);
        return replacement;
    }

    internal static int LayoutId(GameObject root)
    {
        var t=root.transform;
        for(int i=0;i<t.childCount;i++){
            string name=t.GetChild(i).name;
            if(name.StartsWith(Marker,StringComparison.Ordinal) && int.TryParse(name.AsSpan(Marker.Length),out int id))return id;
        }
        return 0;
    }
    static GameObject Prefab(string guid)
    {
        if(prefabs.TryGetValue(guid,out var asset) && asset!=null)return asset;
        var reference=new AssetReference(guid);
        var op=reference.LoadAssetAsync<GameObject>();
        try{return prefabs[guid]=op.WaitForCompletion()??throw new InvalidDataException("Missing game prefab "+guid);}
        catch{reference.ReleaseAsset();throw;}
    }
    internal static void PrepareCabin(AirshipAsset hull,SavedShip? saved)
    {
        if(!hull.Furnished)return;
        var parent=hull.Root.transform;
        var initial=saved==null?R14Interior.NewShipItems(AirshipOptions.StarterTools()):saved.InteriorPending??Array.Empty<int>();
        foreach(int id in initial){
            if(!R14Interior.HasLayout(id) || R14Interior.IsRetiredFactoryItem(id))continue;
            var item=R14Interior.Get(id);
            Prepare(id,"",V(item.Position),Quaternion.Euler(0,EffectiveFactoryYaw(item),0));
        }
        if(saved?.Cargo is {} cargo){
            Mod.UpgradeLegacyVanillaSupportOffsets(saved);
            foreach(var row in cargo){
                if(row?.Valid!=true || !R14Interior.HasLayout(row.Key.InteriorId) || row.Payload==null || row.PreferNative ||
                   string.IsNullOrEmpty(row.Key.Id) || Mod.IsUntouchedFactoryKettle(row))continue;
                try{UpgradeFittedPose(row);}
                catch(Exception ex){
                    MelonLoader.MelonLogger.Warning($"飞艇内装 {row.Key.InteriorId} 升级姿态失败，将在启用时重试：{ex.Message}");
                    continue;
                }
                var q=row.Rotation;
                Prepare(row.Key.InteriorId,row.Key.Id,V(row.Position),new Quaternion(q[0],q[1],q[2],q[3]));
            }
        }
        void Prepare(int id,string instance,Vector3 local,Quaternion rotation){
            if(hull.PreparedFurniture.ContainsKey((id,instance)))return;
            try{
                var go=Build(id,parent.TransformPoint(local),parent.rotation*rotation,instance.Length==0,parent);
                hull.PreparedFurniture.Add((id,instance),go);
            }catch(Exception ex){
                // Preloading the same standby hull may be requested repeatedly. Deployment still tries a fresh build.
                hull.PreparedFurniture[(id,instance)]=null;
                MelonLoader.MelonLogger.Warning($"飞艇内装 {id} 将在启用时重试：{ex.Message}");
            }
        }
    }
    static void NormalizeVanillaPlacementRules(DecorationItem deco,R14Interior.Item? item)
    {
        if(item==null || !EffectiveWallFlag(item))return;
        if((deco.m_PlacementRules & PlaceMeshRules.AllowWallPlacement)==0 || item.Id==92)
            deco.m_PlacementRules=(deco.m_PlacementRules & ~(PlaceMeshRules.AllowFloorPlacement|PlaceMeshRules.AllowStacking))
                |PlaceMeshRules.AllowWallPlacement|PlaceMeshRules.IgnoreCloseObjects;
    }

    internal static void ClearEmptyNewContainer(GameObject go)
    {
        foreach(var bin in go.GetComponentsInChildren<Container>(true)){
            if(bin==null)continue;
            bin.DestroyAllGear();
            bin.m_GearToInstantiate?.Clear();
            bin.m_LootTableData=null;
            bin.m_LockedLootTableData=null;
            bin.m_LootTablePrefab=null;
            bin.m_LockedLootTablePrefab=null;
            bin.m_LootTable=null;
            bin.m_ScriptedItemPrefabs=null;
            bin.m_ChanceEmpty=100f;
            bin.m_SpawnChance=100f;
            bin.m_StartInspected=bin.m_Inspected=bin.m_RolledSpawnChance=true;
            bin.m_NotPopulated=false;
        }
    }

    static void FixMirrorWallPoint(GameObject go,int id)
    {
        if(id!=103)return;
        var deco=go.GetComponent<DecorationItem>();
        if(deco==null || deco.m_ReferencePoints==null)return;
        foreach(var rp in deco.m_ReferencePoints){
            if(rp==null || rp.m_ReferenceType!=DecorationItem.PlacementReference.ReferenceType.Wall || rp.m_Transform==null)continue;
            var wp=rp.m_Transform;
            if(Vector3.Dot(go.transform.InverseTransformDirection(wp.forward),Vector3.right)>.5f)
                wp.localRotation*=Quaternion.Euler(0f,180f,0f);
        }
    }

    static void SetupDecoration(GameObject go,R14Interior.Item item)=>SetupDecoration(go,
        ItemAddress(item),R14FurnitureNames.Key(item.Id),V(item.Size),EffectiveWallFlag(item),item.Native,!UsesCatalogPlaceable(item.Id),item);

    internal static void RestoreDecoration(GameObject go,string address,string name,int interiorId)
    {
        var item=interiorId>0 && interiorId<=R14Interior.Art.Value.Items.Length?R14Interior.Get(interiorId):null;
        bool catalogFixture=UsesCatalogPlaceable(interiorId);
        if(catalogFixture)address=R14Catalog.Address(interiorId);
        FixMirrorWallPoint(go,interiorId);
        if(go.GetComponent<DecorationItem>() is {} existing){
            if(item!=null)SetDecorationName(existing,R14FurnitureNames.Key(interiorId),item.Native);
            NormalizeVanillaPlacementRules(existing,item);
            if(catalogFixture){
                existing.m_AllowInInventory=false;
                existing.m_DecorationPrefab=new(address);
                if(go.GetComponent<Placeable>() is {} ep)ep.m_Addressable=new(address);
            }
            return;
        }
        var size=go.GetComponentInChildren<Renderer>()?.bounds.size??Vector3.one;
        SetupDecoration(go,address,item==null?name:R14FurnitureNames.Key(interiorId),size,item!=null && EffectiveWallFlag(item),item?.Native??true,!catalogFixture,item);
        EnableFurnitureInteraction(go);
    }
    static void SetDecorationName(DecorationItem deco,string displayKey,bool native)
    {
        if(native){
            if(!string.IsNullOrEmpty(deco.m_DisplayName?.m_LocalizationID))return;
            var label=deco.GetComponentInChildren<BreakDown>(true)?.m_LocalizedDisplayName;
            if(!string.IsNullOrEmpty(label?.m_LocalizationID)){deco.m_DisplayName=label;return;}
        }
        deco.m_DisplayName=new LocalizedString{m_LocalizationID=displayKey};
    }
    static void SetupDecoration(GameObject go,string address,string display,Vector3 size,bool wall,bool native,bool allowInInventory=true,R14Interior.Item? item=null)
    {
        if(go.GetComponent<GearItem>()!=null)return;
        var deco=go.GetComponent<DecorationItem>();
        if(deco==null){
            var defaults=Prefab(DecorationDefaultsAddress).GetComponent<DecorationItem>();
            deco=go.AddComponent<DecorationItem>();
            deco.m_AllowInInventory=allowInInventory;
            deco.m_ActionPicker=defaults.m_ActionPicker;
            // Vanilla's crate icon is also usable when an authored decoration
            // has neither its own inventory icon nor an optional icon provider.
            deco.m_IconReference=new("6b2377a17bd75f04da5ad3fcfef48d35");
            deco.m_Weight=Il2CppTLD.IntBackedUnit.ItemWeight.FromKilograms(Math.Clamp(size.x*size.y*size.z*2f,.1f,30f));
            deco.m_PlacementRules=PlaceMeshRules.Default|PlaceMeshRules.IgnoreCloseObjects|
                (wall?PlaceMeshRules.AllowWallPlacement:PlaceMeshRules.AllowFloorPlacement|PlaceMeshRules.AllowStacking);
            foreach(var c in go.GetComponentsInChildren<Collider>(true))
                if(c.gameObject.layer==vp_Layer.Default || c.gameObject.layer==vp_Layer.TerrainObject)c.gameObject.layer=vp_Layer.InteractiveProp;
            if(go.layer==vp_Layer.Default || go.layer==vp_Layer.TerrainObject)go.layer=vp_Layer.InteractiveProp;
        }
        if(!allowInInventory)deco.m_AllowInInventory=false;
        NormalizeVanillaPlacementRules(deco,item);
        SetDecorationName(deco,display,native);
        deco.m_DecorationPrefab=new(address);
        if(go.GetComponent<Placeable>() is {} placed)placed.m_Addressable=new(address);
    }
    static void EnableFurnitureInteraction(GameObject go)
    {
        var deco=go.GetComponent<DecorationItem>();
        if(deco==null)return;
        var breakdown=deco.m_Breakdown ?? go.GetComponent<BreakDown>();
        if(breakdown!=null)breakdown.m_AllowEditModePlacement=true;
        deco.enabled=true;
        deco.GatherRenderers();
        deco.RefreshInteractionSetup();
    }
    internal static GameObject Template(int id,Transform library)
    {
        var item=R14Interior.Get(id);
        if(UsesCatalogPlaceable(id)){
            var nativeGo=Build(id,Vector3.zero,Quaternion.identity,false,library);
            if(id==2)foreach(var door in nativeGo.GetComponentsInChildren<BrokenDecorationInteraction>(true))
                door.UpdateState(BrokenDecorationState.Repaired);
            EnableFurnitureInteraction(nativeGo);
            nativeGo.SetActive(true);
            return nativeGo;
        }
        // Old inventories, shore containers, and ashore safehouses may still request
        // a former composed furnishing's catalog address; forward straight to the vanilla prefab.
        if(item.Native){
            var prefab=Prefab(item.Address);
            if(prefab.GetComponent<Placeable>()==null)
                throw new InvalidDataException("Native item lacks Placeable for legacy catalog request: "+item.Name);
            var prefabDeco=prefab.GetComponent<DecorationItem>();
            bool needPocketable=prefabDeco!=null && !prefabDeco.m_AllowInInventory;
            if(needPocketable || id==103){
                var clone=UObject.Instantiate(prefab,library,false);
                clone.name=prefab.name;
                try{
                    if(needPocketable){
                        var cloneDeco=clone.GetComponent<DecorationItem>();
                        if(cloneDeco!=null){
                            cloneDeco.m_AllowInInventory=true;
                            if(string.IsNullOrEmpty(cloneDeco.m_IconReference?.AssetGUID))
                                cloneDeco.m_IconReference=new("6b2377a17bd75f04da5ad3fcfef48d35");
                        }
                    }
                    FixMirrorWallPoint(clone,id);
                    clone.SetActive(true);
                    return clone;
                }catch{UObject.Destroy(clone);throw;}
            }
            return prefab;
        }
        var go=string.IsNullOrEmpty(item.Donor)?new GameObject(item.Name):UObject.Instantiate(Prefab(item.Donor),library,false);
        go.name=item.Name;
        go.transform.SetParent(library,false);
        try{
            // Generic composed containers retain their donor inventory.
            if(item.Donor.Length>0){
                foreach(var r in go.GetComponentsInChildren<Renderer>(true))r.enabled=false;
                foreach(var c in go.GetComponentsInChildren<Collider>(true))c.enabled=false;
            }
            go.transform.localPosition=Vector3.zero;go.transform.localRotation=Quaternion.identity;go.transform.localScale=Vector3.one;
            var mark=new GameObject(Marker+id).transform;
            mark.SetParent(go.transform,false);
            var container=go.GetComponentInChildren<Container>(true);
            // Inactive library templates are skipped by SCPlus's active-child
            // layer walk. Give their authored hit surfaces the placement layer.
            if(id==90)FitToilet(mark,item);
            else if(id==91)FitVanity(go,mark,item);
            else R14Interior.FitParts(mark,item.Parts,true,c=>c.gameObject.layer=vp_Layer.InteractiveProp,
                collisionRoot:container==null || container.gameObject==go?go:null);
            if(go.layer==vp_Layer.Default || go.layer==vp_Layer.TerrainObject)go.layer=vp_Layer.InteractiveProp;
            if(container!=null && container.gameObject!=go){
                // Keep the replacement hit surfaces in the container's interaction hierarchy.
                var surfaces=mark.gameObject.GetComponentsInChildren<MeshCollider>(true);
                foreach(var c in surfaces)c.transform.SetParent(container.transform,true);
            }
            var placement=go.GetComponent<Placeable>()??go.AddComponent<Placeable>();
            placement.m_Guid="";placement.m_Addressable=new(R14Catalog.Address(id));
            SetupDecoration(go,item);
            go.SetActive(true);
            return go;
        }catch{UObject.Destroy(go);throw;}
    }
    static Bounds ModelBounds(GameObject go)
    {
        Bounds total=default;bool first=true;
        var root=go.transform.worldToLocalMatrix;
        foreach(var mf in go.GetComponentsInChildren<MeshFilter>(true)){
            var mr=mf.GetComponent<MeshRenderer>();
            if(mf.sharedMesh==null || mr==null || !mr.enabled)continue;
            // The staged hull is inactive. Hidden alternate meshes inside the prefab still stay excluded.
            var t=mf.transform;
            while(t!=go.transform && t.gameObject.activeSelf)t=t.parent;
            if(t!=go.transform)continue;
            var m=root*mf.transform.localToWorldMatrix;
            var b=mf.sharedMesh.bounds;
            for(int n=0;n<8;n++){
                var p=m.MultiplyPoint3x4(new Vector3((n&1)==0?b.min.x:b.max.x,(n&2)==0?b.min.y:b.max.y,(n&4)==0?b.min.z:b.max.z));
                if(first){first=false;total=new Bounds(p,Vector3.zero);}else total.Encapsulate(p);
            }
        }
        if(first)throw new InvalidDataException("Native model has no visible mesh: "+go.name);
        return total;
    }
    internal static GameObject Create(int id,Vector3 pos,Quaternion rot,bool firstPlacement,GameObject? prepared=null)
    {
        var go=prepared!=null?prepared:Build(id,pos,rot,firstPlacement,null);
        try{
            if(prepared!=null){
                go.transform.SetParent(null,true);
                if(!firstPlacement)go.transform.SetPositionAndRotation(pos,rot);
            }
            go.SetActive(true);
            if(go.GetComponent<Placeable>() is {} placed){
                if(string.IsNullOrEmpty(placed.m_Guid))placed.m_Guid=Guid.NewGuid().ToString("D");
                if(PlaceableManager.GetPlacementState(placed)==PlacementState.Unregistered)PlaceableManager.Add(placed);
                PlaceableManager.SetActive(placed,true);
            }
            if(id==2)foreach(var door in go.GetComponentsInChildren<BrokenDecorationInteraction>(true))
                door.UpdateState(BrokenDecorationState.Repaired);
            EnableFurnitureInteraction(go);
            return go;
        }catch{go.SetActive(false);UObject.Destroy(go);throw;}
    }
    static GameObject Build(int id,Vector3 pos,Quaternion rot,bool firstPlacement,Transform? parent)
    {
        var item=R14Interior.Get(id);
        GameObject? go=null;
        try{
            var offset=Vector3.zero;
            if(item.Native){
                var prefab=Prefab(item.Address);
                go=UObject.Instantiate(prefab,pos,rot,parent);
                go.name=prefab.name;
                go.SetActive(parent==null);
                // The optional video mod adds a screen, UI and camera under LOD0.
                // Only the vanilla TV body determines the fit on the cabinet.
                var b=id==50
                    ?go.transform.Find("OBJ_Television_LOD0").GetComponent<MeshFilter>().sharedMesh.bounds
                    :ModelBounds(go);
                var size=V(item.Size);
                var scale=go.transform.localScale;
                if(!item.KeepNativeScale && id is not (19 or 50)){
                    scale=new Vector3(size.x/Math.Max(.001f,b.size.x),size.y/Math.Max(.001f,b.size.y),size.z/Math.Max(.001f,b.size.z));
                    go.transform.localScale=scale;
                }
                offset=Vector3.Scale(new Vector3(b.center.x,b.min.y,b.center.z),scale);
                if(firstPlacement)go.transform.position=pos-rot*offset;
                if(R14VanillaMigration.TryGet(id,out var mig) && mig!=null && mig.ClearNewContainer)
                    ClearEmptyNewContainer(go);
                FixMirrorWallPoint(go,id);
            }else{
                go=UObject.Instantiate(R14Catalog.Model(id),pos,rot,parent);
                go.name=item.Name;
                if(parent!=null)go.SetActive(false);
                return go;
            }
            var mark=new GameObject(Marker+id).transform;
            mark.SetParent(go.transform,false);
            if(item.Native && item.Extra.Length>0){
                var scale=go.transform.localScale;
                mark.localScale=new Vector3(1/scale.x,1/scale.y,1/scale.z);
                mark.localPosition=Vector3.Scale(offset,mark.localScale);
                R14Interior.FitParts(mark,item.Extra,true);
            }
            if(UsesCatalogPlaceable(id)){
                var placement=go.GetComponent<Placeable>()??go.AddComponent<Placeable>();
                placement.m_Guid="";
                placement.m_Addressable=new(R14Catalog.Address(id));
            }
            SetupDecoration(go,item);
            return go;
        }catch{
            if(go!=null){go.SetActive(false);UObject.Destroy(go);}
            throw;
        }
    }
}

public sealed partial class Mod
{
    internal static GameObject? TakePreparedFurniture(int layout,string instance)=>
        ship!=null && ship.PreparedFurniture.Remove((layout,instance),out var go)?go:null;

    internal static bool IsFittedInteriorRoot(GameObject root)=>deckItems.TryGetValue(root.GetInstanceID(),out var item)
        && item.Pose.Key.InteriorId>0;

    // Keep the native action picker, placement, cancel and confirm operations.
    // In cabin edit mode a hit on a mesh or an appliance handle selects its furnishing.
    static partial void ResolveCargoDisplayName(R4CargoKey key,GameObject? root,ref string? label)
    {
        R14Interior.Item? layout=key.InteriorId>0 && R14Interior.HasLayout(key.InteriorId)
            ? R14Interior.Get(key.InteriorId) : null;
        if(layout!=null && !layout.Native){
            string display=layout.DisplayLabel();
            if(!string.IsNullOrWhiteSpace(display)){label=display;return;}
        }
        var target=root!=null?root:R4CargoIdentity.TryFindSaved(key);
        if(target!=null){
            var gear=target.GetComponent<GearItem>();
            if(gear!=null && !string.IsNullOrWhiteSpace(gear.DisplayName)){label=gear.DisplayName;return;}
            var deco=target.GetComponent<DecorationItem>();
            if(deco!=null && !string.IsNullOrWhiteSpace(deco.DisplayName)){label=deco.DisplayName;return;}
            var container=target.GetComponent<Container>();
            if(container?.LocalizedDisplayName is {} loc && loc.IsSet()){
                string display=loc.Text();
                if(!string.IsNullOrWhiteSpace(display)){label=display;return;}
            }
        }
        if(layout!=null){
            string display=layout.DisplayLabel();
            if(!string.IsNullOrWhiteSpace(display))label=display;
        }
    }

    static void InteriorUnderCrosshairs(PlayerManager __instance,float __0,ref GameObject __result)
    {
        if(!R4CargoSafehouse.EditingCabin || __instance.m_ObjectToPlace!=null || __0<=0)return;
        Transform hit;
        if(__result!=null)hit=__result.transform;
        else{
            var view=GameManager.GetMainCamera();
            if(view==null || !Physics.Raycast(view.transform.position,view.transform.forward,out var contact,
                __0,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore))return;
            hit=contact.collider.transform;
        }
        var owner=DeckOwner(hit);
        if(owner?.Pose.Key.InteriorId>0 && !owner.Held && !CargoIsStored(owner.Root))
            __result=owner.Root;
    }

    static bool MoveInteriorGear(GearItem __instance,ref bool __result)
    {
        if(!R4CargoSafehouse.EditingCabin || __instance.m_InPlayerInventory || __instance.m_InsideContainer ||
           !IsFittedInteriorRoot(__instance.gameObject))return true;
        var manager=GameManager.GetPlayerManagerComponent();
        if(manager==null || manager.m_ObjectToPlace!=null)return true;
        __result=manager.StartPlaceMesh(__instance.gameObject,PlaceMeshFlags.None,
            PlaceMeshRules.Default|PlaceMeshRules.AllowFloorPlacement|PlaceMeshRules.AllowStacking|PlaceMeshRules.IgnoreCloseObjects);
        return false;
    }

    const int MaxInteriorAttempts=3;
    static readonly Queue<(int Id,int Attempts,float ReadyAt)> pendingInterior=new();
    static readonly List<int> deferredInterior=new();
    static void StartInterior(IEnumerable<int> ids)
    {
        pendingInterior.Clear();deferredInterior.Clear();
        foreach(int id in ids.Distinct().Where(Valid).OrderBy(id=>R14Interior.Get(id).Position[1]))
            pendingInterior.Enqueue((id,0,0));
        static bool Valid(int id){
            if(R14Interior.IsRetiredFactoryItem(id))return false;
            if(R14Interior.HasLayout(id))return true;
            MelonLoader.MelonLogger.Warning($"跳过没有布局定义的初始内装 {id}。");
            return false;
        }
    }
    static int[]? InteriorPending()=>pendingInterior.Count==0 && deferredInterior.Count==0?null:
        pendingInterior.Select(row=>row.Id).Concat(deferredInterior).ToArray();
    static void FitPendingInterior(bool wholeCabin=false)
    {
        if(ship?.Furnished!=true || !pendingInterior.TryPeek(out var next) || next.ReadyAt>Time.unscaledTime)return;
        var vessel=ship;
        var hull=vessel.Root.transform;
        // An already saved instance owns its inventory, even if an older save also lists its factory slot as pending.
        HashSet<int>? restoredSlots=null;
        if(wholeCabin && (missingCargo.Count>0 || deckItems.Count>0)){
            restoredSlots=new HashSet<int>();
            void CollectRestoredInteriorIds(R4CargoPayload? payload){
                if(payload==null)return;
                foreach(var part in payload.Parts){
                    if(part.Attached is {} att){
                        if(att.Key.InteriorId>0)restoredSlots.Add(att.Key.InteriorId);
                        CollectRestoredInteriorIds(att.Item);
                    }
                    if(part.Decorations!=null)foreach(var dec in part.Decorations){
                        if(dec.Key.InteriorId>0)restoredSlots.Add(dec.Key.InteriorId);
                        CollectRestoredInteriorIds(dec.Item);
                    }
                }
            }
            foreach(var p in missingCargo){
                if(p.OriginalMount && p.Key.InteriorId>0)restoredSlots.Add(p.Key.InteriorId);
                CollectRestoredInteriorIds(p.Payload);
            }
            foreach(var d in deckItems.Values){
                if(d.Pose.OriginalMount && d.Pose.Key.InteriorId>0)restoredSlots.Add(d.Pose.Key.InteriorId);
                CollectRestoredInteriorIds(d.Pose.Payload);
            }
        }
        int count=wholeCabin?pendingInterior.Count:Math.Min(6,pendingInterior.Count);
        var mountedBatch=new List<DeckItem>(count);
        double deadline=Time.realtimeSinceStartupAsDouble+.002;
        bool outerShadowDefer=deferShadowPurge;
        deferShadowPurge=true;
        try{
        for(int n=0;n<count && pendingInterior.Peek().ReadyAt<=Time.unscaledTime;n++){
            var (id,attempts,_)=pendingInterior.Peek();
            if(restoredSlots?.Contains(id)==true){pendingInterior.Dequeue();continue;}
            var item=R14Interior.Get(id);
            GameObject? go=null;
            DeckItem? mounted=null;
            try{
                go=R14Furnishing.Create(id,hull.TransformPoint(V(item.Position)),hull.rotation*Quaternion.Euler(0,R14Furnishing.EffectiveFactoryYaw(item),0),true,TakePreparedFurniture(id,""));
                if(!R4CargoIdentity.TryDescribe(go,true,out var key))throw new InvalidDataException("不能登记艇载身份");
                key.InteriorId=id;key.BakedPath=key.AssetScene=key.BakedRegion=null;
                var pose=CargoPose(go,key);pose.OriginalMount=true;
                mounted=AttachCargo(go,pose);
            }catch(Exception ex){
                if(go!=null && deckItems.TryGetValue(go.GetInstanceID(),out mounted)){
                    MelonLoader.MelonLogger.Warning($"保留已登记的初始内装 {id}：{ex.GetBaseException()}");
                }else{
                    if(go!=null){
                        try{go.SetActive(false);}catch(Exception cleanup){MelonLoader.MelonLogger.Warning(cleanup.Message);}
                        try{UObject.Destroy(go);}catch(Exception cleanup){
                            // Don't create another copy while the original may still exist in this scene.
                            attempts=MaxInteriorAttempts-1;MelonLoader.MelonLogger.Warning(cleanup.Message);
                        }
                    }
                    if(++attempts<MaxInteriorAttempts)pendingInterior.Enqueue((id,attempts,Time.unscaledTime+5));
                    else deferredInterior.Add(id);
                    if(attempts==1 || attempts==MaxInteriorAttempts)
                        MelonLoader.MelonLogger.Warning($"初始内装 {id} {item.Name} {(attempts==MaxInteriorAttempts?"留待下次加载":"稍后重试")}：{ex.GetBaseException()}");
                }
            }
            pendingInterior.Dequeue();
            if(mounted!=null){mounted.Surface=vessel.HullSupport;mountedBatch.Add(mounted);}
            if(!wholeCabin && Time.realtimeSinceStartupAsDouble>=deadline)break;
        }
        }finally{
            deferShadowPurge=outerShadowDefer;
            if(!outerShadowDefer)FlushShadowPurge();
        }
        if(pendingInterior.Count==0 && deferredInterior.Count==0)MelonLoader.MelonLogger.Msg("R14 initial furnishings installed.");
        if(mountedBatch.Count==0)return;
        try{Physics.SyncTransforms();}
        catch(Exception ex){MelonLoader.MelonLogger.Warning($"初始内装沿用船体支撑：{ex.GetBaseException()}");return;}
        foreach(var mounted in mountedBatch){
            try{
                if(SupportedCargo(mounted.Root,true) is {Aboard:true} contact)AssignSupport(mounted,contact);
            }catch(Exception ex){
                AssignSupport(mounted,new(vessel.HullSupport,null,true,0));
                MelonLoader.MelonLogger.Warning($"内装 {mounted.Pose.Key.InteriorId} 沿用船体支撑：{ex.GetBaseException()}");
            }
        }
        TryAttachUntouchedFactoryPotToStove();
    }
}
