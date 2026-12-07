using CTC.Core.Models;
using TrainControl.Contracts.Enums;

namespace CTC.Core.Tracking;

/// <summary>
/// How well CTC's evidence supports the location it shows for a released train (see
/// <see cref="TrainLocationTracking"/>). Kept apart from the train's movement phase, its physical
/// dispatch lifecycle and its wayside authorization: a train can be dispatched and hold a valid movement
/// request while CTC is uncertain where it is.
/// </summary>
public enum TrainTrackingState
{
    /// <summary>Released by CTC, but no occupancy CTC attributes to it has been seen at its start block yet.</summary>
    AwaitingPlacement = 0,

    /// <summary>
    /// The available evidence supports <see cref="DispatchedTrainState.CurrentBlockId"/>. It is still an
    /// inference from anonymous occupancy, never an independently measured position.
    /// </summary>
    Tracking,

    /// <summary>
    /// An unexpected or ambiguous observation has more than one plausible explanation. CTC keeps the last
    /// supported block (<see cref="DispatchedTrainState.CurrentBlockId"/>) and records the candidate
    /// (<see cref="TrainLocationTracking.Pending"/>) until further observations resolve it.
    /// </summary>
    Uncertain,

    /// <summary>
    /// The evidence no longer supports any location (e.g. track feedback has been unavailable for too long).
    /// The block shown is only the last known one; CTC holds no movement request for the train.
    /// </summary>
    Lost,
}

/// <summary>What an unresolved occupancy observation would mean for the train if it were confirmed.</summary>
public enum PendingObservationKind
{
    /// <summary>The train's start block became occupied, but the occupancy is not (yet) attributed to it.</summary>
    Placement = 0,

    /// <summary>The train's next route block became occupied, but the evidence does not yet support the move.</summary>
    Advance,
}

/// <summary>
/// An occupancy observation CTC could not yet attribute to the train: the block, the route position it
/// would put the train at, and why it is unresolved.
/// </summary>
/// <param name="CompetingTrainIds">Other trains the same occupancy could belong to; empty when only this train could explain it.</param>
public sealed record PendingOccupancyObservation(
    string BlockId,
    int RouteIndex,
    PendingObservationKind Kind,
    string Reason,
    TimeSpan ObservedAtSimTime,
    DateTimeOffset ObservedAtUtc,
    IReadOnlyList<string> CompetingTrainIds);

/// <summary>
/// One wayside authorization decision CTC received for one of the train's own requests (active or prepared
/// successor), kept as movement evidence. The request ID is CTC's own label: the record says what the Track
/// Controller authorized for that request, never which physical train occupies a block.
/// </summary>
/// <param name="ReachedBlockIds">
/// The blocks beyond <paramref name="TargetBlockId"/> that the granted authority (measured from the target
/// block's entry) reaches into, in route order; empty when nothing was granted beyond the target block.
/// </param>
/// <param name="SupersededRequestId">For a successor the Track Controller promoted at a block transition: the train's request it replaced.</param>
/// <param name="Report">The <see cref="TrackingClock.Report"/> the decision was first seen in.</param>
/// <param name="EvaluatedAtUtc">The wayside evaluation time it was first reported with (<c>BlockStatusMessage.ReportedAtUtc</c>); null from a non-periodic sender.</param>
public sealed record AuthorityEvidence(
    string RequestId,
    string TargetBlockId,
    MovementAuthorizationState State,
    double AuthorizedSpeedMetersPerSecond,
    IReadOnlyList<string> ReachedBlockIds,
    string SupersededRequestId,
    TimeSpan SimTime,
    long ClockEpoch,
    DateTimeOffset ReceivedAtUtc,
    long Report = 0,
    DateTimeOffset? EvaluatedAtUtc = null)
{
    public bool IsGrant => State is MovementAuthorizationState.Approved or MovementAuthorizationState.Restricted;
}

/// <summary>
/// What CTC needs to take back its latest location advance if later observations contradict it (see
/// <see cref="TrainLocationTracker"/>): the train's state just before it, and whether the block it left has
/// stayed occupied ever since.
/// </summary>
public sealed class AdvanceUndoRecord
{
    internal AdvanceUndoRecord(DispatchedTrainState train)
    {
        FromBlockId = train.CurrentBlockId;
        FromRouteIndex = train.ActiveRouteIndex;
        FromPreviousBlockId = train.PreviousBlockId;
        FromEnteredAtSimTime = train.LocationTracking.EnteredCurrentBlockAtSimTime;
        FromEnteredClockEpoch = train.LocationTracking.EnteredCurrentBlockClockEpoch;
        Phase = train.Phase;
        ActualArrivalTime = train.ActualArrivalTime;
        IsLegSuggestionPending = train.IsLegSuggestionPending;
        Stops = train.Stops.Select(stop => new MovementPlanStop
        {
            BlockId = stop.BlockId,
            ArrivalTime = stop.ArrivalTime,
            DwellTime = stop.DwellTime,
            RouteIndex = stop.RouteIndex,
            PlannedSpeedMetersPerSecond = stop.PlannedSpeedMetersPerSecond,
            TimingWarning = stop.TimingWarning,
        }).ToList();
    }

    public string FromBlockId { get; }

    public int FromRouteIndex { get; }

    public string FromPreviousBlockId { get; }

    internal TimeSpan? FromEnteredAtSimTime { get; }

    internal long FromEnteredClockEpoch { get; }

    internal TrainMovementPhase Phase { get; }

    internal TimeSpan? ActualArrivalTime { get; }

    internal bool IsLegSuggestionPending { get; }

    internal IReadOnlyList<MovementPlanStop> Stops { get; }

    /// <summary>
    /// False once the block the train left (<see cref="FromBlockId"/>) reported anything but Occupied after the
    /// advance: from then on its rear has evidently left (or CTC can no longer tell), so the advance is never undone.
    /// </summary>
    public bool FromBlockContinuouslyOccupied { get; internal set; } = true;
}

/// <summary>
/// CTC's train location tracking state for one released train: how well the evidence supports its
/// <see cref="DispatchedTrainState.CurrentBlockId"/>, the observation it could not resolve yet, and the
/// bounded movement evidence the inference uses (<see cref="TrainLocationTracker"/>). Everything here belongs
/// to the train, so it is discarded with it by a system reset and starts empty at every release.
/// </summary>
public sealed class TrainLocationTracking
{
    /// <summary>At most this many authorization decisions are kept (oldest dropped first).</summary>
    public const int MaxAuthorityEvidence = 8;

    private readonly List<AuthorityEvidence> _authorityHistory = new List<AuthorityEvidence>(MaxAuthorityEvidence);

    public TrainTrackingState State { get; internal set; } = TrainTrackingState.AwaitingPlacement;

    /// <summary>Dispatcher-readable reason for <see cref="State"/>, e.g. "Normal sequential occupancy transition into A2."</summary>
    public string Explanation { get; internal set; } = string.Empty;

    /// <summary>Wall time <see cref="State"/> or <see cref="Explanation"/> last changed; null before the first change.</summary>
    public DateTimeOffset? ChangedAtUtc { get; internal set; }

    /// <summary>The unresolved observation, while <see cref="State"/> is <see cref="TrainTrackingState.Uncertain"/>; otherwise null.</summary>
    public PendingOccupancyObservation? Pending { get; internal set; }

    /// <summary>
    /// Simulation time CTC committed the train to its current block; null when unknown (its start block, or
    /// after a recovery). Used only to judge whether the next transition is physically plausible.
    /// </summary>
    public TimeSpan? EnteredCurrentBlockAtSimTime { get; internal set; }

    /// <summary><see cref="TrackingClock.Epoch"/> of <see cref="EnteredCurrentBlockAtSimTime"/>: a clock change or reset in between makes it unusable.</summary>
    public long EnteredCurrentBlockClockEpoch { get; internal set; }

    /// <summary>Latest authorization decisions for the train's own requests, oldest first; at most <see cref="MaxAuthorityEvidence"/>.</summary>
    public IReadOnlyList<AuthorityEvidence> AuthorityHistory => _authorityHistory;

    /// <summary>True once any wayside authorization report for one of the train's requests has arrived since release.</summary>
    public bool HasWaysideAuthorizationReports { get; private set; }

    /// <summary>The latest advance and what is needed to undo it; null when none can be undone.</summary>
    public AdvanceUndoRecord? LastAdvance { get; internal set; }

    /// <summary>Wall time the train's current block went stale while CTC was tracking it; null when its feedback is fresh.</summary>
    public DateTimeOffset? FeedbackStaleSinceUtc { get; internal set; }

    /// <summary>
    /// Set when CTC corrected the train's location backwards (or dropped an observation the Track Controller
    /// may have acted on): the movement request it holds was ended at the wayside for the wrong block, so the
    /// next synchronization issues a fresh one from the corrected block instead of waiting for a handoff.
    /// </summary>
    public bool RequiresFreshMovementRequest { get; internal set; }

    /// <summary>Why the train's next movement is held while its location is not supported; empty when not held. Used to report the hold once.</summary>
    internal string HeldMovementReason { get; set; } = string.Empty;

    /// <summary>Whether CTC currently has enough evidence to plan new movements for the train from its current block.</summary>
    public bool SupportsMovementPlanning => State == TrainTrackingState.Tracking;

    internal void RecordAuthority(AuthorityEvidence evidence)
    {
        HasWaysideAuthorizationReports = true;
        if (_authorityHistory.Count > 0 && _authorityHistory[^1] is { } last
            && last.RequestId == evidence.RequestId && last.State == evidence.State
            && last.ReachedBlockIds.SequenceEqual(evidence.ReachedBlockIds)
            && Math.Abs(last.AuthorizedSpeedMetersPerSecond - evidence.AuthorizedSpeedMetersPerSecond) < 1e-9)
        {
            // A repeated decision only refreshes when it was last seen; it keeps the report it was first made in.
            _authorityHistory[^1] = evidence with { Report = last.Report, EvaluatedAtUtc = last.EvaluatedAtUtc };
            return;
        }

        if (_authorityHistory.Count == MaxAuthorityEvidence)
        {
            _authorityHistory.RemoveAt(0);
        }

        _authorityHistory.Add(evidence);
    }

    /// <summary>Back to "just released": nothing observed, no evidence, no pending observation.</summary>
    public void Reset(string explanation = "")
    {
        State = TrainTrackingState.AwaitingPlacement;
        Explanation = explanation;
        ChangedAtUtc = null;
        Pending = null;
        EnteredCurrentBlockAtSimTime = null;
        EnteredCurrentBlockClockEpoch = 0;
        _authorityHistory.Clear();
        HasWaysideAuthorizationReports = false;
        LastAdvance = null;
        FeedbackStaleSinceUtc = null;
        RequiresFreshMovementRequest = false;
        HeldMovementReason = string.Empty;
    }
}
