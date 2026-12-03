namespace TrainControl.Contracts.Enums;

/// <summary>Operation requested of the shared simulation clock (see SimulationTimeControlMessage).</summary>
public enum SimulationClockCommand
{
    /// <summary>Run, or resume after a pause.</summary>
    Run,

    Pause,

    /// <summary>Change the playback rate (1..10).</summary>
    SetSpeed,

    /// <summary>
    /// Jump the CURRENT time to a time of day. The configured start time is unchanged, so a reset
    /// still returns to it. (The dispatcher's Set Time button uses <see cref="ConfigureStartTime"/>.)
    /// </summary>
    SetTime,

    /// <summary>Return to the startup state: the configured start time, paused, 1x.</summary>
    Reset,
    /// <summary>
    /// Whole-system reset: the clock pauses, every module receives a ResetMessage and returns to its
    /// startup state (no trains, no requests, no failures) and confirms it with a ResetDoneMessage;
    /// only then does the clock return to its start time (paused, 1x).
    /// </summary>
    ResetSystem,

    /// <summary>
    /// The operator's Set Time: makes the given time the configured simulation start time (what
    /// Reset and Reset System return to for the rest of this session) AND moves the current time to
    /// it. Speed and paused/running state are kept.
    /// </summary>
    ConfigureStartTime,
}
