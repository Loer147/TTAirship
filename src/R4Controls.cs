using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using NVec = System.Numerics.Vector3;

namespace TTAirship;

internal sealed class R4Controls
{
    const float InsideReach = 3.5f;
    const float KeyboardTurnLimit = .85f;
    const float PitchPerScrollStep = .2f;
    internal const float LadderCoverReach = 9f, OuterLadderReach = 3.5f;
    const float BoilerLadderAimReach = 1.85f * 2f / 3f;
    Il2CppStructArray<RaycastHit>? hits;
    Collider? pointedCollider, grabbedCollider;
    const int TrackSegments = 12;
    readonly NVec[] track = new NVec[TrackSegments+1];
    NVec localHit, localEye, localForward, grabEye, lastTrackEye, lastTrackForward;
    NVec wheelCenter, wheelAxis, previousSpoke;
    float wheelDeadRadiusSquared;
    string? pointed, grabbed, holdTarget;

    float trackFraction, balanceClickTravel, holdElapsed, holdRequired;
    bool keyboardYoke, keyboardHorn, pendingBalanceClick, showAimDot, rightClickHeld;
    int aimFrame = -1, aimMode, rightClickFrame = -1;

    public bool CapturingMouse => grabbed != null || holdTarget != null;
    public bool HoldingAction => holdTarget != null;
    public string? HoldTarget => holdTarget;
    public float HoldElapsed => holdElapsed;
    public float HoldRequired => holdTarget != null ? holdRequired : 0f;
    public bool HoveringHoldTarget => grabbed == null && R4NativeClickHold.IsHoldTarget(pointed);
    internal bool HoldingHorn => grabbed == "controls.horn" || keyboardHorn;
    public bool YokeHeld => grabbed == "yoke.turn" || keyboardYoke;
    public bool HasTarget => pointed != null;
    public bool HasRightClickTarget(SteamPlant plant)
        => pointed is ("boiler.firebox" or "boiler.fire") && plant.FireboxAngle > 0f
        || pointed is ("boiler.fill_lid" or "boiler.water") && plant.FillLid > 0f;
    public bool RefreshRightClickCapture()
    {
        if (rightClickHeld && Time.frameCount != rightClickFrame &&
            (Input.GetMouseButtonDown(1) || (!Input.GetMouseButton(1) && !Input.GetMouseButtonUp(1))))
            rightClickHeld = false;
        return rightClickHeld;
    }
    public bool ShowAimDot => showAimDot || CapturingMouse;
    public string? Target => grabbed ?? holdTarget ?? pointed;

    static float Handle(SteamPlant plant, string id) => id switch
    {
        "throttle.l" => plant.ThrottleLeft,
        "throttle.r" => plant.ThrottleRight,
        _ => plant.Read(id)
    };

    public void Release()
    {
        grabbed = holdTarget = pointed = null;
        grabbedCollider = pointedCollider = null;
        holdElapsed = holdRequired = 0f;
        keyboardYoke = false;
        keyboardHorn = false;
        pendingBalanceClick = false;
        showAimDot = false;
        rightClickHeld = false;
        rightClickFrame = -1;
        aimFrame = -1;
    }

    static bool HelmControl(string id) => id is "yoke.turn" or "throttle.l" or "throttle.r"
        or "gear.l" or "gear.r" or "thrust.tilt" or "ballonet.mode" or "controls.link" or "controls.horn" or "controls.searchlight"
        or "map.world" or "map.region" or "map.board" or "map.surface" or "map.legend" or "map.legend.card" or "map.zoom.in" or "map.zoom.out"
        || id.StartsWith("map.page.",StringComparison.Ordinal) || id.StartsWith("map.filter.",StringComparison.Ordinal);

    static bool CrankWheel(string id) => id is "boiler.air" or "boiler.feed" or "boiler.relief";

    static bool Accessible(string action, bool aboard, bool seated)
    {
        if (seated) return HelmControl(action);
        return aboard || action is "door" or "boarding.toggle" or "boarding.ladder";
    }

    static NVec Local(Vector3 v) => new(v.x,v.y,v.z);

    public void Aim(AirshipAsset ship, Camera? camera, Transform? player, bool aboard, bool seated, bool thirdPerson)
    {
        // Several native button probes run in one frame. Share the aim result with
        // the HUD and the click handler instead of recasting for every input probe.
        int mode = (aboard ? 1 : 0) | (seated ? 2 : 0) | (thirdPerson ? 4 : 0);
        int frame = Time.frameCount;
        if (frame == aimFrame && mode == aimMode) return;
        aimFrame = frame;
        aimMode = mode;
        pointed = null;
        pointedCollider = null;
        showAimDot = false;
        var shipRoot = ship.Root.transform;
        if (camera == null || thirdPerson)
        {
            if (grabbed != null) Release();
            return;
        }
        var view = camera.transform;
        var forward = aboard || seated ? view.forward : camera.ViewportPointToRay(new Vector3(.5f,.5f,0)).direction;
        localEye = Local(shipRoot.InverseTransformPoint(view.position));
        localForward = Local(shipRoot.InverseTransformDirection(forward));
        // The reticle should already be visible before the narrow grip is hit.
        showAimDot = seated || aboard &&
            (NVec.DistanceSquared(localEye,new NVec(0,1.1f,18.1f)) < InsideReach*InsideReach ||
             NVec.DistanceSquared(localEye,new NVec(0,1.5f,12.9f)) < InsideReach*InsideReach);
        if (grabbed != null)
        {
            // Test in ship space: a walking player cannot continue cranking from across the room;
            // moving the ship with the operator still aboard does not release their grip.
            if (grabbedCollider != null && Accessible(grabbed, aboard, seated)
                && (seated || NVec.DistanceSquared(localEye,grabEye) < .36f)) return;
            Release();
        }
        Cast(ship,player,aboard,seated,view.position,forward,true,out var grip,out var point);
        bool assisted=pointed==null && grip!=null;
        if(assisted){
            // A generous pick must have a clear line to the physical item as well.
            // Test without the surrounds so a wall or neighbouring control can veto it.
            var toward=(grip!.bounds.center-view.position).normalized;
            Cast(ship,player,aboard,seated,view.position,toward,false,out _,out point);
            if(pointed!=ship.HitAction(grip)){pointed=null;pointedCollider=null;}
        }
        if(pointed==null)return;
        localHit=Local(shipRoot.InverseTransformPoint(point));
        if(CrankWheel(pointed)){
            if(!ship.TryValveWheel(pointed,out var center,out var axis)){pointed=null;pointedCollider=null;return;}
            wheelAxis=NVec.Normalize(Local(shipRoot.InverseTransformDirection(axis)));
            var axle=Local(shipRoot.InverseTransformPoint(center));
            wheelCenter=axle+wheelAxis*NVec.Dot(localHit-axle,wheelAxis);
            if(assisted){
                float incidence=NVec.Dot(localForward,wheelAxis);
                if(Math.Abs(incidence)<.04f){pointed=null;pointedCollider=null;return;}
                localHit=localEye+localForward*(NVec.Dot(wheelCenter-localEye,wheelAxis)/incidence);
            }
        }else if(assisted){
            localHit=localEye+localForward*NVec.Dot(localHit-localEye,localForward);
        }
        showAimDot|=pointed is "door" or "boarding.toggle" or "boarding.ladder" || NVec.DistanceSquared(localHit,localEye)<=InsideReach*InsideReach;
    }

    void Cast(AirshipAsset ship,Transform? player,bool aboard,bool seated,Vector3 origin,Vector3 direction,
        bool allowAssist,out Collider? grip,out Vector3 point)
    {
        hits??=new Il2CppStructArray<RaycastHit>(64);
        float reach=seated?InsideReach:aboard?LadderCoverReach:15f;
        int count=Physics.RaycastNonAlloc(origin,direction,hits,reach,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Collide);
        var ray=hits;
        if(count==hits.Length){
            ray=Physics.RaycastAll(origin,direction,reach,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Collide);
            count=ray.Length;
        }
        float nearestHit = float.PositiveInfinity, nearestBlock = float.PositiveInfinity;
        float faceDistance=float.PositiveInfinity, faceBlock=float.PositiveInfinity;
        // Use the same moving frame as the visible outer skin, including during deployment.
        if(!seated && localEye.X < -4.12f){
            var hinge=ship.HatchFrame;
            var start=hinge.InverseTransformPoint(origin);
            var step=hinge.InverseTransformPoint(origin+direction)-start;
            if(Math.Abs(step.x)>.0001f){
                float t=(-.040f-start.x)/step.x;
                var contact=start+step*t;
                if(t>=0 && t<=LadderCoverReach && contact.y>=-.045f && contact.y<=.55f && Math.Abs(contact.z)<=.766f)
                    faceDistance=t;
            }
        }
        float gripScore=float.PositiveInfinity,nextScore=float.PositiveInfinity,gripDepth=float.PositiveInfinity;
        grip=null;point=default;pointed=null;pointedCollider=null;
        for (int i = 0; i < count; ++i)
        {
            var hit = ray[i];
            var col = hit.collider;
            if (col == null || (player != null && (col.transform == player || col.transform.IsChildOf(player)))) continue;
            var id = ship.HitAction(col);
            if (id != null && Accessible(id, aboard, seated) &&
                hit.distance <= (id switch { "boarding.toggle"=>LadderCoverReach, "boarding.ladder"=>OuterLadderReach,
                    "boiler.ladder"=>BoilerLadderAimReach, _=>aboard?InsideReach:reach }))
            {
                if(id!="boarding.toggle")faceBlock=Mathf.Min(faceBlock,hit.distance);
                if (hit.distance < nearestHit)
                {
                    nearestHit = hit.distance;
                    pointed = id;
                    pointedCollider = col;
                    point = hit.point;
                }
            }
            else if (!col.isTrigger && !ship.SkipForPicking(col))
            {
                nearestBlock = Mathf.Min(nearestBlock, hit.distance);
                if(faceDistance<float.PositiveInfinity){
                    // Disregard surrounding ship skin only where it overlaps the aperture.
                    bool rim=false;
                    if(ship.IsHatchSurround(col)){
                        var p=ship.HatchFrame.InverseTransformPoint(hit.point);
                        rim=Math.Abs(p.x+.04f)<=.22f && p.y>=-.20f && p.y<=.70f && Math.Abs(p.z)<=.96f;
                    }
                    if(!rim)faceBlock=Mathf.Min(faceBlock,hit.distance);
                }
            }
            else if(allowAssist && aboard && col.isTrigger && ship.AssistedGrip(col) is {} target
                && ship.HitAction(target) is {} action && Accessible(action,aboard,seated)){
                var offset=Local(target.bounds.center-origin);
                float depth=NVec.Dot(offset,Local(direction));
                if(depth<=0 || offset.LengthSquared()>InsideReach*InsideReach)continue;
                float score=NVec.Cross(offset,Local(direction)).Length()/depth;
                if(score<gripScore){nextScore=gripScore;gripScore=score;gripDepth=depth;grip=target;}
                else nextScore=Math.Min(nextScore,score);
            }
        }
        // Around the left thrust and tilt tracks their surrounds can meet. If two
        // handles are within 0.3 degrees of a tie, require a more definite aim.
        if(gripDepth>nearestBlock+.002f || nextScore-gripScore<.0052f)grip=null;
        if (nearestHit > nearestBlock + .002f)
        {
            pointed = null;
            pointedCollider = null;
        }
        if(faceDistance<float.PositiveInfinity && faceDistance<=faceBlock+.002f &&
           (pointed==null || faceDistance<nearestHit)){
            pointed="boarding.toggle";
            pointedCollider=null;
            point=origin+direction*faceDistance;
        }
    }

    public bool Update(SteamPlant plant, bool seated, bool thirdPerson, Action<string> dispatch, Action<string> notice)
    {
        RefreshRightClickCapture();
        keyboardYoke = false;
        keyboardHorn = false;
        bool consumed = false;
        if (grabbed != null && (!Input.GetMouseButton(0) || thirdPerson))
        {
            bool keepDot=showAimDot && !thirdPerson;
            if (!thirdPerson && grabbed!="yoke.turn" && Input.GetMouseButtonUp(0))
            {
                Drag(plant,notice);
                // Selecting the current detent can align an initially asymmetric pair.
                // Do this only on release, never while crossing away from that detent.
                if (plant.LinkedControls && grabbed is ("gear.l" or "gear.r") && plant.GearLeft != plant.GearRight)
                    Shift(plant,grabbed,(int)plant.Read(grabbed),notice);
            }
            if (pendingBalanceClick && !thirdPerson && Input.GetMouseButtonUp(0) && plant.BallonetMode == 0)
                plant.SetControl("ballonet.mode", 0);
            Release();
            showAimDot=keepDot;
            consumed = true;
        }
        if (grabbed != null)
        {
            Drag(plant, notice);
            consumed = true;
        }
        else if (holdTarget != null)
        {
            if (thirdPerson || !Input.GetMouseButton(0) || pointed != holdTarget)
            {
                holdTarget = null;
                holdElapsed = holdRequired = 0f;
            }
            else
            {
                holdElapsed += Mathf.Clamp(Time.unscaledDeltaTime, 0f, .1f);
                consumed = true;
                if (holdElapsed >= holdRequired)
                {
                    string completed = holdTarget;
                    holdTarget = null;
                    holdElapsed = holdRequired = 0f;
                    dispatch(completed);
                }
            }
        }
        else if (!thirdPerson && pointed != null)
        {
            float wheel=Input.mouseScrollDelta.y;
            if (wheel!=0 && (CrankWheel(pointed) || pointed=="boiler.supply"))
            {
                float value=pointed=="boiler.supply" ? (wheel>0?1f:0f) : plant.Read(pointed)+wheel*.05f;
                plant.SetControl(pointed,value);
                consumed=true;
            }
            else if (Input.GetMouseButtonDown(0))
            {
                float duration = R4NativeClickHold.HoldDuration(pointed);
                if (duration > 0f) { holdTarget = pointed; holdElapsed = 0f; holdRequired = duration; }
                else if (pointed.StartsWith("map.",StringComparison.Ordinal)) { dispatch(pointed); return true; }
                else Begin(plant, dispatch);
                consumed = true;
            }
            else if (Input.GetMouseButtonDown(1) && HasRightClickTarget(plant))
            {
                rightClickHeld = true;
                rightClickFrame = Time.frameCount;
                dispatch(pointed is "boiler.firebox" or "boiler.fire" ? "boiler.firebox.close" : "boiler.fill_lid.close");
                consumed = true;
            }
        }
        if (seated)
        {
            keyboardHorn = Input.GetKey(KeyCode.H);
            float dt = Mathf.Clamp(Time.unscaledDeltaTime, 0, .1f);
            bool forward = Input.GetKey(KeyCode.UpArrow) || Input.GetKey(KeyCode.PageUp);
            bool aft = Input.GetKey(KeyCode.DownArrow) || Input.GetKey(KeyCode.PageDown);
            int seat = (aft ? 1 : 0) - (forward ? 1 : 0);
            if (seat != 0) plant.SetControl("seat.offset", Mathf.Clamp(plant.SeatOffset + seat * dt * .45f, 0, .8f));
            if (grabbed != "yoke.turn")
            {
                int turn = (Input.GetKey(KeyCode.A) ? 1 : 0) - (Input.GetKey(KeyCode.D) ? 1 : 0);
                int pull = (Input.GetKey(KeyCode.S) ? 1 : 0) - (Input.GetKey(KeyCode.W) ? 1 : 0);
                keyboardYoke = turn != 0 || pull != 0;
                if (keyboardYoke)
                {
                    plant.SetControl("yoke.turn", Mathf.MoveTowards(plant.Read("yoke.turn"), turn * KeyboardTurnLimit, 2.5f * dt));
                    plant.SetControl("yoke.push_pull", Mathf.MoveTowards(plant.Read("yoke.push_pull"), pull, 2.5f * dt));
                }
            }
        }
        return consumed;
    }

    void Begin(SteamPlant plant, Action<string> dispatch)
    {
        var id = pointed!;
        switch (id)
        {
            case "controls.horn":
                grabbed=id;
                grabbedCollider=pointedCollider;
                grabEye=localEye;
                break;
            case "boiler.firebox": case "boiler.fire":
                dispatch("boiler.fire");
                break;
            case "boiler.fill_lid": case "boiler.water":
                dispatch("boiler.water");
                break;
            case "boiler.supply":
                plant.SetControl(id, plant.MainSteamOpen ? 0 : 1);
                break;
            case "controls.link":
                if (plant.SetControl(id, plant.LinkedControls ? 0 : 1)) dispatch(id);
                break;
            case "boiler.air": case "boiler.feed": case "boiler.relief":
            case "yoke.turn": case "throttle.l": case "throttle.r": case "thrust.tilt":
            case "gear.l": case "gear.r": case "ballonet.mode":
                grabbed = id;
                grabbedCollider = pointedCollider;
                grabEye = localEye;
                if (CrankWheel(id))
                {
                    var spoke = localHit - wheelCenter;
                    wheelDeadRadiusSquared = spoke.LengthSquared() * .09f;
                    previousSpoke = spoke.LengthSquared()>1e-8f?NVec.Normalize(spoke):default;
                }
                else if (id == "yoke.turn") ScrollYoke(plant);
                else BeginTrack(id,Handle(plant,id));
                pendingBalanceClick = id == "ballonet.mode" && plant.BallonetMode == 0 && !plant.AutoBalance;
                balanceClickTravel = 0;
                break;
            default:
                dispatch(id);
                break;
        }
    }

    void BeginTrack(string id,float value)
    {
        trackFraction = id switch
        {
            "ballonet.mode" or "gear.l" or "gear.r" => (value+1)*.5f,
            "thrust.tilt" => value/90f,
            "throttle.l" or "throttle.r" => .1f+value*(value<0 ? .01f : .009f),
            _ => value
        };
        // Preserve the exact grab point on the handle, including an off-centre click.
        var origin = localHit - TrackOffset(id,trackFraction);
        for (int i=0;i<=TrackSegments;i++) track[i]=origin+TrackOffset(id,(float)i/TrackSegments);
        lastTrackEye=localEye;
        lastTrackForward=localForward;
    }

    NVec TrackOffset(string id,float fraction)
    {
        if (id=="ballonet.mode") return -NVec.UnitX*(.30f*fraction);
        if (id is "gear.l" or "gear.r") return NVec.UnitZ*(.25f*fraction);
        if (id is "thrust.tilt" or "throttle.l" or "throttle.r")
        {
            // Grip centres in the authored rig follow an 80-degree arc about the X axle.
            bool tilt = id=="thrust.tilt";
            float angle=(fraction-.5f)*(80*MathF.PI/180)*(tilt ? -1 : 1);
            float radius=tilt ? .179167f : .275f;
            return new NVec(0,radius*MathF.Cos(angle),radius*MathF.Sin(angle));
        }
        throw new ArgumentOutOfRangeException(nameof(id),id,"Unknown lever track");
    }

    float AimedFraction()
    {
        // Find the point along the physical stroke nearest the centre ray.
        // Working in ship space also cancels forward flight and rotation.
        float best=trackFraction, bestDistance=float.PositiveInfinity;
        for (int i=0;i<TrackSegments;i++)
        {
            var offset=track[i]-localEye;
            var segment=track[i+1]-track[i];
            var perpendicular=segment-localForward*NVec.Dot(segment,localForward);
            float lengthSquared=perpendicular.LengthSquared();
            if (lengthSquared<segment.LengthSquared()*.012f || NVec.Dot(offset,localForward)<=.03f) continue;
            float along=Math.Clamp(-NVec.Dot(offset,perpendicular)/lengthSquared,0,1);
            float fraction=(i+along)/TrackSegments;
            var delta=offset+along*segment;
            var miss=delta-localForward*NVec.Dot(delta,localForward);
            float change=fraction-trackFraction;
            float distance=miss.LengthSquared()+.000004f*change*change;
            if (distance<bestDistance) { best=fraction; bestDistance=distance; }
        }
        return best;
    }

    void TrackBalanceClick(float x, float y)
    {
        if (!pendingBalanceClick) return;
        // A click tolerates hand jitter, but a drag in any direction counts as movement.
        balanceClickTravel += Math.Abs(x) + Math.Abs(y);
        if (balanceClickTravel >= 1.5f) pendingBalanceClick = false;
    }

    void DragWheel(SteamPlant plant, string id)
    {
        float incidence = NVec.Dot(localForward, wheelAxis);
        if (Math.Abs(incidence) < .04f)
        {
            previousSpoke = default;
            return;
        }
        float distance = NVec.Dot(wheelCenter - localEye, wheelAxis) / incidence;
        var spoke = localEye + localForward * distance - wheelCenter;
        if (distance <= 0 || spoke.LengthSquared() <= wheelDeadRadiusSquared)
        {
            // Crossing the hub or turning away breaks the angle reference.
            previousSpoke = default;
            return;
        }
        var direction = NVec.Normalize(spoke);
        if (previousSpoke != default)
        {
            float cosine = NVec.Dot(previousSpoke, direction);
            // A single jump across the axle gives no direction of rotation.
            if (cosine > -.95f)
            {
                float sine = NVec.Dot(wheelAxis, NVec.Cross(previousSpoke, direction));
                float fraction = MathF.Atan2(sine, cosine) / (3f * MathF.PI);
                if (Math.Abs(fraction) > 1e-7f) plant.SetControl(id, plant.Read(id) + fraction);
            }
        }
        previousSpoke = direction;
    }

    void Drag(SteamPlant plant, Action<string> notice)
    {
        var id = grabbed!;
        if(id=="controls.horn")return;
        if (id == "yoke.turn")
        {
            float x = Input.GetAxis("Mouse X");
            if (x != 0f) plant.SetControl(id, plant.YokeTurn - .085f * x);
            ScrollYoke(plant);
            return;
        }
        TrackBalanceClick(Input.GetAxis("Mouse X"), Input.GetAxis("Mouse Y"));
        if (CrankWheel(id))
        {
            DragWheel(plant,id);
            return;
        }
        if (NVec.DistanceSquared(lastTrackEye,localEye)<1e-9f && NVec.DistanceSquared(lastTrackForward,localForward)<1e-9f) return;
        lastTrackEye=localEye;
        lastTrackForward=localForward;
        trackFraction = AimedFraction();
        switch (id)
        {
            case "gear.l": case "gear.r": case "ballonet.mode":
                float handleValue=2*trackFraction-1;
                int current = (int)plant.Read(id);
                // Leave a small dead band at each detent so hand tremor cannot
                // repeatedly rock a selector in and out of a just-engaged gear.
                int requested = handleValue >= (current == 1 ? .45f : .55f) ? 1
                    : handleValue <= (current == -1 ? -.45f : -.55f) ? -1 : 0;
                if (requested != current)
                {
                    if (id=="ballonet.mode") plant.SetControl(id,requested);
                    else Shift(plant,id,requested,notice);
                }
                break;
            case "throttle.l": case "throttle.r":
                plant.SetControl(id, trackFraction<=.1f ? trackFraction*100-10 : (trackFraction-.1f)/.009f);
                break;
            case "thrust.tilt":
                plant.SetControl(id, 90f*trackFraction);
                break;
            default:
                plant.SetControl(id, trackFraction);
                break;
        }
    }

    static void ScrollYoke(SteamPlant plant)
    {
        float steps = Input.mouseScrollDelta.y;
        if (steps != 0f) plant.SetControl("yoke.push_pull", plant.YokePull + PitchPerScrollStep * steps);
    }

    void Shift(SteamPlant plant, string id, int requested, Action<string> notice)
    {
        if (plant.SetControl(id,requested)) return;
        bool leftBusy = (plant.LinkedControls || id == "gear.l") && plant.GearLeft != requested && plant.RpmLeft != 0;
        bool rightBusy = (plant.LinkedControls || id == "gear.r") && plant.GearRight != requested && plant.RpmRight != 0;
        if (!leftBusy && !rightBusy) return;
        string side = leftBusy && rightBusy ? "双桨" : leftBusy ? "左桨" : "右桨";
        Release();
        string warning = leftBusy && rightBusy ? "Both propellers are still turning." :
            leftBusy ? "The left propeller is still turning." : "The right propeller is still turning.";
        notice(L10n.Pick($"{side}仍在转动，停稳后才能挂入前进或倒档。",warning+" Wait until stopped before shifting."));
    }

    internal static string SeatHelp(bool thirdPerson)
    {
        var camera=thirdPerson?L10n.Pick("鼠标环绕　滚轮缩放","Mouse to orbit · Scroll to zoom")
            :L10n.Pick("按住驾驶盘横拖转向、滚轮俯仰　按住右键放大","Hold LMB on yoke, drag to steer, scroll to pitch · Hold RMB to zoom");
        return camera+L10n.Pick("　W/S 俯仰　A/D 转向　H 鸣笛\nC 切换视角　↑/↓ 前后移座　Z/X 调高低　空格离座",
            " · W/S pitch · A/D steer · H whistle\nC change view · ↑/↓ slide seat · Z/X seat height · Space stand up");
    }

    public string GetHint(SteamPlant plant) => Target switch
    {
        "door"=>L10n.Pick("外舱门","Outer cabin door"),
        "bedroom.door"=>L10n.Pick("卧室滑门","Sliding bedroom door"),
        "bathroom.door"=>L10n.Pick("卫生间门","Bathroom door"),
        "chair"=>L10n.Pick("驾驶椅","Pilot's seat"),
        "boarding.toggle"=>L10n.Pick("外梯盖板","Boarding ladder hatch"),
        "boarding.ladder"=>L10n.Pick("登艇梯","Boarding ladder"),
        "boiler.ladder"=>L10n.Pick("锅炉梯","Boiler ladder"),
        "light.cockpit"=>L10n.Pick("驾驶室灯开关","Cockpit light switch"),
        "light.hall"=>L10n.Pick("大厅与机舱灯开关","Main cabin and engine room light switch"),
        "light.bedroom"=>L10n.Pick("卧室灯开关","Bedroom light switch"),
        "light.bathroom"=>L10n.Pick("卫生间灯开关","Bathroom light switch"),
        "light.corridor"=>L10n.Pick("走廊灯开关","Corridor light switch"),
        "controls.searchlight"=>L10n.Pick("艇首射灯开关","Bow searchlight switch"),
        "controls.horn"=>L10n.Pick("汽笛","Steam whistle"),
        "controls.link"=>L10n.Pick("推杆联动开关","Throttle and gear link"),
        "yoke.turn"=>L10n.Pick("驾驶盘","Control yoke"),
        "throttle.l"=>L10n.Pick("左推力杆","Left throttle"), "throttle.r"=>L10n.Pick("右推力杆","Right throttle"),
        "gear.l"=>L10n.Pick("左桨换向杆","Left reversing lever"), "gear.r"=>L10n.Pick("右桨换向杆","Right reversing lever"),
        "thrust.tilt"=>L10n.Pick("双桨倾角杆","Propeller tilt lever"),
        "ballonet.mode"=>L10n.Pick("气囊调节杆","Gas bag control lever"),
        "brake.repair"=>L10n.Pick("刹车检修面板","Brake service hatch"),
        "boiler.repair"=>L10n.Pick("锅炉检修面板","Boiler service hatch"),
        "cabin.thermometer"=>plant.CabinTemperature is float t && float.IsFinite(t)
            ? $"{L10n.Pick("舱内温度","Cabin temperature")} {t:F1} °C" : L10n.Pick("舱内温度计","Cabin thermometer"),
        "boiler.firebox" or "boiler.fire"=>L10n.Pick("炉膛","Firebox"),
        "boiler.fill_lid" or "boiler.water"=>L10n.Pick("锅炉水箱","Boiler supply tank"),
        "boiler.supply"=>$"{L10n.Pick("主蒸汽阀","Main steam valve")} {plant.Read("boiler.supply"):0%}",
        "boiler.air"=>$"{L10n.Pick("进风阀","Draft damper")} {plant.Read("boiler.air"):0%}",
        "boiler.feed"=>$"{L10n.Pick("给水阀","Feedwater valve")} {plant.Read("boiler.feed"):0%}",
        "boiler.relief"=>$"{L10n.Pick("泄压阀","Pressure relief valve")} {plant.Read("boiler.relief"):0%}",
        string id when id.StartsWith("map.",StringComparison.Ordinal)=> L10n.Pick("航图","Navigation chart"),
        _=>""
    };
}
