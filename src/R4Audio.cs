using Il2Cpp;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppTLD.SaveState;
using UnityEngine;
using UObject=UnityEngine.Object;

namespace TTAirship;

internal sealed partial class R4Audio : IDisposable
{
    // Asset IDs and file names come from sound-map.json. These are mechanical
    // actions and their emitter nodes in the installed model.
    static readonly (string Part,string Node,string Open,string Close,float OpenRate,float CloseRate)[] Doors={
        ("outer_door","COL_MOV_EntryDoor","01-01","01-02",1.8f,1.25f),
        ("ladder","COL_MOV_LadderHatch","03-01","03-02",1f,1f),
        ("bedroom_door","COL_HIT_BedroomDoor_Handle","06-01","06-02",1f,1f),
        ("bathroom_door","COL_HIT_WashroomDoor_Handle","07-01","07-02",1f,1f),
        ("firebox","COL_HIT_FireboxDoor","15-01","15-02",1f,1f),
        ("fill_lid","COL_HIT_BoilerFillLid","17-01","17-03",1f,1f),
    };
    static readonly (string Input,string Node,string Slot,float Range)[] Handles={
        ("throttle.l","COL_HIT_PortThrust","09-01",100),
        ("throttle.r","COL_HIT_StarboardThrust","09-01",100),
        ("gear.l","COL_HIT_PortReverser","10-01",1),
        ("gear.r","COL_HIT_StarboardReverser","10-01",1),
        ("thrust.tilt","COL_HIT_CommonTilt","12-01",90),
        ("ballonet.mode","COL_HIT_Ballonet","13-01",1),
    };
    static readonly (string Input,string Node)[] Wheels={
        ("boiler.air","COL_HIT_DraftValve"),("boiler.feed","COL_HIT_FeedValve"),
        ("boiler.supply","COL_HIT_MainSteamValve"),("boiler.relief","COL_HIT_ReliefValve")
    };

    sealed class Voice
    {
        internal readonly AudioSource Source;
        internal readonly Transform Emitter;
        internal readonly float Radius,Calibration;
        internal float Gain,DistanceGain=1,ViewGain=1,ReservedUntil,Pan,AppliedVolume=-1;
        internal bool Looping;
        internal Voice(AudioSource source,Transform emitter,float gain,float radius,float calibration)
        {Source=source;Emitter=emitter;Gain=gain;Radius=radius;Calibration=calibration;}
    }

    readonly AirshipAsset ship;
    readonly R4SoundCatalog map;
    readonly Dictionary<string,AudioClip> clips=new(StringComparer.Ordinal);
    readonly Dictionary<string,(Voice Voice,AudioClip Open,AudioClip Close,float OpenRate,float CloseRate)> doors=new(StringComparer.Ordinal);
    readonly List<Voice> voices=new();
    readonly List<Voice>[] clickPool=new List<Voice>[Handles.Length];
    readonly int[] notches=new int[Handles.Length];
    readonly float[] angles=new float[Wheels.Length];
    readonly Voice[] handles=new Voice[Handles.Length],wheels=new Voice[Wheels.Length];
    readonly Voice[] props=new Voice[2];
    readonly Voice[] cabinProps=new Voice[2];
    readonly Voice engine,relief,pour;
    readonly Dictionary<string,Voice> buttons=new(StringComparer.Ordinal);
    readonly Voice wind,cabinWind,contact;
    readonly AudioClip windClip,muffledWindClip,lightImpact,heavyImpact,brakeClick;
    sealed class WhistlePlayback
    {
        internal readonly Voice Opening,Body;
        internal bool Playing;
        double rampStart,rampEnd;
        float startGain,targetGain;

        internal WhistlePlayback(Voice opening,Voice body){Opening=opening;Body=body;}

        internal void Ramp(double now,float from,float target,double seconds)
        {
            rampStart=now;rampEnd=now+seconds;
            startGain=from;targetGain=target;
        }

        internal float GainAt(double now)
        {
            if(now>=rampEnd)return targetGain;
            float fraction=(float)Math.Clamp((now-rampStart)/(rampEnd-rampStart),0d,1d);
            return startGain+(targetGain-startGain)*fraction;
        }
    }
    readonly WhistlePlayback[] whistles=new WhistlePlayback[2];
    WhistlePlayback? currentWhistle;
    bool hornHeld;
    const float HornGain=.92f,HornLead=.025f;
    const double HornReleaseTime=.50,HornRetriggerTime=.025;
    Voice? inflow;
    double nextThrottleClick,nextTiltClick;
    readonly float[] wheelMotion=new float[Wheels.Length];
    AudioListener? ownListener,nativeListener;
    Camera? earCamera;
    Vector3 eye,earRight;
    bool paused,restored,venting,pouring,disposed;
    float gameMix=1f,mix=1f,masterOpt=-1f,engineOpt=-1f,propOpt=-1f,nextSettings,interior,attackRemaining;
    float roomTransmission=1f;

    static Stream Open(string name)=>typeof(R4Audio).Assembly.GetManifestResourceStream("TTAirship."+name)
        ??throw new InvalidDataException("Missing embedded airship sound resource "+name);

    internal R4Audio(AirshipAsset ship)
    {
        this.ship=ship;
        using var manifest=Open("sound-map.json");
        map=new R4SoundCatalog(manifest);
        try
        {
            foreach(var item in map.Files)
            {
                LoadClip(item.Key,item.Value);
            }
            foreach(var door in Doors)
            {
                var voice=Make(Node(door.Node),door.Part,.85f,2.5f);
                doors.Add(door.Part,(voice,Clip(door.Open),Clip(door.Close),door.OpenRate,door.CloseRate));
            }
            brakeClick=R4ExtraAudioClip("throttle_brake_entry.wav");
            for(int i=0;i<Handles.Length;i++)
            {
                handles[i]=Make(Node(Handles[i].Node),Handles[i].Input,.65f,1.6f);
                clickPool[i]=new List<Voice>();
            }
            for(int i=0;i<Wheels.Length;i++) wheels[i]=Make(Node(Wheels[i].Node),Wheels[i].Input,0f,3f);
            foreach(var key in new[]{"controls.link","controls.searchlight","light.cockpit","light.hall",
                "light.bedroom","light.bathroom","light.corridor"})
                buttons.Add(key,Make(Node(key),key,.65f,1.6f));
            engine=Make(Node("COL_EQ_EngineBody"),"engine",0f,13f);
            for(int i=0;i<props.Length;i++)
            {
                var rotor=Node(i==0?"COL_EXT_Prop_L_Rotor":"COL_EXT_Prop_R_Rotor");
                props[i]=Make(rotor,i==0?"port propeller":"starboard propeller",0f,R4MachineMix.PropellerRadius);
                cabinProps[i]=Make(rotor,i==0?"port cabin propeller":"starboard cabin propeller",0f,R4MachineMix.PropellerRadius);
            }
            relief=Make(Node("COL_HIT_ReliefValve"),"relief",.84f,4f);
            pour=Make(Node("COL_HIT_BoilerFillLid"),"pour",.8f,2f);
            wind=Make(ship.Root.transform,"passage wind",0f,95f);
            cabinWind=Make(ship.Root.transform,"cabin passage wind",0f,95f);
            windClip=R4ExtraAudioClip("passage_wind.wav");
            muffledWindClip=clips["passage_wind.cabin"];
            contact=Make(ship.Root.transform,"hull contact",0f,118f);
            lightImpact=R4ExtraAudioClip("hull_contact.wav");
            heavyImpact=R4ExtraAudioClip("hull_heavy_strike.wav");
            var outlet=Node("COL_EQ_BoilerDrum");
            var opening=R4ExtraAudioClip("steam_whistle_attack.wav");
            var held=R4ExtraAudioClip("steam_whistle_sustain.wav");
            for(int i=0;i<whistles.Length;i++)
            {
                var attack=Make(outlet,"steam whistle attack "+i,0f,104f);
                var body=Make(outlet,"steam whistle sustain "+i,0f,104f);
                attack.Source.clip=opening;
                body.Source.clip=held;body.Source.loop=true;
                whistles[i]=new WhistlePlayback(attack,body);
            }
            BuildPlantAudio();
        }
        catch { Dispose();throw; }
    }

    Transform Node(string name)=>ship.TryNode(name,out var node)?node:throw new InvalidDataException("Missing R4 audio node "+name);
    AudioClip Clip(string slot,int phase=0)=>clips[map.Slots[slot][phase]];
    AudioClip R4ExtraAudioClip(string filename)=>clips.TryGetValue(filename,out var cached)?cached:LoadClip(filename,filename);

    AudioClip LoadClip(string key,string filename)
    {
        using var wave=Open("Audio."+filename);
        var (channels,rate,samples)=R4SoundCatalog.ReadPcm(wave);
        float trim=key switch {"safe_dial"=>1.5f,"valve_crank"=>.90f,"airbag_fill.wav"=>1.5f,_=>1f};
        if(trim!=1) for(int i=0;i<samples.Length;i++) samples[i]*=trim;
        if(key=="engine_run")
            for(int i=0;i<samples.Length;i++)samples[i]=.246f*MathF.Tanh(20f*samples[i]);
        if(key=="passage_wind.wav")
        {
            for(int i=0;i<samples.Length;i++)samples[i]=.20f*MathF.Tanh(20f*samples[i]);
            CreateClip("passage_wind.cabin",FilterCabinBand(samples,channels,rate,1850),channels,rate);
        }
        if(key=="propeller_run")
        {
            R4MachineMix.PreparePropeller(samples,channels,rate);
            CreateClip("propeller_run.cabin",FilterPropeller(samples,channels,rate),channels,rate);
        }
        return CreateClip(key,samples,channels,rate);
    }

    AudioClip CreateClip(string key,float[] samples,int channels,int rate)
    {
        var clip=AudioClip.Create("TTAirship."+key,samples.Length/channels,channels,rate,false);
        clips.Add(key,clip);
        clip.hideFlags|=HideFlags.DontUnloadUnusedAsset;
        if(!clip.SetData((Il2CppStructArray<float>)samples,0)) throw new InvalidDataException("Failed to load "+key);
        return clip;
    }

    internal static float[] FilterPropeller(float[] samples,int channels,int rate)
        =>FilterCabinBand(samples,channels,rate,2450);

    static float[] FilterCabinBand(float[] samples,int channels,int rate,int cutoff)
    {
        // Two opposite one-pole passes put the filtered cabin recording in phase
        // with the original. Warm each pass around the loop before writing it.
        double k=(1-Math.Cos(2*Math.PI*cutoff/rate))/(Math.Sqrt(2)-1);
        float alpha=(float)(Math.Sqrt(k*k+2*k)-k);
        var filtered=new float[samples.Length];
        for(int c=0;c<channels;c++)
        {
            float state=0;
            for(int i=c;i<samples.Length;i+=channels)state+=alpha*(samples[i]-state);
            for(int i=c;i<samples.Length;i+=channels)filtered[i]=state+=alpha*(samples[i]-state);
            int last=samples.Length-channels+c;
            for(int i=last;i>=0;i-=channels)state+=alpha*(filtered[i]-state);
            for(int i=last;i>=0;i-=channels)filtered[i]=state+=alpha*(filtered[i]-state);
        }
        return filtered;
    }

    Voice Make(Transform anchor,string name,float gain,float radius,float calibration=1f)
    {
        var go=new GameObject("R4 sound "+name);
        try
        {
            go.transform.SetParent(anchor,false);
            var s=go.AddComponent(Il2CppType.Of<AudioSource>()).Cast<AudioSource>();
            // The game's Unity listener can sit on the body while the view orbits.
            s.playOnAwake=false;s.dopplerLevel=0;s.spatialBlend=0;
            s.minDistance=radius;s.maxDistance=radius*12;s.volume=gain*mix*calibration;
            var voice=new Voice(s,go.transform,gain,radius,calibration);
            voices.Add(voice);
            return voice;
        }
        catch
        {
            try{UObject.Destroy(go);}
            catch(Exception cleanup){MelonLoader.MelonLogger.Warning("R4 sound cleanup: "+cleanup);}
            throw;
        }
    }

    void SetGain(Voice v,float gain)
    {
        v.Gain=gain;
        ApplyVolume(v);
    }

    void ApplyVolume(Voice v)
    {
        float value=Math.Clamp(v.Gain*v.DistanceGain*v.ViewGain*v.Calibration*mix,0f,1f);
        if(Math.Abs(value-v.AppliedVolume)<.0001f)return;
        v.AppliedVolume=value;v.Source.volume=value;
    }

    void Position(Voice v)
    {
        if(earCamera==null)return;
        var offset=v.Emitter.position-eye;
        var distance=offset.magnitude;
        v.DistanceGain=R4MachineMix.Distance(distance,v.Radius);
        float pan=distance>.01f?.8f*Vector3.Dot(offset,earRight)/distance:0f;
        if(Math.Abs(pan-v.Pan)>.003f){v.Source.panStereo=pan;v.Pan=pan;}
        ApplyVolume(v);
    }

    void SyncOptionVolumes()
    {
        float nextMaster=AirshipOptions.MasterVolume;
        float nextEngine=AirshipOptions.EngineVolume;
        float nextProp=AirshipOptions.PropellerVolume;
        float nextMix=gameMix*nextMaster;
        if(nextMix==mix && nextMaster==masterOpt && nextEngine==engineOpt && nextProp==propOpt)return;
        mix=nextMix;masterOpt=nextMaster;engineOpt=nextEngine;propOpt=nextProp;
        engine.ViewGain=roomTransmission*nextEngine;
        for(int i=0;i<props.Length;i++)
        {
            props[i].ViewGain=(1f-interior)*nextProp;
            cabinProps[i].ViewGain=interior*R4MachineMix.CabinPropellerGain*roomTransmission*nextProp;
        }
        foreach(var v in voices) ApplyVolume(v);
    }

    void RefreshSettings()
    {
        // TLD's main audio mix runs in Wwise. Read its options without changing
        // the listener volume of other mods using Unity audio.
        var options=SettingsState.Instance;
        if(options!=null)
            gameMix=Math.Clamp(options.m_MasterVolume,0,1)*Math.Clamp(options.m_SoundVolume,0,1);
        SyncOptionVolumes();
        // Some scenes only supply an AkAudioListener. Use the actual FPS camera
        // (also used for seated/orbit view) when Unity has no enabled listener.
        var camera=GameManager.GetVpFPSCamera()?.GetCameraComponent();
        earCamera=camera;
        if(camera==null) return;
        if(ownListener!=null && ownListener.gameObject!=camera.gameObject)
        {
            ownListener.enabled=false;UObject.Destroy(ownListener);ownListener=null;
        }
        if(ownListener==null && nativeListener!=null && nativeListener.isActiveAndEnabled)return;
        var listenerType=Il2CppType.Of<AudioListener>();
        foreach(var candidate in UObject.FindObjectsByType(listenerType,FindObjectsSortMode.None))
        {
            var listener=candidate.Cast<AudioListener>();
            if(!listener.isActiveAndEnabled || listener==ownListener)continue;
            nativeListener=listener;
            if(ownListener!=null){ownListener.enabled=false;UObject.Destroy(ownListener);ownListener=null;}
            return;
        }
        if(ownListener==null)ownListener=camera.gameObject.AddComponent(listenerType).Cast<AudioListener>();
    }

    void Play(Voice voice,AudioClip clip,bool loop=false)
    {
        var s=voice.Source;
        Position(voice);
        voice.Looping=loop;
        s.Stop();s.clip=clip;s.loop=loop;s.Play();
    }

    void Loop(Voice voice,AudioClip clip,bool active)
    {
        var s=voice.Source;
        if(active)
        {
            if(!voice.Looping) Play(voice,clip,true);
        }
        else if(voice.Looping) {s.Stop();voice.Looping=false;}
    }

    internal void Restore(SteamPlant plant)
    {
        foreach(var voice in voices) {voice.Source.Stop();voice.ReservedUntil=0;voice.Looping=false;}
        StopHorn();
        Array.Clear(wheelMotion);
        foreach(var wheel in wheels)SetGain(wheel,0);
        SetGain(wind,0);SetGain(cabinWind,0);
        pouring=false;restored=true;attackRemaining=0;nextThrottleClick=nextTiltClick=0;
        for(int i=0;i<Handles.Length;i++) notches[i]=Notch(i,plant);
        for(int i=0;i<Wheels.Length;i++) angles[i]=plant.Read(Wheels[i].Input);
        venting=Venting(plant);
        RefreshSettings();
        RefreshEar(false,1,true);
        nextSettings=Time.unscaledTime+1f;
        RestorePlantAudio(plant);
        if(!paused)
        {
            if(venting) Play(relief,Clip("19-01",1),true);
            Machines(plant,1f,true);
        }
    }

    int Notch(int i,SteamPlant p)
    {
        var h=Handles[i];
        float value=p.Read(h.Input);
        if(h.Slot=="09-01" && value<0f)return -1;
        return R4SoundCatalog.Notch(value,h.Range,map.Steps.GetValueOrDefault(h.Slot));
    }

    void Clicks(int index,int count)
    {
        var slot=Handles[index].Slot;
        if(slot is "09-01" or "12-01")
        {
            ref double nextAllowed=ref (slot=="12-01" ? ref nextTiltClick : ref nextThrottleClick);
            if(!R4SoundCatalog.TakeThrottleClick(Time.unscaledTimeAsDouble,ref nextAllowed))return;
            count=1;
        }
        var voice=handles[index];
        var clip=Clip(slot);
        Position(voice);
        voice.Source.PlayOneShot(clip);
        if(count==1)return;
        // PlayOneShot called repeatedly in the same mixer frame would produce
        // one loud click. Place the additional crossed teeth in time order.
        float spacing=Math.Clamp(Time.unscaledDeltaTime/count,.008f,.035f);
        float now=Time.unscaledTime;
        for(int k=1;k<count;k++)
        {
            Voice? extra=null;
            foreach(var candidate in clickPool[index])
                if(candidate.ReservedUntil<=now && !candidate.Source.isPlaying) {extra=candidate;break;}
            if(extra==null)
            {
                extra=Make(voice.Source.transform,"tooth",voice.Gain,voice.Source.minDistance);
                clickPool[index].Add(extra);
            }
            float delay=k*spacing;
            extra.ReservedUntil=now+delay+clip.length;
            Position(extra);
            extra.Source.clip=clip;extra.Source.PlayDelayed(delay);
        }
    }

    void RefreshEar(bool thirdPerson,float dt,bool instant=false)
    {
        if(earCamera==null)return;
        var ear=earCamera.transform;
        eye=ear.position;earRight=ear.right;
        var localEar=thirdPerson?default:ship.Root.transform.InverseTransformPoint(eye);
        bool cabin=!thirdPerson && R4CabinShape.Contains(localEar);
        float target=cabin?1f:0f;
        interior=instant?target:R4MachineMix.Approach(interior,target,dt,.12f);
        string? room=cabin?R4MachineMix.RoomDoorAt(localEar.x,localEar.z,ship.Furnished):null;
        // About -12 dB with this room's door closed and -6 dB halfway open.
        float roomTarget=room==null?1f:MathF.Pow(.25f,1f-ship.RoomDoorPosition(room));
        roomTransmission=instant?roomTarget:R4MachineMix.Approach(roomTransmission,roomTarget,Math.Min(dt,1f/30f),.12f);
        engine.ViewGain=roomTransmission*AirshipOptions.EngineVolume;
    }

    void Machines(SteamPlant p,float dt,bool instant=false)
    {
        Machine(engine,Clip("21-01"),p.EngineRpm,265f,false,dt,instant);
        var exteriorClip=Clip("14-01");
        var cabinClip=clips["propeller_run.cabin"];
        float propVol=AirshipOptions.PropellerVolume;
        for(int i=0;i<props.Length;i++)
        {
            var dry=props[i];var cabin=cabinProps[i];
            dry.ViewGain=(1f-interior)*propVol;
            cabin.ViewGain=interior*R4MachineMix.CabinPropellerGain*roomTransmission*propVol;
            Machine(dry,exteriorClip,i==0?p.RpmLeft:p.RpmRight,SteamPlant.MaximumRpm,true,dt,instant);
            SetGain(cabin,dry.Gain);
            if(dry.Looping && Math.Abs(cabin.Source.pitch-dry.Source.pitch)>.002f)
                cabin.Source.pitch=dry.Source.pitch;
            bool starting=dry.Looping && !cabin.Looping;
            Loop(cabin,cabinClip,dry.Looping);
            if(starting)cabin.Source.timeSamples=dry.Source.timeSamples;
        }
    }

    void Machine(Voice voice,AudioClip clip,float rpm,float maximum,bool propeller,float dt,bool instant)
    {
        var (gain,pitch)=R4MachineMix.Machine(rpm,maximum,propeller);
        float next=instant?gain:R4MachineMix.Approach(voice.Gain,gain,dt,.075f);
        SetGain(voice,next);
        if(next==0f){Loop(voice,clip,false);return;}
        if(Math.Abs(voice.Source.pitch-pitch)>.002f)voice.Source.pitch=pitch;
        bool starting=!voice.Looping;
        Loop(voice,clip,true);
        if(starting && voice==props[1])voice.Source.timeSamples=clip.samples/3;
    }

    static bool Venting(SteamPlant p)=>p.Read("boiler.relief")>0 && p.Pressure>0;

    internal void Tick(SteamPlant plant,bool thirdPerson,float actualSpeed=0f)
    {
        if(paused || disposed) return;
        if(!restored) {Restore(plant);return;}
        if(Time.unscaledTime>=nextSettings)
        {
            RefreshSettings();
            nextSettings=Time.unscaledTime+1f;
        }
        else SyncOptionVolumes();
        float dt=Math.Min(.15f,Time.unscaledDeltaTime);
        RefreshEar(thirdPerson,dt);
        float now=Time.unscaledTime;
        foreach(var voice in voices)
            if(voice.Looping || voice.ReservedUntil>now || voice.Source.isPlaying) Position(voice);
        bool brakePlayed=false;
        for(int i=0;i<Handles.Length;i++)
        {
            int previous=notches[i],next=Notch(i,plant);
            if(previous==next)continue;
            notches[i]=next;
            if(Handles[i].Slot=="09-01")
            {
                if(next<0)
                {
                    if(!plant.LinkedControls || !brakePlayed)
                    {
                        Position(handles[i]);
                        handles[i].Source.PlayOneShot(brakeClick);
                        brakePlayed=true;
                    }
                    continue;
                }
                // Releasing the brake to neutral crosses no positive detent.
                previous=Math.Max(0,previous);
            }
            int count=Math.Abs(next-previous);
            if(count>0) Clicks(i,count);
        }
        for(int i=0;i<Wheels.Length;i++)
        {
            float angle=plant.Read(Wheels[i].Input);
            bool moved=angle!=angles[i];
            // A wheel notch has no mouse-down interval. Sustain the mechanism
            // through its attack, and renew it only when the shaft really moves.
            if(moved)wheelMotion[i]=.20f;
            else wheelMotion[i]=Math.Max(0,wheelMotion[i]-dt);
            bool moving=wheelMotion[i]>0;
            var wheel=wheels[i];
            // Continue from the current audible level after a reversal or a
            // gap in mouse reports. One stalled frame cannot skip the ramp.
            float step=.96f*Math.Min(dt,1f/30f)/(moving?.12f:.22f);
            float difference=(moving?.96f:0f)-wheel.Gain;
            SetGain(wheel,wheel.Gain+Math.Clamp(difference,-step,step));
            Loop(wheel,Clip("18-01"),wheel.Gain>0f);
            angles[i]=angle;
        }
        PassageWind(actualSpeed,dt);
        Machines(plant,dt);
        AdvanceWhistles(Time.unscaledTimeAsDouble);
        bool open=Venting(plant);
        if(venting!=open)
        {
            var clip=Clip("19-01",open?0:2);
            Play(relief,clip);
            attackRemaining=open?clip.length:0f;
        }
        else if(open && !relief.Looping)
        {
            attackRemaining=Math.Max(0,attackRemaining-Time.unscaledDeltaTime);
            if(attackRemaining==0f && !relief.Source.isPlaying)Play(relief,Clip("19-01",1),true);
        }
        venting=open;
    }

    void PassageWind(float actualSpeed,float dt)
    {
        var (gain,pitch)=R4MachineMix.PassageWind(actualSpeed);
        float level=R4MachineMix.Approach(wind.Gain,gain,dt,.13f);
        wind.ViewGain=1f-interior;
        cabinWind.ViewGain=.78f*interior*roomTransmission;
        SetGain(wind,level);SetGain(cabinWind,level);
        if(Math.Abs(wind.Source.pitch-pitch)>.002f)
            wind.Source.pitch=cabinWind.Source.pitch=pitch;
        bool startPair=level>0f && !wind.Looping;
        Loop(wind,windClip,level>0f);
        Loop(cabinWind,muffledWindClip,level>0f);
        if(startPair)cabinWind.Source.timeSamples=wind.Source.timeSamples;
    }

    // The summon owns the exterior wind emitter until landing. Its animation runs before
    // the normal flight tick, including on a hull whose steam systems have not started.
    internal void SignalWind(float elapsed,float speed,bool start)
    {
        if(disposed)return;
        if(elapsed>=SignalFlare.DescentSeconds){
            wind.Source.Stop();wind.Looping=false;SetGain(wind,0);return;
        }
        if(start || Time.unscaledTime>=nextSettings){
            RefreshSettings();nextSettings=Time.unscaledTime+1f;
        }else SyncOptionVolumes();
        if(earCamera!=null){var ear=earCamera.transform;eye=ear.position;earRight=ear.right;}
        if(start){
            Loop(cabinWind,muffledWindClip,false);
            wind.ViewGain=1;wind.Source.pitch=1;
            SetGain(wind,0);
            Play(wind,R4ExtraAudioClip("signal_descent_wind.wav"));
            return;
        }
        // A stalled game frame can advance the descent by less time than the mixer.
        var source=wind.Source;
        if(Math.Abs(source.time-elapsed)>.35f){
            if(!source.isPlaying)source.Play();
            source.time=elapsed;
        }
        Position(wind);
        SetGain(wind,earCamera==null?0f:.9f*speed/(speed+16f));
    }

    internal void Impact(Vector3 worldPoint,float inwardSpeed)
    {
        if(paused || disposed || inwardSpeed<=0)return;
        contact.Emitter.localPosition=ship.Root.transform.InverseTransformPoint(worldPoint);
        var (gain,pitch,heavy)=R4MachineMix.Impact(inwardSpeed);
        SetGain(contact,gain);
        contact.Source.pitch=pitch;
        Play(contact,heavy?heavyImpact:lightImpact);
        contact.Source.timeSamples=0;
    }

    internal void SetHorn(bool held)
    {
        if(paused || disposed || held==hornHeld)return;
        hornHeld=held;
        double now=Time.unscaledTimeAsDouble;
        if(held)StartWhistle(now);
        else if(currentWhistle is { Playing:true } whistle)
            FadeWhistle(whistle,now,HornReleaseTime);
    }

    static void FadeWhistle(WhistlePlayback whistle,double now,double seconds)
        =>whistle.Ramp(now,whistle.Opening.Gain,0f,seconds);

    void StartWhistle(double now)
    {
        AdvanceWhistles(now);
        var next=Array.Find(whistles,p=>!p.Playing);
        if(next==null)
        {
            // Both pairs can be busy only when clicking again within the
            // short overlap. Resume the latest phrase without a third voice.
            var current=currentWhistle!;
            current.Ramp(now,current.Opening.Gain,HornGain,HornRetriggerTime);
            return;
        }

        if(currentWhistle is { Playing:true } previous)
            FadeWhistle(previous,now,HornRetriggerTime);
        currentWhistle=next;
        next.Playing=true;
        next.Ramp(now,HornGain,HornGain,0);
        Position(next.Opening);Position(next.Body);
        SetGain(next.Opening,HornGain);SetGain(next.Body,HornGain);
        // Both parts are scheduled only on press. A release can span their
        // normal boundary using one envelope, even before the first sample.
        next.Opening.Source.PlayDelayed(HornLead);
        next.Body.Source.PlayDelayed(HornLead+next.Opening.Source.clip!.length);
    }

    void AdvanceWhistles(double now)
    {
        foreach(var whistle in whistles)
        {
            if(!whistle.Playing)continue;
            float gain=whistle.GainAt(now);
            SetGain(whistle.Opening,gain);SetGain(whistle.Body,gain);
            if(gain<=0f)StopWhistle(whistle);
        }
    }

    void StopHorn()
    {
        hornHeld=false;
        currentWhistle=null;
        foreach(var whistle in whistles)
            if(whistle.Playing)StopWhistle(whistle);
    }

    static void StopWhistle(WhistlePlayback whistle)
    {
        whistle.Playing=false;
        StopVoice(whistle.Opening);StopVoice(whistle.Body);

        static void StopVoice(Voice voice)
        {
            voice.Gain=voice.AppliedVolume=0f;
            voice.Source.volume=0f;
            voice.Source.Stop();
        }
    }

    internal void Action(string part,bool open)
    {
        if(paused || disposed)return;
        if(part=="horn")
        {
            SetHorn(open);
            return;
        }
        if(buttons.TryGetValue(part,out var button))
        {
            if(part.StartsWith("light.",StringComparison.Ordinal))button.Source.pitch=open?1.04f:.92f;
            Position(button);
            button.Source.PlayOneShot(Clip("09-01"));
            return;
        }
        if(!doors.TryGetValue(part,out var action))return;
        action.Voice.Source.pitch=open?action.OpenRate:action.CloseRate;
        Play(action.Voice,open?action.Open:action.Close);
    }

    internal void Pour(bool active)
    {
        if(disposed || pouring==active) return;
        pouring=active;
        if(active)
        {
            Play(pour,Clip("17-02"));
            if(paused) pour.Source.Pause();
        }
        else pour.Source.Stop();
    }

    internal void PourOnce()
    {
        if(paused || disposed) return;
        pouring=false;
        Play(pour,Clip("17-02"));
    }

    internal void SetPaused(bool value)
    {
        if(disposed || value==paused) return;
        paused=value;
        if(value)StopHorn();
        foreach(var voice in voices)
        {
            if(value) voice.Source.Pause();else voice.Source.UnPause();
        }
    }

    public void Dispose()
    {
        if(disposed) return;
        disposed=true;
        Exception? firstError=null;
        void Release(Action cleanup)
        {
            try{cleanup();}catch(Exception ex){firstError??=ex;}
        }
        foreach(var voice in voices)
        {
            Release(()=>{if(voice.Source!=null)voice.Source.Stop();});
            Release(()=>{if(voice.Emitter!=null)UObject.Destroy(voice.Emitter.gameObject);});
        }
        Release(()=>{if(ownListener!=null)ownListener.enabled=false;});
        Release(()=>{if(ownListener!=null)UObject.Destroy(ownListener);});
        foreach(var clip in clips.Values)Release(()=>{if(clip!=null)UObject.Destroy(clip);});
        voices.Clear();clips.Clear();
        if(firstError!=null)MelonLoader.MelonLogger.Warning("R4 sound cleanup: "+firstError);
    }
}
