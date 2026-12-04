using CTC.Core.Dispatching;
using CTC.Core.Models;
using TrainControl.Common.Utilities;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace CTC.Core.Tracking;

/// <summary>
/// One occupancy change of one block, as applied from a wayside report: what the block was (by its last
/// definite report) and what it is now. Built by <see cref="Services.CTCService"/> for every applied status.
/// </summary>
/// <param name="PreviousOccupancy">
/// The occupancy that counts as "before" for train entry: Occupied when the block's last definite report was
/// Occupied (a block that only went Unknown in between shows no new train), otherwise its previous value.
/// </param>
/// <param name="ReportedAtUtc">The wayside evaluation time of the status (null from a non-periodic sender).</param>
public sealed record OccupancyObservation(CtcBlockState Block, OccupancyState PreviousOccupancy, OccupancyState Occupancy, DateTimeOffset? ReportedAtUtc = null)
{
    /// <summary>A transition INTO Occupied: the only change that can mean a train entered the block.</summary>
    public bool IsEntry => Occupancy == OccupancyState.Occupied && PreviousOccupancy != OccupancyState.Occupied;

    /// <summary>A definitely occupied block reported Clear.</summary>
    public bool IsClearance => Occupancy == OccupancyState.Clear && PreviousOccupancy == OccupancyState.Occupied;
}

/// <summary>What one tracking decision did, for <see cref="Services.CTCService"/> to report and act on.</summary>
public enum TrackingEventKind
{
    /// <summary>A released train was first seen at its start block (it now holds movement requests).</summary>
    Detected = 0,

    /// <summary>A train's location was committed one route block forward (it may arrive at a stop).</summary>
    Advanced,

    /// <summary>The occupancy could belong to more than one train; none was moved.</summary>
    Ambiguous,

    /// <summary>A train's tracking state or explanation changed without its location changing.</summary>
    StatusChanged,

    /// <summary>A contradicted advance was taken back: the train is at the block it was at before.</summary>
    Corrected,
}

/// <summary>One tracking decision: the train it concerns (null for an ambiguity), the block, and a dispatcher-readable message.</summary>
public sealed record TrackingEvent(TrackingEventKind Kind, DispatchedTrainState? Train, string BlockId, string Message, IReadOnlyList<DispatchedTrainState> Trains)
{
    public static TrackingEvent For(TrackingEventKind kind, DispatchedTrainState train, string blockId, string message) =>
        new TrackingEvent(kind, train, blockId, message, [train]);
}

/// <summary>
/// Outcome of one occupancy report (compatibility view of <see cref="TrainLocationTracker.Evaluate"/>): the train
/// CTC moved forward, or the trains that could each explain the occupancy (more than one means it is ambiguous and
/// nobody moved), or the released train first seen in the block CTC released it at.
/// </summary>
public sealed record TrainLocationResult(DispatchedTrainState? AdvancedTrain, IReadOnlyList<DispatchedTrainState> AmbiguousTrains, DispatchedTrainState? DetectedTrain = null)
{
    public static TrainLocationResult None { get; } = new TrainLocationResult(null, []);

    public bool IsAmbiguous => AmbiguousTrains.Count > 0;
}

/// <summary>
/// Evidence-based train tracking: infers which dispatched train an anonymous occupancy change belongs to, the
/// way a real CTC follows trains through track circuits, and how well that inference is supported
/// (<see cref="TrainLocationTracking"/>).
/// </summary>
/// <remarks>
/// <para>
/// The Track Controller reports only that SOMETHING occupies a block, and a track failure (broken rail, track
/// circuit, power) reports Occupied exactly like a train. CTC knows where each train entered (it released it
/// there) and which blocks it is expected to follow (<see cref="DispatchedTrainState.ActiveRouteBlockIds"/>, by
/// route index, so a route may revisit a block). It never receives a train's identity or position from any
/// module, so an occupancy that nothing explains well enough is left anonymous or marked uncertain: never
/// guessed.
/// </para>
/// <para><b>Rules, all deterministic.</b></para>
/// <list type="number">
///   <item>Only a transition INTO Occupied can mean an entry; repeated Occupied snapshots and a block coming back
///   from Unknown to the Occupied it last was never move a train. A block clearing never moves a train backwards
///   and never by itself advances it, except as corroboration (rules 5 and 6).</item>
///   <item>Candidates for an entry into block B: a train released at B and not yet seen (placement), and every
///   train whose NEXT route block is B and whose current block has been seen occupied (advance). Route blocks are
///   never skipped. A candidate whose move into B the reported switch positions physically exclude is dropped;
///   so is a placement the physical dispatch lifecycle contradicts (refused, or not yet delivered).</item>
///   <item>More than one remaining candidate: ambiguous. Nobody moves; each candidate becomes Uncertain with B as
///   its pending observation. The choice never depends on collection order or train ID.</item>
///   <item>One advance candidate moves into B at once (Tracking) when the evidence supports it: its current block
///   is already clear (it cannot still be there), or the Track Controller recently granted it authority reaching
///   into B (including promoting its prepared successor for B), or no wayside authorization report exists at all
///   (a non-live sender such as the TestUI), or the wayside's decision on the request it holds has not arrived yet
///   (a delayed report never counts against a move). Without a supporting grant, the timing must also not be
///   physically implausible (B occupied sooner than the train could have crossed its current block at any
///   permitted speed, allowing for observation latency). Otherwise it stays where it is, Uncertain, with B pending.
///   A wayside decision made before the occupancy change that did not reach B is evidence against the move.</item>
///   <item>Recovery: a pending advance is committed when the train's current block clears while B stays occupied
///   (the train left and B is the only place it can be); a pending observation is dropped when B clears while the
///   train's block stays occupied (e.g. a fault that cleared).</item>
///   <item>Correction: an advance is taken back when B clears while the block the train left has stayed occupied
///   ever since and the block after B is definitely clear (the train cannot have left B without entering it).</item>
///   <item>Lost: a train whose current block's feedback has been stale too long. Fresh feedback showing the block
///   occupied restores tracking.</item>
/// </list>
/// <para>
/// Fundamental limitation: a failure that makes the next route block report Occupied while the train holds
/// authority into it, at a plausible time, is indistinguishable from the train entering it. CTC then advances
/// (as any occupancy-based CTC would), the Track Controller still protects the occupied block, and the move is
/// taken back by rule 6 if the occupancy later clears behind a train that never left its block.
/// </para>
/// </remarks>
public static class TrainLocationTracker
{
    /// <summary>A wayside grant counts as movement evidence for this long in simulation time after it was last reported.</summary>
    public static readonly TimeSpan AuthorityEvidenceSimWindow = TimeSpan.FromSeconds(30);

    /// <summary>... or this long in wall time (so a paused or stopped clock, or message skew, does not expire it early).</summary>
    public static readonly TimeSpan AuthorityEvidenceWallWindow = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The simulation-time window never keeps a grant longer than this in wall time: while the clock is paused (no
    /// simulation time passes, so no train moves) a long-withdrawn grant must not keep supporting new occupancy.
    /// A grant still in force is re-reported on every wayside evaluation, so it never ages out while valid.
    /// </summary>
    public static readonly TimeSpan AuthorityEvidenceMaxWallAge = TimeSpan.FromSeconds(60);

    /// <summary>Wall time a tracked train's current block may stay stale before its tracking is Lost.</summary>
    public static readonly TimeSpan LostAfterStaleFeedback = TimeSpan.FromSeconds(5);

    /// <summary>Observation latency allowed, in wall seconds (scaled by the simulation rate), when judging timing.</summary>
    public const double ObservationLatencyWallSeconds = 1.5;

    /// <summary>Margin on the fastest speed a train could plausibly have had when judging timing.</summary>
    public const double SpeedMargin = 1.5;

    /// <summary>
    /// Single-observation compatibility entry point: evaluates one block's change as a one-entry batch. New code
    /// uses <see cref="Evaluate"/>.
    /// </summary>
    public static TrainLocationResult ApplyOccupancy(CtcSystemState state, CtcBlockState block, OccupancyState previousOccupancy)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(block);

        var events = Evaluate(state, [new OccupancyObservation(block, previousOccupancy, block.Occupancy)], DateTimeOffset.UtcNow);
        var detected = events.FirstOrDefault(e => e.Kind == TrackingEventKind.Detected)?.Train;
        var advanced = events.FirstOrDefault(e => e.Kind == TrackingEventKind.Advanced)?.Train;
        var ambiguous = events.FirstOrDefault(e => e.Kind == TrackingEventKind.Ambiguous)?.Trains ?? [];
        return new TrainLocationResult(advanced, ambiguous, detected);
    }

    /// <summary>
    /// Evaluates every occupancy change of one wayside report (a single status or a whole batch) against the
    /// dispatched trains, after all of the report's statuses and movement decisions were applied, so no decision
    /// depends on the order of blocks inside the report. Entries are evaluated in report order, then clearances.
    /// </summary>
    /// <returns>Every tracking decision made, in order.</returns>
    public static IReadOnlyList<TrackingEvent> Evaluate(CtcSystemState state, IReadOnlyList<OccupancyObservation> observations, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(observations);

        var events = new List<TrackingEvent>();
        if (observations.Count == 0 || state.DispatchedTrains.Count == 0)
        {
            return events;
        }

        var context = new Context(state, nowUtc, events);

        // Entries first, in report order. An entry no train explained yet is retried once after another
        // train advanced in this report (a fast train can show two blocks in one evaluation, in any order).
        var deferred = new List<OccupancyObservation>();
        bool anyAdvanced = false;
        foreach (var observation in observations.Where(o => o.IsEntry))
        {
            switch (EvaluateEntry(context, observation))
            {
                case EntryOutcome.Unexplained:
                    deferred.Add(observation);
                    break;
                case EntryOutcome.Advanced:
                    anyAdvanced = true;
                    break;
            }
        }

        if (anyAdvanced)
        {
            foreach (var observation in deferred)
            {
                EvaluateEntry(context, observation);
            }
        }

        foreach (var observation in observations.Where(o => o.IsClearance))
        {
            EvaluateClearance(context, observation);
        }

        // Anything else that changed the block the train left (Unknown, stale) ends the chance to undo its advance.
        foreach (var observation in observations.Where(o => o.Occupancy != OccupancyState.Occupied))
        {
            foreach (var train in state.DispatchedTrains)
            {
                if (train.LocationTracking.LastAdvance is { } undo && undo.FromBlockId == observation.Block.BlockId)
                {
                    undo.FromBlockContinuouslyOccupied = false;
                }
            }
        }

        foreach (var observation in observations)
        {
            ReconcileFreshFeedback(context, observation.Block);
        }

        return events;
    }

    /// <summary>
    /// Records a wayside authorization decision on one of the train's own requests as movement evidence (bounded
    /// history). The blocks the granted authority reaches are worked out from the request's own route and the
    /// layout's block lengths.
    /// </summary>
    /// <param name="evaluatedAtUtc">The wayside evaluation time of the status that carried the decision; null from a non-periodic sender.</param>
    public static void RecordAuthorization(CtcSystemState state, DispatchedTrainState train, MovementRequestState request, MovementAuthorizationReport report, DateTimeOffset nowUtc, DateTimeOffset? evaluatedAtUtc = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(train);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(report);

        var reached = new List<string>();
        bool grant = report.State is MovementAuthorizationState.Approved or MovementAuthorizationState.Restricted;
        if (grant && state.FindBlock(request.Plan.TargetBlockId) is { } target)
        {
            double covered = target.LengthMeters;
            foreach (string blockId in request.Plan.PathBlockIds)
            {
                if (report.AuthorizedAuthorityMeters <= covered + 1e-6)
                {
                    break;
                }

                reached.Add(blockId);
                covered += state.FindBlock(blockId)?.LengthMeters ?? double.PositiveInfinity;
            }
        }

        train.LocationTracking.RecordAuthority(new AuthorityEvidence(
            request.RequestId,
            request.Plan.TargetBlockId,
            report.State,
            report.AuthorizedSpeedMetersPerSecond,
            reached,
            report.SupersededRequestId ?? string.Empty,
            state.TrackingClock.Now,
            state.TrackingClock.Epoch,
            nowUtc,
            state.TrackingClock.Report,
            evaluatedAtUtc));
    }

    /// <summary>
    /// Re-evaluates a released train's start block after a stage of its physical dispatch was reported: a confirmed
    /// placement resolves a start-block occupancy CTC had not attributed. A refusal changes nothing but the
    /// explanation: the Track Model also reports a dispatch as refused ("placement withdrawn") when the train was
    /// placed on the track some other way (a manual block placement), so a refusal cannot show that the occupancy is
    /// not the train. CTC says so instead of guessing either way.
    /// </summary>
    public static IReadOnlyList<TrackingEvent> ApplyDispatchStage(CtcSystemState state, DispatchedTrainState train, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(train);

        var events = new List<TrackingEvent>();
        var context = new Context(state, nowUtc, events);
        var tracking = train.LocationTracking;
        if (train.DispatchRequest is not { IsRouteUpdate: false } dispatch || state.FindBlock(train.CurrentBlockId) is not { } start)
        {
            return events;
        }

        string name = TrainIds.DisplayName(train.TrainId);
        if (dispatch.Stage == TrainDispatchStage.Rejected && train.CurrentBlockOccupancyObserved
            && train.ActiveRouteIndex == 0 && tracking.LastAdvance is null && tracking.State == TrainTrackingState.Tracking)
        {
            SetState(context, train, TrainTrackingState.Tracking,
                $"{name} is tracked at its start block {start.BlockId} from its occupancy, but the Track Model reported its dispatch refused or withdrawn ({dispatch.StageDetail}). "
                + "That also happens when a train is placed by hand, so CTC cannot tell whether the occupancy is the train or a failure of the block.",
                null);
            return events;
        }

        if (!train.CurrentBlockOccupancyObserved && tracking.Pending is { Kind: PendingObservationKind.Placement, CompetingTrainIds.Count: 0 }
            && dispatch.Stage is TrainDispatchStage.Placed or TrainDispatchStage.ActivationRequested
            && start.Occupancy == OccupancyState.Occupied)
        {
            Detect(context, train, start, $"{name} detected at its start block {start.BlockId}: it was occupied, and the Track Model has now reported the placement.");
        }

        return events;
    }

    /// <summary>
    /// Wall-time pass (with the block freshness check): a tracked train whose current block went stale becomes
    /// Uncertain, and Lost once it has stayed stale for <see cref="LostAfterStaleFeedback"/>.
    /// </summary>
    public static IReadOnlyList<TrackingEvent> RefreshFeedbackFreshness(CtcSystemState state, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(state);

        var events = new List<TrackingEvent>();
        var context = new Context(state, nowUtc, events);
        foreach (var train in state.DispatchedTrains)
        {
            var tracking = train.LocationTracking;

            // CTC can no longer say the block the train advanced from stayed occupied: that advance is never undone.
            if (tracking.LastAdvance is { FromBlockContinuouslyOccupied: true } undo && state.FindBlock(undo.FromBlockId) is { IsStatusStale: true })
            {
                undo.FromBlockContinuouslyOccupied = false;
            }

            if (!train.CurrentBlockOccupancyObserved || state.FindBlock(train.CurrentBlockId) is not { } block)
            {
                continue;
            }

            if (!block.IsStatusStale)
            {
                continue;
            }

            string name = TrainIds.DisplayName(train.TrainId);
            if (tracking.FeedbackStaleSinceUtc is null)
            {
                tracking.FeedbackStaleSinceUtc = nowUtc;
                if (tracking.State != TrainTrackingState.Lost)
                {
                    SetState(context, train, TrainTrackingState.Uncertain,
                        $"Track feedback for {name}'s block {block.BlockId} is stale; {block.BlockId} is only its last known location.", tracking.Pending);
                }
            }
            else if (tracking.State != TrainTrackingState.Lost && nowUtc - tracking.FeedbackStaleSinceUtc >= LostAfterStaleFeedback)
            {
                SetState(context, train, TrainTrackingState.Lost,
                    $"Tracking lost: no fresh track feedback for {block.BlockId} for {LostAfterStaleFeedback.TotalSeconds:0} s. {block.BlockId} is only {name}'s last known location; CTC holds no movement request for it until feedback resumes.",
                    tracking.Pending);
            }
        }

        return events;
    }

    /// <summary>The block after the train's current block on its active route, or null at the end of it.</summary>
    public static string? NextBlockId(DispatchedTrainState train)
    {
        ArgumentNullException.ThrowIfNull(train);

        int next = train.ActiveRouteIndex + 1;
        return HasValidActiveRoute(train) && next < train.ActiveRouteBlockIds.Count ? train.ActiveRouteBlockIds[next] : null;
    }

    // ---- Entries ----

    private enum EntryOutcome { Unexplained, Advanced, Other }

    private enum Support { Supported, Unavailable, Contradicted }

    private enum Timing { Plausible, Unknown, Implausible }

    private sealed record Candidate(DispatchedTrainState Train, PendingObservationKind Kind, int RouteIndex);

    private static EntryOutcome EvaluateEntry(Context context, OccupancyObservation observation)
    {
        var block = observation.Block;
        if (block.Occupancy != OccupancyState.Occupied || context.LineOf(block) is not { } line)
        {
            return EntryOutcome.Other;
        }

        var trains = context.State.DispatchedTrains.Where(train => train.LineId == line.LineId && HasValidActiveRoute(train)).ToList();
        var candidates = new List<Candidate>();
        var excluded = new List<(Candidate Candidate, string SwitchBlockId)>();
        foreach (var train in trains)
        {
            if (!train.CurrentBlockOccupancyObserved && train.CurrentBlockId == block.BlockId)
            {
                candidates.Add(new Candidate(train, PendingObservationKind.Placement, train.ActiveRouteIndex));
            }
            else if (train.CurrentBlockOccupancyObserved && NextBlockId(train) == block.BlockId)
            {
                var advance = new Candidate(train, PendingObservationKind.Advance, train.ActiveRouteIndex + 1);
                if (SwitchExcludes(context, train.CurrentBlockId, block.BlockId) is { } switchBlock)
                {
                    excluded.Add((advance, switchBlock));
                    continue;
                }

                candidates.Add(advance);
            }
        }

        if (candidates.Count == 0 && excluded.Count == 1)
        {
            // Only one train could explain it, but the reported switch position says it cannot have got there. A
            // switch report can lag, so this is not a reason to drop the train: it is uncertain (or, if its own block
            // is already clear, it can only be in the block).
            var (only, switchBlockId) = excluded[0];
            return EvaluateAdvance(context, only.Train, block, only.RouteIndex, trailingCleared: false, observation.ReportedAtUtc, switchBlockId);
        }

        if (candidates.Count == 0)
        {
            if (excluded.Count > 1)
            {
                MarkAmbiguous(context, block, excluded.Select(entry => entry.Candidate).ToList());
                return EntryOutcome.Other;
            }

            return EntryOutcome.Unexplained;
        }

        if (candidates.Count > 1)
        {
            // Several trains could each explain it. A placement the dispatch lifecycle contradicts cannot.
            var plausible = candidates.Where(c => c.Kind == PendingObservationKind.Advance || PlacementSupport(c.Train) != Support.Contradicted).ToList();
            if (plausible.Count == 0)
            {
                // Only placements, every one contradicted by its dispatch: each is recorded as unattributed.
                foreach (var placement in candidates)
                {
                    EvaluatePlacement(context, placement.Train, block);
                }

                return EntryOutcome.Other;
            }

            if (plausible.Count > 1)
            {
                MarkAmbiguous(context, block, plausible);
                return EntryOutcome.Other;
            }

            candidates = plausible;
        }

        var candidate = candidates[0];
        return candidate.Kind == PendingObservationKind.Placement
            ? EvaluatePlacement(context, candidate.Train, block)
            : EvaluateAdvance(context, candidate.Train, block, candidate.RouteIndex, trailingCleared: false, observation.ReportedAtUtc);
    }

    private static EntryOutcome EvaluatePlacement(Context context, DispatchedTrainState train, CtcBlockState block)
    {
        string name = TrainIds.DisplayName(train.TrainId);
        switch (PlacementSupport(train))
        {
            case Support.Contradicted:
                const string why = "its dispatch had not reached the Track Controller yet, so no placement can have happened";
                SetState(context, train, TrainTrackingState.Uncertain,
                    $"Unexpected occupancy at {name}'s start block {block.BlockId}: {why}, so the occupancy is not attributed to it. The block stays occupied and unsafe; CTC waits for the placement to be confirmed.",
                    Pending(context, train, block.BlockId, train.ActiveRouteIndex, PendingObservationKind.Placement, why, []));
                return EntryOutcome.Other;

            default:
                string note = train.DispatchRequest?.Stage switch
                {
                    TrainDispatchStage.Placed => "; the Track Model reported the placement",
                    TrainDispatchStage.ActivationRequested => "; Train Model activation was requested",
                    TrainDispatchStage.Rejected => $"; note: the Track Model reported the dispatch refused or withdrawn ({train.DispatchRequest.StageDetail}), as it also does for a train placed by hand, so this cannot be told apart from a failure of the block",
                    null when train.DispatchRequest is null => "; no dispatch lifecycle information",
                    _ => "; the Track Model has not confirmed the placement yet",
                };
                Detect(context, train, block, $"{name} detected at its start block {block.BlockId} (inferred from occupancy after its dispatch{note}).");
                return EntryOutcome.Other;
        }
    }

    private static Support PlacementSupport(DispatchedTrainState train) => train.DispatchRequest switch
    {
        null => Support.Unavailable,
        { Stage: TrainDispatchStage.Placed or TrainDispatchStage.ActivationRequested } => Support.Supported,
        { Delivery: not MovementRequestDelivery.Delivered, Stage: null } => Support.Contradicted,
        _ => Support.Unavailable,
    };

    /// <param name="switchConflictBlockId">A switch whose reported position is set away from <paramref name="block"/>; null when none.</param>
    private static EntryOutcome EvaluateAdvance(Context context, DispatchedTrainState train, CtcBlockState block, int routeIndex, bool trailingCleared, DateTimeOffset? entryEvaluatedAtUtc = null, string? switchConflictBlockId = null)
    {
        string name = TrainIds.DisplayName(train.TrainId);
        string from = train.CurrentBlockId;
        var current = context.State.FindBlock(from);
        string switchNote = switchConflictBlockId is null ? string.Empty : $" (although switch {switchConflictBlockId} is reported set away from it)";

        // A train cannot still be in a block that reports clear: the only place on its route it can be is B.
        if (trailingCleared || current?.Occupancy == OccupancyState.Clear)
        {
            Commit(context, train, block, routeIndex, $"Moved into {block.BlockId}: it became occupied and {from} is clear (sequential occupancy){switchNote}.");
            return EntryOutcome.Advanced;
        }

        // A second block in the same wayside report: the front would have crossed all of the block it just entered
        // between two reports. Even a grant cannot make that possible; only when it is physically possible (a fast
        // clock, a short block) is this the train rather than, e.g., a failure reported in the same evaluation.
        if (context.AdvancedInThisReport.Contains(train) && current is not null && JumpNote(context, train, current) is { } jump)
        {
            SetState(context, train, TrainTrackingState.Uncertain,
                $"Unexpected occupancy on next route block {block.BlockId}: {jump}. It may be a track fault; {name} is kept at {from} (last supported block) until more occupancy evidence arrives.",
                Pending(context, train, block.BlockId, routeIndex, PendingObservationKind.Advance, jump, []));
            return EntryOutcome.Other;
        }

        if (switchConflictBlockId is not null)
        {
            string conflict = $"switch {switchConflictBlockId} is reported set away from {block.BlockId}, so the train cannot have entered it unless that report is out of date";
            SetState(context, train, TrainTrackingState.Uncertain,
                $"Unexpected occupancy on next route block {block.BlockId}: {conflict}. {name} is kept at {from} (last supported block) until more occupancy evidence arrives.",
                Pending(context, train, block.BlockId, routeIndex, PendingObservationKind.Advance, conflict, []));
            return EntryOutcome.Other;
        }

        var support = AuthoritySupport(context, train, block.BlockId, entryEvaluatedAtUtc);

        // Timing is weighed only when no wayside grant supports the move: CTC does not know where in its block the
        // train is, so a travel-time estimate never overrules the Track Controller's own authority into the block.
        var (timing, timingNote) = support == Support.Supported ? (Timing.Unknown, string.Empty) : TimingPlausibility(context, train, current);
        if (support != Support.Contradicted && timing != Timing.Implausible)
        {
            string basis = support == Support.Supported
                ? "the Track Controller's authority reached it"
                : HasReports(train)
                    ? "the wayside's decision on the current request has not arrived yet, so the occupancy sequence supports it"
                    : "no wayside authorization report is available, so only the occupancy sequence supports it";
            Commit(context, train, block, routeIndex, $"Normal sequential occupancy transition into {block.BlockId} ({basis}).");
            return EntryOutcome.Advanced;
        }

        string reason = support == Support.Contradicted
            ? $"the Track Controller's latest decision did not give it authority reaching {block.BlockId}"
            : timingNote;
        SetState(context, train, TrainTrackingState.Uncertain,
            $"Unexpected occupancy on next route block {block.BlockId}: {reason}. It may be a track fault or the train; {name} is kept at {from} (last supported block) until more occupancy evidence arrives.",
            Pending(context, train, block.BlockId, routeIndex, PendingObservationKind.Advance, reason, []));
        return EntryOutcome.Other;
    }

    /// <summary>
    /// What the wayside's authorization decisions say about the train moving into <paramref name="blockId"/>:
    /// <list type="bullet">
    ///   <item>Supported: the latest decision made before the occupancy change on one of its requests was a recent
    ///   grant reaching into the block, or the Track Controller promoted the train's prepared successor for the block
    ///   (it does so only from a grant covering it). An earlier grant the wayside has since withdrawn counts for nothing.</item>
    ///   <item>Contradicted: the wayside had already decided on the request the train holds now, before this report,
    ///   and that decision did not reach the block (or the train holds no request at all while the wayside reports
    ///   on it).</item>
    ///   <item>Unavailable: no such decision yet (no wayside reports, or the decision on the current request has not
    ///   arrived: a delayed report never counts against a movement). Decisions evaluated in the same report as the
    ///   occupancy are consequences of it, not evidence about it.</item>
    /// </list>
    /// </summary>
    private static Support AuthoritySupport(Context context, DispatchedTrainState train, string blockId, DateTimeOffset? entryEvaluatedAtUtc)
    {
        var tracking = train.LocationTracking;
        if (!tracking.HasWaysideAuthorizationReports)
        {
            return Support.Unavailable;
        }

        var clock = context.State.TrackingClock;
        bool MadeBeforeEntry(AuthorityEvidence evidence) =>
            entryEvaluatedAtUtc is { } entry && evidence.EvaluatedAtUtc is { } evaluated ? evaluated < entry : evidence.Report < clock.Report;

        // The Track Controller promoting the train's prepared successor for B states the transition itself.
        if (tracking.AuthorityHistory.Any(evidence => evidence.TargetBlockId == blockId && evidence.SupersededRequestId.Length > 0))
        {
            return Support.Supported;
        }

        // Otherwise only the latest decision on each request made BEFORE the occupancy change counts: a grant the
        // wayside withdrew or shortened afterwards (e.g. because of a fault ahead) no longer supports anything, and a
        // decision evaluated together with the occupancy is a consequence of it. A grant ages out of the window too.
        foreach (var latest in tracking.AuthorityHistory.Where(MadeBeforeEntry).GroupBy(evidence => evidence.RequestId).Select(group => group.Last()))
        {
            TimeSpan wallAge = context.NowUtc - latest.ReceivedAtUtc;
            bool recent = wallAge <= AuthorityEvidenceWallWindow
                || (latest.ClockEpoch == clock.Epoch && clock.Now - latest.SimTime <= AuthorityEvidenceSimWindow && wallAge <= AuthorityEvidenceMaxWallAge);
            if (recent && latest.IsGrant && latest.TargetBlockId != blockId && latest.ReachedBlockIds.Contains(blockId))
            {
                return Support.Supported;
            }
        }

        if (train.MovementRequest is not { } current)
        {
            return Support.Contradicted;
        }

        // The latest decision on the request the train holds, made before the occupancy change: by wayside evaluation
        // time when both carry one (a wayside may send one evaluation's statuses one by one), otherwise by report.
        var decided = tracking.AuthorityHistory.LastOrDefault(evidence => evidence.RequestId == current.RequestId && MadeBeforeEntry(evidence));
        return decided is null ? Support.Unavailable : Support.Contradicted;
    }

    /// <summary>
    /// Whether the train could have crossed its current block in the simulation time since CTC committed it
    /// there. Unknown when that time is unknown (start block, recovery, clock change) or no simulation time passed.
    /// </summary>
    private static (Timing Timing, string Note) TimingPlausibility(Context context, DispatchedTrainState train, CtcBlockState? current)
    {
        var tracking = train.LocationTracking;
        var clock = context.State.TrackingClock;
        if (current is null || current.LengthMeters <= 0 || tracking.EnteredCurrentBlockAtSimTime is not { } entered
            || tracking.EnteredCurrentBlockClockEpoch != clock.Epoch)
        {
            return (Timing.Unknown, string.Empty);
        }

        double elapsed = (clock.Now - entered).TotalSeconds;
        if (elapsed <= 0)
        {
            return (Timing.Unknown, string.Empty);
        }

        double fastest = Math.Max(UnitConversion.KilometersPerHourToMetersPerSecond(current.SpeedLimitKilometersPerHour), train.SuggestedSpeedMetersPerSecond);
        foreach (var evidence in tracking.AuthorityHistory)
        {
            fastest = Math.Max(fastest, evidence.AuthorizedSpeedMetersPerSecond);
        }

        if (fastest <= 0)
        {
            return (Timing.Unknown, string.Empty);
        }

        double minimum = current.LengthMeters / (fastest * SpeedMargin);
        double allowance = ObservationLatencyWallSeconds * Math.Max(1.0, clock.EstimatedRate) + 0.5;
        return elapsed + allowance < minimum
            ? (Timing.Implausible, $"it became occupied {elapsed:0.0} s after the train entered {current.BlockId}, sooner than it could cross {current.BlockId} ({current.LengthMeters:0} m) at any permitted speed")
            : (Timing.Plausible, string.Empty);
    }

    /// <summary>
    /// Why the train cannot have crossed all of <paramref name="current"/> (which CTC committed it to in this same
    /// report) since the previous wayside report; null when it can (at the fastest permitted speed, with the
    /// simulation rate and observation latency allowed for).
    /// </summary>
    private static string? JumpNote(Context context, DispatchedTrainState train, CtcBlockState current)
    {
        var clock = context.State.TrackingClock;
        double fastest = Math.Max(UnitConversion.KilometersPerHourToMetersPerSecond(current.SpeedLimitKilometersPerHour), train.SuggestedSpeedMetersPerSecond);
        foreach (var evidence in train.LocationTracking.AuthorityHistory)
        {
            fastest = Math.Max(fastest, evidence.AuthorizedSpeedMetersPerSecond);
        }

        if (fastest <= 0 || current.LengthMeters <= 0)
        {
            return null;
        }

        double interval = clock.PreviousReportAtUtc is { } previous ? Math.Max(0, (context.NowUtc - previous).TotalSeconds) : 0;
        double reach = fastest * SpeedMargin * (interval + ObservationLatencyWallSeconds) * Math.Max(1.0, clock.EstimatedRate);
        return current.LengthMeters > reach
            ? $"it was reported occupied together with the train entering {current.BlockId}, but no train crosses {current.BlockId} ({current.LengthMeters:0} m) between two wayside reports"
            : null;
    }

    /// <summary>The switch block whose reported position physically prevents a move from <paramref name="from"/> to <paramref name="to"/>; null if none does.</summary>
    private static string? SwitchExcludes(Context context, string from, string to)
    {
        static bool SetAway(CtcBlockState switchBlock, string leg) =>
            switchBlock.HasSwitch && switchBlock.Switch != SwitchPosition.Unknown && !switchBlock.IsStatusStale
            && (switchBlock.NormalNextBlockId == leg || switchBlock.ReverseNextBlockId == leg)
            && (switchBlock.Switch == SwitchPosition.Normal ? switchBlock.NormalNextBlockId : switchBlock.ReverseNextBlockId) != leg;

        if (context.State.FindBlock(from) is { } fromBlock && SetAway(fromBlock, to))
        {
            return fromBlock.BlockId;
        }

        return context.State.FindBlock(to) is { } toBlock && SetAway(toBlock, from) ? toBlock.BlockId : null;
    }

    private static void MarkAmbiguous(Context context, CtcBlockState block, IReadOnlyList<Candidate> candidates)
    {
        // Ordered by train ID only so the message is stable; no train is preferred.
        var ordered = candidates.OrderBy(c => c.Train.TrainId, StringComparer.Ordinal).ToList();
        string names = string.Join(" or ", ordered.Select(c => TrainIds.DisplayName(c.Train.TrainId)));
        foreach (var candidate in ordered)
        {
            var others = ordered.Where(c => c != candidate).Select(c => c.Train.TrainId).ToList();
            string reason = $"multiple trains could explain the occupancy of {block.BlockId} ({names})";
            string where = candidate.Kind == PendingObservationKind.Placement
                ? $"it is still awaiting placement at {candidate.Train.CurrentBlockId}"
                : $"it is kept at {candidate.Train.CurrentBlockId} (last supported block)";
            SetState(context, candidate.Train, TrainTrackingState.Uncertain,
                $"Block {block.BlockId} became occupied, but {reason}; {where} until more occupancy evidence resolves it.",
                Pending(context, candidate.Train, block.BlockId, candidate.RouteIndex, candidate.Kind, reason, others));
        }

        context.Events.Add(new TrackingEvent(
            TrackingEventKind.Ambiguous,
            null,
            block.BlockId,
            $"Block {block.BlockId} became occupied, but it could be {names}; no train location was changed.",
            ordered.Select(c => c.Train).ToList()));
    }

    // ---- Clearances ----

    private static void EvaluateClearance(Context context, OccupancyObservation observation)
    {
        var block = observation.Block;
        if (block.Occupancy != OccupancyState.Clear || context.LineOf(block) is not { } line)
        {
            return;
        }

        foreach (var train in context.State.DispatchedTrains.Where(t => t.LineId == line.LineId).ToList())
        {
            var tracking = train.LocationTracking;
            string name = TrainIds.DisplayName(train.TrainId);

            if (tracking.Pending is { } pending)
            {
                var pendingBlock = context.State.FindBlock(pending.BlockId);
                if (pending.Kind == PendingObservationKind.Advance && block.BlockId == train.CurrentBlockId
                    && pendingBlock?.Occupancy == OccupancyState.Occupied && HasValidActiveRoute(train) && NextBlockId(train) == pending.BlockId)
                {
                    // The train left its block; the only place on its route it can be is the pending block.
                    string from = train.CurrentBlockId;
                    var competitors = pending.CompetingTrainIds;
                    Commit(context, train, pendingBlock, train.ActiveRouteIndex + 1,
                        $"Tracking recovered: {from} cleared while {pendingBlock.BlockId} stayed occupied, so {name} moved into {pendingBlock.BlockId}.");
                    ReleaseCompetitors(context, competitors, pendingBlock.BlockId, train);
                    continue;
                }

                if (block.BlockId == pending.BlockId)
                {
                    // The unexplained occupancy went away without the train moving on.
                    var own = context.State.FindBlock(train.CurrentBlockId);
                    if (pending.Kind == PendingObservationKind.Placement)
                    {
                        SetState(context, train, TrainTrackingState.AwaitingPlacement,
                            $"The unattributed occupancy of {name}'s start block {block.BlockId} cleared; it is awaiting placement.", null);
                    }
                    else
                    {
                        tracking.RequiresFreshMovementRequest = true;
                        SetState(context, train, own?.Occupancy == OccupancyState.Occupied ? TrainTrackingState.Tracking : TrainTrackingState.Uncertain,
                            own?.Occupancy == OccupancyState.Occupied
                                ? $"Tracking recovered: the unexpected occupancy of {block.BlockId} cleared while {train.CurrentBlockId} stayed occupied, so {name} is still at {train.CurrentBlockId}."
                                : $"The unexpected occupancy of {block.BlockId} cleared, but {train.CurrentBlockId} is not occupied either; {train.CurrentBlockId} is only {name}'s last supported block.",
                            null);
                    }

                    continue;
                }
            }

            if (!train.CurrentBlockOccupancyObserved)
            {
                continue;
            }

            if (tracking.LastAdvance is { } undo && block.BlockId == undo.FromBlockId)
            {
                // Its rear left the block it advanced from: the advance is corroborated and is never undone now.
                tracking.LastAdvance = null;
                continue;
            }

            if (block.BlockId == train.CurrentBlockId)
            {
                EvaluateCurrentBlockCleared(context, train, block);
            }
        }
    }

    private static void EvaluateCurrentBlockCleared(Context context, DispatchedTrainState train, CtcBlockState block)
    {
        var tracking = train.LocationTracking;
        string name = TrainIds.DisplayName(train.TrainId);
        string? nextId = NextBlockId(train);
        var next = nextId is null ? null : context.State.FindBlock(nextId);

        if (tracking.LastAdvance is { FromBlockContinuouslyOccupied: true } undo
            && context.State.FindBlock(undo.FromBlockId) is { Occupancy: OccupancyState.Occupied, IsStatusStale: false })
        {
            if (next is { Occupancy: OccupancyState.Clear, IsStatusStale: false })
            {
                Correct(context, train, undo,
                    $"Tracking corrected: {block.BlockId} cleared while {undo.FromBlockId} (the block {name} came from) stayed occupied and {next.BlockId} stayed clear, so the occupancy of {block.BlockId} was not this train (e.g. a track fault that cleared). {name} is back at {undo.FromBlockId}.");
                return;
            }

            if (train.Phase != TrainMovementPhase.Completed)
            {
                SetState(context, train, TrainTrackingState.Uncertain,
                    $"{block.BlockId} cleared while {undo.FromBlockId} (the block {name} came from) stayed occupied{(next is null ? ", at the end of its route" : $" and {next.BlockId} is {next.Occupancy}")}: CTC cannot tell whether {name} is in {undo.FromBlockId} or moved on. {block.BlockId} is only its last supported block.",
                    null);
                return;
            }
        }

        // A missed or out-of-order entry: the train left its block and its next block is already occupied.
        if (next is { Occupancy: OccupancyState.Occupied } && tracking.State != TrainTrackingState.Lost
            && !context.State.DispatchedTrains.Any(other => other != train && other.LineId == train.LineId
                && (other.CurrentBlockId == next.BlockId || NextBlockId(other) == next.BlockId)))
        {
            EvaluateAdvance(context, train, next, train.ActiveRouteIndex + 1, trailingCleared: true,
                switchConflictBlockId: SwitchExcludes(context, train.CurrentBlockId, next.BlockId));
        }
    }

    private static void ReleaseCompetitors(Context context, IReadOnlyList<string> competitorIds, string blockId, DispatchedTrainState owner)
    {
        foreach (string id in competitorIds)
        {
            if (context.State.FindDispatchedTrain(id) is { } other && other.LocationTracking.Pending?.BlockId == blockId)
            {
                bool placed = other.CurrentBlockOccupancyObserved;
                SetState(context, other, placed ? TrainTrackingState.Tracking : TrainTrackingState.AwaitingPlacement,
                    $"The occupancy of {blockId} was resolved as {TrainIds.DisplayName(owner.TrainId)}; {TrainIds.DisplayName(other.TrainId)} is {(placed ? $"tracked at {other.CurrentBlockId}" : $"awaiting placement at {other.CurrentBlockId}")}.",
                    null);
            }
        }
    }

    // ---- Fresh feedback after staleness ----

    private static void ReconcileFreshFeedback(Context context, CtcBlockState block)
    {
        if (block.IsStatusStale)
        {
            return;
        }

        foreach (var train in context.State.DispatchedTrains)
        {
            var tracking = train.LocationTracking;
            if (tracking.FeedbackStaleSinceUtc is null || train.CurrentBlockId != block.BlockId)
            {
                continue;
            }

            tracking.FeedbackStaleSinceUtc = null;
            if (tracking.Pending is not null || tracking.State == TrainTrackingState.Tracking)
            {
                continue;
            }

            string name = TrainIds.DisplayName(train.TrainId);
            if (block.Occupancy == OccupancyState.Occupied)
            {
                tracking.EnteredCurrentBlockAtSimTime = null; // CTC cannot tell when it got there
                SetState(context, train, TrainTrackingState.Tracking,
                    $"Tracking recovered: fresh track feedback shows {block.BlockId} occupied again, where {name} was last tracked.", null);
            }
            else
            {
                SetState(context, train, TrainTrackingState.Uncertain,
                    $"Track feedback for {block.BlockId} resumed, but it is not occupied; {block.BlockId} is only {name}'s last known location until occupancy shows where it is.", null);
            }
        }
    }

    // ---- State changes ----

    private static void Detect(Context context, DispatchedTrainState train, CtcBlockState block, string message)
    {
        var tracking = train.LocationTracking;
        train.CurrentBlockOccupancyObserved = true;
        tracking.EnteredCurrentBlockAtSimTime = null; // where in the block it was placed is unknown
        tracking.EnteredCurrentBlockClockEpoch = context.State.TrackingClock.Epoch;
        var competitors = tracking.Pending?.CompetingTrainIds ?? [];
        SetState(context, train, TrainTrackingState.Tracking, message, null, raise: false);
        context.Events.Add(TrackingEvent.For(TrackingEventKind.Detected, train, block.BlockId, message));
        ReleaseCompetitors(context, competitors, block.BlockId, train);
    }

    private static void Commit(Context context, DispatchedTrainState train, CtcBlockState block, int routeIndex, string explanation)
    {
        var tracking = train.LocationTracking;
        tracking.LastAdvance = new AdvanceUndoRecord(train);
        tracking.RequiresFreshMovementRequest = false; // the normal handoff applies from here
        train.PreviousBlockId = train.CurrentBlockId;
        train.CurrentBlockId = block.BlockId;
        train.ActiveRouteIndex = routeIndex;
        train.CurrentBlockOccupancyObserved = true;
        context.AdvancedInThisReport.Add(train);
        tracking.EnteredCurrentBlockAtSimTime = context.State.TrackingClock.Now;
        tracking.EnteredCurrentBlockClockEpoch = context.State.TrackingClock.Epoch;
        bool wasTracking = tracking.State == TrainTrackingState.Tracking;
        SetState(context, train, TrainTrackingState.Tracking, explanation, null, raise: !wasTracking);
        context.Events.Add(TrackingEvent.For(TrackingEventKind.Advanced, train, block.BlockId, explanation));
    }

    private static void Correct(Context context, DispatchedTrainState train, AdvanceUndoRecord undo, string explanation)
    {
        var tracking = train.LocationTracking;
        train.CurrentBlockId = undo.FromBlockId;
        train.ActiveRouteIndex = undo.FromRouteIndex;
        train.PreviousBlockId = undo.FromPreviousBlockId;
        train.Phase = undo.Phase;
        train.ActualArrivalTime = undo.ActualArrivalTime;
        train.IsLegSuggestionPending = undo.IsLegSuggestionPending;
        train.Stops.Clear();
        foreach (var stop in undo.Stops)
        {
            train.Stops.Add(stop);
        }

        tracking.EnteredCurrentBlockAtSimTime = undo.FromEnteredAtSimTime;
        tracking.EnteredCurrentBlockClockEpoch = undo.FromEnteredClockEpoch;
        tracking.LastAdvance = null;
        tracking.RequiresFreshMovementRequest = true;
        SetState(context, train, TrainTrackingState.Tracking, explanation, null, raise: false);
        context.Events.Add(TrackingEvent.For(TrackingEventKind.Corrected, train, undo.FromBlockId, explanation));
    }

    private static PendingOccupancyObservation Pending(Context context, DispatchedTrainState train, string blockId, int routeIndex, PendingObservationKind kind, string reason, IReadOnlyList<string> competitors) =>
        train.LocationTracking.Pending is { } existing && existing.BlockId == blockId && existing.Kind == kind && existing.CompetingTrainIds.SequenceEqual(competitors)
            ? existing
            : new PendingOccupancyObservation(blockId, routeIndex, kind, reason, context.State.TrackingClock.Now, context.NowUtc, competitors);

    private static void SetState(Context context, DispatchedTrainState train, TrainTrackingState state, string explanation, PendingOccupancyObservation? pending, bool raise = true)
    {
        var tracking = train.LocationTracking;
        bool changed = tracking.State != state || tracking.Explanation != explanation || !Equals(tracking.Pending, pending);
        tracking.State = state;
        tracking.Explanation = explanation;
        tracking.Pending = pending;
        if (state == TrainTrackingState.Tracking)
        {
            tracking.HeldMovementReason = string.Empty;
        }

        if (!changed)
        {
            return;
        }

        tracking.ChangedAtUtc = context.NowUtc;
        if (raise)
        {
            context.Events.Add(TrackingEvent.For(TrackingEventKind.StatusChanged, train, train.CurrentBlockId, explanation));
        }
    }

    private static bool HasReports(DispatchedTrainState train) => train.LocationTracking.HasWaysideAuthorizationReports;

    private static bool HasValidActiveRoute(DispatchedTrainState train) =>
        !string.IsNullOrEmpty(train.CurrentBlockId)
        && train.ActiveRouteIndex >= 0
        && train.ActiveRouteIndex < train.ActiveRouteBlockIds.Count
        && train.ActiveRouteBlockIds[train.ActiveRouteIndex] == train.CurrentBlockId;

    /// <summary>Per-evaluation lookups and the event list.</summary>
    private sealed class Context(CtcSystemState state, DateTimeOffset nowUtc, List<TrackingEvent> events)
    {
        private readonly Dictionary<CtcBlockState, CtcLineState?> _lines = new Dictionary<CtcBlockState, CtcLineState?>();

        public CtcSystemState State { get; } = state;

        public DateTimeOffset NowUtc { get; } = nowUtc;

        public List<TrackingEvent> Events { get; } = events;

        /// <summary>Trains CTC committed one block forward in this evaluation.</summary>
        public HashSet<DispatchedTrainState> AdvancedInThisReport { get; } = new HashSet<DispatchedTrainState>();

        public CtcLineState? LineOf(CtcBlockState block)
        {
            if (!_lines.TryGetValue(block, out var line))
            {
                line = State.Lines.FirstOrDefault(candidate => candidate.Blocks.Contains(block));
                _lines[block] = line;
            }

            return line;
        }
    }
}
