using CTC.Core.Tracking;

namespace CTC.Core.Models;

/// <summary>
/// Aggregate of everything the CTC office currently knows about the railway.
/// Built by <see cref="Services.CTCService"/> from shared contract messages; it never
/// stores another subsystem's messages or internal types directly.
/// </summary>
public class CtcSystemState
{
    public IList<CtcLineState> Lines { get; } = new List<CtcLineState>();

    public IList<ScheduledTrain> ScheduledTrains { get; } = new List<ScheduledTrain>();

    public IList<DispatchQueueEntry> DispatchQueue { get; } = new List<DispatchQueueEntry>();

    public IList<DispatchedTrainState> DispatchedTrains { get; } = new List<DispatchedTrainState>();

    /// <summary>
    /// Trains that completed service and were retired into the yard (history, newest last). They are no longer
    /// dispatched; kept for the dispatcher's record until a system reset.
    /// </summary>
    public IList<RetiredTrainRecord> RetiredTrains { get; } = new List<RetiredTrainRecord>();

    /// <summary>
    /// Movement requests of retired trains whose cancellation the Track Controller has not received yet; retried on
    /// every synchronization pass until delivered (cancellations are idempotent).
    /// </summary>
    public List<MovementRequestState> RetiredTrainCancellations { get; } = [];

    /// <summary>
    /// Track Model runs that ended with a whole-system reset (newest last, a few kept): their ticket-sales
    /// snapshots, still in flight or re-sent, can no longer repopulate the reset throughput.
    /// </summary>
    public List<string> RetiredTicketSalesRuns { get; } = [];

    /// <summary>
    /// Current simulation time of day. Set externally from the shared simulation
    /// clock; CTC does not advance it on its own.
    /// </summary>
    public TimeSpan SystemTime { get; set; }

    /// <summary>
    /// Wall time CTC last received <see cref="SystemTime"/> from the shared simulation clock; null
    /// until the first update. The clock publishes about ten times a second, paused or not, so an old
    /// value means the clock is unavailable and <see cref="SystemTime"/> is not a trustworthy "now".
    /// </summary>
    public DateTimeOffset? SystemTimeReceivedAtUtc { get; set; }

    /// <summary>
    /// <see cref="SystemTime"/> as train tracking uses it: its discontinuities (clock changes, resets) and how fast
    /// it runs against wall time (see <see cref="Tracking.TrackingClock"/>).
    /// </summary>
    public TrackingClock TrackingClock { get; } = new TrackingClock();

    /// <summary>
    /// How trains are started: <see cref="CtcOperatingMode.Automatic"/> (the start-up default) releases
    /// queued schedules at their departure times; <see cref="CtcOperatingMode.Manual"/> suspends those
    /// releases and lets the dispatcher start individual trains immediately. Changed only through
    /// <see cref="Services.CTCService.SetOperatingMode"/>.
    /// </summary>
    public CtcOperatingMode OperatingMode { get; set; } = CtcOperatingMode.Automatic;

    /// <summary>
    /// The coordinated whole-system reset as CTC knows it: while one is in progress (or the last one
    /// failed) operations are refused; after one, blocks stay Unknown until fresh track feedback arrives.
    /// </summary>
    public CtcSystemResetState SystemReset { get; } = new CtcSystemResetState();

    public CtcLineState? FindLine(string lineId) => Lines.FirstOrDefault(line => line.LineId == lineId);

    /// <summary>
    /// Finds a block by ID across all lines. Block IDs are assumed to be unique
    /// across the whole layout because block status messages carry no line ID.
    /// </summary>
    public CtcBlockState? FindBlock(string blockId) => Lines.SelectMany(line => line.Blocks).FirstOrDefault(block => block.BlockId == blockId);

    public DispatchedTrainState? FindDispatchedTrain(string trainId) => DispatchedTrains.FirstOrDefault(train => train.TrainId == trainId);
}

/// <summary>One train that completed service and was retired into its line's yard.</summary>
/// <param name="DispatchRequestId">The placement it ran under (its lifecycle).</param>
/// <param name="RetiredAt">Simulation time CTC received the Track Model's confirmation.</param>
public sealed record RetiredTrainRecord(string TrainId, string LineId, string YardBlockId, string DispatchRequestId, TimeSpan RetiredAt, string Summary);
