namespace CTC.Core.Tracking;

/// <summary>
/// The shared simulation clock as train tracking needs it: an <see cref="Epoch"/> that changes whenever the
/// time jumps (a deliberate clock change, a backwards step, a reset), so elapsed simulation time is never
/// computed across a discontinuity, and an estimate of how fast simulation time runs against wall time
/// (1x, 2x, 5x, 10x), used only to widen the allowance for observation latency.
/// </summary>
/// <remarks>
/// Fed from <see cref="Services.CTCService.SetSystemTimeAsync"/>. It never advances time on its own and never
/// substitutes wall time for simulation time; wall time only paces the rate estimate.
/// </remarks>
public sealed class TrackingClock
{
    /// <summary>A forward step this much larger than the wall time since the previous update (at the fastest rate) is a jump.</summary>
    public static readonly TimeSpan JumpTolerance = TimeSpan.FromSeconds(30);

    /// <summary>The fastest simulation rate the system offers; the estimate never exceeds it.</summary>
    public const double MaximumRate = 10.0;

    private TimeSpan? _lastSimTime;
    private DateTimeOffset? _lastWallTime;

    /// <summary>Changes on every time discontinuity; elapsed time is meaningful only within one epoch.</summary>
    public long Epoch { get; private set; } = 1;

    /// <summary>Latest simulation time seen; zero before the first update.</summary>
    public TimeSpan Now => _lastSimTime ?? TimeSpan.Zero;

    /// <summary>
    /// Recent simulation seconds per wall second while the clock ran (paused updates are ignored, so a
    /// resumed clock keeps its rate); 1 until measured.
    /// </summary>
    public double EstimatedRate { get; private set; } = 1.0;

    /// <summary>
    /// Sequence number of the wayside report being applied (see <see cref="BeginReport"/>). Authorization decisions
    /// are stamped with it, so tracking can tell a decision made BEFORE an occupancy change (evidence about the move)
    /// from one evaluated together with it (a consequence of it, e.g. a grant withheld because the train's own front
    /// now occupies the block ahead).
    /// </summary>
    public long Report { get; private set; }

    /// <summary>Wall time the previous wayside report was applied; null before the second one.</summary>
    public DateTimeOffset? PreviousReportAtUtc { get; private set; }

    private DateTimeOffset? _reportAtUtc;

    /// <summary>Starts a new wayside report (a single status or a batch) received at <paramref name="nowUtc"/> and returns its sequence number.</summary>
    public long BeginReport(DateTimeOffset nowUtc)
    {
        PreviousReportAtUtc = _reportAtUtc;
        _reportAtUtc = nowUtc;
        return ++Report;
    }

    public void Observe(TimeSpan simTime, DateTimeOffset wallTime)
    {
        if (_lastSimTime is { } lastSim && _lastWallTime is { } lastWall)
        {
            TimeSpan simStep = simTime - lastSim;
            double wallSeconds = Math.Max(0, (wallTime - lastWall).TotalSeconds);
            if (simStep < TimeSpan.Zero || simStep.TotalSeconds > wallSeconds * MaximumRate + JumpTolerance.TotalSeconds)
            {
                Epoch++;
            }
            else if (simStep > TimeSpan.Zero && wallSeconds >= 0.05)
            {
                double sample = Math.Min(MaximumRate, simStep.TotalSeconds / wallSeconds);
                EstimatedRate = 0.7 * EstimatedRate + 0.3 * sample;
            }
        }

        _lastSimTime = simTime;
        _lastWallTime = wallTime;
    }

    /// <summary>A system reset: nothing measured before it applies afterwards.</summary>
    public void Reset()
    {
        Epoch++;
        _lastSimTime = null;
        _lastWallTime = null;
        _reportAtUtc = null;
        PreviousReportAtUtc = null;
        EstimatedRate = 1.0;
    }
}
