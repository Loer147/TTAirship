using UnityEngine;

namespace TTAirship;

public sealed partial class Mod
{
    enum Ladder { None, Outside, Boiler }
    static Ladder climbing;
    static float travelSinceRung;
    static float climbMetres, ladderLimit=1, nextLadderGroundProbe, nextBoardingContact;
    static bool mounting,steppingOff,climbingOntoDeck;
    static string? boilerClimbBlocker;
    static string? outsideClimbBlocker;
    static float boilerGripProgress=1,boilerGripYaw;
    static float retryBoardingAfter;
    static bool boardingBlocked;
    static partial void ResetBoardingBlock(){boardingBlocked=false;retryBoardingAfter=0;}
    static Vector3 stoppedBoardingAt;
    static Quaternion stoppedBoardingRotation;
    // Feet follow the centre of the clear side of the R4 rungs. Each route
    // continues over the lip to a full-width part of the actual standing surface.
    static readonly Vector3[] outsideRoute={
        new(-6.28f,-3.43f,14.245f),new(-6.16f,-.055f,14.245f),new(-5.47f,-.055f,14.245f)
    };
    // On a hillside the lower rungs swing back underneath the landing. Keep
    // an upright climber at its exposed lip for the short pull onto the deck.
    static readonly Vector3[] lipRoute={
        new(-6.115f,-3.43f,14.245f),new(-6.115f,-.055f,14.245f),new(-5.47f,-.055f,14.245f)
    };
    static readonly Vector3[] boilerRoute={
        // The seven R4 treads run across a diagonal on the cylindrical boiler.
        // The standing axis is 56 cm out, normal to the centre of every tread.
        new(-2.2327f,.02f,13.5897f),new(-1.8914f,2.72f,13.3977f),
        new(-.855f,2.72f,13.19f),new(-.855f,2.635f,13.19f)
    };
    const float PlatformOut=26f/65,TiltedDown=40.56f/65, ExtensionStarts=43f/65, ExtensionEnds=63.9f/65;
    static bool OnLadder=>climbing!=Ladder.None;
    static Vector3 Feet()=>player!.position+Vector3.up*(capsule!.center.y-capsule.height*.5f);
    static Vector3 LocalFeet()=>ship!.Root.transform.InverseTransformPoint(Feet());
    static Vector3[] OutsideRoute()=>ladderPosition<TiltedDown-.002f?lipRoute:outsideRoute;

    static void CheckBoardingThreshold()
    {
        if(Time.realtimeSinceStartup<nextBoardingContact)return;
        nextBoardingContact=Time.realtimeSinceStartup+.12f;
        if(aboard){
            if(!RidingHull())ReleasePlayer();
            return;
        }
        var feet=LocalFeet();
        bool entrance=feet.x>=-5.84f && feet.x<=-3.05f && Mathf.Abs(feet.z-14.245f)<1f;
        if(entrance && feet.y>=-.28f && feet.y<=.5f && HasShipSupport(.45f))Board();
    }
    static bool HasShipSupport(float distance)
    {
        var origin=Feet()+Vector3.up*.20f;
        var hits=lookHits;
        int count=Physics.RaycastNonAlloc(origin,Vector3.down,hits,distance,~0,QueryTriggerInteraction.Ignore);
        if(count==hits.Length){
            hits=Physics.RaycastAll(origin,Vector3.down,distance,~0,QueryTriggerInteraction.Ignore);
            count=hits.Length;
        }
        float best=float.PositiveInfinity;
        Collider? floor=null;
        for(int i=0;i<count;i++){
            var hit=hits[i];
            if(hit.collider==null || IsPlayer(hit.collider) || !CollidesWithPlayer(hit.collider) ||
                hit.normal.y<.5f || hit.distance>=best)continue;
            floor=hit.collider;best=hit.distance;
        }
        return floor!=null && !External(floor);
    }

    static void ToggleBoardingDoor()
    {
        if(doorOpen && ((ship!.DoorOpenFraction>=.35f && DoorwayOccupied())||LadderOccupied())){Notice(L10n.Pick("先离开门槛和梯子，再关门。","Clear the doorway and ladder before closing the door."));return;}
        SetBoardingDoor(!doorOpen);
    }
    static void SetBoardingDoor(bool open)
    {
        if(open==doorOpen)return;
        doorOpen=open;
        retryDoorAfter=0;
        ship!.OpenDoor(open);
        audio?.Action("outer_door",open);
        if(!open)SetLadder(false);
    }
    static void ToggleBoardingLadder()
    {
        if(!aboard && ladderDown && ladderPosition<PlatformOut-.001f &&
            (boardingBlocked || retryBoardingAfter>Time.realtimeSinceStartup) &&
            doorOpen && ship!=null && ship.DoorOpenFraction>=.85f && ship.PlatformOuterX>-5.35f &&
            TryBoardBlockedPlatform())
            return;
        if(ladderDown && LadderOccupied()){Notice(L10n.Pick("先离开梯子和伸缩平台，再收梯。","Step off the ladder and platform before retracting them."));return;}
        SetLadder(!ladderDown);
    }
    static void SetLadder(bool down)
    {
        if(ladderDown==down)return;
        ladderDown=down;
        audio?.Action("ladder",down);
        nextLadderGroundProbe=retryBoardingAfter=0;
        boardingBlocked=false;
    }
    static bool DoorwayOccupied()
    {
        if(player==null||capsule==null)return false;
        var feet=LocalFeet();
        return feet.x>=-4.97f && feet.x<=-4.01f && Mathf.Abs(feet.z-14.245f)<1.02f
            && feet.y<2.28f && feet.y+capsule.height>.10f;
    }
    static bool LadderOccupied()
    {
        if(climbing==Ladder.Outside)return true;
        if(player==null||capsule==null)return false;
        var feet=LocalFeet();
        if(Mathf.Abs(feet.z-14.245f)>.92f || feet.x< -6.08f || feet.x> -4.26f)return false;
        // The landing retracts under the fixed wooden/steel sill. Someone on
        // that fixed ramp can operate it; someone supported by the landing cannot.
        int count=Physics.RaycastNonAlloc(Feet()+Vector3.up*.17f,Vector3.down,lookHits,.34f,~0,QueryTriggerInteraction.Ignore);
        float nearest=float.PositiveInfinity;
        Collider? support=null;
        for(int i=0;i<count;i++){
            var h=lookHits[i];
            if(h.collider==null||IsPlayer(h.collider)||h.normal.y<.45f||h.distance>=nearest)continue;
            nearest=h.distance;support=h.collider;
        }
        return (support!=null&&ship!.IsBoardingPlatform(support)) ||
            (feet.x> -5.82f && feet.x< -4.44f && feet.y<-.19f && feet.y+capsule.height>-.45f);
    }
    static float BoardingTarget()
    {
        // Someone walking onto a closing platform can still step safely back inside.
        if(!doorOpen && ship!.ClosingDoor && DoorwayOccupied())SetBoardingDoor(true);
        if(!ladderDown && ladderPosition>0 && LadderOccupied())SetLadder(true);
        if(!ladderDown)return 0;
        if(Time.realtimeSinceStartup<nextLadderGroundProbe)return ladderLimit;
        nextLadderGroundProbe=Time.realtimeSinceStartup+.2f;
        var root=ship!.Root.transform;
        float ground=-10;
        // The telescoping bottom is below the hull when fully extended. Stop the
        // rails just above the higher contact on their two sides on sloping terrain.
        for(int i=0;i<railProbeX.Length;i++){
            float height=-10;
            foreach(float z in railProbeZ){
                var from=root.TransformPoint(new Vector3(railProbeX[i],.30f,z));
                if(SurfaceBelow(from,4.35f,out var hit))
                    height=Mathf.Max(height,root.InverseTransformPoint(hit.point).y);
            }
            railHeights[i]=height;
        }
        ground=railHeights[0];
        if(ground<=-3.52f)ladderLimit=1;
        else if(ground<=-1.52f)
            ladderLimit=Mathf.Lerp(ExtensionStarts,ExtensionEnds,Mathf.Clamp01((-1.468f-ground-.055f)/1.98f));
        else ladderLimit=TiltedDown;
        if(railHeights.Max()>-1.52f){
            // Top rail swings through 90 degrees before extension begins.
            // Its sweep runs from 26/65 to 40.56/65 of the deployment stroke.
            float clear=0,blocked=1;
            for(int i=0;i<10;i++){
                float mid=(clear+blocked)*.5f,angle=mid*Mathf.PI*.5f;
                float sin=Mathf.Sin(angle),cos=Mathf.Cos(angle);
                float tipY=SwingTipHeight(sin,cos);
                float tipX=-5.7565f+1.2355f*cos-.1565f*sin;
                int k=tipX<=railProbeX[1]?0:1;
                float soil=Mathf.Lerp(railHeights[k],railHeights[k+1],Mathf.InverseLerp(railProbeX[k],railProbeX[k+1],tipX));
                if(tipY>=soil+.055f)clear=mid;else blocked=mid;
            }
            if(clear<.999f)ladderLimit=Mathf.Lerp(PlatformOut,TiltedDown,clear);
        }
        return ladderLimit;
    }
    static readonly float[] railProbeZ={13.84f,14.65f};
    static readonly float[] railProbeX={-5.913f,-5.20f,-4.51f},railHeights=new float[3];
    static float SwingTipHeight(float sin,float cos)=>-.2325f-1.2355f*sin-.1565f*cos;
    static float AdvanceBoarding(float current,float next)
    {
        if(next<=current)return next;
        var root=ship!.Root.transform;
        if(Time.realtimeSinceStartup<retryBoardingAfter &&
            (root.position-stoppedBoardingAt).sqrMagnitude<.01f &&
            Quaternion.Angle(root.rotation,stoppedBoardingRotation)<.5f)return current;
        float accepted=ship.AdvanceLadder(current,next,ClearBox);
        if(accepted<next){
            boardingBlocked=true;
            retryBoardingAfter=Time.realtimeSinceStartup+1;
            stoppedBoardingAt=root.position;stoppedBoardingRotation=root.rotation;
        }else{
            boardingBlocked=false;
            retryBoardingAfter=0;
        }
        return accepted;
    }

    static float RouteLength(Vector3[] route)
    {
        float length=0;
        for(int i=1;i<route.Length;i++)length+=Vector3.Distance(route[i-1],route[i]);
        return length;
    }
    static Vector3 RouteFeet(Vector3[] route,float metres)
    {
        for(int i=1;i<route.Length;i++){
            float length=Vector3.Distance(route[i-1],route[i]);
            if(metres<=length)return Vector3.Lerp(route[i-1],route[i],metres/length);
            metres-=length;
        }
        return route[^1];
    }
    static float NearestMetres(Vector3[] route,Vector3 feet)
    {
        float best=float.PositiveInfinity,result=0,along=0;
        for(int i=1;i<route.Length;i++){
            var d=route[i]-route[i-1];
            var f=Mathf.Clamp01(Vector3.Dot(feet-route[i-1],d)/d.sqrMagnitude);
            float distance=(route[i-1]+f*d-feet).sqrMagnitude;
            if(distance<best){best=distance;result=along+f*d.magnitude;}
            along+=d.magnitude;
        }
        return result;
    }
    static bool OutsideFoot(out Vector3 groundWorld,out float bottom)
    {
        var root=ship!.Root.transform;
        // The outside step is far enough from the rails to release the normal
        // character capsule, including its wider radius after disembarking.
        var route=OutsideRoute();
        var first=route[0];
        float deployed=Mathf.InverseLerp(ExtensionStarts,ExtensionEnds,ladderPosition);
        float angle=Mathf.InverseLerp(PlatformOut,TiltedDown,ladderPosition)*Mathf.PI*.5f;
        // Keep the boots just inside the rail end as it swings down and then extends.
        float lowest=Mathf.Lerp(SwingTipHeight(Mathf.Sin(angle),Mathf.Cos(angle))+.018f,first.y,deployed);
        float GroundMetres(float y)=>(y-first.y)*Vector3.Distance(first,route[1])/(route[1].y-first.y);
        bottom=Mathf.Max(0,GroundMetres(lowest));
        var step=RouteFeet(route,bottom);
        var bodyProbe=root.TransformPoint(new Vector3(step.x,.32f,step.z));
        if(SurfaceBelow(bodyProbe,5.1f,out var support,forClimber:true) && support.normal.y>.45f){
            var standing=support.point+Vector3.up*(.3f*(1/support.normal.y-1)+.025f);
            bottom=Mathf.Max(bottom,GroundMetres(root.InverseTransformPoint(standing).y));
        }
        step.x-=.38f;
        var start=root.TransformPoint(new Vector3(step.x,.32f,step.z));
        if(SurfaceBelow(start,5.1f,out var hit,forClimber:true)){
            var level=root.InverseTransformPoint(hit.point).y;
            if(level>=lowest-.62f && level<.3f && hit.normal.y>=.53f){
                bottom=Mathf.Max(bottom,GroundMetres(level+.02f));
                float radius=aboard?oldRadius:capsule!.radius;
                groundWorld=hit.point+Vector3.up*(radius*(1/hit.normal.y-1));
                return true;
            }
        }
        groundWorld=default;
        return false;
    }
    const float BoilerGripBlendSeconds=.32f;
    static float GripBlend(float t)=>t*t*(3-2*t);

    internal static bool TryResolveBlockedBoardingLocalTarget(
        Vector3 localFeet, float platformOuterX, bool doorOpen, float doorOpenFraction,
        Vector3 entryFeet, float airspeed, float verticalSpeed,
        out Vector3 primaryLocalTarget, out Vector3 fallbackLocalTarget, out bool hasFallback)
    {
        primaryLocalTarget = default;
        fallbackLocalTarget = default;
        hasFallback = false;
        if (Mathf.Abs(airspeed) >= 3f || Mathf.Abs(verticalSpeed) >= 1f) return false;
        if (localFeet.x < -8.8f || localFeet.x > -3.8f || Mathf.Abs(localFeet.z - 14.245f) > 3.2f ||
            localFeet.y < -2.2f || localFeet.y > 0.7f) return false;
        bool openDoor = doorOpen && doorOpenFraction >= 0.85f;
        if (openDoor)
        {
            if (platformOuterX <= -5.17f)
            {
                float px = Mathf.Clamp(platformOuterX + 0.32f, -5.47f, -4.85f);
                primaryLocalTarget = new Vector3(px, -0.055f, 14.245f);
                fallbackLocalTarget = new Vector3(-4.05f, 0.08f, 14.245f);
                hasFallback = true;
                return true;
            }
            primaryLocalTarget = new Vector3(-4.05f, 0.08f, 14.245f);
            fallbackLocalTarget = entryFeet;
            hasFallback = true;
            return true;
        }
        // Closed door pushes outward to X = -4.729 m on opening; require enough deck clearance outside both
        // the door swing (-4.729 - 0.30 = -5.03 m) and the outer lip (platformOuterX + 0.32 m).
        if (platformOuterX <= -5.35f)
        {
            float px = Mathf.Clamp(platformOuterX + 0.32f, -5.47f, -5.03f);
            primaryLocalTarget = new Vector3(px, -0.055f, 14.245f);
            return true;
        }
        return false;
    }

    static bool TryBoardBlockedPlatform()
    {
        if (aboard || ship == null || player == null || capsule == null) return false;
        if (!boardingBlocked && retryBoardingAfter <= Time.realtimeSinceStartup) return false;
        var entryFeet = AirshipAsset.V(ship.Data.EntryFeet);
        if (!TryResolveBlockedBoardingLocalTarget(
                LocalFeet(), ship.PlatformOuterX, doorOpen, ship.DoorOpenFraction,
                entryFeet, actualAirspeed, actualVertical,
                out var primaryLocal, out var fallbackLocal, out bool hasFallback))
            return false;

        var root = ship.Root.transform;
        const float aboardClearanceRadius = 0.315f; // RoomToStand subtracts 0.015 -> exact 0.30 m aboard capsule radius.
        var primaryWorld = root.TransformPoint(primaryLocal);
        Vector3? chosen = RoomToStand(primaryWorld, aboardClearanceRadius, externalOnly: false) ? primaryWorld : null;
        if (chosen == null && hasFallback)
        {
            var fallbackWorld = root.TransformPoint(fallbackLocal);
            if (RoomToStand(fallbackWorld, aboardClearanceRadius, externalOnly: false)) chosen = fallbackWorld;
        }
        if (chosen == null && doorOpen && ship.DoorOpenFraction >= 0.85f &&
            (!hasFallback || (fallbackLocal - entryFeet).sqrMagnitude > 1e-4f))
        {
            var entryWorld = root.TransformPoint(entryFeet);
            if (RoomToStand(entryWorld, aboardClearanceRadius, externalOnly: false)) chosen = entryWorld;
        }
        if (chosen == null) return false;

        Board();
        MovePlayerFeet(chosen.Value, clearance: 0.02f);
        cockpit.Release();
        clickFrame = Time.frameCount;
        Physics.SyncTransforms();
        motor?.Stop();
        return true;
    }

    static void BeginClimb(bool outside)
    {
        if(controls.Seated || OnLadder || ship==null || player==null || capsule==null)return;
        if(R4TraderMoving.IsPlacing() || (!outside && R4TraderMoving.IsCarryingOrPlacing())){
            Notice(outside
                ? L10n.Pick("请先完成或取消手头设备的摆放，再攀爬登艇梯。","Finish or cancel placing the device before climbing the boarding ladder.")
                : L10n.Pick("请先把怀里的设备放下，再攀爬锅炉检修梯。","Set down what you're carrying before climbing the boiler ladder."));
            return;
        }
        // On a slope the rails can already meet the terrain before rotating
        // upright. The clear climbing side stays outside the platform edge.
        if(outside && (!ladderDown || ladderPosition<PlatformOut-.001f)){
            if(ladderDown && TryBoardBlockedPlatform())return;
            Notice(!ladderDown?L10n.Pick("点击外侧梯盖或门口斜坡放下梯子。","Click the outer ladder hatch or the doorway ramp to lower the ladder."):(boardingBlocked || retryBoardingAfter>Time.realtimeSinceStartup)
                ?L10n.Pick("地形挡住了梯架。请先打开外舱门，再点梯盖或梯子进入。","The ground is blocking the ladder. Open the outer door first, then click the hatch or ladder to step aboard.")
                :L10n.Pick("请等外梯放稳，或从与甲板齐平的入口走入。","Wait for the ladder to settle, or walk aboard if the doorway is level with the ground."));return;
        }
        // The remaining route segments lead off the ladder onto the platform or boiler.
        var route=outside?OutsideRoute():boilerRoute;
        var feet=LocalFeet();
        float rungHeight=Mathf.InverseLerp(route[0].y,route[1].y,feet.y);
        float nearest=rungHeight*Vector3.Distance(route[0],route[1]);
        if(outside){
            OutsideFoot(out _,out var minimum);
            nearest=Mathf.Max(minimum,nearest);
            outsideClimbBlocker=null;
        }
        var targetFeet=ship.Root.transform.TransformPoint(RouteFeet(route,nearest));
        if(LadderClimbBlocker(Feet(),targetFeet,attaching:true,outside:outside) is {} obstacle){
            var label=outside?"外梯":"锅炉梯";
            MelonLoader.MelonLogger.Msg($"{label}抓握受阻：{obstacle}，脚部={feet}");
            Notice(L10n.Pick($"通往{label}的路被挡住了。",outside?"The path to the boarding ladder is blocked.":"The path to the boiler ladder is blocked."));return;
        }
        if(!aboard)Board();
        MovePlayerFeet(targetFeet,clearance:0);
        climbing=outside?Ladder.Outside:Ladder.Boiler;
        climbMetres=nearest;
        travelSinceRung=0;
        boilerClimbBlocker=null;
        mounting=steppingOff=climbingOntoDeck=false;
        cockpit.Release();
        if(!outside){
            var root=ship.Root.transform;
            boilerGripProgress=0;boilerGripYaw=0;
            if(LocalFeet().y<1.8f && fps!=null){
                var towardsRung=root.TransformDirection(new Vector3(.8716f,0,-.4903f));
                float heading=Mathf.Atan2(towardsRung.x,towardsRung.z)*Mathf.Rad2Deg;
                float turn=Mathf.DeltaAngle(fps.GetCameraComponent().transform.eulerAngles.y,heading);
                boilerGripYaw=Mathf.Clamp(turn,-12f,12f);
            }
        }
    }
    static bool CanAimFromLadder=>climbing==Ladder.Boiler && !climbingOntoDeck && !mounting
        && LocalFeet().y>=1.43f && (LocalFeet()+Vector3.up*1.28f-AirshipAsset.WaterPort).sqrMagnitude<1.55f*1.55f;
    static void ReadLadder()
    {
        if(Input.GetKeyDown(KeyCode.Space)){
            CaptureSpaceExit();
            if(climbing==Ladder.Outside)LetGoOutside();
            else LetGoBoiler();
            return;
        }
        if(CanAimFromLadder){
            Aim();
            if(cockpit.Target is "boiler.fill_lid" or "boiler.water"){
                if(Input.GetMouseButtonDown(0)){DispatchAction("boiler.water");return;}
                if(Input.GetMouseButtonDown(1)){DispatchAction("boiler.fill_lid.close");return;}
            }
        }else if(cockpit.HasTarget)cockpit.Release();
        TickClimb();
    }
    static void TickClimb()
    {
        if(Paused() || ship==null || player==null || capsule==null)return;
        var root=ship.Root.transform;
        var route=climbing==Ladder.Outside?OutsideRoute():boilerRoute;
        float low=0;
        Vector3 ground=default;
        bool canStepOff=climbing==Ladder.Boiler || OutsideFoot(out ground,out low);
        float length=RouteLength(route);
        float dt=Mathf.Clamp(Time.deltaTime,0,.1f);
        int direction=(Input.GetKey(KeyCode.W)?1:0)-(Input.GetKey(KeyCode.S)?1:0);
        if(direction==0){
            var forward=Il2Cpp.InputManager.GetPlayerMovement(Il2Cpp.GameManager.Instance()).y;
            direction=forward>.2f?1:forward<-.2f?-1:0;
        }
        if(direction<0)climbingOntoDeck=false;
        if(steppingOff){
            if(direction>0)steppingOff=false;
            else if(!canStepOff || !CanStepToGround(ground)){LetGoOutside();return;}
            else{
                var current=Feet();
                var step=Vector3.MoveTowards(current,ground,1.7f*dt);
                // Use the native capsule for the short step. A rock can lie between
                // two clear endpoints, or move into this path while the player steps.
                capsule.Move(step-current);
                var actual=Feet();
                if((actual-ground).sqrMagnitude<.0036f ||
                    (step-current).sqrMagnitude>.000001f && Vector3.Dot(actual-current,step-current)<(step-current).sqrMagnitude*.10f)
                    LetGoOutside();
                return;
            }
        }
        // From the last physical rung the player can let go of W. Finish the
        // short rise and step inboard automatically, then hand back native walking.
        float lastRung=Vector3.Distance(route[0],route[1])-(climbing==Ladder.Boiler?.68f:.34f);
        if(!mounting && direction>0 && climbMetres+1.55f*dt>=lastRung)climbingOntoDeck=true;
        float previousMetres=climbMetres;
        if(!mounting)climbMetres+=(climbingOntoDeck?4.4f:direction*1.55f)*dt;
        climbMetres=Mathf.Clamp(climbMetres,low,length);
        var feet=Feet();
        var target=RouteFeet(route,climbMetres);
        bool blending=climbing==Ladder.Boiler && boilerGripProgress<1;
        float progress=boilerGripProgress;
        if(blending){
            if(Input.GetAxisRaw("Mouse X")!=0 || Input.GetAxisRaw("Mouse Y")!=0)boilerGripYaw=0;
            if(direction!=0 || climbingOntoDeck)progress=Mathf.Clamp01(progress+dt/BoilerGripBlendSeconds);
        }
        var destination=root.TransformPoint(target);
        var next=climbing==Ladder.Outside?destination:Vector3.MoveTowards(feet,destination,(climbingOntoDeck?4.7f:2.4f)*dt);
        // If terrain interrupts the route, stay on the reachable rung and let
        // the opposite key back the player away instead of advancing unseen.
        if(climbing==Ladder.Outside){
            if(LadderClimbBlocker(feet,next,attaching:false,outside:true) is {} obstacle){
                bool release=direction<0 || previousMetres<=low+.04f;
                if(outsideClimbBlocker!=obstacle || release){
                    MelonLoader.MelonLogger.Msg($"外梯受阻：{obstacle}，脚部={LocalFeet()}，梯程={previousMetres:F2}");
                    Notice(release?L10n.Pick("外梯前有障碍，已松开。","The boarding ladder is obstructed. You let go.")
                        :L10n.Pick("外梯前有障碍，可以退回或按空格松手。","The boarding ladder is obstructed. Climb back or press Space to let go."));
                    outsideClimbBlocker=obstacle;
                }
                climbMetres=previousMetres;climbingOntoDeck=false;
                if(release)LetGoOutside();
                return;
            }
            if(next!=feet)outsideClimbBlocker=null;
        }
        if(climbing==Ladder.Boiler){
            if(LadderClimbBlocker(feet,next,mounting) is {} obstacle){
                if(obstacle!=boilerClimbBlocker){
                    MelonLoader.MelonLogger.Msg($"锅炉梯碰撞：{obstacle}，抓梯={mounting}，脚部={root.InverseTransformPoint(feet)}");
                    Notice(mounting?L10n.Pick("通往锅炉梯的路被挡住了。","The path to the boiler ladder is blocked.")
                        :L10n.Pick("梯路被挡住了，可以退回或按空格松手。","The ladder is obstructed. Climb back or press Space to let go."));
                    boilerClimbBlocker=obstacle;
                }
                if(mounting)LetGoBoiler();
                else{
                    climbMetres=blending?previousMetres:NearestMetres(route,root.InverseTransformPoint(feet));
                    climbingOntoDeck=false;
                }
                return;
            }
            if(next!=feet)boilerClimbBlocker=null;
        }
        // The ladder owns movement until dismount, just like the moving deck.
        // A walking controller can reject short increments or settle against a
        // tread; the swept, ship-relative path already checked this displacement.
        player.position+=next-feet;
        if(blending){
            float delta=boilerGripYaw*(GripBlend(progress)-GripBlend(boilerGripProgress));
            if(delta!=0)fps?.AddToYaw(delta);
            boilerGripProgress=progress;
        }
        if(!mounting && !climbingOntoDeck && direction!=0)
        {
            var axis=root.TransformDirection((route[1]-route[0]).normalized);
            audio?.Climb(ref travelSinceRung,Vector3.Dot(next-feet,axis),
                climbing==Ladder.Boiler?.34f:.36f,next);
        }
        if((next-destination).sqrMagnitude>(climbing==Ladder.Boiler?.0001f:.00001f))return;
        if(mounting){mounting=false;return;}
        bool bottom=!climbingOntoDeck && direction<0 && climbMetres<=low+.001f;
        if(!bottom && !(climbingOntoDeck && climbMetres>=length-.001f))return;
        bool outsideBottom=bottom && climbing==Ladder.Outside;
        if(outsideBottom){
            if(canStepOff && CanStepToGround(ground))steppingOff=true;
            else LetGoOutside();
            return;
        }
        if(climbing==Ladder.Boiler){LetGoBoiler();return;}
        climbing=Ladder.None;climbingOntoDeck=false;cockpit.Release();
        MovePlayerFeet(destination);
        clickFrame=Time.frameCount;
    }
    static bool CanStepToGround(Vector3 ground)
    {
        var delta=ground-Feet();
        return delta.x*delta.x+delta.z*delta.z<=.70f*.70f && Math.Abs(delta.y)<=.65f &&
            RoomToStand(ground,oldRadius);
    }
    static void LetGoBoiler()
    {
        climbing=Ladder.None;
        mounting=steppingOff=climbingOntoDeck=false;
        boilerClimbBlocker=null;
        clickFrame=Time.frameCount;
        cockpit.Release();
        Physics.SyncTransforms();
        motor!.Stop();
    }
    static void LetGoOutside()
    {
        // Stop performs a zero-displacement CharacterController.Move followed
        // by ResetController. Keep its contact correction after restoring the
        // outside capsule, including at an obstructed landing.
        clickFrame=Time.frameCount;
        ReleasePlayer();
        Physics.SyncTransforms();
        motor!.Stop();
    }
    static void RestoreClimb(SavedShip state)
    {
        if((state.ClimbedLadder!="outside" && state.ClimbedLadder!="boiler")||!float.IsFinite(state.ClimbMetres))return;
        bool outside=state.ClimbedLadder=="outside";
        if(outside && (!ladderDown || ladderPosition<PlatformOut-.001f)){
            if(!OutsideFoot(out _,out _)){
                climbing=Ladder.None;
                MovePlayerFeet(ship!.Root.transform.TransformPoint(AirshipAsset.V(ship.Data.EntryFeet)));
                return;
            }
            // Restore() already positioned the player at the saved local feet.
            LetGoOutside();
            return;
        }
        climbing=outside?Ladder.Outside:Ladder.Boiler;
        var route=outside?OutsideRoute():boilerRoute;
        travelSinceRung=0;
        float lowest=0;
        if(outside)OutsideFoot(out _,out lowest);
        climbMetres=Mathf.Clamp(state.ClimbMetres,lowest,RouteLength(route));
        mounting=false;steppingOff=false;climbingOntoDeck=state.LandingFromLadder;
        var destination=ship!.Root.transform.TransformPoint(RouteFeet(route,climbMetres));
        if(!outside){
            boilerClimbBlocker=null;
            boilerGripProgress=1;boilerGripYaw=0;
            if((Feet()-destination).sqrMagnitude>1.4f*1.4f)LetGoBoiler();
            else mounting=(Feet()-destination).sqrMagnitude>.0001f;
            return;
        }
        if(!RoomToStand(destination,.30f,true) || (Feet()-destination).sqrMagnitude>1.4f*1.4f){
            if(!OutsideFoot(out _,out _)){
                climbing=Ladder.None;
                MovePlayerFeet(ship!.Root.transform.TransformPoint(AirshipAsset.V(ship.Data.EntryFeet)));
                return;
            }
            LetGoOutside();return;
        }
        MovePlayerFeet(destination,clearance:0);
    }
    static string ClimbingHint()=>climbing==Ladder.Outside?L10n.Pick("登艇梯","Boarding ladder"):L10n.Pick("锅炉梯","Boiler ladder");
}
