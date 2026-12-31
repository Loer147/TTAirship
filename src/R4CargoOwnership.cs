extern alias Il2Cpp;
using HarmonyLib;
using Il2Cpp;
using Il2CppTLD.Gameplay;
using Il2CppTLD.PDID;
using Il2CppTLD.Placement;
using MelonLoader;
using UnityEngine;
using Native=Il2Cpp::Il2CppSystem.Collections.Generic;
using static TTAirship.AirshipAsset;
using PlacementRows=Il2Cpp::Il2CppSystem.Collections.Generic.List<Il2CppTLD.Placement.PlaceableInfoSaveData>;

namespace TTAirship;

public sealed partial class Mod
{
    // A source scene can restore authored scenery that isn't in its serialized
    // gear list. Keep the identity after the ship or its cargo has moved on.
    static Dictionary<string,List<R4CargoKey>> retiredCargo=new(StringComparer.Ordinal);
    static readonly Dictionary<string,R4CargoKey> authoredKeys=new(StringComparer.Ordinal);
    static readonly HashSet<string> cargoProblems=new(StringComparer.Ordinal);
    static readonly Dictionary<string,string> heldCargoNotes=new(StringComparer.Ordinal);
    sealed class CargoHandoff
    {
        internal readonly List<DeckItem> Released=new();
        internal readonly List<R4CargoPose> Deferred=new();
    }
    static CargoHandoff? cargoHandoff;
    static readonly Dictionary<int,GameObject> hiddenCargo=new();
    static readonly Dictionary<string,GameObject> localShoreDecorations=new(StringComparer.Ordinal);
    static Dictionary<string,R4CargoPayload> savedCargoMask=new(StringComparer.Ordinal);
    static float nextRetiredCargoCheck;
    static string cargoRegion="";
    static string CargoToken(R4CargoKey k)=>k.Kind+"/"+k.Id;

    static Dictionary<string,List<R4CargoKey>> SnapshotCargoLedger()
    {
        if(!ActiveSceneUnloaded && cargoRegion==GameManager.m_ActiveScene && retiredCargo.TryGetValue(cargoRegion,out var rows))
            foreach(var key in rows.ToArray()){
                if(!localShoreDecorations.TryGetValue(CargoToken(key),out var root))continue;
                if(root==null){ReleaseCargoClaim(key);continue;}
                if(key.Kind=="placeable" && key.ShoreDecoration!=null){
                    if(!CargoInPlayerUse(root) && !CargoIsStored(root) &&
                       root.GetComponent<Placeable>() is {} sp && !sp.m_Invalidated &&
                       R4CargoIdentity.ReadPlacementState(sp,out bool sm)==PlacementState.Active && sm)
                        ReleaseCargoClaim(key);
                    continue;
                }
                if(!CargoInPlayerUse(root) && !CargoIsStored(root))CaptureShoreDecoration(key,root);
            }
        return retiredCargo;
    }
    static void RestoreCargoLedger(Dictionary<string,List<R4CargoKey>>? saved)
    {
        heldCargoNotes.Clear();cargoHandoff=null;
        retiredCargo=saved??new(StringComparer.Ordinal);
        authoredKeys.Clear();
        foreach(var items in retiredCargo.Values)
            foreach(var key in items)if(key.BakedPath!=null)authoredKeys[CargoToken(key)]=key;
        EnterCargoRegion("");
    }
    static void EnterCargoRegion(string region)
    {
        hiddenCargo.Clear();localShoreDecorations.Clear();savedCargoMask.Clear();cargoProblems.Clear();nextRetiredCargoCheck=0;cargoRegion=region;
    }
    static void RecoverAuthoredPath(R4CargoKey key)
    {
        if(key.BakedPath==null && authoredKeys.TryGetValue(CargoToken(key),out var original)){
            key.AssetScene=original.AssetScene;key.BakedRegion=original.BakedRegion;key.BakedPath=original.BakedPath;
        }
        if(key.BakedPath!=null)authoredKeys[CargoToken(key)]=key;
    }
    static void RememberCargoClaim(R4CargoKey key)
    {
        if(key.Id.Length==0 || scene.Length==0)return;
        RecoverAuthoredPath(key);
        if(!retiredCargo.TryGetValue(scene,out var list))retiredCargo.Add(scene,list=new());
        if(key.ScName!=null && key.ScOrigin is {Length:3} at)
            list.RemoveAll(row=>row.Id!=key.Id && row.Kind==key.Kind && row.ScName==key.ScName &&
                row.ScNativeScene==key.ScNativeScene && row.ScOrigin is {Length:3} old && (V(at)-V(old)).sqrMagnitude<.0001f);
        int index=list.FindIndex(x=>x.Id==key.Id && x.Kind==key.Kind);
        var capture=key.Copy();capture.OriginOnly=false;capture.ShorePosition=null;capture.ShoreDecoration=null;
        localShoreDecorations.Remove(CargoToken(key));
        if(index<0)list.Add(capture);else list[index]=capture;
    }
    static bool InSourceRegion(string? original,string region)=>original==region ||
        original?.StartsWith(region+"_",StringComparison.Ordinal)==true;
    static bool HasSourceHere(R4CargoKey key)=>key.BakedPath!=null && InSourceRegion(key.BakedRegion??key.AssetScene,scene) ||
        key.ScName!=null && InSourceRegion(key.ScNativeScene,scene);
    static void ReleaseCargoClaim(R4CargoKey key,GameObject? shore=null)
    {
        if(!retiredCargo.TryGetValue(scene,out var list))return;
        int i=list.FindIndex(x=>x.Id==key.Id && x.Kind==key.Kind);
        // SCPlus can issue a new ID when loading a legitimate copy on shore.
        if(i<0 && shore!=null)i=list.FindIndex(x=>MatchesScOrigin(shore,x));
        if(i<0)return;
        var claim=list[i];
        var saveDecoration=shore!=null && CanSaveShoreDecoration(claim);
        if(!saveDecoration){localShoreDecorations.Remove(CargoToken(claim));claim.ShoreDecoration=null;}
        if(HasSourceHere(claim) || saveDecoration){
            claim.OriginOnly=true;
            claim.ShorePosition=shore!=null && claim.ScName!=null?A(shore.transform.position):null;
            if(saveDecoration)CaptureShoreDecoration(claim,shore!);
        }else list.RemoveAt(i);
        if(list.Count==0)retiredCargo.Remove(scene);
    }
    static void ReleaseConfirmedShoreClaim(GameObject candidate)
    {
        if(hydratingCargo || !loaded || cargoRegion!=GameManager.m_ActiveScene)return;
        var root=R4CargoIdentity.Root(candidate);
        if(root!=null && !deckItems.ContainsKey(root.GetInstanceID()) && !CargoIsStored(root) && R4CargoIdentity.TryReadKeyForRemoval(root,out var key)){
            hiddenCargo.Remove(root.GetInstanceID());
            var original=authoredKeys.GetValueOrDefault(CargoToken(key))??key;
            if(CanSaveShoreDecoration(original) &&
                (!retiredCargo.TryGetValue(scene,out var rows) || !rows.Exists(r=>r.Id==key.Id && r.Kind==key.Kind)))
                RememberCargoClaim(original);
            ReleaseCargoClaim(key,root);
        }
    }
    static bool CanSaveShoreDecoration(R4CargoKey key)=>key.Kind=="decoration" && (key.BakedPath!=null || key.InteriorId>0) && key.ScName==null;
    static partial void UpgradeLegacyCatalogLedger(HashSet<string>? upgradedIds)
    {
        foreach(var list in retiredCargo.Values){
            foreach(var claim in list){
                if(claim.Kind=="decoration" && (R14Furnishing.UsesCatalogPlaceable(claim.InteriorId) ||
                   (upgradedIds!=null && !string.IsNullOrEmpty(claim.Id) && upgradedIds.Contains(claim.Id)))){
                    claim.Kind="placeable";
                    if(string.IsNullOrEmpty(claim.Name) && R14Furnishing.UsesCatalogPlaceable(claim.InteriorId))
                        claim.Name=claim.InteriorId==1?"INTERACTIVE_StoveMetalA":"CONTAINER_KitchenCabinetBSink";
                    claim.ScName=claim.ScNativeScene=null;
                    claim.ScOrigin=null;
                    if(claim.ShoreDecoration?.Payload is {} payload){
                        if(R14Furnishing.UsesCatalogPlaceable(claim.InteriorId))
                            payload.Address=R14Catalog.Address(claim.InteriorId);
                        if(string.IsNullOrEmpty(payload.Body) && !string.IsNullOrEmpty(payload.Address))
                            payload.Body=SynthesizeCatalogPlaceableBody(claim,payload,claim.ShoreDecoration.Position,claim.ShoreDecoration.Rotation);
                        else if(!string.IsNullOrEmpty(payload.Body) && !string.IsNullOrEmpty(payload.Address)){
                            try{
                                var bodyData=Utils.DeserializeObject<Il2CppTLD.Placement.PlaceableSaveData>(payload.Body);
                                if(bodyData!=null){
                                    bodyData.m_Addressable=new(payload.Address);
                                    if(!string.IsNullOrEmpty(claim.Name))bodyData.m_Name=claim.Name;
                                    payload.Body=Utils.SerializeObject(bodyData);
                                }
                            }catch{}
                        }
                    }
                }
            }
        }
    }
    static void CaptureShoreDecoration(R4CargoKey key,GameObject root)
    {
        localShoreDecorations[CargoToken(key)]=root;
        try{
            key.ShoreDecoration=new(){Position=A(root.transform.position),Rotation=CargoArray(root.transform.rotation),
                Payload=R4CargoPayload.Capture(root,key)};
        }catch(Exception ex){ReportCargoProblem(key,ex);}
    }
    static void RestoreShoreDecoration(R4CargoKey key)
    {
        var row=key.ShoreDecoration;
        if(row==null || localShoreDecorations.ContainsKey(CargoToken(key)))return;
        var root=R4CargoIdentity.TryFindSaved(key)??PdidTable.GetGameObject(key.Id);
        if(root!=null){
            if(root.GetComponent<DecorationItem>() is {} decor && decor!=null &&
               (GameManager.GetInventoryComponent()?.DecorationInInventory(decor)==true ||
                (root.GetComponentInParent<Container>() is {} cont && cont!=null && cont.m_DecorationItems?.Contains(decor)==true))){
                ReleaseCargoClaim(key);return;
            }
            if(CargoInPlayerUse(root) || CargoIsStored(root) || deckItems.ContainsKey(root.GetInstanceID()))return;
        }
        hydratingCargo=true;
        try{
            var pos=V(row.Position);var rot=CargoRotation(row.Rotation);
            if(root==null)root=row.Payload.Restore(key,pos,rot);
            else if(R14Furnishing.LegacyFurniture(key,row.Payload) || R14Furnishing.IsOldFittedModel(root,key)){
                var pose=new R4CargoPose{Key=key,Payload=row.Payload,Position=new[]{pos.x,pos.y,pos.z},Rotation=new[]{rot.x,rot.y,rot.z,rot.w}};
                R14Furnishing.UpgradeFittedPose(pose);
                pos=V(pose.Position);rot=CargoRotation(pose.Rotation);
                row.Position=A(pos);row.Rotation=CargoArray(rot);
                root=R14Furnishing.ReplaceFittedModel(root,pose,pos,rot);
            }
            else row.Payload.ApplyToExisting(root,key,pos,rot);
            localShoreDecorations[CargoToken(key)]=root;
        }catch(Exception ex){ReportCargoProblem(key,ex);}
        finally{hydratingCargo=false;}
    }
    static void ReleaseCarriedSource(GameObject root)
    {
        if(hydratingCargo || !loaded || cargoRegion!=GameManager.m_ActiveScene ||
            !retiredCargo.TryGetValue(scene,out var list) || !R4CargoIdentity.TryReadKeyForRemoval(root,out var key))return;
        var claim=list.Find(c=>c.Id==key.Id && c.Kind==key.Kind || MatchesScOrigin(root,c));
        if(claim!=null)ReleaseCargoClaim(claim);
    }
    static bool IsGearInDeckSlot(GameObject root)
    {
        bool handled=false,inSlot=false;
        CheckFastGearInDeckSlot(root,ref handled,ref inSlot);
        if(handled)return inSlot;
        var gear=root.GetComponent<GearItem>();
        if(gear==null)return false;
        foreach(var item in deckItems.Values){
            if(item.Root==null || item.Root==root)continue;
            if(NestedCargoGear(item.Root).Any(nested=>nested==gear))return true;
        }
        return false;
    }
    internal static void ReportCargoProblem(R4CargoKey key,Exception ex)
    {
        if(cargoProblems.Add(CargoToken(key)+"/"+ex.Message))
            MelonLogger.Warning($"飞艇货物 {key.Name}（{key.Id}）暂未完成收存或恢复：{ex.Message}");
    }
    static bool ReadyToTravelWithCargo(SavedShip snapshot,out string why)
        =>ReadyToTravelWithCargo(snapshot,out why,out _);
    static bool ReadyToTravelWithCargo(SavedShip snapshot,out string why,out bool waitForChange)
        =>CheckCargoForTravel(snapshot,false,out why,out waitForChange);
    internal static string FriendlyCargoName(R4CargoKey key,GameObject? root=null)
    {
        string? label=null;
        try{ResolveCargoDisplayName(key,root,ref label);}catch{}
        if(!string.IsNullOrWhiteSpace(label))return label!;
        string raw=key.Name??"";
        if(raw.Length==0 || IsInternalCargoName(raw))
            return L10n.Pick("一件舱内物品","an onboard item");
        return raw;
    }
    static bool IsInternalCargoName(string name)
        =>name.StartsWith("GEAR_",StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("INTERACTIVE_",StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("CONTAINER_",StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("FURNITURE_",StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("OBJ_",StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("PROP_",StringComparison.OrdinalIgnoreCase)
        || name.Contains("_Prefab",StringComparison.OrdinalIgnoreCase);
    static bool CommitCargoForTravel(SavedShip snapshot,out string why)
    {
        try{return CheckCargoForTravel(snapshot,true,out why,out _);}
        catch(Exception ex){
            CancelCargoHandoff();
            MelonLogger.Warning($"[TTAirship] 艇上物资跨区打包中断：{ex}");
            why=L10n.Pick("艇上部分物品暂未整理就绪，请重新驶入航线出口再试。","Some items aboard are not ready to travel yet. Approach the route exit again to retry.");
            return false;
        }
    }
    static bool CheckCargoForTravel(SavedShip snapshot,bool commit,out string why,out bool waitForChange)
    {
        why="";waitForChange=true;
        bool heldWarming=false;
        CheckHeldWarmingForTravel(ref heldWarming);
        if(pendingPlacement!=null || heldWarming || settlingCargo.Values.Any(i=>NearCargoDeck(i.Root)) ||
           looseProps.Values.Any(i=>NearCargoDeck(i.Root)) || deckItems.Values.Any(i=>i.Held) || optionalCargo.Count!=0){
            why=L10n.Pick("正在等艇上物品摆放完成。","Waiting for items aboard the airship to finish being placed.");return false;
        }
        var failed=deckItems.Values.Where(i=>!i.CurrentPayload).ToArray();
        var keepInScene=new List<DeckItem>();
        foreach(var item in failed){
            if(item.Root!=null && ship?.Root!=null && !item.Root.transform.IsChildOf(ship.Root.transform) &&
               !DeckOwns(item.Root.transform.parent) && R4CargoPayload.NativeCanKeep(item.Root,item.Pose.Key)){
                keepInScene.Add(item);continue;
            }
            waitForChange=false;
            why=string.Format(L10n.Pick("无法完整装载「{0}」。请将它放入背包或卸到地面，再重新驶入出口。",
                "Cannot pack {0} safely. Put it in your inventory or offload it on shore, then approach the exit again."),FriendlyCargoName(item.Pose.Key,item.Root));
            return false;
        }
        var pending=snapshot.Cargo.Where(p=>p.NativeRegion==null && (p.Payload==null || p.PreferNative) &&
            !keepInScene.Any(item=>ReferenceEquals(item.Pose,p))).ToArray();
        if(pending.Length>0 && Time.unscaledTime<deckScanUntil){
            why=L10n.Pick("正在恢复艇上旧物资。","Waiting for the original cargo to load.");return false;
        }
        // Complete all decisions before releasing anything. Another item can still veto departure.
        if(!commit)return true;
        cargoHandoff??=new();
        foreach(var item in keepInScene){
            int id=item.Root.GetInstanceID();
            cargoHandoff.Released.Add(item);
            ReleaseCargoClaim(item.Pose.Key,item.Root);item.Release();deckItems.Remove(id);changedSupports.Add(id);
            RememberHeldCargo(item.Pose.Key,scene);
        }
        if(keepInScene.Count!=0)snapshot.Cargo=snapshot.Cargo.Where(row=>!keepInScene.Any(i=>ReferenceEquals(i.Pose,row))).ToArray();
        foreach(var row in pending){
            cargoHandoff.Deferred.Add(row);
            row.NativeRegion=scene;deferredNativeCargo.Add(row);RememberHeldCargo(row.Key,scene);
        }
        return true;
    }
    static void CompleteCargoHandoff()=>cargoHandoff=null;
    static void CancelCargoHandoff()
    {
        var transfer=cargoHandoff;
        cargoHandoff=null;heldCargoNotes.Clear();
        if(transfer==null)return;
        foreach(var row in transfer.Deferred){row.NativeRegion=null;deferredNativeCargo.Remove(row);}
        foreach(var item in transfer.Released){
            if(ship?.Root==null || item.Root==null || CargoIsStored(item.Root) || CargoInPlayerUse(item.Root))continue;
            int id=item.Root.GetInstanceID();
            if(deckItems.TryGetValue(id,out var other) && !ReferenceEquals(item,other))continue;
            deckItems[id]=item;
            try{
                RememberCargoClaim(item.Pose.Key);item.Freeze();PositionCargo(item);
            }catch(Exception ex){ReportCargoProblem(item.Pose.Key,ex);}
        }
    }
    static void RememberHeldCargo(R4CargoKey key,string origin)
        =>heldCargoNotes[CargoToken(key)]=FriendlyCargoName(key)+" ("+RegionName(origin)+")";
    static bool NeedsNativeRegion(R4CargoPose row)=>row.NativeRegion==null && (row.Payload==null || row.PreferNative);
    static void PreserveRemoteCargo(SavedShip snapshot,string origin)
    {
        foreach(var row in snapshot.Cargo.Where(NeedsNativeRegion)){
            row.NativeRegion=origin;RememberHeldCargo(row.Key,origin);
        }
    }
    static string ConsumeCargoDepartureNote()
    {
        if(heldCargoNotes.Count==0)return "";
        string names=string.Join(", ",heldCargoNotes.Values.Distinct());heldCargoNotes.Clear();
        return string.Format(L10n.Pick(" 留在原地区等待领取或恢复的物资：{0}。"," Cargo left in its original region for collection or recovery: {0}."),names);
    }
    static IEnumerable<GameObject> AuthoredCargo(R4CargoKey key,bool includeDeck)
    {
        if(key.BakedPath==null && key.ScName==null)yield break;
        var items=DecorationItem.s_DecorationItems;
        IEnumerable<GameObject> Candidates(){
            if(items!=null)foreach(var item in items)if(item!=null)yield return item.gameObject;
            // SCPlus keeps the authored original in its list while inactive;
            // it can already have left the native active decorations registry.
            if(key.ScName!=null && scList?.GetValue(null) is System.Collections.IList list)
                foreach(var entry in list)if(entry is Component c && c!=null)yield return c.gameObject;
        }
        var seen=new HashSet<int>();
        foreach(var root in Candidates()){
            if(!seen.Add(root.GetInstanceID()))continue;
            var item=root.GetComponent<DecorationItem>();
            if(item==null || (item.name!=key.Name && item.name!=key.Name+"(Clone)") || CargoInPlayerUse(root))continue;
            if(!includeDeck && deckItems.ContainsKey(root.GetInstanceID()))continue;
            if(GameManager.GetInventoryComponent()?.DecorationInInventory(item)==true ||
                root.GetComponentInParent<Container>()?.m_DecorationItems?.Contains(item)==true)continue;
            bool baked=key.BakedPath!=null && key.AssetScene==root.scene.name &&
                R4CargoIdentity.BakedPath(root.transform)==key.BakedPath;
            bool sc=MatchesScOrigin(root,key);
            if(!baked && !sc)continue;
            var id=ObjectGuid.MaybeGetGuidFromGameObject(root);
            // The authored SCPlus copy can receive a fresh PDID on each visit.
            if(!string.IsNullOrEmpty(id) && id!=key.Id && !sc)continue;
            yield return root;
        }
    }
    static GameObject? FindAuthoredCargo(R4CargoKey key)
    {
        var matches=AuthoredCargo(key,true).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }
    static void RetireNativeCopy(GameObject? root)
    {
        if(root==null || !root.activeInHierarchy || deckItems.ContainsKey(root.GetInstanceID()) ||
            IsGearInDeckSlot(root) || CargoInPlayerUse(root) || CargoIsStored(root) || R4CargoIdentity.Root(root)!=root)return;
        bool warmingTracked=false;
        CheckWarmingTracked(root,ref warmingTracked);
        if(warmingTracked)return;
        hiddenCargo[root.GetInstanceID()]=root;
        root.SetActive(false);
    }
    static Dictionary<string,List<GameObject>> BuildAuthoredIndex(bool includeSc)
    {
        const string cloneSuffix="(Clone)";
        var byName=new Dictionary<string,List<GameObject>>(StringComparer.Ordinal);
        var seen=new HashSet<int>();
        void AddCandidate(GameObject root){
            if(root==null || !seen.Add(root.GetInstanceID()) || !root.activeInHierarchy)return;
            if(deckItems.ContainsKey(root.GetInstanceID()) || CargoInPlayerUse(root))return;
            var item=root.GetComponent<DecorationItem>();
            if(item==null)return;
            var inv=GameManager.GetInventoryComponent();
            if(inv!=null && inv.DecorationInInventory(item))return;
            var container=root.GetComponentInParent<Container>();
            if(container!=null && container.m_DecorationItems!=null && container.m_DecorationItems.Contains(item))return;
            string name=item.name;
            string baseName=name.EndsWith(cloneSuffix,StringComparison.Ordinal)?name[..^cloneSuffix.Length]:name;
            if(!byName.TryGetValue(baseName,out var bucket))byName[baseName]=bucket=new();
            bucket.Add(root);
        }
        var items=DecorationItem.s_DecorationItems;
        if(items!=null)foreach(var item in items)if(item!=null)AddCandidate(item.gameObject);
        if(includeSc && scList?.GetValue(null) is System.Collections.IList list)
            foreach(var entry in list)if(entry is Component c && c!=null)AddCandidate(c.gameObject);
        return byName;
    }

    static IEnumerable<GameObject> MatchIndexedAuthored(R4CargoKey key,Dictionary<string,List<GameObject>> index,Dictionary<string,GameObject[]> sceneRoots)
    {
        if(key.BakedPath==null && key.ScName==null)yield break;
        if(!index.TryGetValue(key.Name,out var bucket))yield break;
        foreach(var root in bucket){
            if(root==null || !root.activeInHierarchy || deckItems.ContainsKey(root.GetInstanceID()) || CargoInPlayerUse(root))continue;
            bool baked=key.BakedPath!=null && key.AssetScene==root.scene.name &&
                R4CargoIdentity.BakedPath(root.transform,sceneRoots)==key.BakedPath;
            bool sc=MatchesScOrigin(root,key);
            if(!baked && !sc)continue;
            var id=ObjectGuid.MaybeGetGuidFromGameObject(root);
            if(!string.IsNullOrEmpty(id) && id!=key.Id && !sc)continue;
            yield return root;
        }
    }

    static void TickRetiredCargo()
    {
        if(cargoRegion!=GameManager.m_ActiveScene || Time.unscaledTime<nextRetiredCargoCheck ||
            !retiredCargo.TryGetValue(cargoRegion,out var list))return;
        nextRetiredCargoCheck=Time.unscaledTime+3;
        var pending=new HashSet<string>(missingCargo.Where(p=>p.NativeRegion==null || p.NativeRegion==scene).Select(p=>CargoToken(p.Key)));
        bool anyNeedIndex=list.Any(k=>!pending.Contains(CargoToken(k)) && (k.BakedPath!=null || k.ScName!=null));
        var index=anyNeedIndex?BuildAuthoredIndex(list.Any(k=>k.ScName!=null)):null;
        var sceneRoots=anyNeedIndex?new Dictionary<string,GameObject[]>(StringComparer.Ordinal):null;
        foreach(var key in list.ToArray()){
            if(pending.Contains(CargoToken(key)))continue;
            RestoreShoreDecoration(key);
            if(!key.OriginOnly)RetireNativeCopy(R4CargoIdentity.TryFindSaved(key));
            if(index==null || (key.BakedPath==null && key.ScName==null))continue;
            var copies=MatchIndexedAuthored(key,index,sceneRoots!).ToArray();
            GameObject? scShore=null;
            if(key.OriginOnly && key.ScName!=null && key.ShorePosition is {Length:3} shore){
                // SCPlus normally creates a fresh instance. A non-pickupable
                // fixture instead moves the native original to the saved pose.
                scShore=copies.Where(root=>MatchesScOrigin(root,key) && (IsScInstance(root) ||
                    (root.transform.position-V(shore)).sqrMagnitude<=.035f*.035f))
                    .OrderByDescending(IsScInstance).ThenByDescending(root=>R4CargoIdentity.NativeId(root)==key.Id)
                    .ThenBy(root=>(root.transform.position-V(shore)).sqrMagnitude).FirstOrDefault();
            }
            foreach(var root in copies){
                if(key.OriginOnly){
                    if(MatchesScOrigin(root,key)){
                        if(root==scShore)continue;
                    }else if(!string.IsNullOrEmpty(ObjectGuid.MaybeGetGuidFromGameObject(root)))continue;
                }
                RetireNativeCopy(root);
            }
        }
    }

    static void InstallCargoOwnershipCore(HarmonyLib.Harmony harmony)
    {
        void Scope(Type type,string method,string before){
            var target=R4GearCompat.ResolveHarmonyTarget(type,method,Type.EmptyTypes);
            harmony.Patch(target,new HarmonyMethod(typeof(Mod),before),finalizer:new HarmonyMethod(typeof(Mod),nameof(EndCargoMask)));
        }
        Scope(typeof(GearManager),nameof(GearManager.Serialize),nameof(MaskShipGear));
        Scope(typeof(ContainerManager),nameof(ContainerManager.Serialize),nameof(MaskShipContainers));
        Scope(typeof(CustomSpawnedItemManager),nameof(CustomSpawnedItemManager.SerializeAll),nameof(MaskShipBoxes));
        Scope(typeof(DecorationItem),nameof(DecorationItem.SerializeAll),nameof(MaskShipDecorations));
        Scope(typeof(FireManager),nameof(FireManager.Serialize),nameof(MaskShipFires));
        Scope(typeof(CuringStorage),nameof(CuringStorage.SerializeAllCuringStorage),nameof(MaskShipCures));
        Scope(typeof(FramedPhoto),nameof(FramedPhoto.SerializeFramedPhotos),nameof(MaskShipPhotos));
        Scope(typeof(OpenCloseManager),nameof(OpenCloseManager.SerializeAll),nameof(MaskShipDoors));
        Scope(typeof(WaterSourceManager),nameof(WaterSourceManager.Serialize),nameof(MaskShipWater));
        Scope(typeof(BreakDown),nameof(BreakDown.SerializeAll),nameof(MaskShipBreakdown));
        Scope(typeof(HarvestableManager),nameof(HarvestableManager.SerializeAll),nameof(MaskShipHarvest));
        Scope(typeof(BrokenDecorationInteraction),nameof(BrokenDecorationInteraction.SerializeAll),nameof(MaskShipRepairs));
        // SaveSceneData inlines SerializeScenePlacements into Serialize(false);
        // the global pass Serialize(true) selects only PlacementState.OnPlayer.
        var serializePlacements=R4GearCompat.ResolveHarmonyTarget(typeof(PlaceableManager),nameof(PlaceableManager.Serialize),new[]{typeof(bool)});
        harmony.Patch(serializePlacements,postfix:new HarmonyMethod(typeof(Mod),nameof(FilterShipPlacements)));
    }
    sealed class CargoMask
    {
        internal readonly List<Action> Undo=new();
        internal void Restore(){for(int i=Undo.Count-1;i>=0;i--)Undo[i]();}
    }
    static Exception? EndCargoMask(Exception? __exception,CargoMask? __state)
    {
        __state?.Restore();
        return __exception;
    }
    static void SetSavedCargoMask(SavedShip? saved)
    {
        var mask=new Dictionary<string,R4CargoPayload>(StringComparer.Ordinal);
        if(saved?.Cargo!=null)foreach(var pose in saved.Cargo)
            if(pose.Payload!=null && !pose.PreferNative)mask[CargoToken(pose.Key)]=pose.Payload;
        savedCargoMask=mask;
    }
    static IEnumerable<GameObject> ShipSaveRoots()
    {
        if(!cargoSaveAuthoritative || cargoRegion!=GameManager.m_ActiveScene)yield break;
        var visited=new HashSet<int>();
        foreach(var item in deckItems.Values){
            if(item.Root==null || CargoIsStored(item.Root))continue;
            bool inUse=item.Held || CargoInPlayerUse(item.Root);
            var payload=item.Pose.Payload;
            bool authoritative=inUse ? (payload!=null && !item.Pose.PreferNative) : item.CurrentPayload;
            if(!authoritative || payload==null ||
                !savedCargoMask.TryGetValue(CargoToken(item.Pose.Key),out var saved) || !ReferenceEquals(saved,payload))continue;
            foreach(var obj in CargoContents(item.Root,payload,visited))yield return obj;
        }
        foreach(var item in hiddenCargo.Values)if(item!=null && !item.activeInHierarchy)yield return item;
        var extraWarming=new List<GameObject>();
        CollectWarmingSaveRoots(visited,extraWarming);
        foreach(var obj in extraWarming)yield return obj;
    }
    static IEnumerable<GameObject> CargoContents(GameObject root,R4CargoPayload payload,HashSet<int> visited)
    {
        if(!visited.Add(root.GetInstanceID()))yield break;
        yield return root;
        var attached=payload.Parts.Where(p=>p.Attached!=null).Select(p=>p.Attached!)
            .GroupBy(p=>CargoToken(p.Key)).ToDictionary(g=>g.Key,g=>g.First());
        if(attached.Count>0)foreach(var gear in NestedCargoGear(root)){
            if(!R4CargoIdentity.TryReadKeyForRemoval(gear.gameObject,out var key) ||
                !attached.TryGetValue(CargoToken(key),out var row))continue;
            foreach(var obj in CargoContents(gear.gameObject,row.Item,visited))yield return obj;
        }
        if(!payload.Parts.Any(p=>p.Decorations is {Count:>0}))yield break;
        var packed=payload.Parts.Where(p=>p.Decorations!=null).SelectMany(p=>p.Decorations!)
            .GroupBy(p=>CargoToken(p.Key)).ToDictionary(g=>g.Key,g=>g.First());
        foreach(var c in root.GetComponentsInChildren<Container>(true)){
            if(!R4CargoPayload.OwnedComponent(root,c) || c.m_DecorationItems==null)continue;
            foreach(var child in c.m_DecorationItems){
                if(child==null || !R4CargoIdentity.TryReadKeyForRemoval(child.gameObject,out var key) ||
                    !packed.TryGetValue(CargoToken(key),out var row))continue;
                foreach(var obj in CargoContents(child.gameObject,row.Item,visited))yield return obj;
            }
        }
    }
    static void MaskShipGear(out CargoMask __state)
    {
        if(cargoSaveAuthoritative)observedSaveMasks|=CargoSaveMasks.Gear;
        __state=new();
        foreach(var root in ShipSaveRoots()){
            foreach(var g in root.GetComponentsInChildren<GearItem>(true))
                if(R4CargoPayload.OwnedComponent(root,g))HideGearFromScene(g,__state);
        }
    }
    static void HideGearFromScene(GearItem? g,CargoMask mask)
    {
        if(g==null || g.m_DisableSerialization || g.m_InPlayerInventory)return;
        mask.Undo.Add(()=>{if(g!=null)g.m_DisableSerialization=false;});
        g.m_DisableSerialization=true;
    }
    static void MaskShipContainers(out CargoMask __state)
    {
        if(cargoSaveAuthoritative)observedSaveMasks|=CargoSaveMasks.Containers;
        __state=new();
        foreach(var root in ShipSaveRoots())foreach(var c in root.GetComponentsInChildren<Container>(true)){
            if(c==null || c.m_DisableSerialization || !R4CargoPayload.OwnedComponent(root,c))continue;
            __state.Undo.Add(()=>{if(c!=null)c.m_DisableSerialization=false;});
            c.m_DisableSerialization=true;
        }
    }
    static void MaskShipBoxes(out CargoMask __state)
    {
        __state=new();var list=CustomSpawnedItemManager.s_Items;
        if(list==null)return;
        foreach(var root in ShipSaveRoots()){
            var item=root.GetComponent<CustomSpawnedItem>();
            if(item==null)continue;
            int i=list.IndexOf(item);
            if(i<0)continue;
            __state.Undo.Add(()=>{if(item!=null && !list.Contains(item))list.Insert(Math.Min(i,list.Count),item);});
            list.RemoveAt(i);
        }
    }
    static CargoMask HideParts<T>(Native.List<T>? list) where T:Component
    {
        var mask=new CargoMask();
        if(list==null)return mask;
        try{
            foreach(var root in ShipSaveRoots())foreach(var item in root.GetComponentsInChildren<T>(true)){
                if(item==null || !R4CargoPayload.OwnedComponent(root,item))continue;
                int i=list.IndexOf(item);
                if(i<0)continue;
                mask.Undo.Add(()=>{if(item!=null && !list.Contains(item))list.Insert(Math.Min(i,list.Count),item);});
                list.RemoveAt(i);
            }
        }catch{mask.Restore();throw;}
        return mask;
    }
    static void MaskShipDecorations(out CargoMask __state)
    {
        if(cargoSaveAuthoritative)observedSaveMasks|=CargoSaveMasks.Decorations;
        __state=HideParts(DecorationItem.s_DecorationItems);
    }
    static void MaskShipFires(out CargoMask __state)=>__state=HideParts(FireManager.m_Fires);
    static void MaskShipCures(out CargoMask __state)=>__state=HideParts(CuringStorage.s_AllCuringStorage);
    static void MaskShipPhotos(out CargoMask __state)=>__state=HideParts(FramedPhoto.s_AllFramedPhotos);
    static void MaskShipDoors(out CargoMask __state)=>__state=HideParts(OpenCloseManager.m_OpenClosers);
    static void MaskShipWater(out CargoMask __state)=>__state=HideParts(WaterSourceManager.m_WaterSources);
    static void MaskShipBreakdown(out CargoMask __state)=>__state=HideParts(BreakDown.m_BreakDownObjects);
    static void MaskShipHarvest(out CargoMask __state)=>__state=HideParts(HarvestableManager.m_Harvestables);
    static void MaskShipRepairs(out CargoMask __state)=>__state=HideParts(BrokenDecorationInteraction.s_BrokenDecorationItems);
    static void FilterShipPlacements(bool __0,PlacementRows __result)
    {
        if(__0 || __result==null || !cargoSaveAuthoritative)return;
        observedSaveMasks|=CargoSaveMasks.Placements;
        var ids=new HashSet<string>(StringComparer.Ordinal);
        var inactiveOwnedIds=new HashSet<string>(StringComparer.Ordinal);
        var hiddenIds=new HashSet<int>();
        foreach(var h in hiddenCargo.Values)if(h!=null)hiddenIds.Add(h.GetInstanceID());
        var handles=new HashSet<int>();
        foreach(var root in ShipSaveRoots()){
            bool hidden=hiddenIds.Contains(root.GetInstanceID());
            foreach(var p in root.GetComponentsInChildren<Placeable>(true)){
                if(p==null || !R4CargoPayload.OwnedComponent(root,p))continue;
                handles.Add(p.GetInstanceID());
                if(!string.IsNullOrEmpty(p.m_Guid)){
                    ids.Add(p.m_Guid);
                    if(!hidden)inactiveOwnedIds.Add(p.m_Guid);
                }
            }
        }
        if(handles.Count>0 && PlaceableManager.s_Placeables is {} registry){
            List<string>? stray=null;
            foreach(var key in registry.Keys){
                if(string.IsNullOrEmpty(key))continue;
                var h=registry[key]?.m_Handle;
                if(h==null || !handles.Contains(h.GetInstanceID()))continue;
                ids.Add(key);
                if(!hiddenIds.Contains(h.gameObject.GetInstanceID()))inactiveOwnedIds.Add(key);
                if(!string.IsNullOrEmpty(h.m_Guid) && key!=h.m_Guid)(stray??=new()).Add(key);
            }
            if(stray!=null)foreach(var key in stray)registry.Remove(key);
        }
        for(int i=__result.Count-1;i>=0;i--){
            var row=__result[i];
            if(row==null)continue;
            if((row.m_State==PlacementState.Active && ids.Contains(row.m_Guid)) ||
               (row.m_State==PlacementState.Inactive && inactiveOwnedIds.Contains(row.m_Guid)))
                __result.RemoveAt(i);
        }
    }
}
