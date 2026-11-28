namespace CTC.Core.Models;

/// <summary>Where CTC is in a coordinated whole-system reset (see <see cref="CtcSystemResetState"/>).</summary>
public enum CtcSystemResetPhase
{
    /// <summary>Normal operation.</summary>
    None,

    /// <summary>
    /// The shared clock is resetting every module. Dispatches, schedule changes, movement and track
    /// requests are refused, and live wayside reports are not applied (they describe the old run).
    /// </summary>
    InProgress,

    /// <summary>
    /// The last reset did not complete (a module failed or was unavailable). Operations stay refused,
    /// because another module may still hold trains of the previous run, until a reset succeeds.
    /// Live wayside reports are applied again so the territory shows the real track.
    /// </summary>
    Failed,
}

/// <summary>
/// CTC's view of the coordinated whole-system reset, as reported by the shared clock (the Launcher),
/// plus whether CTC has fresh post-reset track feedback yet. Changed only by
/// <see cref="Services.CTCService"/>.
/// </summary>
public sealed class CtcSystemResetState
{
    public CtcSystemResetPhase Phase { get; internal set; } = CtcSystemResetPhase.None;

    /// <summary>The reset CTC last heard about; null before any.</summary>
    public long? ResetId { get; internal set; }

    /// <summary>Dispatcher-readable progress or failure (e.g. "Waiting for Track Controller to reset.").</summary>
    public string Detail { get; internal set; } = string.Empty;

    /// <summary>The module being waited for, or the one that failed; empty otherwise.</summary>
    public string Participant { get; internal set; } = string.Empty;

    /// <summary>
    /// After a reset, until the Track Controller reports the reset track: every block is Unknown (so
    /// none is safe for a dispatch) until fresh live feedback arrives.
    /// </summary>
    public bool IsAwaitingFreshTrackFeedback { get; internal set; }

    /// <summary>The last reset ID whose local CTC reset was applied (from its ResetMessage).</summary>
    public long? LocalResetId { get; internal set; }

    /// <summary>Operations that change the railway are refused while this is true.</summary>
    public bool BlocksOperations => Phase != CtcSystemResetPhase.None;

    /// <summary>Why an operation is refused right now; null when operations are allowed.</summary>
    public string? BlockingReason => Phase switch
    {
        CtcSystemResetPhase.InProgress => "A system reset is in progress; wait for it to complete.",
        CtcSystemResetPhase.Failed => $"The last system reset did not complete{(Detail.Length > 0 ? $" ({Detail.TrimEnd('.')})" : string.Empty)}. Press Reset System again once the problem is resolved.",
        _ => null,
    };
}
