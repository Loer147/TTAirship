using System.Text.Json.Serialization;

namespace TTAirship;

// Game minutes run the boiler and its consumables. Real seconds run controls,
// machinery and flight so a passing-time action cannot teleport the ship.
public sealed class SteamPlant
{
    public const float TankCapacity = 120f;
    public const float BoilerCapacity = 40f;
    public const float RepairPerMetal = 20f;
    public const float MaximumRpm = 1200f;
    public const float MaximumSeatHeight = .35f;
    internal const float MaximumForwardSpeed = 60f / 3.6f;
    internal const float SideDragSeconds = 1.8f;
    private const float MaximumVerticalSpeed = 5f;
    private const float MaximumTurnRate = 12f;
    internal const double BoilerStepMinutes = 0.05;
    private const float SteamPerLitre = 50f;
    private const float NormalDraft = .25f;
    private const float RatedEnginePressure = 88f;
    private const float MinimumOperatingIntegrity = 20f;
    private const float FullPowerIntegrity = 40f;
    // Handwheel travel is independent of the flywheel and propeller run-up.
    private const float MainValveTravelSeconds = .30f;
    private const float MaximumPitch = 22f;
    private const float MaximumPitchRate = 7f;
    private const float NeutralGasCharge = 50f;
    internal const float GasPointsPerGameMinute = 7.5f;

    public float TankLitres { get; set; }
    public float BoilerLitres { get; set; }
    public float Temperature { get; set; }
    public float Pressure { get; set; }
    public float Integrity { get; set; } = 100f;
    public float BrakeIntegrity { get; set; } = 100f;
    public float? CabinTemperature { get; set; }
    public float CabinOutsideTemperature { get; set; }
    public float Air { get; set; } = .25f;
    public float Feed { get; set; }
    public float Relief { get; set; }
    public bool MainSteamOpen { get; set; }
    public float MainSteamWheel { get; set; }
    public float FireboxAngle { get; set; }
    public float FillLid { get; set; }
    public double RemainingGameMinutes { get; set; }

    public float ThrottleLeft { get; set; }
    public float ThrottleRight { get; set; }
    public bool LinkedControls { get; set; }
    public int GearLeft { get; set; }
    public int GearRight { get; set; }
    public float Tilt { get; set; }
    public int BallonetMode { get; set; }
    // A new or legacy ship in the centre detent holds its stored charge until
    // the player selects centre. Persist that selection independently of pose.
    public bool AutoBalance { get; set; }
    public float GasCharge { get; set; } = NeutralGasCharge;
    public float SeatOffset { get; set; }
    public float SeatHeight { get; set; } = MaximumSeatHeight - .05f;
    public float YokeTurn { get; set; }
    public float YokePull { get; set; }
    // Earlier saves drove the tail straight from the yoke. Missing deflections
    // recover that pose on load; a newly spawned tail starts at neutral.
    private float? rudder, elevator;
    public float Rudder { get => rudder ?? 0f; set => rudder = value; }
    public float Elevator { get => elevator ?? 0f; set => elevator = value; }
    public float RudderRate { get; set; }
    public float ElevatorRate { get; set; }

    public float RpmLeft { get; set; }
    public float RpmRight { get; set; }
    public float RpmRateLeft { get; set; }
    public float RpmRateRight { get; set; }
    public float ShaftBrakeLeft { get; set; }
    public float ShaftBrakeRight { get; set; }
    public float PhaseLeft { get; set; }
    public float PhaseRight { get; set; }
    public float EngineRpm { get; set; }
    public float EngineRpmRate { get; set; }
    public float EnginePhase { get; set; }
    public float ForwardSpeed { get; set; }
    public float SideSpeed { get; set; }
    public float VerticalSpeed { get; set; }
    public float TurnRate { get; set; }
    public float TurnAcceleration { get; set; }
    public float Pitch { get; set; }
    public float PitchRate { get; set; }

    internal void StopForSignalLanding()
    {
        ThrottleLeft = ThrottleRight = 0f;
        GearLeft = GearRight = 0;
        Tilt = YokeTurn = YokePull = 0f;
        Rudder = Elevator = RudderRate = ElevatorRate = 0f;
        RpmLeft = RpmRight = RpmRateLeft = RpmRateRight = 0f;
        ShaftBrakeLeft = ShaftBrakeRight = 0f;
        ForwardSpeed = SideSpeed = VerticalSpeed = 0f;
        TurnRate = TurnAcceleration = Pitch = PitchRate = 0f;
        BallonetMode = 0;
        AutoBalance = true;
        GasCharge = NeutralGasCharge;
    }

    internal void SettleForAirwayArrival()
    {
        SideSpeed = 0f;
        TurnRate = TurnAcceleration = 0f;
        YokeTurn = Rudder = RudderRate = 0f;
        YokePull = Elevator = ElevatorRate = 0f;
        Pitch = PitchRate = 0f;
        if (ForwardSpeed < 0f) ForwardSpeed = 0f;
        if (GearLeft < 0) { GearLeft = 0; ThrottleLeft = Math.Max(0f, ThrottleLeft); RpmLeft = RpmRateLeft = ShaftBrakeLeft = 0f; }
        if (GearRight < 0) { GearRight = 0; ThrottleRight = Math.Max(0f, ThrottleRight); RpmRight = RpmRateRight = ShaftBrakeRight = 0f; }
        if (RpmLeft < 0f) RpmLeft = RpmRateLeft = 0f;
        if (RpmRight < 0f) RpmRight = RpmRateRight = 0f;
    }

    // The closed firebox banks the fire through 10% draft. As the damper
    // opens, the fuel cost joins the ordinary fire at the 25% setting.
    [JsonIgnore] public float FuelDurationScale { get; set; } = 1f;
    [JsonIgnore] public float HeatRetentionScale { get; set; } = 1f;
    [JsonIgnore] public float DoorOpenFraction { get; set; }
    [JsonIgnore] public bool FireDamped => Air == 0f && FireboxAngle == 0f;
    [JsonIgnore] public float DraftFuelMultiplier => FireDamped ? 0f : (Air < NormalDraft && FireboxAngle == 0f
        ? .5f + .5f * Math.Clamp((Air - .1f) / (NormalDraft - .1f), 0f, 1f)
        : 1f + Math.Max(0f, Air - NormalDraft) * (2f / 3f)) / Math.Clamp(FuelDurationScale, .1f, 3f);
    [JsonIgnore] public bool EngineRunning => EngineRpm > .1f;
    [JsonIgnore] public bool SupplyingSteam => MainSteamWheel > 0f && Pressure > 0f && Integrity >= MinimumOperatingIntegrity;
    internal float DriveEfficiency => Integrity < MinimumOperatingIntegrity ? 0f : Math.Min(1f, Integrity / FullPowerIntegrity);
    [JsonIgnore] public float EngineLoad => FullValvePower > 0f
        ? Math.Min(100f, 100f * RequestedPower / FullValvePower) * Admission : 0f;
    [JsonIgnore] public float Buoyancy => (GasCharge - NeutralGasCharge) * .2f;
    // The full two-shaft rating is reached just before the red band.
    private float FullValvePower => SupplyingSteam ? Pressure * (100f / RatedEnginePressure) : 0f;
    // The valve can only be commanded to its two stops. The port opens and
    // closes gradually during travel, even at high pressure or under no load.
    private float Admission => MainSteamWheel * MainSteamWheel * (3f - 2f * MainSteamWheel);
    private float RequestedPower => .5f * (EngagedThrottle(ThrottleLeft, GearLeft) + EngagedThrottle(ThrottleRight, GearRight));

    private static float EngagedThrottle(float throttle, int gear) => gear == 0 ? 0f : Math.Max(0f, throttle);
    private static float Towards(float from, float to, float amount) => from + Math.Clamp(to - from, -amount, amount);
    private static float Phase(float angle, float rpm, float dt) => ((angle + rpm * 6f * dt) % 360f + 360f) % 360f;

    public float AddTankWater(float litres)
    {
        if (!float.IsFinite(litres) || litres <= 0f) return 0f;
        float added = Math.Min(litres, TankCapacity - TankLitres);
        TankLitres += added;
        return added;
    }

    public bool Repair()
    {
        if (Integrity >= 100f) return false;
        Integrity = Math.Min(100f, Integrity + RepairPerMetal);
        return true;
    }

    public bool RepairBrakes()
    {
        if (BrakeIntegrity >= 100f) return false;
        BrakeIntegrity = Math.Min(100f, BrakeIntegrity + RepairPerMetal);
        return true;
    }

    // Only the part spent burning fuel receives the draft multiplier. If one
    // long step crosses burnout, its remaining seconds advance ordinary embers.
    internal static double FireClockSeconds(double fuelSeconds, double gameSeconds, float rate)
    {
        if (rate == 0f) return 0d;
        double burning = Math.Min(gameSeconds, Math.Max(0d, fuelSeconds) / rate);
        return gameSeconds + burning * (rate - 1d);
    }

    public void NormalizeAfterLoad()
    {
        // Missing fields acquire the class defaults when reading an older save.
        static float Bound(float value, float min, float max, float fallback = 0f) =>
            float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
        static float Angle(float value) => float.IsFinite(value) ? (value % 360f + 360f) % 360f : 0f;
        TankLitres = Bound(TankLitres, 0f, TankCapacity);
        BoilerLitres = Bound(BoilerLitres, 0f, BoilerCapacity);
        Temperature = Bound(Temperature, 0f, 800f);
        Pressure = Bound(Pressure, 0f, 110f);
        Integrity = Bound(Integrity, 0f, 100f, 100f);
        BrakeIntegrity = Bound(BrakeIntegrity, 0f, 100f, 100f);
        if (CabinTemperature.HasValue && !float.IsFinite(CabinTemperature.Value)) CabinTemperature = null;
        if (!float.IsFinite(CabinOutsideTemperature)) CabinOutsideTemperature = 0f;
        Air = Bound(Air, 0f, 1f, .25f);
        Feed = Bound(Feed, 0f, 1f);
        Relief = Bound(Relief, 0f, 1f);
        MainSteamWheel = Bound(MainSteamWheel, 0f, 1f);
        FireboxAngle = Bound(FireboxAngle, 0f, 10f);
        FillLid = Bound(FillLid, 0f, 100f);
        RemainingGameMinutes = double.IsFinite(RemainingGameMinutes) && RemainingGameMinutes >= 0 ?
            RemainingGameMinutes % BoilerStepMinutes : 0;
        ThrottleLeft = Bound(ThrottleLeft, -10f, 100f);
        ThrottleRight = Bound(ThrottleRight, -10f, 100f);
        GearLeft = Math.Clamp(GearLeft, -1, 1);
        GearRight = Math.Clamp(GearRight, -1, 1);
        Tilt = Bound(Tilt, 0f, 90f);
        BallonetMode = Math.Clamp(BallonetMode, -1, 1);
        if (BallonetMode != 0) AutoBalance = false;
        GasCharge = Bound(GasCharge, 0f, 100f, NeutralGasCharge);
        SeatOffset = Bound(SeatOffset, 0f, .8f);
        SeatHeight = Bound(SeatHeight, -.15f, MaximumSeatHeight);
        YokeTurn = Bound(YokeTurn, -1f, 1f);
        YokePull = Bound(YokePull, -1f, 1f);
        Rudder = Bound(rudder ?? YokeTurn, -1f, 1f);
        Elevator = Bound(elevator ?? YokePull, -1f, 1f);
        RudderRate = Bound(RudderRate, -8f, 8f);
        ElevatorRate = Bound(ElevatorRate, -8f, 8f);
        RpmLeft = Bound(RpmLeft, -MaximumRpm, MaximumRpm);
        RpmRight = Bound(RpmRight, -MaximumRpm, MaximumRpm);
        RpmRateLeft = Bound(RpmRateLeft, -10000f, 10000f);
        RpmRateRight = Bound(RpmRateRight, -10000f, 10000f);
        ShaftBrakeLeft = Bound(ShaftBrakeLeft, 0f, 1f);
        ShaftBrakeRight = Bound(ShaftBrakeRight, 0f, 1f);
        EngineRpm = Bound(EngineRpm, 0f, 265f);
        EngineRpmRate = Bound(EngineRpmRate, -1000f, 1000f);
        PhaseLeft = Angle(PhaseLeft);
        PhaseRight = Angle(PhaseRight);
        EnginePhase = Angle(EnginePhase);
        ForwardSpeed = Bound(ForwardSpeed, -MaximumForwardSpeed, MaximumForwardSpeed);
        SideSpeed = Bound(SideSpeed, -MaximumForwardSpeed, MaximumForwardSpeed);
        VerticalSpeed = Bound(VerticalSpeed, -MaximumVerticalSpeed, MaximumVerticalSpeed);
        TurnRate = Bound(TurnRate, -MaximumTurnRate, MaximumTurnRate);
        TurnAcceleration = Bound(TurnAcceleration, -40f, 40f);
        Pitch = Bound(Pitch, -MaximumPitch, MaximumPitch);
        PitchRate = Bound(PitchRate, -MaximumPitchRate, MaximumPitchRate);
        FuelDurationScale = Math.Clamp(float.IsFinite(FuelDurationScale) && FuelDurationScale > 0f ? FuelDurationScale : 1f, .1f, 3f);
        HeatRetentionScale = Math.Clamp(float.IsFinite(HeatRetentionScale) && HeatRetentionScale > 0f ? HeatRetentionScale : 1f, .1f, 3f);
        DoorOpenFraction = Bound(DoorOpenFraction, 0f, 1f);
    }

    public bool SetControl(string id, float value)
    {
        if (!float.IsFinite(value)) return false;
        float before = Read(id);
        switch (id)
        {
            case "controls.link": LinkedControls = value >= .5f; break;
            case "throttle.l": case "throttle.r":
                float throttle = Math.Clamp(value, -10f, 100f);
                if (LinkedControls)
                {
                    bool changed = ThrottleLeft != throttle || ThrottleRight != throttle;
                    ThrottleLeft = ThrottleRight = throttle;
                    return changed;
                }
                if (id == "throttle.l") ThrottleLeft = throttle;
                else ThrottleRight = throttle;
                break;
            case "gear.l": case "gear.r":
                int gear = Detent(value);
                bool shiftLeft = (LinkedControls || id == "gear.l") && GearLeft != gear;
                bool shiftRight = (LinkedControls || id == "gear.r") && GearRight != gear;
                if (gear != 0 && ((shiftLeft && RpmLeft != 0f) || (shiftRight && RpmRight != 0f))) return false;
                if (shiftLeft) GearLeft = gear;
                if (shiftRight) GearRight = gear;
                return shiftLeft || shiftRight;
            case "yoke.turn": YokeTurn = Math.Clamp(value, -1f, 1f); break;
            case "yoke.push_pull": YokePull = Math.Clamp(value, -1f, 1f); break;
            case "thrust.tilt": Tilt = Math.Clamp(value, 0f, 90f); break;
            case "ballonet.mode":
                int mode = Detent(value);
                bool balance = mode == 0;
                if (mode == BallonetMode && balance == AutoBalance) return false;
                BallonetMode = mode;
                AutoBalance = balance;
                return true;
            case "boiler.air": Air = Math.Clamp(value, 0f, 1f); break;
            case "boiler.feed": Feed = Math.Clamp(value, 0f, 1f); break;
            case "boiler.relief": Relief = Math.Clamp(value, 0f, 1f); break;
            case "boiler.supply":
                bool open = value >= .5f;
                if (open == MainSteamOpen) return false;
                MainSteamOpen = open;
                return true;
            case "boiler.firebox": FireboxAngle = Math.Clamp(value, 0f, 10f); break;
            case "boiler.fill_lid": FillLid = Math.Clamp(value, 0f, 100f); break;
            case "seat.offset": SeatOffset = Math.Clamp(value, 0f, .8f); break;
            default: return false;
        }
        return Read(id) != before;
    }

    private static int Detent(float value) => value <= -.5f ? -1 : value >= .5f ? 1 : 0;

    // Independent state for each side. Stopped means exactly zero so the dial
    // and the gear interlock agree, including when a brake is pulled partway.
    public float Read(string id) => id switch
    {
        "throttle.l" => ThrottleLeft, "throttle.r" => ThrottleRight,
        "controls.link" => LinkedControls ? 1f : 0f,
        "gear.l" => GearLeft, "gear.r" => GearRight,
        "yoke.turn" => YokeTurn, "yoke.push_pull" => YokePull,
        "tail.rudder" => Rudder, "tail.elevator" => Elevator,
        "thrust.tilt" => Tilt, "ballonet.mode" => BallonetMode,
        "rpm.l" => RpmLeft, "rpm.r" => RpmRight,
        "prop.phase.l" => PhaseLeft, "prop.phase.r" => PhaseRight,
        "engine.crank" => EnginePhase,
        "boiler.air" => Air, "boiler.feed" => Feed, "boiler.relief" => Relief,
        "boiler.supply" => MainSteamWheel, "boiler.firebox" => FireboxAngle, "boiler.fill_lid" => FillLid,
        "steam_pressure" => Pressure, "fire_temperature" => Temperature,
        "water_level" => TankLitres * 100f / TankCapacity, // R4's former boiler-water tube now reads the tank.
        "fuel_level" => BoilerLitres * 100f / BoilerCapacity,
        "engine_load" => EngineLoad, "boiler_integrity" => Integrity,
        "buoyancy" => Buoyancy, "gas_charge" => GasCharge,
        "pitch" => Pitch, "turn_rate" => TurnRate, "vertical_speed" => VerticalSpeed,
        "airspeed" => 3.6f * MathF.Sqrt(ForwardSpeed * ForwardSpeed + SideSpeed * SideSpeed + VerticalSpeed * VerticalSpeed),
        "warning.pressure" => Pressure > 100f ? 3f : Pressure >= 90f ? 2f : Pressure >= 70f ? 1f : 0f,
        "warning.boiler" => BoilerLitres <= 0f ? 2f : BoilerLitres < .2f * BoilerCapacity || BoilerLitres > .8f * BoilerCapacity ? 1f : 0f,
        "warning.mechanical" => Integrity < MinimumOperatingIntegrity ? 2f : Integrity < FullPowerIntegrity ? 1f : 0f,
        "warning.power" => MainSteamOpen && RequestedPower > FullValvePower * Admission + .001f ? 1f : 0f,
        "seat.offset" => SeatOffset,
        _ => 0f
    };

    // The caller splits a long passing-time interval at the native fire's
    // burnout time, using the corresponding fire input on either side.
    public void Advance(double gameMinutes, float realSeconds, bool fireBurning, float nativeHeat, bool yokeHeld)
    {
        if (double.IsFinite(gameMinutes) && gameMinutes > 0)
        {
            double total = RemainingGameMinutes + gameMinutes;
            double steps = Math.Floor(total / BoilerStepMinutes + 1e-9);
            RemainingGameMinutes = Math.Max(0, total - steps * BoilerStepMinutes);
            float target = fireBurning ? FireTemperatureTarget(nativeHeat) : 0f;
            while (steps-- > 0)
            {
                if (!BoilerStep(target, (float)BoilerStepMinutes)) break;
            }
        }
        AdvanceMachinery(realSeconds, yokeHeld, false);
    }

    private void AdvanceMachinery(float realSeconds, bool yokeHeld, bool parked)
    {
        if (!float.IsFinite(realSeconds) || realSeconds <= 0f) return;
        while (realSeconds > 0f)
        {
            float step = Math.Min(.05f, realSeconds);
            FlightStep(step, yokeHeld, parked);
            realSeconds -= step;
        }
    }

    public static float WaterEfficiency(float boilerLitres)
    {
        float level = Math.Clamp(boilerLitres / BoilerCapacity, 0f, 1f);
        if (level < .2f) return level / .2f;
        if (level > .8f) return 1f - .65f * ((level - .8f) / .2f);
        return 1f;
    }

    private float FireTemperatureTarget(float nativeHeat)
    {
        float heat = Math.Clamp(nativeHeat, 0f, 80f);
        float smoulder = 104f + heat / 80f;
        float fullFire = Math.Min(800f, (140f + 4.4f * heat) * 1.625f);
        float combustion = Air * (.8f + .2f * Air);
        return smoulder + (fullFire - smoulder) * combustion;
    }

    // The region has no collision world while unloaded. Age its boiler and
    // settle the machinery without extrapolating the ship's position or pose.
    public void AdvanceParked(double gameMinutes, double burnMinutes, float savedHeat, float realSeconds)
    {
        if (gameMinutes <= 0) return;
        SideSpeed = Glide(SideSpeed, 0f, SideDragSeconds, Math.Max(0f, realSeconds));
        PitchRate = 0f;
        double hot = Math.Clamp(burnMinutes, 0, gameMinutes);
        double secondsPerMinute = Math.Max(0, realSeconds) / gameMinutes;
        SettlePeriod(hot, true);
        SettlePeriod(gameMinutes - hot, false);

        void SettlePeriod(double minutes, bool fire)
        {
            if (minutes <= 0) return;
            double seconds = minutes * secondsPerMinute;
            double wheelTravel = Math.Min(seconds, MainValveTravelSeconds * Math.Abs((MainSteamOpen ? 1f : 0f) - MainSteamWheel));
            double transition = seconds > 0 ? minutes * wheelTravel / seconds : 0;
            int steps = (int)Math.Ceiling(wheelTravel / .05);
            for (int i = 0; i < steps; i++)
                ParkedStep(transition / steps, (float)(wheelTravel / steps));
            // Once the final pressure and controls are known, this covers even
            // a full-speed hull coasting to rest without integrating days of motion.
            ParkedStep(minutes - transition, (float)Math.Min(seconds - wheelTravel, 120));

            void ParkedStep(double elapsedMinutes, float elapsedSeconds)
            {
                Advance(elapsedMinutes, 0f, fire, savedHeat, false);
                AdvanceMachinery(elapsedSeconds, false, true);
            }
        }
    }

    private bool BoilerStep(float targetTemperature, float dt)
    {
        float oldTemperature = Temperature, oldPressure = Pressure, oldWater = BoilerLitres;
        float oldIntegrity = Integrity, oldGas = GasCharge;
        float? oldCabinTemperature = CabinTemperature;
        R4CabinHeat.Advance(this, dt);
        if (BallonetMode != 0 || AutoBalance)
        {
            float target = BallonetMode > 0 ? 100f : BallonetMode < 0 ? 0f : NeutralGasCharge;
            GasCharge = Towards(GasCharge, target, GasPointsPerGameMinute * dt);
        }
        float temperatureRate = 64f;
        if (Temperature > targetTemperature)
        {
            // Restricting a hot fire cuts its output quickly at first. The
            // remaining heat and the stored steam still take time to settle.
            float restriction = targetTemperature > 0f ? Math.Max(0f, 1f - Air / NormalDraft) : 0f;
            temperatureRate = 32f + .12f * restriction * (Temperature - targetTemperature);
        }
        Temperature = Towards(Temperature, targetTemperature, temperatureRate * dt);
        float feed = Math.Min(3f * Feed * dt, Math.Min(TankLitres, BoilerCapacity - BoilerLitres));
        TankLitres -= feed;
        BoilerLitres += feed;

        // Keep pressure as a steam reserve. Only generated steam consumes water.
        // The capacity limit backs off boiling rather than boiling water away
        // into an already full, isolated reserve without a steam outlet.
        // These temperatures belong to the firebox. A smouldering fire can
        // maintain a small reserve; progressively hotter firing is needed to
        // keep transferring heat to a working boiler at higher pressure.
        float workingPressure = Math.Max(0f, Pressure - 30f);
        float requiredFireboxTemperature = 100f + Pressure * .125f + workingPressure * 8.3f;
        float heatMargin = Temperature - requiredFireboxTemperature;
        float excess = Math.Max(0f, heatMargin);
        // A hot fire transfers more of its surplus heat to the boiler. At
        // 799.5 degrees and pressure 88 the healthy boiler makes 8.925 steam
        // units/min, balancing both full shafts (8.18) and ordinary loss (.744).
        float hotFire = Math.Clamp((Temperature - 320f) / (799.5f - 320f), 0f, 1f);
        float boilingRate = (.021f + .0163f * hotFire) * excess + .2f * Math.Min(excess, 6f);
        float potential = Integrity >= MinimumOperatingIntegrity ? boilingRate * WaterEfficiency(BoilerLitres) * dt : 0f;
        float consumption = SupplyingSteam ? Admission * (.18f + .080f * Math.Min(RequestedPower, FullValvePower)) : 0f;
        float heatLoss = (Pressure > 0f ? .04f : 0f) + .008f * Pressure + .85f * Math.Clamp(-heatMargin, 0f, 8f);
        float outflow = (consumption + heatLoss + Relief * (20f + Pressure * .12f)) * dt;
        float produced = Math.Min(potential, Math.Min(BoilerLitres * SteamPerLitre, 110f - Pressure + outflow));
        BoilerLitres = Math.Max(0f, BoilerLitres - produced / SteamPerLitre);
        // The final film cannot supply steam indefinitely as the low-water
        // efficiency approaches zero. Mark a boiling residue below 1 mL dry.
        if (produced > 0f && BoilerLitres < .001f) BoilerLitres = 0f;
        Pressure = Math.Clamp(Pressure + produced - outflow, 0f, 110f);
        float damagePerHour = Pressure > 100f ? 12f : Pressure >= 90f ? 3f : Pressure >= 70f ? .3f : 0f;
        Integrity = Math.Max(0f, Integrity - damagePerHour * dt / 60f);
        // A cold, stationary empty boiler (or an exhausted one at steady fire)
        // has nothing left to integrate even if a save advanced by many days.
        return oldPressure != Pressure || oldTemperature != Temperature || oldIntegrity != Integrity ||
               oldWater != BoilerLitres || feed > 0f || oldGas != GasCharge || oldCabinTemperature != CabinTemperature;
    }

    // Exact critically damped response for a constant target during this step.
    // Carrying the actual RPM slope through a lever reversal or brake release
    // keeps changes continuous even when the new time constant is different.
    private static (float Value, float Rate) Damped(float current, float rate, float target, float seconds,
        float minimum, float maximum, float tolerance, float dt)
    {
        if (current == target && rate == 0f) return (target, 0f);
        double omega = 1d / seconds;
        double error = current - (double)target;
        double travel = (rate + omega * error) * dt;
        double decay = Math.Exp(-omega * dt);
        float next = (float)(target + (error + travel) * decay);
        float nextRate = (float)((rate - omega * travel) * decay);
        if (next <= minimum) return (minimum, 0f);
        if (next >= maximum) return (maximum, 0f);
        if (Math.Abs(next - target) <= tolerance && Math.Abs(nextRate) * seconds <= tolerance)
            return (target, 0f);
        return (next, nextRate);
    }

    private static (float Rpm, float Rate, float Brake) PropellerStep(float rpm, float rate, float lastBrake,
        float throttle, int gear, float share, float condition, float dt)
    {
        // Disengaging removes drive torque immediately; the shaft keeps its speed.
        if (gear == 0 && rpm * rate >= 0f) rate = 0f;
        float target = EngagedThrottle(throttle, gear) * gear * share * (MaximumRpm / 100f);
        float brake = Math.Max(0f, -throttle * .1f);
        // The shoes take up and release in a small fraction of a second. Vary
        // the response clock continuously with actual brake force. Releasing
        // a short brake must never stop the shaft sooner than holding it.
        const float brakeSeconds = .14f;
        float shaftSeconds = target == 0f ? 6f : 5.65f;
        float brakeGain = 6.3f * condition;
        float brakeTravel = (brake - lastBrake) * (1f - MathF.Exp(-dt / brakeSeconds));
        float nextBrake = lastBrake + brakeTravel;
        float responseTime = (dt + brakeGain * (brake * dt - brakeTravel * brakeSeconds)) / shaftSeconds;
        float oldFrequency = (1f + brakeGain * lastBrake) / shaftSeconds;
        float newFrequency = (1f + brakeGain * nextBrake) / shaftSeconds;
        // A shaft can coast in neutral. It can never cross zero into an
        // unselected gear as residual deceleration unwinds after a short brake.
        int direction = rpm != 0f ? Math.Sign(rpm) : gear;
        // Bearing friction gives an unpowered shaft a finite run-down. Its
        // physical stop at zero absorbs the remaining torque in either gear.
        if (target == 0f && rpm != 0f) target = -8f * direction;
        float tolerance = Math.Min(.12f, .0001f * Math.Abs(target));
        var shaft = Damped(rpm, rate / oldFrequency, target, 1f, direction < 0 ? -MaximumRpm : 0f,
            direction > 0 ? MaximumRpm : 0f, tolerance, responseTime);
        return (shaft.Value, shaft.Rate * newFrequency, nextBrake);
    }

    private static float Glide(float speed, float target, float seconds, float dt)
    {
        float next = (float)(target + (speed - (double)target) * Math.Exp(-dt / seconds));
        float tolerance = target == 0f ? .001f : Math.Min(.001f, .0001f * Math.Abs(target));
        return Math.Abs(next - target) <= tolerance ? target : next;
    }

    private void FlightStep(float dt, bool yokeHeld, bool parked)
    {
        MainSteamWheel = Towards(MainSteamWheel, MainSteamOpen ? 1f : 0f, dt / MainValveTravelSeconds);
        if (!yokeHeld)
        {
            YokeTurn = Towards(YokeTurn, 0f, 1.2f * dt);
            YokePull = Towards(YokePull, 0f, 1.2f * dt);
        }
        // Linkages move the surfaces while the helm and its feedback dot track the hand.
        // Reversing mid-travel carries the current deflection and velocity through the turn.
        (Rudder, RudderRate) = Damped(Rudder, RudderRate, YokeTurn, .30f, -1f, 1f, .0001f, dt);
        (Elevator, ElevatorRate) = Damped(Elevator, ElevatorRate, YokePull, .30f, -1f, 1f, .0001f, dt);
        float demand = RequestedPower;
        float available = FullValvePower;
        // Mechanical wear reduces the work delivered by admitted steam at every lever setting.
        float efficiency = DriveEfficiency;
        float share = demand > 0f ? Admission * Math.Min(1f, available / demand) * efficiency : 0f;
        float oldLeft = RpmLeft, oldRight = RpmRight, oldEngine = EngineRpm;
        float condition = BrakeIntegrity * .01f;
        (RpmLeft, RpmRateLeft, ShaftBrakeLeft) = PropellerStep(RpmLeft, RpmRateLeft, ShaftBrakeLeft, ThrottleLeft, GearLeft, share, condition, dt);
        (RpmRight, RpmRateRight, ShaftBrakeRight) = PropellerStep(RpmRight, RpmRateRight, ShaftBrakeRight, ThrottleRight, GearRight, share, condition, dt);
        // Wear counts kinetic energy taken from a rotating shaft while its shoes
        // are engaged. Two full-speed stops (one per shaft) cost about one point.
        float leftWork = ShaftBrakeLeft * Math.Max(0f, oldLeft * oldLeft - RpmLeft * RpmLeft);
        float rightWork = ShaftBrakeRight * Math.Max(0f, oldRight * oldRight - RpmRight * RpmRight);
        BrakeIntegrity = Math.Max(0f, BrakeIntegrity - (leftWork + rightWork) / (2f * MaximumRpm * MaximumRpm));
        float targetEngineRpm = Admission * (Math.Min(1f, available / 10f) * 45f + 2.2f * Math.Min(demand, available) * efficiency);
        // At cut-off the bearings also bring the unloaded crank to a full stop.
        if (targetEngineRpm == 0f && EngineRpm > 0f) targetEngineRpm = -2f;
        (EngineRpm, EngineRpmRate) = Damped(EngineRpm, EngineRpmRate, targetEngineRpm, 2.35f, 0f, 265f,
            Math.Min(.04f, .0001f * Math.Abs(targetEngineRpm)), dt);
        PhaseLeft = Phase(PhaseLeft, (oldLeft + RpmLeft) * .5f, dt);
        PhaseRight = Phase(PhaseRight, (oldRight + RpmRight) * .5f, dt);
        EnginePhase = Phase(EnginePhase, (oldEngine + EngineRpm) * .5f, dt);

        const float Rad = MathF.PI / 180f;
        float netThrust = (RpmLeft + RpmRight) / (2f * MaximumRpm);
        float differential = (RpmLeft - RpmRight) / (2f * MaximumRpm);
        float horizontalFraction = Math.Max(0f, MathF.Cos(Tilt * Rad));
        // The rudder and elevator need longitudinal airflow or axial prop wash.
        // Vertical lift and opposing propellers can still act without this flow.
        float rudderAuthority = Math.Clamp(Math.Max(Math.Abs(ForwardSpeed) / MaximumForwardSpeed,
            Math.Abs(netThrust) * horizontalFraction), 0f, 1f);
        float targetTurn = MaximumTurnRate * (differential * horizontalFraction - Rudder * rudderAuthority);
        targetTurn = Math.Clamp(targetTurn, -MaximumTurnRate, MaximumTurnRate);
        // The rudder linkage and propeller shafts already take time to transmit
        // the command. Their actual torque accelerates the hull against angular
        // drag; a second slow actuator here would hide brief helm corrections.
        const float yawDragSeconds = 1.8f;
        TurnRate = Glide(TurnRate, targetTurn, yawDragSeconds, dt);
        TurnAcceleration = (targetTurn - TurnRate) / yawDragSeconds;
        if (!parked)
        {
            float pitchTarget = Elevator * MaximumPitch * rudderAuthority;
            float pitchError = pitchTarget - Pitch;
            float desiredPitchRate = MaximumPitchRate * MathF.Tanh(pitchError / 12f);
            PitchRate = Towards(PitchRate, desiredPitchRate, 18f * dt);
            Pitch = Math.Clamp(Pitch + PitchRate * dt, -MaximumPitch, MaximumPitch);
            if (Math.Abs(pitchTarget - Pitch) < .012f && Math.Abs(PitchRate) < .015f)
            {
                Pitch = pitchTarget;
                PitchRate = 0f;
            }
        }

        float pitchRadians = Pitch * Rad;
        float pitchCos = MathF.Cos(pitchRadians);
        float axialDrive = MaximumForwardSpeed * netThrust * horizontalFraction;
        float liftDrive = 2f * netThrust * MathF.Sin(Tilt * Rad);
        float forwardTarget = axialDrive * pitchCos - liftDrive * MathF.Sin(pitchRadians);
        ForwardSpeed = Glide(ForwardSpeed, forwardTarget, 8.85f, dt);

        // Elevator climb uses the actual horizontal speed, so it also works
        // while coasting and cannot lift a motionless hull on its own.
        // The tilted prop's lift is perpendicular to the pitched deck.
        float verticalTarget = ForwardSpeed * MathF.Tan(pitchRadians) + liftDrive / pitchCos + Buoyancy * .2f;
        verticalTarget = Math.Clamp(verticalTarget, -MaximumVerticalSpeed, MaximumVerticalSpeed);
        // Lift changes have limited authority over the entire hull. Preserve
        // that limit even on a full up/down reversal and ease out near trim.
        float verticalError = verticalTarget - VerticalSpeed;
        VerticalSpeed += .9f * MathF.Tanh(verticalError / 1.8f) * dt;
        float verticalTolerance = verticalTarget == 0f ? .001f : Math.Min(.001f, Math.Abs(verticalTarget) * .0001f);
        if (Math.Abs(verticalTarget - VerticalSpeed) <= verticalTolerance) VerticalSpeed = verticalTarget;
    }
}

// The native fire can be awaiting its prefab while the player changes draft,
// saves again, or leaves a second region. Keep its original native timestamp.
// Only the signed fuel-clock correction is folded into a pending snapshot.
internal sealed class R4PendingFuel
{
    internal double RawMinutes { get; private set; }
    internal double AdjustmentSeconds { get; private set; }
    internal double InitialMinutes { get; }
    double lastMinute;
    float rate;

    internal R4PendingFuel(double? savedRaw, double? nativeRaw, double legacyEta, float air,
        double nativeMinute, double savedMinute, float currentRate)
    {
        float oldRate = 1f + Math.Max(0f, air - .25f) * (2f / 3f);
        if (savedRaw.HasValue)
            RawMinutes = Math.Max(0, savedRaw.Value);
        else if (nativeRaw.HasValue)
        {
            RawMinutes = Math.Max(0, nativeRaw.Value);
            // Legacy saves made while the donor was pending kept its older
            // JSON untouched. Bring it forward to that save at the old rate.
            lastMinute = nativeMinute;
            rate = oldRate;
            Advance(savedMinute, currentRate);
        }
        else RawMinutes = Math.Max(0, legacyEta) * oldRate;
        InitialMinutes = RawMinutes;
        lastMinute = savedMinute;
        rate = currentRate;
    }

    internal void Advance(double nowMinute, float nextRate)
    {
        double elapsed = Math.Max(0, nowMinute - lastMinute);
        double hot = rate == 0f ? elapsed : Math.Min(elapsed, RawMinutes / rate);
        AdjustmentSeconds += hot * (rate - 1d) * 60d;
        RawMinutes = Math.Max(0, RawMinutes - hot * rate);
        lastMinute += elapsed;
        rate = nextRate;
    }
}

internal static class R4CabinHeat
{
    internal const float PassiveGain = 10f;
    internal const float HeatedRoom = 18f;

    // A radiator on the running engine's steam circuit. The pressure reserve
    // can heat the room after the fire goes out; rotation from coasting alone can't.
    internal static void Advance(SteamPlant plant, double gameMinutes)
    {
        float door = float.IsFinite(plant.DoorOpenFraction) ? Math.Clamp(plant.DoorOpenFraction, 0f, 1f) : 0f;
        float retention = float.IsFinite(plant.HeatRetentionScale) && plant.HeatRetentionScale > 0f
            ? Math.Clamp(plant.HeatRetentionScale, .1f, 3f) : 1f;
        float effectivePassive = PassiveGain * (1f - .8f * door);
        float passive = plant.CabinOutsideTemperature + effectivePassive;
        float current = plant.CabinTemperature is float saved && float.IsFinite(saved)
            ? saved : plant.CabinOutsideTemperature + PassiveGain;
        float admission = plant.SupplyingSteam ? Math.Clamp(plant.MainSteamWheel, 0f, 1f) : 0f;
        float steam = admission * Math.Clamp(plant.Pressure / 25f, 0f, 1f);
        float heatedCeiling = HeatedRoom - door * Math.Clamp((HeatedRoom - plant.CabinOutsideTemperature) * .45f, 4f, 22f);
        float target = passive + steam * Math.Max(0f, heatedCeiling - passive);
        // 90% of warm-up in 15 game minutes. An unheated room takes two
        // game hours to lose half its excess temperature; open door vents gradually (~45m half-time).
        double coolingConstant = (173.1d + (65.0d - 173.1d) * door) * retention;
        double timeConstant = target > current && steam > 0f ? 6.5d : coolingConstant;
        if (gameMinutes > 0)
            current = (float)(target + (current - target) * Math.Exp(-gameMinutes / timeConstant));
        plant.CabinTemperature = Math.Abs(current - target) < .002f ? target : current;
    }
}
