using CTC.Core.Tracking;

namespace CTC.Core.Models;

/// <summary>
/// CTC's view of a train it has released onto the line.
/// </summary>
/// <remarks>
/// The train's original <see cref="ScheduledTrain"/> is kept unchanged in
/// <see cref="CtcSystemState.ScheduledTrains"/>; this records the plan CTC is CURRENTLY
/// suggesting, which the dispatcher can change after release.
/// </remarks>
public class DispatchedTrainState
{
    /// <summary>Three-digit train ID assigned when the schedule was built, e.g. "000" (see <see cref="TrainIds"/>).</summary>
    public string TrainId { get; set; } = string.Empty;

    /// <summary>Line the train was dispatched on.</summary>
    public string LineId { get; set; } = string.Empty;

    /// <summary>
    /// Speed in the latest MovementSuggestion CTC successfully sent for this train (NOT what
    /// the Track Controller authorized). Set at release, whenever the dispatcher changes the
    /// movement under way, and when the train starts its next movement after a stop; it is not
    /// recalculated as the train moves from block to block.
    /// </summary>
    public double SuggestedSpeedMetersPerSecond { get; set; }

    /// <summary>
    /// Authority in the latest MovementSuggestion CTC successfully sent for this train (NOT
    /// what the Track Controller authorized). Set at release and whenever the dispatcher
    /// changes the movement plan; it is not recalculated automatically as the train moves.
    /// </summary>
    public double SuggestedAuthorityMeters { get; set; }

    /// <summary>
    /// Block CTC currently places the train in: the foremost block it has logically advanced
    /// the train into; empty when unknown. Set to the schedule's route start block at release,
    /// then inferred from sequential track occupancy by <see cref="Tracking.TrainLocationTracker"/>:
    /// when the next block of <see cref="ActiveRouteBlockIds"/> becomes occupied and no other
    /// train could explain it, the train moves into that block. <c>BlockStatusMessage</c> never
    /// names the train; the identity comes only from CTC's own dispatch and route knowledge.
    /// A trailing block clearing never moves it. Re-planning (route, speed and authority)
    /// starts from this block.
    /// </summary>
    public string CurrentBlockId { get; set; } = string.Empty;

    /// <summary>
    /// The blocks CTC currently expects this train to follow, in travel order. At release, the
    /// scheduled route; after the dispatcher changes the plan, the newly calculated route
    /// (starting at <see cref="CurrentBlockId"/>). Runtime state only: the train's
    /// <see cref="ScheduledTrain.Route"/> is never changed.
    /// </summary>
    public IList<string> ActiveRouteBlockIds { get; } = new List<string>();

    /// <summary>Position of <see cref="CurrentBlockId"/> in <see cref="ActiveRouteBlockIds"/>.</summary>
    public int ActiveRouteIndex { get; set; }

    /// <summary>
    /// True once the Track Controller has reported <see cref="CurrentBlockId"/> occupied. The
    /// train is advanced to its next route block only after that, so CTC never carries a train
    /// identity forward from a block it has not seen the train in. The block clearing later does
    /// not reset it, so the old block may clear before the next one is reported occupied.
    /// </summary>
    public bool CurrentBlockOccupancyObserved { get; set; }

    /// <summary>
    /// How well CTC's evidence supports <see cref="CurrentBlockId"/> (tracking, uncertain, lost), the observation
    /// it could not resolve yet, and the bounded movement evidence behind it (see <see cref="TrainLocationTracker"/>).
    /// Separate from <see cref="Phase"/>, <see cref="DispatchRequest"/> and <see cref="MovementRequest"/>.
    /// While it is uncertain or lost, <see cref="CurrentBlockId"/> is the last SUPPORTED block, not a confirmed position.
    /// </summary>
    public TrainLocationTracking LocationTracking { get; } = new TrainLocationTracking();

    /// <summary>
    /// The Active Movement Plan: the stops the train has not yet left, in travel order. At
    /// release, every timed block of the schedule after the route start (with its dwell);
    /// afterwards, as edited by the dispatcher. <c>Stops[0]</c> is <see cref="CurrentStop"/>;
    /// a stop is removed when the train departs it. Each stop's
    /// <see cref="MovementPlanStop.RouteIndex"/> points into <see cref="ActiveRouteBlockIds"/>.
    /// </summary>
    public IList<MovementPlanStop> Stops { get; } = new List<MovementPlanStop>();

    /// <summary>The stop the train is travelling to, dwelling at, or (when completed) finished at; null if none.</summary>
    public MovementPlanStop? CurrentStop => Stops.Count > 0 ? Stops[0] : null;

    /// <summary>Where the train is relative to <see cref="CurrentStop"/>.</summary>
    public TrainMovementPhase Phase { get; set; }

    /// <summary>Time of simulation day CTC saw the train enter <see cref="CurrentStop"/>; null while en route.</summary>
    public TimeSpan? ActualArrivalTime { get; set; }

    /// <summary>
    /// When the train may leave <see cref="CurrentStop"/>: its actual arrival plus its dwell;
    /// null while en route.
    /// </summary>
    public TimeSpan? ReadyToDepartTime => ActualArrivalTime + CurrentStop?.DwellTime;

    /// <summary>
    /// The train started its movement to <see cref="CurrentStop"/> without CTC having sent the
    /// suggestion for it yet (it was seen leaving the previous stop before a SystemTime update);
    /// the suggestion is sent on the next SystemTime update.
    /// </summary>
    public bool IsLegSuggestionPending { get; set; }

    /// <summary>
    /// Block the latest suggested speed is planned to reach: the current stop of the Active
    /// Movement Plan. At release, the next timed block of the schedule. Not necessarily the
    /// schedule's final block.
    /// </summary>
    public string TargetBlockId => CurrentStop?.BlockId ?? string.Empty;

    /// <summary>Time of simulation day the train is planned to enter <see cref="TargetBlockId"/>.</summary>
    public TimeSpan TargetArrivalTime => CurrentStop?.ArrivalTime ?? TimeSpan.Zero;

    /// <summary>Planned dwell at <see cref="TargetBlockId"/>.</summary>
    public TimeSpan TargetDwellTime => CurrentStop?.DwellTime ?? TimeSpan.Zero;

    /// <summary>
    /// Whether the train has been seen on the track since CTC released it. CTC sends a physical dispatch
    /// (<see cref="DispatchRequest"/>) through the Track Controller to the Track Model, but a delivered or
    /// accepted dispatch is not a placement: CTC knows the train is there only once its start block
    /// reports occupied (<see cref="CurrentBlockOccupancyObserved"/>), inferred from anonymous occupancy.
    /// </summary>
    public TrainReleaseStatus ReleaseStatus => CurrentBlockOccupancyObserved ? TrainReleaseStatus.DetectedOnTrack : TrainReleaseStatus.AwaitingPlacement;

    /// <summary>
    /// The physical dispatch CTC sent for this train (see <see cref="Dispatching.TrainDispatchCoordinator"/>):
    /// its delivery and the stages reported back. Kept after the train is detected, so later lifecycle
    /// reports (a tracking fault, retirement) can still be matched to it. Null before the first pass.
    /// </summary>
    public TrainDispatchRequestState? DispatchRequest { get; set; }

    /// <summary>The latest route update sent for this train after it was placed (a dispatcher re-plan); null when none.</summary>
    public TrainDispatchRequestState? RouteUpdate { get; set; }

    /// <summary>The Track Model's latest lifecycle report for the placed train (tracking fault, retirement); empty when none.</summary>
    public string TrackingStatus { get; set; } = string.Empty;

    /// <summary>
    /// The block the train was in before <see cref="CurrentBlockId"/>, empty at its start block.
    /// It is the entry block of the train's movement request, and survives a re-plan (which
    /// restarts <see cref="ActiveRouteBlockIds"/> at the current block).
    /// </summary>
    public string PreviousBlockId { get; set; } = string.Empty;

    /// <summary>
    /// Fixed end of the current movement-authority segment: the index in <see cref="ActiveRouteBlockIds"/>
    /// of the last block it covers; -1 for none. Set when a movement starts (release, departure after a
    /// stop, a dispatcher re-plan) and when the train explicitly continues into its next segment (see
    /// <see cref="MovementEndRouteIndex"/>); moving block to block never extends it, and requests only ever
    /// cover less (when a block ahead is unsafe), never more.
    /// </summary>
    public int AuthorityLimitRouteIndex { get; set; } = -1;

    /// <summary>
    /// Where the current movement's authority ends: the last route index it may reach before the first block
    /// that was unsafe when it started, or the route's end; -1 for none. A route that revisits blocks or must
    /// set a switch two ways cannot be requested at once, so the movement is covered by bounded segments
    /// (<see cref="Routing.MovementSegmentation"/>): <see cref="AuthorityLimitRouteIndex"/> is the current
    /// segment's end and is at most this. While it is less, CTC continues into the next segment with an
    /// explicit new movement request once the Track Controller can protect it.
    /// </summary>
    public int MovementEndRouteIndex { get; set; } = -1;

    /// <summary>
    /// Dispatcher-readable reason the train cannot continue into its next authority segment yet (e.g. its rear
    /// is still in the protection zone of a switch the next segment must move); empty when it is not waiting.
    /// </summary>
    public string NextSegmentWaitReason { get; set; } = string.Empty;

    /// <summary>
    /// The movement request CTC currently holds at the Track Controller for this train, with its
    /// delivery, acknowledgement and authorization; null when the train holds none (awaiting
    /// placement, completed, or no safe authority).
    /// </summary>
    public MovementRequestState? MovementRequest { get; set; }

    /// <summary>
    /// The successor CTC has prepared at the Track Controller for the train's next block, behind
    /// <see cref="MovementRequest"/>; null when none. It grants nothing: the Track Controller hands
    /// authority over to it only when it observes the train entering that block, and CTC adopts it
    /// as <see cref="MovementRequest"/> once it tracks the train there.
    /// </summary>
    public MovementRequestState? StagedMovementRequest { get; set; }

    /// <summary>
    /// Requests CTC no longer holds whose clean-up cancellation could not be delivered yet; retried
    /// on every synchronization pass. Cancellations are idempotent at the Track Controller.
    /// </summary>
    public List<MovementRequestState> UncancelledRequests { get; } = [];

    /// <summary>
    /// Why the train is moving: in passenger service toward the dispatcher's destinations, or on its automatic
    /// return to the yard after completing them (a generated, non-service destination).
    /// </summary>
    public TrainMovementPurpose Purpose { get; set; }

    /// <summary>The yard exit block of the current (or committed) yard return; empty when none.</summary>
    public string YardExitBlockId { get; set; } = string.Empty;

    /// <summary>
    /// Why a train that completed its service has no yard return yet ("Awaiting Yard Route"): no yard exit on its
    /// line, no legal route, tracking not supported, or the Track Model refused the route. Empty otherwise.
    /// </summary>
    public string YardReturnWaitReason { get; set; } = string.Empty;

    /// <summary>Wall time before which a refused yard return is not planned again (so a refusal is not resent every tick).</summary>
    public DateTimeOffset? YardReturnRetryAfterUtc { get; set; }

    /// <summary>
    /// The Track Model reported the train passing its yard boundary (<see cref="TrainControl.Contracts.Enums.TrainDispatchStage.EnteringYard"/>):
    /// its retirement is committed, so no dispatcher re-plan is accepted any more.
    /// </summary>
    public bool RetirementCommitted { get; set; }

    /// <summary>
    /// The current service plan replaced a yard return the dispatcher cancelled; if the track refuses its route,
    /// CTC goes back to returning the train to the yard.
    /// </summary>
    public bool ReplacedYardReturn { get; set; }

    /// <summary>
    /// The track refused the dispatcher's route that replaced a yard return: the yard return is planned again on the
    /// next SystemTime update (from wherever the train is then), replacing the refused plan.
    /// </summary>
    public bool RestoreYardReturn { get; set; }
}

/// <summary>Why a dispatched train is moving (see <see cref="DispatchedTrainState.Purpose"/>).</summary>
public enum TrainMovementPurpose
{
    /// <summary>Passenger service toward the dispatcher's explicit destinations.</summary>
    Service = 0,

    /// <summary>The automatic return to the yard after the final destination and dwell.</summary>
    ReturnToYard,
}

/// <summary>Whether a released train has been seen on the track (see <see cref="DispatchedTrainState.ReleaseStatus"/>).</summary>
public enum TrainReleaseStatus
{
    /// <summary>
    /// CTC released the train (its departure time came and its start block was safe) and sends its
    /// physical dispatch, but has not yet seen it on the track. CTC sends no movement request for it.
    /// </summary>
    AwaitingPlacement = 0,

    /// <summary>
    /// The train's start block reported occupied after release and CTC attributes that occupancy to
    /// it (inferred from anonymous occupancy; the block status never names a train).
    /// </summary>
    DetectedOnTrack,
}
