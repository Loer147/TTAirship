using Il2Cpp;
using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    static Panel_Map? pilotMap;
    static int pilotMapFrame=-1;
    static readonly R4Presentation mapRead=new("原版地图状态"),mapAction=new("原版地图操作");
    static float nextPassageMapClose;
    static float nextMapLookup;
    static Panel_Map? nativeMap;

    // Panel_Base.IsEnabled in the current game reads its GameObject.activeSelf. Keep
    // that native visibility test available when a panel callback or patch throws.
    static bool? MapOpen(Panel_Map? map)
    {
        if(map is null)return false;
        if(mapRead.Ready)try{return map!=null && map.IsEnabled();}catch(Exception ex){mapRead.Failed(ex);}
        try{return map!=null && map.gameObject.activeSelf;}
        catch(Exception ex){mapRead.Failed(ex);return null;}
    }
    static bool PilotMapOpen()
    {
        try{
            if(MapOpen(pilotMap)!=false)return true;
            if(!controls.Seated)return false;
            if(nativeMap==null && Time.unscaledTime>=nextMapLookup){
                nextMapLookup=Time.unscaledTime+1;
                nativeMap=InterfaceManager.GetPanel<Panel_Map>();
                if(nativeMap!=null)nextMapLookup=0;
            }
            return nativeMap!=pilotMap && MapOpen(nativeMap)==true;
        }catch(Exception ex){mapRead.Failed(ex);return false;}
    }

    static bool CloseMapForPassage()
    {
        try{
            var map=nativeMap=InterfaceManager.GetPanel<Panel_Map>();
            if(map==null)map=pilotMap;
            if(map==null || MapOpen(map)==false){nextPassageMapClose=0;return true;}
            var owner=seatOwner;
            if(controls.Seated && (owner==null || owner!=GameManager.GetPlayerManagerComponent()))return false;
            if(Time.unscaledTime<nextPassageMapClose)return false;
            nextPassageMapClose=Time.unscaledTime+1;
            try{map.Enable(false);}
            catch(Exception ex){
                mapAction.Failed(ex);
                if(MapOpen(map)!=false)map.OnCancel();
            }
            if(MapOpen(map)!=false)return false;
            pilotMapFrame=Time.frameCount;
            if(controls.Seated && owner!=null && owner==seatOwner && owner==GameManager.GetPlayerManagerComponent() &&
                owner.GetControlMode()==PlayerControlMode.Normal)owner.SetControlMode(PlayerControlMode.Locked);
            pilotMap=null;nextPassageMapClose=0;
            return true;
        }catch(Exception ex){mapAction.Failed(ex);return false;}
    }

    // GameManager and Melon can read the same Rewired press in either order.
    // Use one transition for both, keeping the player's walking controller locked.
    static bool BeforePilotMapAction()=>!ready || faulted || !controls.Seated || !WorldReady() || !HandlePilotMap();

    static bool HandlePilotMap()
    {
        if(!controls.Seated)return false;
        if(pilotMapFrame==Time.frameCount)return true;
        try{
            var owner=seatOwner;
            if(owner==null || owner!=GameManager.GetPlayerManagerComponent())return false;
            if(pilotMap is not null){
                if(pilotMap==null || MapOpen(pilotMap)==false){
                    // Escape and navigation to another native panel can also close the map.
                    if(Paused() || boiler?.Busy==true)return false;
                    if(owner.GetControlMode()==PlayerControlMode.Normal)owner.SetControlMode(PlayerControlMode.Locked);
                    pilotMap=null;
                    pilotMapFrame=Time.frameCount;
                    return true;
                }
                if(!InputManager.GetApplicationHasFocus() || uConsole.m_On || modMenuOpen?.GetValue(null) is true
                    || InterfaceManager.IsPanelEnabled<Panel_PauseMenu>() || !InputManager.GetOpenMapPressed(pilotMap))return false;
                pilotMapFrame=Time.frameCount;
                try{pilotMap.OnCancel();}
                catch(Exception ex){
                    mapAction.Failed(ex);
                    if(MapOpen(pilotMap)!=false)pilotMap.Enable(false);
                }
                return true;
            }

            if(!InputManager.GetOpenMapPressed(GameManager.Instance()) || GameManager.m_BlockNonMovementInput
                || Paused() || boiler?.Busy==true || owner.GetControlMode()!=PlayerControlMode.Locked)return false;
            var map=nativeMap=InterfaceManager.GetPanel<Panel_Map>();
            if(map==null)return false;
            cockpit.Release();
            pilotMapFrame=Time.frameCount;
            // A patched Enable may throw after opening the panel. Keep ownership until
            // its actual visibility and the player's native control mode can be checked.
            pilotMap=map;
            map.Enable(true);
            return true;
        }catch(Exception ex){mapAction.Failed(ex);return pilotMapFrame==Time.frameCount;}
    }
}
