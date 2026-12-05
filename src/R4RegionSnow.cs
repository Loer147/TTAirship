using Il2Cpp;
using UnityEngine;

namespace TTAirship;

// Map-placed road, roof and terrain snow have their own weather/wind activation
// components. Only those roots are registered here; fires, footprints and snow
// impact effects stay under their original owners.
internal sealed class R4RegionSnow
{
    ParticleActivationManager? manager;
    readonly Dictionary<int, R4SnowEmitter[]> groups=new();
    readonly HashSet<int> activeGroups=new(), added=new();
    readonly List<R4SnowEmitter> all=new(), near=new();
    float nextRegistry, nextNear;
    internal int RegistryScans { get; private set; }
    internal int BoundsPasses { get; private set; }
    internal void RefreshNearbyNextFrame() => nextNear=0;

    static bool RootName(string name) =>
        name.StartsWith("FX_SnowDriftRoad_",StringComparison.Ordinal) ||
        name.StartsWith("FX_SnowDriftRoof_",StringComparison.Ordinal) ||
        name.StartsWith("FX_SnowDriftPeak_",StringComparison.Ordinal) ||
        name.StartsWith("FX_SnowDriftTerrain_",StringComparison.Ordinal) ||
        name.StartsWith("FX_SnowDriftPatch_",StringComparison.Ordinal) ||
        name.StartsWith("FX_Snow_SlightlyToWindy",StringComparison.Ordinal) ||
        name.StartsWith("FX_Snow_VeryWindyToBlizzard",StringComparison.Ordinal);

    static bool ChildName(string name) => RootName(name) ||
        name.StartsWith("FX_SnowSheets",StringComparison.Ordinal) ||
        name.StartsWith("FX_SnowSweep",StringComparison.Ordinal) ||
        name.StartsWith("FX_SnowFlakes",StringComparison.Ordinal);

    internal List<R4SnowEmitter> Nearby(in Matrix4x4 toCabin)
    {
        float now=Time.unscaledTime;
        if(now>=nextRegistry)
        {
            var current=GameManager.GetParticleActivationManager();
            if(current!=manager) { Clear(); manager=current; }
            if(current!=null) Refresh(current);
            nextRegistry=now+4f;
            nextNear=now;
        }
        if(now>=nextNear)
        {
            BoundsPasses++;
            near.Clear();
            foreach(var card in all)
                if(card.Renderer!=null && card.System!=null && card.System.gameObject.activeInHierarchy &&
                    R4CabinSnow.OverlapsCabin(toCabin,card.Renderer.bounds,40f))
                    near.Add(card);
            nextNear=now+.5f;
        }
        return near;
    }

    void Refresh(ParticleActivationManager current)
    {
        RegistryScans++;
        activeGroups.Clear(); added.Clear(); all.Clear();
        var list=current.m_ParticleSystems;
        if(list!=null)
        for(int i=0, count=list.Count;i<count;i++)
        {
            var system=list[i];
            if(system==null || !RootName(system.name)) continue;
            int id=system.GetInstanceID();
            if(!activeGroups.Add(id)) continue;
            if(!groups.TryGetValue(id,out var cards))
            {
                var found=new List<R4SnowEmitter>();
                foreach(var child in system.GetComponentsInChildren<ParticleSystem>(true))
                {
                    if(child==null || !ChildName(child.name)) continue;
                    var renderer=child.GetComponent<ParticleSystemRenderer>();
                    if(renderer!=null) found.Add(new R4SnowEmitter(child,renderer,true,true));
                }
                groups.Add(id,cards=found.ToArray());
            }
            foreach(var card in cards)
                if(card.System!=null && added.Add(card.System.GetInstanceID())) all.Add(card);
        }
        if(groups.Count!=activeGroups.Count)
            foreach(int id in groups.Keys.Where(id=>!activeGroups.Contains(id)).ToArray()) groups.Remove(id);
    }

    internal void Clear()
    {
        manager=null;
        groups.Clear(); activeGroups.Clear(); added.Clear(); all.Clear(); near.Clear();
        nextRegistry=nextNear=0;
    }
}
