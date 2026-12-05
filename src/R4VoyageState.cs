namespace TTAirship;

// One record per survival slot. A crossing keeps the source intact until a live
// destination has accepted the hull. The game's loaded region resolves a replay.
internal sealed class R4VoyageState
{
    public int Format {get;set;}=1;
    public bool SignalIssued {get;set;}
    public bool SignalUsed {get;set;}
    internal bool NeedsSignal=>!SignalIssued && !SignalUsed;
    public string Region {get;set;}="";
    public SavedShip? Vessel {get;set;}
    public R4Passage? Passage {get;set;}
    public Dictionary<string,List<SavedShip>> Legacy {get;set;}=new();
    public Dictionary<string,List<R4CargoKey>> CargoLedger {get;set;}=new();

    internal R4VoyageState ParkedCheckpoint()
    {
        var copy=(R4VoyageState)MemberwiseClone();
        copy.Passage=null;
        return copy;
    }

    internal static R4VoyageState Migrate(Dictionary<string,SavedShip> regions,string current)
    {
        var state=new R4VoyageState();
        if(regions.Count==0)return state;
        string selected=regions.ContainsKey(current)?current:regions.OrderByDescending(x=>x.Value.Aboard)
            .ThenByDescending(x=>x.Value.SavedAtHours??0).ThenBy(x=>x.Key,StringComparer.Ordinal).First().Key;
        state.Park(selected,regions[selected]);
        foreach(var item in regions)if(item.Key!=selected)state.Moor(item.Key,item.Value);
        return state;
    }

    internal SavedShip? ParkedIn(string region)=>Region==region?Vessel:null;
    internal SavedShip? SavedHullIn(string region)=>ParkedIn(region)??Legacy.GetValueOrDefault(region)?.FirstOrDefault();
    internal void Park(string region,SavedShip vessel)
    {
        // A normal save takes a fresh ship snapshot; keep the live hull's gate locks.
        if(Region==region && Vessel!=null)vessel.SuppressedAirways=Vessel.SuppressedAirways;
        Region=region;Vessel=vessel;
    }

    internal void SuppressAirway(string id)
    {
        if(Vessel!=null)(Vessel.SuppressedAirways??=new()).Add(id);
    }

    void Moor(string region,SavedShip vessel)
    {
        vessel.Aboard=false;vessel.ResumeBlockedSeat=false;
        if(!Legacy.TryGetValue(region,out var boats))Legacy.Add(region,boats=new());
        boats.Add(vessel);
    }

    // Pre-voyage saves could contain several independently furnished hulls.
    // Keep each entire cabin and boiler together. A player returning on foot can
    // board a moored hull after the travelling one has left this region.
    internal bool AdoptMoored(string region)
    {
        if(Passage!=null || Region==region || !Legacy.TryGetValue(region,out var boats) || boats.Count==0)return false;
        if(Vessel!=null)Moor(Region,Vessel);
        var recovered=boats[0];boats.RemoveAt(0);
        if(boats.Count==0)Legacy.Remove(region);
        Park(region,recovered);return true;
    }

    internal void Begin(string source,SavedShip vessel,R4Passage passage)
    {
        if(Passage!=null || source!=Region || source==passage.Destination || vessel==null)
            throw new InvalidOperationException(L10n.Pick("飞艇已在转场，或出发地区与记录不符。","The airship is already in transit or its departure region has changed."));
        Park(source,vessel);Passage=passage;
    }

    internal void Land(string region,SavedShip vessel)
    {
        if(Passage?.Destination!=region)throw new InvalidOperationException(L10n.Pick("到达地区与航线不符。","The arrival region does not match this route."));
        bool ferryArrival=Passage.Id==R4AirRoutes.FerryId;
        Park(region,vessel);Passage=null;
        vessel.SuppressedAirways=null;
        var p=vessel.Position;
        var center=new System.Numerics.Vector3(p[0],p[1],p[2]);
        // Two Mystery Lake circles overlap. Only circles covering the actual
        // accepted arrival pose were already occupied when this hull appeared.
        foreach(var gate in R4AirRoutes.From(region))
            if(R4AirRoutes.Contains(gate,center))SuppressAirway(gate.Id);
        if(ferryArrival && !R4AirRoutes.From(region).Any(e=>e.Id==R4AirRoutes.FerryId))
            SuppressAirway(R4AirRoutes.FerryId);
    }
}

internal sealed class R4Passage
{
    public string Id {get;set;}="";
    public string Destination {get;set;}="";
    public float Height {get;set;}
    public float Lateral {get;set;}
    public float HeadingOffset {get;set;}
    public bool Seated {get;set;}
    public float StandingYaw {get;set;}
    public float StandingPitch {get;set;}
    public bool ThirdPerson {get;set;}
    public float LookYaw {get;set;}
    public float LookPitch {get;set;}
    public float OrbitYaw {get;set;}
    public float OrbitPitch {get;set;}
    public float OrbitZoom {get;set;}
}
