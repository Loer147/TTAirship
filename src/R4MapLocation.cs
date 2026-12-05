using System.Reflection;
using Il2Cpp;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace TTAirship;

public sealed partial class Mod
{
    static FieldInfo? mapSettings,mapModuleEnabled,mapArrowEnabled;
    const string MapArrowSprite="ico_map_directional";
    // The native addressable catalog registers the two Skills prefabs by GUID.
    const string SkillsHd="58a3a7ceea4e8634fbfc470ea0f7017a",SkillsSd="3fbe769259373ce4bb6eaf6a511a1057";
    static Transform? restoredMapIcon;
    static UISprite? reboundMapWidget;
    static UIAtlas? oldMapAtlas,boundMapAtlas;
    static string? oldMapSprite;
    static AsyncOperationHandle<GameObject>? mapAtlasRequest;
    static int mapAtlasAttempts;
    static float retryMapAtlasAt;
    static float nextMapLocation;
    static int lastMapPage=-1;

    static void FindMapSettings()
    {
        const BindingFlags fields=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
        mapSettings=Type.GetType("TldHacks.ModMain, TldHacks")?.GetField("Settings",fields);
        mapModuleEnabled=mapSettings?.FieldType.GetField("MapM_Enabled",fields);
        mapArrowEnabled=mapSettings?.FieldType.GetField("MapM_PlayerArrow",fields);
    }

    static void ReleaseMapLocation()
    {
        ReleaseMapIcon();
        nextMapLocation=0;
        lastMapPage=-1;
    }

    static void ReleaseMapIcon()
    {
        if(restoredMapIcon!=null && restoredMapIcon.gameObject.activeSelf)restoredMapIcon.gameObject.SetActive(false);
        restoredMapIcon=null;
        ReleaseMapGraphic();
    }

    static void ReleaseMapGraphic()
    {
        if(reboundMapWidget!=null && reboundMapWidget.atlas==boundMapAtlas && reboundMapWidget.spriteName==MapArrowSprite){
            reboundMapWidget.atlas=oldMapAtlas;
            reboundMapWidget.spriteName=oldMapSprite;
            reboundMapWidget.MarkAsChanged();
        }
        reboundMapWidget=null;
        oldMapAtlas=null;
        boundMapAtlas=null;
        oldMapSprite=null;
        if(mapAtlasRequest?.IsValid()==true)Addressables.Release(mapAtlasRequest);
        mapAtlasRequest=null;
        mapAtlasAttempts=0;
        retryMapAtlasAt=0;
    }

    static bool HasMapArrow(UIAtlas? atlas)
    {
        if(atlas==null)return false;
        var material=atlas.spriteMaterial;
        if(material==null || material.mainTexture==null)return false;
        var sprite=atlas.GetSprite(MapArrowSprite);
        return sprite!=null && sprite.name==MapArrowSprite && sprite.width>0 && sprite.height>0;
    }

    static UIAtlas? LoadOriginalMapAtlas()
    {
        if(mapAtlasRequest?.IsValid()==true){
            if(!mapAtlasRequest.IsDone)return null;
            if(mapAtlasRequest.Status==AsyncOperationStatus.Succeeded)return mapAtlasRequest.Result?.GetComponent<UIAtlas>();
            Addressables.Release(mapAtlasRequest);
            mapAtlasRequest=null;
            retryMapAtlasAt=Time.unscaledTime+2;
        }
        if(mapAtlasAttempts>=3 || Time.unscaledTime<retryMapAtlasAt)return null;
        var key=InterfaceManager.GetReplacementAtlasLabel()=="SD" ? SkillsSd : SkillsHd;
        mapAtlasAttempts++;
        mapAtlasRequest=Addressables.LoadAssetAsync<GameObject>(key);
        return null;
    }

    static void EnsureMapGraphic(Transform icon)
    {
        var widget=icon.GetComponent<UISprite>();
        if(reboundMapWidget!=null && reboundMapWidget!=widget)ReleaseMapGraphic();
        if(widget==null || widget.spriteName==MapArrowSprite && HasMapArrow(widget.atlas))return;

        UIAtlas? atlas=null;
        var global=InterfaceManager.GetInstance()?.m_ScalableAtlases;
        if(global!=null){
            foreach(var candidate in global){
                if(HasMapArrow(candidate)){atlas=candidate;break;}
            }
        }
        if(atlas==null){
            atlas=LoadOriginalMapAtlas();
            if(!HasMapArrow(atlas))return;
        }
        if(reboundMapWidget!=widget || widget.atlas!=boundMapAtlas || widget.spriteName!=MapArrowSprite){
            reboundMapWidget=widget;
            oldMapAtlas=widget.atlas;
            oldMapSprite=widget.spriteName;
        }
        boundMapAtlas=atlas;
        widget.atlas=atlas;
        widget.spriteName=MapArrowSprite;
        widget.MarkAsChanged();
    }

    // Native page changes reset the arrow after the map add-on's open callback.
    static void AfterMapPageReset()
    {
        nextMapLocation=0;
    }

    static void AfterMapLocationEnable(bool enable)
    {
        if(!enable)ReleaseMapLocation();
    }

    static bool IsPlayerMapPage(Panel_Map map,int page,string? region)
    {
        if(string.IsNullOrEmpty(region) || page!=map.GetIndexOfCurrentScene())return false;
        if(page!=0)return true;
        // The native index also returns zero when all lookups miss. Verify the
        // first page against the same native scene/parent-region candidates.
        bool Match(string? key)=>string.Equals(key,region,StringComparison.OrdinalIgnoreCase);
        var current=map.GetMapNameOfCurrentScene();
        if(Match(current))return true;
        var forced=GameManager.m_SceneTransitionData?.m_ForceNextSceneLoadTriggerScene;
        if(!string.IsNullOrEmpty(forced) && Match(map.GetMapNameOfScene(forced)))return true;
        if(!string.IsNullOrEmpty(current)){
            var parent=InterfaceManager.GetRegionForScene(current);
            if(!string.IsNullOrEmpty(parent) && Match(map.GetMapNameOfScene(parent)))return true;
        }
        return false;
    }

    static void AfterMapLocationUpdate(Panel_Map __instance)
    {
        if(mapArrowEnabled==null || !__instance.IsEnabled())return;
        int page=__instance.m_RegionSelectedIndex;
        float now=Time.unscaledTime;
        if(page==lastMapPage && now<nextMapLocation)return;
        lastMapPage=page;
        nextMapLocation=now+.12f;

        // A separately loaded interior has its own coordinate system. Its root
        // is not a point on the outdoor region map. Leave it to the native UI.
        if(!WorldReady() || GameManager.GetWeatherComponent()?.IsIndoorScene()!=false){
            if(restoredMapIcon!=null || reboundMapWidget!=null || mapAtlasAttempts>0)ReleaseMapLocation();
            return;
        }
        var actor=GameManager.GetPlayerTransform();
        var settings=mapSettings?.GetValue(null);
        if(actor==null || settings==null || mapModuleEnabled?.GetValue(settings) is not true || mapArrowEnabled.GetValue(settings) is not true){
            if(restoredMapIcon!=null || reboundMapWidget!=null || mapAtlasAttempts>0)ReleaseMapLocation();
            return;
        }
        var icon=__instance.m_PlayerIcon;
        if(restoredMapIcon!=null && restoredMapIcon!=icon)ReleaseMapIcon();
        else if(reboundMapWidget!=null && reboundMapWidget.transform!=icon)ReleaseMapGraphic();
        if(icon==null){
            if(restoredMapIcon!=null || reboundMapWidget!=null || mapAtlasAttempts>0)ReleaseMapLocation();
            return;
        }
        var regions=__instance.m_UnlockedRegionNames;
        // GetIndexOfCurrentScene resolves indoor/transition scene aliases to the
        // unlocked parent region. Use the same region key as native ResetToNormal.
        var region=regions!=null && page>=0 && page<regions.Count ? regions[page] : null;
        if(__instance.IsWorldMapActive() || !IsPlayerMapPage(__instance,page,region)){
            if(icon.gameObject.activeSelf)icon.gameObject.SetActive(false);
            restoredMapIcon=null;
            ReleaseMapGraphic();
            return;
        }
        if(icon.parent==null || !icon.parent.gameObject.activeInHierarchy)return;
        EnsureMapGraphic(icon);
        icon.localPosition=__instance.WorldPositionToMapPosition(region!,actor.position);
        icon.localRotation=__instance.WorldRotationToMapRotation(region!,actor.rotation);
        if(!icon.gameObject.activeSelf){
            icon.gameObject.SetActive(true);
            restoredMapIcon=icon;
        }
    }
}
