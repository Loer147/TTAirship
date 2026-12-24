namespace TTAirship;

internal readonly record struct R4SimulationInput(
    bool SignalDescentActive,
    bool AwaitingLatePlacement,
    bool PlayerDead,
    bool HardPaused,
    bool SystemMenuOpen,
    bool PilotMapOpen,
    bool OverlayActive,
    bool BoilerBusy,
    bool BoilerCollectingSnow,
    bool FireStartingInProgress,
    bool TimeLapseActive,
    bool Sleeping,
    bool PassingTime,
    bool AcceleratedProgressBarActive,
    bool AccelTimePopupActive,
    bool HoldingAtAirwayForOverlay);

internal enum AirwayOverlayDecision
{
    Proceed,
    WaitSilently,
    DeferForOpenMenu
}

internal static class R4WorldSimulation
{
    internal static bool IsSystemPaused(in R4SimulationInput s)
        => s.HardPaused || s.SystemMenuOpen || s.PilotMapOpen;

    internal static bool IsTimeActionInProgress(in R4SimulationInput s)
        => s.FireStartingInProgress
           || s.BoilerCollectingSnow
           || s.TimeLapseActive
           || s.Sleeping
           || s.PassingTime
           || s.AcceleratedProgressBarActive
           || s.AccelTimePopupActive;

    internal static bool ShouldRunFlight(in R4SimulationInput s)
        => !s.SignalDescentActive
           && !s.AwaitingLatePlacement
           && !s.PlayerDead
           && !IsSystemPaused(in s)
           && !IsTimeActionInProgress(in s)
           && !s.HoldingAtAirwayForOverlay;

    internal static bool ShouldSuspendAirshipAudio(in R4SimulationInput s)
    {
        bool exclusiveSnowPour = s.BoilerCollectingSnow
                                 && !s.FireStartingInProgress
                                 && !s.Sleeping
                                 && !s.PassingTime;
        return s.PlayerDead
               || IsSystemPaused(in s)
               || (IsTimeActionInProgress(in s) && !exclusiveSnowPour);
    }

    internal static bool ShouldPauseSignalDescent(in R4SimulationInput s)
        => s.PlayerDead
           || IsSystemPaused(in s)
           || IsTimeActionInProgress(in s);

    internal static AirwayOverlayDecision EvaluateAirwayGate(in R4SimulationInput s)
    {
        if (IsSystemPaused(in s) || IsTimeActionInProgress(in s))
            return AirwayOverlayDecision.WaitSilently;
        if (s.OverlayActive)
            return AirwayOverlayDecision.DeferForOpenMenu;
        return AirwayOverlayDecision.Proceed;
    }
}
