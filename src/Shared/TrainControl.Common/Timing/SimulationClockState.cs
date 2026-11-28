namespace TrainControl.Common.Timing;

/// <summary>
/// Immutable snapshot of the shared simulation clock. The clock host maps it onto the
/// shared <c>SystemTimeMessage</c> contract for distribution.
/// </summary>
/// <param name="SystemTime">Current simulation time of day.</param>
/// <param name="SpeedMultiplier">Playback rate (1 = real time).</param>
/// <param name="IsPaused">True while simulation time is not advancing.</param>
/// <param name="Sequence">Increases whenever the clock's state changes.</param>
/// <param name="StartTime">Configured start time (where a reset returns to).</param>
/// <param name="TimelineVersion">Increases on every deliberate time discontinuity (set, configure, reset).</param>
public readonly record struct SimulationClockState(
    TimeSpan SystemTime,
    double SpeedMultiplier,
    bool IsPaused,
    long Sequence,
    TimeSpan StartTime = default,
    long TimelineVersion = 0);
