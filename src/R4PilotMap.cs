using Il2Cpp;
using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    static Panel_Map? pilotMap;
    static int pilotMapFrame=-1;

    static void CloseMapForPassage()
    {
        var map=InterfaceManager.GetPanel<Panel_Map>();
        if(map==null || !map.IsEnabled())return;
        map.Enable(false);
        pilotMap=null;pilotMapFrame=Time.frameCount;
        var pm=GameManager.GetPlayerManagerComponent();
        if(controls.Seated && pm.GetControlMode()==PlayerControlMode.Normal)pm.SetControlMode(PlayerControlMode.Locked);
    }

    // GameManager and Melon can read the same Rewired press in either order.
    // Use one transition for both, keeping the player's walking controller locked.
    static bool BeforePilotMapAction()=>!ready || faulted || !controls.Seated || !WorldReady() || !HandlePilotMap();

    static bool HandlePilotMap()
    {
        if(!controls.Seated)return false;
        if(pilotMapFrame==Time.frameCount)return true;

        if(pilotMap!=null){
            if(!pilotMap.IsEnabled()){
                // Escape and navigation to another native panel can also close the map.
                if(Paused() || boiler?.Busy==true)return false;
                pilotMap=null;
                var pm=GameManager.GetPlayerManagerComponent();
                if(pm.GetControlMode()==PlayerControlMode.Normal)pm.SetControlMode(PlayerControlMode.Locked);
                pilotMapFrame=Time.frameCount;
                return true;
            }
            if(!InputManager.GetApplicationHasFocus() || uConsole.m_On || modMenuOpen?.GetValue(null) is true
                || InterfaceManager.IsPanelEnabled<Panel_PauseMenu>() || !InputManager.GetOpenMapPressed(pilotMap))return false;
            pilotMapFrame=Time.frameCount;
            pilotMap.OnCancel();
            return true;
        }

        if(!InputManager.GetOpenMapPressed(GameManager.Instance()) || GameManager.m_BlockNonMovementInput
            || Paused() || boiler?.Busy==true || GameManager.GetPlayerManagerComponent().GetControlMode()!=PlayerControlMode.Locked)return false;
        var map=InterfaceManager.GetPanel<Panel_Map>();
        if(map==null)return false;
        cockpit.Release();
        pilotMapFrame=Time.frameCount;
        map.Enable(true);
        if(map.IsEnabled())pilotMap=map;
        return true;
    }
}
