using Il2Cpp;
using Il2CppTLD.IslandTransit;
using Il2CppTLD.OptionalContent;
using UnityEngine;
using WorldPoint=System.Numerics.Vector3;
using UObject=UnityEngine.Object;

namespace TTAirship;

internal static class R4IronRoad
{
    static IslandTransitExchangeBox? box;
    static R4AirRoutes.Endpoint? dock;
    static float nextRefresh;

    internal static bool ContentAvailable(string name)
    {
        var content=OptionalContentManager.Instance;
        if(content==null || !content.IsReadyToBeUsed)return false;
        if(content.m_Configs!=null)
            foreach(var config in content.m_Configs)
                if(config!=null && config.name==name)return content.CanUseContent(config);
        return false;
    }

    internal static void Reset()
    {
        box=null;dock=null;nextRefresh=0;
        R4AirRoutes.SetFerry(null);
    }

    internal static bool Refresh(string scene)
    {
        if(Time.unscaledTime<nextRefresh)return false;
        nextRefresh=Time.unscaledTime+2;
        if(scene!=R4AirRoutes.MainlandPort && dock==null && R4AirRoutes.From(scene).Length>0)return false;
        var previous=dock;
        if(!GameManager.IsOutDoorsScene(scene) || !ContentAvailable("DLC02")){box=null;dock=null;}
        else if(box==null || dock?.Scene!=scene || box.m_LoadScene==null){
            dock=null;box=null;
            // The dock may be inactive until the player is eligible to take the boat.
            foreach(var candidate in UObject.FindObjectsOfType<IslandTransitExchangeBox>(true)){
                if(!candidate.gameObject.scene.isLoaded)continue;
                var endpoint=ReadDock(candidate,scene);
                if(endpoint==null)continue;
                box=candidate;dock=endpoint;break;
            }
        }
        if(previous==dock)return false;
        R4AirRoutes.SetFerry(dock);
        return true;
    }

    static R4AirRoutes.Endpoint? ReadDock(IslandTransitExchangeBox b,string scene)
    {
        var door=b.m_LoadScene;
        if(door==null)return null;
        string destination=door.GetSceneToLoad();
        if(string.IsNullOrWhiteSpace(destination) || destination==scene ||
           (scene!=R4AirRoutes.MainlandPort && destination!=R4AirRoutes.MainlandPort) ||
           !GameManager.IsOutDoorsScene(destination) || string.IsNullOrWhiteSpace(door.m_ExitPointName))return null;
        return Endpoint(scene,destination,b.transform,door.m_ExitPointName);
    }

    static R4AirRoutes.Endpoint Endpoint(string scene,string destination,Transform at,string spawn)
    {
        var p=at.position;var f=at.forward;
        var anchor=new WorldPoint(p.x,p.y,p.z);
        var outward=new WorldPoint(f.x,0,f.z);
        if(outward.LengthSquared()<.001f)outward=WorldPoint.UnitZ;
        return new(R4AirRoutes.FerryId,scene,destination,
            destination==R4AirRoutes.MainlandPort?"荒芜据点":"巨釜岛港口",spawn,anchor,anchor,
            WorldPoint.Normalize(outward),p.y,p.y,destination,spawn);
    }

    internal static bool IsOpen(R4AirRoutes.Endpoint gate)
        => gate==dock && box!=null && box.m_LoadScene!=null && ContentAvailable("DLC02");

    internal static R4AirRoutes.Endpoint Arrival(string scene,string source,Transform player)
    {
        if(dock?.Scene==scene && dock.Destination==source)return dock;
        // The reverse ferry can be absent or not yet initialized. The native destination
        // spawn is already final here and serves as the arrival anchor.
        return Endpoint(scene,source,player,"");
    }
}
