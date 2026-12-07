namespace TrainControl.Contracts.Messages;

/// <summary>
/// Authoritative simulation-clock state, distributed system-wide.
/// Direction: shared simulation clock (hosted by the Launcher) -> every subscribed module
/// (currently CTC, Train Model and Track Model). During isolated testing a module's TestUI may send it
/// instead, standing in for the shared clock.
/// </summary>
/// <remarks>
/// <para>
/// This is a STATE notification only: receiving modules adopt it and never send it back or
/// change it. Requests to change the clock are a separate contract,
/// <see cref="SimulationTimeControlMessage"/>, which only CTC sends.
/// The defaults describe a clock running at real time, so a sender that sets only
/// <see cref="SystemTime"/> (e.g. an older TestUI) is still read sensibly.
/// </para>
/// <para>
/// Ordering: the shared clock stamps every message with its <see cref="ClockId"/> and an increasing
/// <see cref="Sequence"/>, so a receiver can drop a delayed (older) state instead of letting it
/// overwrite a newer one. A message without a <see cref="ClockId"/> comes from a TestUI.
/// </para>
/// </remarks>
public class SystemTimeMessage
{
    /// <summary>Current simulation time of day.</summary>
    public TimeSpan SystemTime { get; set; }

    /// <summary>Playback rate of the clock: 1 = real time, up to 10 = ten times faster.</summary>
    public double SpeedMultiplier { get; set; } = 1.0;

    /// <summary>True while the clock is paused, i.e. <see cref="SystemTime"/> is not advancing.</summary>
    public bool IsPaused { get; set; }

    /// <summary>
    /// Clock state version: increases whenever the clock's state changes (and is repeated, unchanged,
    /// while nothing changes). A receiver ignores a message with a lower sequence than one it already
    /// applied from the same <see cref="ClockId"/>. 0 when sent by a TestUI.
    /// </summary>
    public long Sequence { get; set; }

    /// <summary>
    /// Identifies the clock instance (one Launcher run) that produced this state; empty from a TestUI.
    /// <see cref="Sequence"/> is only comparable between messages of the same clock.
    /// </summary>
    public string ClockId { get; set; } = string.Empty;

    /// <summary>
    /// The configured simulation starting time: where the clock returns on a clock or system reset.
    /// Null when the sender does not report it (a TestUI).
    /// </summary>
    public TimeSpan? StartTime { get; set; }

    /// <summary>
    /// Increases on every DELIBERATE discontinuity of <see cref="SystemTime"/> (time set, start time
    /// configured, clock or system reset). A module that integrates elapsed time (the Train Model)
    /// re-baselines when it changes instead of simulating the jump. 0 from a TestUI.
    /// </summary>
    public long TimelineVersion { get; set; }

    /// <summary>
    /// The latest whole-system reset the clock host coordinated (in progress, completed or failed);
    /// null when none was requested since the clock started.
    /// </summary>
    public SystemResetStatus? SystemReset { get; set; }
}

/// <summary>Stage of a coordinated whole-system reset (see <see cref="SystemResetStatus"/>).</summary>
public enum SystemResetStage
{
    /// <summary>The reset was accepted; the clock is paused and operations are blocked.</summary>
    InProgress,

    /// <summary>Every required module confirmed its reset; the clock is back at its start time, paused, 1x.</summary>
    Completed,

    /// <summary>A module did not confirm its reset (unavailable, timed out or reported a failure). Operations stay blocked until a reset succeeds.</summary>
    Failed,
}

/// <summary>
/// Progress of the latest coordinated whole-system reset, carried on every <see cref="SystemTimeMessage"/>
/// so that CTC converges on it even if one clock update is lost.
/// </summary>
public class SystemResetStatus
{
    /// <summary>The reset's unique, increasing ID (the <see cref="ResetMessage.ResetId"/> sent to every module).</summary>
    public long ResetId { get; set; }

    public SystemResetStage Stage { get; set; }

    /// <summary>
    /// While <see cref="SystemResetStage.InProgress"/>: the module whose reset is being awaited.
    /// When <see cref="SystemResetStage.Failed"/>: the module that failed. Empty otherwise.
    /// </summary>
    public string Participant { get; set; } = string.Empty;

    /// <summary>Modules that confirmed this reset so far, in order.</summary>
    public List<string> CompletedParticipants { get; set; } = new List<string>();

    /// <summary>Dispatcher-readable detail (e.g. why a module failed).</summary>
    public string Detail { get; set; } = string.Empty;
}
