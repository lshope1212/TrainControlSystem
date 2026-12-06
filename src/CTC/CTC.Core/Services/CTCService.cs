using CTC.Core.Dispatching;
using CTC.Core.Exceptions;
using CTC.Core.Interfaces;
using CTC.Core.Models;
using CTC.Core.Routing;
using CTC.Core.Scheduling;
using CTC.Core.Tracking;
using TrainControl.Common.Validation;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace CTC.Core.Services;

/// <summary>
/// CTC office service. Maps shared contract messages into <see cref="CtcSystemState"/>
/// and builds outbound contract messages. Transmission is delegated to an injected
/// <see cref="IMessageSender"/>; this class knows nothing about the transport.
/// In <see cref="CtcOperatingMode.Automatic"/> mode queued trains are released when the shared time reaches
/// their departure (see <see cref="SetSystemTimeAsync"/>); in <see cref="CtcOperatingMode.Manual"/> mode those
/// releases are suspended and the dispatcher starts trains explicitly (<see cref="DispatchTrainManuallyAsync"/>),
/// through the same release and physical dispatch path. Speed and
/// authority rules live in <see cref="SpeedPlanner"/> and <see cref="AuthorityManager"/>,
/// routing in <see cref="RouteManager"/>, train location inference in
/// <see cref="TrainLocationTracker"/>, movement-plan timing (stops, dwell) in
/// <see cref="MovementPlanner"/>, the movement requests held at the Track Controller in
/// <see cref="MovementRequestCoordinator"/>, and physical dispatch in <see cref="TrainDispatchCoordinator"/>.
/// </summary>
/// <remarks>
/// <para>
/// Responsibilities are split deliberately. CTC decides WHEN a train is released and proposes its
/// route, speed and authority. The Track Controller validates every movement against occupancy,
/// equipment, maintenance and territory and is the final authority; CTC reports its acknowledgement
/// and actual authorization separately from transport delivery. At release CTC sends a physical
/// dispatch (<see cref="TrainDispatchRequestMessage"/>) to the Track Controller, which forwards it to the
/// Track Model; the Track Model places the train and has the Train Model activate it. CTC never talks to
/// the Train Model or the Train Controller. A released train stays
/// <see cref="TrainReleaseStatus.AwaitingPlacement"/>, with its dispatch retried until it settles, until
/// its start block reports occupied: delivery or acceptance of the dispatch is never reported as a
/// physical release.
/// </para>
/// <para>
/// A movement's speed and fixed authority end are decided when the movement starts: at release,
/// when a train departs a stop, and when the dispatcher re-plans a released train. Moving from
/// block to block re-expresses the same authority end from the new block (with a new request ID)
/// but never extends it.
/// </para>
/// <para>
/// Async methods resume on the caller's synchronization context, so when called from the
/// UI thread every state change also happens on the UI thread.
/// </para>
/// </remarks>
public class CTCService : ICTCService
{
    /// <summary>
    /// Wall time after which a live wayside status that was not refreshed is treated as stale
    /// (Unknown). The Track Controller reports every block about twice a second.
    /// </summary>
    public static readonly TimeSpan BlockStatusStaleAfter = TimeSpan.FromSeconds(3);

    private readonly IMessageSender _messageSender;
    private readonly TimeProvider _clock;
    private readonly MovementRequestCoordinator _movements;
    private readonly TrainDispatchCoordinator _dispatches;

    // Trains whose next movement is being started right now (see AdvanceMovementPlansAsync). Replaced, not
    // cleared, by a system reset: an operation from before the reset removes its entry from the set it
    // added it to, so it can never release a reservation held by a new train that reuses the train ID.
    private HashSet<string> _movementsInFlight = new HashSet<string>();

    // Train IDs of manual dispatches being made right now (see DispatchTrainManuallyAsync); replaced by a reset as above.
    private HashSet<string> _manualDispatchesInFlight = new HashSet<string>(StringComparer.Ordinal);

    // The current simulation run. Every asynchronous operation runs under it (see BeginOperation); a system
    // reset cancels it and starts a new one, so nothing begun before the reset can change the new run.
    private OperationRun _run = new OperationRun();

    /// <summary>How long a reset waits for operations begun before it to stop.</summary>
    public static readonly TimeSpan ResetDrainTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Wall time before a yard return the Track Model refused is planned (and sent) again.</summary>
    public static readonly TimeSpan YardReturnRetryDelay = TimeSpan.FromSeconds(10);

    public CTCService(IMessageSender messageSender)
        : this(messageSender, null)
    {
    }

    /// <param name="clock">Wall clock for status freshness and request renewal; the system clock by default.</param>
    /// <param name="requestRenewalInterval">Wall time between movement request renewals; see <see cref="MovementRequestCoordinator.DefaultRenewalInterval"/>.</param>
    public CTCService(IMessageSender messageSender, TimeProvider? clock, TimeSpan? requestRenewalInterval = null)
    {
        _messageSender = messageSender ?? throw new ArgumentNullException(nameof(messageSender));
        _clock = clock ?? TimeProvider.System;
        _movements = new MovementRequestCoordinator(messageSender, _clock, requestRenewalInterval);
        _movements.RequestChanged += (train, message) =>
            OnStateChanged(CtcStateChangeKind.MovementRequestUpdated, train.MovementRequest?.Plan.TargetBlockId ?? train.CurrentBlockId, train.TrainId, message);
        _dispatches = new TrainDispatchCoordinator(messageSender, _clock, requestRenewalInterval);
        _dispatches.RequestChanged += (train, message) =>
            OnStateChanged(CtcStateChangeKind.TrainDispatchRequestUpdated, train.DispatchRequest?.Plan.StartBlockId ?? train.CurrentBlockId, train.TrainId, message);
    }

    public CtcSystemState State { get; } = new CtcSystemState();

    /// <inheritdoc />
    public void ResetOperations() => ResetCore(resetId: null);

    /// <inheritdoc />
    public async Task ResetOperationsAsync(long? resetId = null, CancellationToken cancellationToken = default)
    {
        var previous = ResetCore(resetId);
        try
        {
            // Operations begun before the reset were cancelled; wait until each one has unwound, so none
            // of their sends can reach the Track Controller after CTC confirms its reset.
            await previous.Drained.WaitAsync(ResetDrainTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            // They are cancelled and isolated from the new run anyway; only their unwinding is late.
            OnStateChanged(CtcStateChangeKind.SystemResetStatus, message: "System reset: an operation from before the reset is still unwinding; it was cancelled and can no longer change CTC's state.");
        }
    }

    /// <summary>
    /// The local reset. Returns the run it ended, whose <see cref="OperationRun.Drained"/> completes once
    /// every operation begun in it has stopped.
    /// </summary>
    private OperationRun ResetCore(long? resetId)
    {
        var previous = EndRun();
        int trains = State.DispatchedTrains.Count;
        int queued = State.DispatchQueue.Count;

        // The trains (on the track and awaiting placement) take their movement requests, prepared
        // successors, pending cancellations, dispatch and route update requests and location history with them.
        State.DispatchedTrains.Clear();
        State.DispatchQueue.Clear();
        State.ScheduledTrains.Clear();

        // Pending yard returns and retirements went with the trains; the Track Controller restarts with no
        // request, so retired trains' outstanding cancellations are moot, and the retirement history starts over.
        State.RetiredTrainCancellations.Clear();
        State.RetiredTrains.Clear();
        State.OperatingMode = CtcOperatingMode.Automatic;

        // Tracking history lives on the trains (gone now); the clock epoch changes so no elapsed time spans the reset.
        State.TrackingClock.Reset();

        foreach (var line in State.Lines)
        {
            // The Track Model's run ends with this reset: snapshots of it still in flight must not repopulate the zeros.
            RetireTicketSalesRun(line.TicketSalesRunId);
            line.TicketSalesRunId = string.Empty;
            line.TicketSalesSequence = 0;
            line.TicketSalesPerHour = 0;
            line.StationTicketSalesPerHour.Clear();
            foreach (var block in line.Blocks)
            {
                ResetLiveStatus(block);
            }
        }

        // Every block stays Unknown, hence unsafe for a dispatch, until the Track Controller reports the reset track.
        State.SystemReset.IsAwaitingFreshTrackFeedback = true;
        if (resetId is { } id)
        {
            State.SystemReset.LocalResetId = id;
        }

        OnStateChanged(
            CtcStateChangeKind.SystemReset,
            message: $"System reset: CTC removed {trains} dispatched train(s) and {queued} queued train(s), the schedule and every pending request; Automatic Mode. Waiting for fresh track feedback.");
        return previous;
    }

    /// <summary>
    /// Ends the current run and starts a new one. The new run and new in-flight sets are installed FIRST and
    /// the old run cancelled after: any code of an old operation that runs from here on (even synchronously,
    /// inside Cancel) only sees its own, cancelled run.
    /// </summary>
    private OperationRun EndRun()
    {
        var previous = _run;
        _run = new OperationRun();
        _movementsInFlight = new HashSet<string>();
        _manualDispatchesInFlight = new HashSet<string>(StringComparer.Ordinal);
        previous.Cancel();
        return previous;
    }

    /// <summary>
    /// Back to "nothing known": the block's live wayside status, its occupancy history and CTC's pending
    /// requests for it. Not "clear": CTC never assumes the track is empty just because it was reset.
    /// </summary>
    private static void ResetLiveStatus(CtcBlockState block)
    {
        block.Occupancy = OccupancyState.Unknown;
        block.LastDefiniteOccupancy = null;
        block.Signal = SignalState.Unknown;
        block.Switch = SwitchPosition.Unknown;
        block.Crossing = CrossingState.Unknown;
        block.StatusReportedAtUtc = null;
        block.LiveStatusReceivedAtUtc = null;
        block.IsStatusStale = false;

        // The Track Controller restarts every territory with no maintenance closure.
        block.ConfirmedMaintenanceState = MaintenanceState.Open;
        block.RequestedMaintenanceState = MaintenanceState.Open;
        block.PendingMaintenanceRequestId = string.Empty;
        block.PendingSwitchRequestId = string.Empty;
    }

    /// <inheritdoc />
    public void ApplySystemResetStatus(SystemResetStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        var reset = State.SystemReset;

        // Every clock update repeats the latest report; an older reset's report never applies.
        if (reset.ResetId is { } known && status.ResetId < known)
        {
            return;
        }

        bool sameReset = reset.ResetId == status.ResetId;
        switch (status.Stage)
        {
            case SystemResetStage.InProgress:
                if (sameReset && reset.Phase == CtcSystemResetPhase.InProgress)
                {
                    // Progress within the same reset: only the module being waited for changes.
                    if (reset.Participant != status.Participant || reset.Detail != status.Detail)
                    {
                        reset.Participant = status.Participant;
                        reset.Detail = status.Detail;
                        OnStateChanged(CtcStateChangeKind.SystemResetStatus, message: $"System reset in progress: {status.Detail}");
                    }

                    return;
                }

                if (sameReset)
                {
                    return; // CTC already saw this reset finish; a late "in progress" changes nothing
                }

                reset.ResetId = status.ResetId;
                reset.Phase = CtcSystemResetPhase.InProgress;
                reset.Participant = status.Participant;
                reset.Detail = status.Detail;

                // Operations stop now: whatever is in flight is cancelled and can no longer change CTC's
                // state; the state itself is cleared when CTC's own ResetMessage arrives.
                EndRun();
                OnStateChanged(CtcStateChangeKind.SystemResetStatus, message: $"System reset in progress: {status.Detail} Dispatching is suspended.");
                return;

            case SystemResetStage.Completed:
                if (sameReset && reset.Phase == CtcSystemResetPhase.None)
                {
                    return; // a repeated report of a completion already applied
                }

                // CTC started after that reset had already finished: there is nothing to resume.
                bool wasTracking = sameReset || reset.Phase != CtcSystemResetPhase.None;
                reset.ResetId = status.ResetId;
                reset.Phase = CtcSystemResetPhase.None;
                reset.Participant = string.Empty;
                reset.Detail = status.Detail;
                if (wasTracking)
                {
                    OnStateChanged(
                        CtcStateChangeKind.SystemResetStatus,
                        message: reset.IsAwaitingFreshTrackFeedback
                            ? "System reset complete. Waiting for fresh track feedback from the Track Controller before any block is available."
                            : "System reset complete.");
                }

                return;

            case SystemResetStage.Failed:
                if (sameReset && reset.Phase == CtcSystemResetPhase.Failed)
                {
                    return;
                }

                reset.ResetId = status.ResetId;
                reset.Phase = CtcSystemResetPhase.Failed;
                reset.Participant = status.Participant;
                reset.Detail = status.Detail;
                OnStateChanged(CtcStateChangeKind.SystemResetStatus, message: $"System reset FAILED: {status.Detail} Dispatching stays suspended; press Reset System to retry.");
                return;
        }
    }

    /// <summary>
    /// Starts an asynchronous operation in the current run: its token is cancelled by a system reset, and
    /// <see cref="OperationScope.IsStale"/> tells it, after any await, that a reset happened meanwhile.
    /// </summary>
    private OperationScope BeginOperation(CancellationToken cancellationToken) => _run.Enter(cancellationToken);

    /// <exception cref="InvalidOperationException">A system reset is in progress or the last one failed.</exception>
    private void ThrowIfResetBlocksOperations()
    {
        if (State.SystemReset.BlockingReason is { } reason)
        {
            throw new InvalidOperationException(reason);
        }
    }

    public event EventHandler<CtcStateChangedEventArgs>? StateChanged;

    /// <summary>
    /// Brings CTC's territory in line with the layout, line by line (see
    /// <see cref="TrackLayoutReconciler"/>): an equivalent repeated layout changes nothing, and an
    /// incompatible change to a line with released trains is refused for that line.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A line or block ID is blank or duplicated (block IDs must be unique across all lines); nothing changed.
    /// </exception>
    public TrackLayoutSyncResult ApplyTrackLayout(TrackLayoutMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var result = TrackLayoutReconciler.Apply(State, message);

        if (result.Changed)
        {
            OnStateChanged(CtcStateChangeKind.TrackLayout, message: result.Summary);
        }

        if (result.DroppedScheduledTrainIds.Count > 0)
        {
            OnStateChanged(CtcStateChangeKind.Schedule, message: result.Summary);
            OnStateChanged(CtcStateChangeKind.DispatchQueue);
        }

        if (result.RejectedChanges.Count > 0)
        {
            OnStateChanged(CtcStateChangeKind.TrackLayoutRejected, message: string.Join(" ", result.RejectedChanges));
        }

        return result;
    }

    /// <summary>
    /// Records the Track Controller's latest report for a block, then lets
    /// <see cref="TrainLocationTracker"/> infer whether a dispatched train moved into it.
    /// The report never identifies a train; occupancy that no single train explains stays anonymous.
    /// Equivalent to a one-status <see cref="ApplyBlockStatuses"/>, except that a status that cannot be applied throws.
    /// </summary>
    /// <remarks>
    /// A live report (one with <see cref="BlockStatusMessage.ReportedAtUtc"/>) older than the one
    /// already applied for the block is a late duplicate and is ignored entirely. Repeated identical
    /// reports change nothing and raise no event. A report's movement decision is applied to the
    /// request it names; decisions for any other request ID are ignored.
    /// </remarks>
    /// <exception cref="ArgumentException">The block is unknown.</exception>
    public void ApplyBlockStatus(BlockStatusMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        GetBlock(message.BlockId);
        ApplyBlockStatuses([message]);
    }

    /// <summary>
    /// Applies one wayside report: every status (occupancy, equipment, maintenance) and every movement decision it
    /// carries first, then one train tracking evaluation over all of its occupancy changes, so the tracking sees
    /// the whole report (for example a block's occupancy together with the successor the Track Controller promoted
    /// for it) and never depends on the order of blocks inside it. Statuses keep their order otherwise; one that
    /// cannot be applied (an unknown block) is skipped and reported, and does not stop the others.
    /// </summary>
    /// <returns>A dispatcher-readable reason for every status that was not applied; empty when all were.</returns>
    public IReadOnlyList<string> ApplyBlockStatuses(IReadOnlyList<BlockStatusMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var rejected = new List<string>();

        // While the modules are being reset every report describes a track that is about to be (or was
        // just) reset: none is applied, so the blocks stay Unknown until the reset track is reported.
        if (State.SystemReset.Phase == CtcSystemResetPhase.InProgress)
        {
            return rejected;
        }

        var now = _clock.GetUtcNow();
        State.TrackingClock.BeginReport(now);
        var observations = new List<OccupancyObservation>();
        var authorized = new List<(string BlockId, DispatchedTrainState Train)>();
        foreach (var message in OrderChronologically(messages))
        {
            if (message is null || string.IsNullOrWhiteSpace(message.BlockId) || State.FindBlock(message.BlockId) is not { } block)
            {
                rejected.Add($"Unknown block '{message?.BlockId}'.");
                continue;
            }

            if (ApplyStatus(block, message, now) is { } observation)
            {
                observations.Add(observation);
            }

            // Movement decisions are recorded before tracking runs: a successor the Track Controller promoted
            // for a block arrives on that block's own status, as evidence for the transition into it.
            if (message.Movement is { } report && MovementRequestCoordinator.FindRequest(State, report.RequestId) is { Train: { } owner, Request: { } request }
                && request.Plan.TargetBlockId == block.BlockId && !request.IsRetired)
            {
                TrainLocationTracker.RecordAuthorization(State, owner, request, report, now, message.ReportedAtUtc);
            }

            if (_movements.ApplyAuthorization(State, block.BlockId, message.Movement, message.ReportedAtUtc is not null) is { } train)
            {
                authorized.Add((block.BlockId, train));
            }
        }

        RaiseTrackingEvents(TrainLocationTracker.Evaluate(State, observations, now));

        foreach (var (blockId, train) in authorized)
        {
            OnStateChanged(CtcStateChangeKind.MovementRequestUpdated, blockId, train.TrainId, MovementRequestCoordinator.Describe(train));
        }

        return rejected;
    }

    /// <summary>
    /// A report's statuses in the order they were observed: by wayside evaluation time where the sender gives one
    /// (stable, so statuses of one evaluation keep their order), otherwise as received.
    /// </summary>
    private static IEnumerable<BlockStatusMessage> OrderChronologically(IReadOnlyList<BlockStatusMessage> messages) =>
        messages.Count < 2 || messages.All(message => message?.ReportedAtUtc is null)
            ? messages
            : messages.Select((message, index) => (message, index))
                .OrderBy(entry => entry.message?.ReportedAtUtc ?? DateTimeOffset.MinValue)
                .ThenBy(entry => entry.index)
                .Select(entry => entry.message);

    /// <summary>
    /// Records one status on its block. Returns the block's occupancy change for train tracking (also for a block
    /// whose stale status was refreshed), or null when the status was ignored or its occupancy did not change.
    /// </summary>
    private OccupancyObservation? ApplyStatus(CtcBlockState block, BlockStatusMessage message, DateTimeOffset now)
    {
        bool isLive = message.ReportedAtUtc is not null;
        if (isLive && block.StatusReportedAtUtc is { } applied && message.ReportedAtUtc < applied)
        {
            return null;
        }

        if (State.SystemReset.IsAwaitingFreshTrackFeedback)
        {
            State.SystemReset.IsAwaitingFreshTrackFeedback = false;
            OnStateChanged(CtcStateChangeKind.SystemResetStatus, message: "Fresh track feedback received from the Track Controller; the territory shows the actual track again.");
        }

        // Captured first: only a change INTO Occupied can move a train, never a repeated snapshot. A block
        // whose last definite report was Occupied and that only went Unknown in between (stale reports,
        // a track circuit fault) shows no new entry: a long train still straddling it is not a new train.
        OccupancyState previousOccupancy = block.LastDefiniteOccupancy == OccupancyState.Occupied ? OccupancyState.Occupied : block.Occupancy;
        bool wasStale = block.IsStatusStale;
        bool occupancyChanged = block.Occupancy != message.Occupancy;
        bool changed = wasStale
            || occupancyChanged
            || block.Signal != message.Signal
            || block.Switch != message.Switch
            || block.Crossing != message.Crossing
            || block.ConfirmedMaintenanceState != message.Maintenance;

        block.Occupancy = message.Occupancy;
        if (message.Occupancy is OccupancyState.Clear or OccupancyState.Occupied)
        {
            block.LastDefiniteOccupancy = message.Occupancy;
        }

        block.Signal = message.Signal;
        block.Switch = message.Switch;
        block.Crossing = message.Crossing;

        // Only the confirmed state: RequestedMaintenanceState records what CTC asked for
        // and is never overwritten by a wayside report.
        block.ConfirmedMaintenanceState = message.Maintenance;

        block.StatusReportedAtUtc = message.ReportedAtUtc;
        block.LiveStatusReceivedAtUtc = isLive ? now : null;
        block.IsStatusStale = false;

        if (changed)
        {
            OnStateChanged(CtcStateChangeKind.BlockStatus, block.BlockId);
        }

        return occupancyChanged || wasStale || (message.Occupancy == OccupancyState.Occupied && previousOccupancy != OccupancyState.Occupied)
            ? new OccupancyObservation(block, previousOccupancy, block.Occupancy, message.ReportedAtUtc)
            : null;
    }

    /// <summary>Reports every train tracking decision as a state change, and starts a dwell when an advance entered a stop.</summary>
    private void RaiseTrackingEvents(IReadOnlyList<TrackingEvent> events)
    {
        foreach (var e in events)
        {
            switch (e.Kind)
            {
                case TrackingEventKind.Detected when e.Train is { } detected:
                    OnStateChanged(
                        CtcStateChangeKind.TrainDetectedOnTrack,
                        e.BlockId,
                        detected.TrainId,
                        $"{TrainIds.DisplayName(detected.TrainId)} detected at its start block {e.BlockId} (inferred from occupancy{DispatchStageNote(detected)}). Its movement requests start now.");
                    break;

                case TrackingEventKind.Advanced when e.Train is { } advanced:
                    OnStateChanged(CtcStateChangeKind.TrainLocationUpdated, e.BlockId, advanced.TrainId);

                    // Entering the current stop starts its dwell; the dwell ends on a later SystemTime update.
                    // Only a committed advance does this: an unresolved occupancy never starts a dwell.
                    if (MovementPlanner.ApplyTrainAdvanced(advanced, State.SystemTime))
                    {
                        OnStateChanged(CtcStateChangeKind.TrainMovementPhaseChanged, e.BlockId, advanced.TrainId, DescribePhase(advanced));
                    }

                    break;

                case TrackingEventKind.Corrected when e.Train is { } corrected:
                    OnStateChanged(CtcStateChangeKind.TrainLocationUpdated, e.BlockId, corrected.TrainId);
                    OnStateChanged(CtcStateChangeKind.TrainTrackingStatusChanged, e.BlockId, corrected.TrainId, e.Message);
                    break;

                case TrackingEventKind.Ambiguous:
                    OnStateChanged(CtcStateChangeKind.TrainLocationAmbiguous, e.BlockId, message: e.Message);
                    break;

                case TrackingEventKind.StatusChanged when e.Train is { } train:
                    OnStateChanged(CtcStateChangeKind.TrainTrackingStatusChanged, e.BlockId, train.TrainId, e.Message);
                    break;
            }
        }
    }

    /// <summary>
    /// Records the Track Controller's answer to a CTC request. Answers to requests CTC no longer
    /// waits on (stale, repeated, or with no request ID) are ignored.
    /// </summary>
    public void ApplyRequestAcknowledgement(RequestAcknowledgementMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        switch (message.RequestType)
        {
            case nameof(MovementSuggestionMessage):
                if (_movements.ApplyAcknowledgement(State, message) is { } train)
                {
                    OnStateChanged(CtcStateChangeKind.MovementRequestUpdated, message.BlockId, train.TrainId, MovementRequestCoordinator.Describe(train));
                }

                break;

            case nameof(MaintenanceRequestMessage):
                if (FindPendingBlock(message, block => block.PendingMaintenanceRequestId) is { } maintenanceBlock)
                {
                    maintenanceBlock.PendingMaintenanceRequestId = string.Empty;
                    string requested = maintenanceBlock.RequestedMaintenanceState == MaintenanceState.Closed ? "close" : "reopen";
                    if (message.Outcome == RequestAcknowledgementOutcome.Rejected)
                    {
                        // The request is dead: stop showing it as pending so the dispatcher can act again.
                        maintenanceBlock.RequestedMaintenanceState = maintenanceBlock.ConfirmedMaintenanceState;
                        OnStateChanged(CtcStateChangeKind.MaintenanceRequest, maintenanceBlock.BlockId);
                        OnStateChanged(CtcStateChangeKind.RequestAcknowledged, maintenanceBlock.BlockId, message: $"Track Controller rejected the request to {requested} Block {maintenanceBlock.BlockId}: {message.Detail}");
                    }
                    else
                    {
                        OnStateChanged(CtcStateChangeKind.RequestAcknowledged, maintenanceBlock.BlockId, message: $"Track Controller accepted the request to {requested} Block {maintenanceBlock.BlockId} ({message.Detail}). The block's state changes when the Track Controller confirms it.");
                    }
                }

                break;

            case nameof(SwitchPositionRequestMessage):
                if (FindPendingBlock(message, block => block.PendingSwitchRequestId) is { } switchBlock)
                {
                    switchBlock.PendingSwitchRequestId = string.Empty;
                    OnStateChanged(
                        CtcStateChangeKind.RequestAcknowledged,
                        switchBlock.BlockId,
                        message: message.Outcome == RequestAcknowledgementOutcome.Rejected
                            ? $"Track Controller rejected the switch request for Block {switchBlock.BlockId}: {message.Detail}"
                            : $"Track Controller accepted the switch request for Block {switchBlock.BlockId} ({message.Detail}). The displayed position changes only when the switch reports it.");
                }

                break;
        }
    }

    /// <summary>
    /// Records a stage of a physical dispatch or route update (forwarded, activation requested, placed,
    /// rejected, ...) reported by the Track Controller or, through it, the Track Model. Stages of requests
    /// CTC no longer holds are ignored. Never moves or identifies a train: CTC still confirms placement
    /// from the start block's occupancy.
    /// </summary>
    public void ApplyTrainDispatchStatus(TrainDispatchStatusMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (_dispatches.ApplyStatus(State, message) is { } train)
        {
            string detail = message.Stage is TrainDispatchStage.TrackingFault or TrainDispatchStage.Retired
                ? $"{TrainIds.DisplayName(train.TrainId)}: the Track Model reports {message.Stage}: {message.Detail}"
                : TrainDispatchCoordinator.Describe(train);
            OnStateChanged(CtcStateChangeKind.TrainDispatchRequestUpdated, message.StartBlockId, train.TrainId, detail);

            // Corroboration only: a refusal withdraws a placement CTC attributed, a confirmed placement resolves an
            // unattributed start-block occupancy. The lifecycle never tracks the train beyond its start block.
            RaiseTrackingEvents(TrainLocationTracker.ApplyDispatchStage(State, train, _clock.GetUtcNow()));

            switch (message.Stage)
            {
                case TrainDispatchStage.EnteringYard:
                    CommitRetirement(train, message);
                    break;

                // Only the Track Model's confirmation that the train physically left the main line at a yard exit
                // retires it here; CTC's own inference (a completed plan, zero authority, cleared blocks) never does.
                case TrainDispatchStage.Retired when !string.IsNullOrEmpty(message.YardBlockId):
                    RetireIntoYard(train, message);
                    break;

                case TrainDispatchStage.Rejected when !message.IsRetryable && train.RouteUpdate?.RequestId == message.RequestId:
                    HandleRefusedRouteUpdate(train, train.RouteUpdate, message);
                    break;
            }
        }
    }

    /// <summary>
    /// The Track Model reports the train passing its yard boundary: its retirement is committed. From now on no
    /// dispatcher re-plan is accepted (the Track Model refuses route updates too), and a re-plan that crossed this
    /// report loses: the train's plan becomes its yard exit again, so it never requests authority beyond it.
    /// </summary>
    private void CommitRetirement(DispatchedTrainState train, TrainDispatchStatusMessage message)
    {
        string yardBlock = string.IsNullOrEmpty(message.YardBlockId) ? train.YardExitBlockId : message.YardBlockId;
        train.RetirementCommitted = true;
        train.Purpose = TrainMovementPurpose.ReturnToYard;
        train.YardExitBlockId = yardBlock;
        train.RestoreYardReturn = false;
        if (train.RouteUpdate is { Plan.RetireAtRouteEnd: false, IsSettled: false })
        {
            train.RouteUpdate = null; // a re-plan still in flight can no longer apply
        }

        int yardIndex = -1;
        for (int i = Math.Max(0, train.ActiveRouteIndex); i < train.ActiveRouteBlockIds.Count; i++)
        {
            if (train.ActiveRouteBlockIds[i] == yardBlock)
            {
                yardIndex = i;
                break;
            }
        }

        if (yardIndex >= 0 && !(train.CurrentStop is { IsYardReturn: true } current && current.RouteIndex == yardIndex))
        {
            while (train.ActiveRouteBlockIds.Count > yardIndex + 1)
            {
                train.ActiveRouteBlockIds.RemoveAt(train.ActiveRouteBlockIds.Count - 1);
            }

            train.AuthorityLimitRouteIndex = Math.Min(train.AuthorityLimitRouteIndex, yardIndex);
            train.MovementEndRouteIndex = Math.Min(train.MovementEndRouteIndex, yardIndex);
            train.Stops.Clear();
            train.Stops.Add(MovementPlanner.CreateYardReturnStop(yardBlock, yardIndex, 0, train.SuggestedSpeedMetersPerSecond, State.SystemTime));
        }

        train.Phase = TrainMovementPhase.RetirementPending;
        train.ActualArrivalTime ??= State.SystemTime;
        string yard = State.FindLine(train.LineId) is { } line ? YardExits.YardName(line) : "yard";
        OnStateChanged(
            CtcStateChangeKind.TrainMovementPhaseChanged,
            yardBlock,
            train.TrainId,
            $"{TrainIds.DisplayName(train.TrainId)} is entering the {yard} at {yardBlock}: its retirement is committed. The Track Model retires it once it has cleared the main line.");
    }

    /// <summary>
    /// The Track Model confirmed the train left the main line into the yard and retired it: CTC removes it from the
    /// dispatched trains, with its Active Movement Plan, tracking and requests (which are cancelled at the Track
    /// Controller, so its authority is no longer renewed), and records the completed service.
    /// </summary>
    private void RetireIntoYard(DispatchedTrainState train, TrainDispatchStatusMessage message)
    {
        string name = TrainIds.DisplayName(train.TrainId);
        string yard = State.FindLine(train.LineId) is { } line ? YardExits.YardName(line) : "yard";
        string summary = $"{name} completed service and retired to the {yard} (it left the main line at {message.YardBlockId}).";

        MovementRequestCoordinator.HandOverRetiredRequests(State, train);
        State.DispatchedTrains.Remove(train);
        State.RetiredTrains.Add(new RetiredTrainRecord(train.TrainId, train.LineId, message.YardBlockId, train.DispatchRequest?.RequestId ?? string.Empty, State.SystemTime, summary));
        OnStateChanged(CtcStateChangeKind.TrainRetired, message.YardBlockId, train.TrainId, summary);
    }

    /// <summary>
    /// The Track Model refused a route update for good. A refused yard return leaves the train where it is
    /// ("Awaiting Yard Route", holding no request) and is planned again after <see cref="YardReturnRetryDelay"/>. A
    /// refused dispatcher route that was to replace a yard return restores the yard return. Any other refusal keeps
    /// the existing behaviour (shown to the dispatcher; the Track Model keeps the previous route).
    /// </summary>
    private void HandleRefusedRouteUpdate(DispatchedTrainState train, TrainDispatchRequestState update, TrainDispatchStatusMessage message)
    {
        string name = TrainIds.DisplayName(train.TrainId);
        if (train.RetirementCommitted)
        {
            return;
        }

        if (update.Plan.RetireAtRouteEnd)
        {
            train.Phase = TrainMovementPhase.Completed;
            train.Purpose = TrainMovementPurpose.Service;
            train.YardReturnWaitReason = $"the Track Model refused the route to the yard exit {update.Plan.RouteBlockIds[^1]}: {message.Detail}";
            train.YardReturnRetryAfterUtc = _clock.GetUtcNow() + YardReturnRetryDelay;
            OnStateChanged(
                CtcStateChangeKind.TrainMovementPhaseChanged,
                train.CurrentBlockId,
                train.TrainId,
                $"{name} cannot return to the yard yet: {train.YardReturnWaitReason}. It is held where it is (no movement request) and CTC retries in {YardReturnRetryDelay.TotalSeconds:0} s.");
            return;
        }

        if (train.ReplacedYardReturn)
        {
            train.ReplacedYardReturn = false;
            train.RestoreYardReturn = true;
            OnStateChanged(
                CtcStateChangeKind.TrainMovementPhaseChanged,
                train.CurrentBlockId,
                train.TrainId,
                $"The Track Model refused {name}'s new route ({message.Detail}); its return to the yard stays in force.");
        }
    }

    /// <summary>What CTC knew of the train's dispatch when it detected the train, for the detection message.</summary>
    private static string DispatchStageNote(DispatchedTrainState train) => train.DispatchRequest?.Stage switch
    {
        TrainDispatchStage.Placed => "; the Track Model reported the placement",
        TrainDispatchStage.ActivationRequested => "; Train Model activation was requested",
        null when train.DispatchRequest is null => "; no dispatch was sent",
        _ => string.Empty,
    };

    /// <summary>
    /// Marks every block whose live status was not refreshed within <see cref="BlockStatusStaleAfter"/>
    /// as stale: occupancy and equipment become Unknown (so the block is unsafe for authority) until
    /// a new report arrives. A status from a non-periodic sender never goes stale. Returns how many
    /// blocks went stale now.
    /// </summary>
    public int RefreshBlockStatusFreshness()
    {
        var now = _clock.GetUtcNow();
        var stale = new List<CtcBlockState>();
        foreach (var block in State.Lines.SelectMany(line => line.Blocks))
        {
            if (!block.IsStatusStale && block.LiveStatusReceivedAtUtc is { } received && now - received > BlockStatusStaleAfter)
            {
                block.IsStatusStale = true;
                block.Occupancy = OccupancyState.Unknown;
                block.Signal = SignalState.Unknown;
                block.Switch = SwitchPosition.Unknown;
                block.Crossing = CrossingState.Unknown;
                stale.Add(block);
                OnStateChanged(CtcStateChangeKind.BlockStatus, block.BlockId);
            }
        }

        RaiseTrackingEvents(TrainLocationTracker.RefreshFeedbackFreshness(State, now));

        if (stale.Count > 0)
        {
            string blocks = stale.Count <= 5 ? string.Join(", ", stale.Select(block => block.BlockId)) : $"{stale.Count} blocks";
            OnStateChanged(
                CtcStateChangeKind.BlockStatusStale,
                message: $"No Track Controller report for {blocks} in {BlockStatusStaleAfter.TotalSeconds:0} s; their status is Unknown until reports resume.");
        }

        return stale.Count;
    }

    /// <summary>
    /// Brings every dispatched train's movement request at the Track Controller in line with its
    /// plan and current location, and renews still-valid requests that are due (see
    /// <see cref="MovementRequestCoordinator"/>). Failures are reported and retried, never thrown.
    /// </summary>
    public async Task SynchronizeMovementRequestsAsync(CancellationToken cancellationToken = default)
    {
        if (State.SystemReset.Phase == CtcSystemResetPhase.InProgress)
        {
            return; // nothing is renewed or sent while the modules are being reset
        }

        using var operation = BeginOperation(cancellationToken);
        await _dispatches.SynchronizeAsync(State, operation.Token);
        ReassessMovementEnds();
        await ContinueIntoNextSegmentsAsync(operation);
        await _movements.SynchronizeAsync(State, operation.Token);
    }

    /// <summary>
    /// Recovery after an obstruction: extends the end of every en-route movement that was cut short because a block
    /// ahead was unsafe when the movement was planned (occupied, failed, of unknown or stale occupancy, or closed),
    /// once the train's remaining route is safe beyond that end again.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A movement's end (<see cref="DispatchedTrainState.MovementEndRouteIndex"/>) is calculated when the movement
    /// starts, from the blocks that are safe at that moment. Without this, a train released, or departing a stop,
    /// while something stood ahead could never be given authority past that point, even after the obstruction
    /// cleared: it would wait forever for a dispatcher re-plan. Each pass therefore re-evaluates the remaining
    /// route from the train's supported current block with exactly the rules of the original calculation
    /// (<see cref="AuthorityManager.CountAuthorizedBlocks"/>) and only ever moves the end further along the route,
    /// never back (shortening is the movement request's job, see <see cref="MovementRequestPlanner"/>).
    /// </para>
    /// <para>
    /// Nothing is sent here: the extended end is requested through the ordinary paths. Within the current authority
    /// segment the request simply covers more blocks; beyond it, <see cref="ContinueIntoNextSegmentsAsync"/> requests
    /// the next segment with all of its existing checks (switch protection zones, segmentation, wait reasons). The
    /// Track Controller still evaluates every request from scratch and remains the final authority.
    /// </para>
    /// <para>
    /// Only a train whose location the evidence supports (<see cref="TrainLocationTracking.SupportsMovementPlanning"/>),
    /// en route with its leg planned, is reassessed: a train at a stop gets its next movement planned at departure, and
    /// an uncertain or lost train never gains authority. A train whose request still targets the block it just left
    /// waits one pass, so the successor that took over there is adopted (not cancelled) before anything is extended.
    /// Speed, destination, stops and scheduled times are untouched.
    /// </para>
    /// </remarks>
    private void ReassessMovementEnds()
    {
        foreach (var train in State.DispatchedTrains)
        {
            int last = train.ActiveRouteBlockIds.Count - 1;
            int current = train.ActiveRouteIndex;
            if (train.MovementEndRouteIndex < 0
                || train.MovementEndRouteIndex >= last
                || train.Phase != TrainMovementPhase.EnRoute
                || train.IsLegSuggestionPending
                || !train.LocationTracking.SupportsMovementPlanning
                || !MovementRequestPlanner.IsEligible(train, train.Phase)
                || _movementsInFlight.Contains(train.TrainId)
                // The request still targets the block the train just left (the handoff is adopted later in this pass):
                // extending now would replace it the ordinary way and cancel the successor that just took over.
                || (train.MovementRequest is { } request && request.Plan.TargetBlockId != train.CurrentBlockId)
                || current < 0
                || current > train.MovementEndRouteIndex
                || train.ActiveRouteBlockIds[current] != train.CurrentBlockId
                || State.FindLine(train.LineId) is not { } line
                || MovementPlanner.ResolveRoute(train, line, current, last) is not { } remaining)
            {
                continue;
            }

            int end = current + AuthorityManager.CountAuthorizedBlocks(remaining, trainOccupiesStartBlock: true) - 1;
            if (end <= train.MovementEndRouteIndex)
            {
                continue;
            }

            string previousEnd = train.ActiveRouteBlockIds[train.MovementEndRouteIndex];
            train.MovementEndRouteIndex = end;
            OnStateChanged(
                CtcStateChangeKind.MovementRequestUpdated,
                train.CurrentBlockId,
                train.TrainId,
                $"{TrainIds.DisplayName(train.TrainId)}'s route beyond {previousEnd} is safe again: its movement may now continue to {train.ActiveRouteBlockIds[end]} "
                + $"(route block {end + 1} of {last + 1}), subject to the Track Controller's authorization.");
        }
    }

    /// <summary>
    /// Continues every train whose movement reaches beyond its current authority segment
    /// (<see cref="DispatchedTrainState.AuthorityLimitRouteIndex"/> before <see cref="DispatchedTrainState.MovementEndRouteIndex"/>)
    /// into its next segment, once that is possible (see <see cref="MovementSegmentation"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The next segment starts at the train's current block and is never implied by the train entering a block:
    /// it is an explicit new movement request with a new request ID, issued like a dispatcher re-plan (the
    /// current request and any prepared successor are cancelled first) and evaluated by the Track Controller from
    /// scratch, which sets the segment's switches before it grants anything. Handoff successors inside a
    /// segment still never pass its end.
    /// </para>
    /// <para>
    /// CTC continues only when the new segment reaches further than the current one and none of the switches it
    /// must move has a protection-zone block that is not clear (typically the train's own rear, still leaving the
    /// zone it passed on the way out). Until then the train keeps its current segment, whose end lies outside
    /// those zones, so it can never be held where it would lock a switch it needs. A failed send leaves the
    /// current segment in place and is retried on the next pass.
    /// </para>
    /// </remarks>
    private async Task ContinueIntoNextSegmentsAsync(OperationScope operation)
    {
        var cancellationToken = operation.Token;
        var movementsInFlight = _movementsInFlight;
        foreach (var train in State.DispatchedTrains.ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (train.AuthorityLimitRouteIndex >= train.MovementEndRouteIndex
                || train.Phase != TrainMovementPhase.EnRoute
                || !train.LocationTracking.SupportsMovementPlanning
                || !MovementRequestPlanner.IsEligible(train, train.Phase)
                || State.FindLine(train.LineId) is not { } line
                || movementsInFlight.Contains(train.TrainId))
            {
                continue;
            }

            var route = train.ActiveRouteBlockIds.ToList();
            int current = train.ActiveRouteIndex;
            int limit = train.AuthorityLimitRouteIndex;
            if (current < 0 || current >= route.Count || route[current] != train.CurrentBlockId || current > limit)
            {
                continue;
            }

            var topology = LineTopology.From(line);
            string? enteredFrom = current == 0 && train.PreviousBlockId.Length > 0 ? train.PreviousBlockId : null;
            int next = MovementSegmentation.SegmentEnd(topology, route, current, train.MovementEndRouteIndex, enteredFrom);
            string? waiting = next <= limit ? null : MovementSegmentation.ExtensionBlocker(line, topology, route, limit, next, enteredFrom);
            var request = next <= limit || waiting is not null
                ? null
                : MovementRequestPlanner.Plan(line, train.TrainId, route, current, next, train.PreviousBlockId, train.SuggestedSpeedMetersPerSecond);

            // Nothing beyond the current segment can be covered yet (e.g. the block after it is occupied).
            if (request is not null && current + request.PathBlockIds.Count <= limit)
            {
                request = null;
                waiting = $"block {route[limit + 1]} after the current segment is not safe to enter yet";
            }

            string trainName = TrainIds.DisplayName(train.TrainId);
            if (request is null)
            {
                string reason = waiting is null ? string.Empty : $"{trainName} waits to continue beyond {route[limit]}: {waiting}.";
                if (reason != train.NextSegmentWaitReason)
                {
                    train.NextSegmentWaitReason = reason;
                    if (reason.Length > 0)
                    {
                        OnStateChanged(CtcStateChangeKind.MovementRequestUpdated, train.CurrentBlockId, train.TrainId, reason);
                    }
                }

                continue;
            }

            movementsInFlight.Add(train.TrainId);
            try
            {
                // Committed first so a pass that runs while this one awaits plans the same request; rolled back
                // if it could not be sent, so CTC never claims a segment it did not request.
                train.AuthorityLimitRouteIndex = next;
                try
                {
                    await _movements.ReplaceAsync(train, request, cancellationToken);
                }
                catch
                {
                    train.AuthorityLimitRouteIndex = limit;
                    throw;
                }

                operation.ThrowIfStale();

                train.NextSegmentWaitReason = string.Empty;
                train.SuggestedAuthorityMeters = request.AuthorityMeters;
                OnStateChanged(
                    CtcStateChangeKind.MovementRequestUpdated,
                    train.CurrentBlockId,
                    train.TrainId,
                    $"{trainName} continues into its next route segment: a new movement request from {route[current]} through {route[next]} "
                    + $"(route block {next + 1} of {route.Count}), beyond the previous segment's end at {route[limit]}.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                OnStateChanged(
                    CtcStateChangeKind.TrainMovementSuggestionFailed,
                    trainId: train.TrainId,
                    message: $"{trainName} is ready to continue beyond {route[limit]}, but its new movement request could not be sent: {ex.Message}");
            }
            finally
            {
                movementsInFlight.Remove(train.TrainId);
            }
        }
    }

    /// <summary>
    /// The end of the first authority segment of a movement from route index <paramref name="start"/> whose
    /// authority may reach <paramref name="movementEnd"/> (see <see cref="MovementSegmentation"/>).
    /// </summary>
    private static int FirstSegmentEnd(CtcLineState line, IReadOnlyList<string> route, int start, int movementEnd, string? enteredFrom) =>
        movementEnd <= start
            ? movementEnd
            : MovementSegmentation.SegmentEnd(LineTopology.From(line), route, start, movementEnd, string.IsNullOrEmpty(enteredFrom) ? null : enteredFrom);

    /// <inheritdoc />
    public bool ApplyTicketSales(TicketSalesMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Guard.NotNullOrWhiteSpace(message.LineId, nameof(message));

        var line = State.FindLine(message.LineId)
            ?? throw new ArgumentException($"Unknown line '{message.LineId}'.", nameof(message));

        if (message.TicketsPerHour < 0)
            throw new ArgumentException("Tickets per hour cannot be negative.", nameof(message));
        if (message.Sequence < 0)
            throw new ArgumentException("A ticket-sales sequence cannot be negative.", nameof(message));

        // The message is a complete snapshot of the line's stations: validate it all before replacing any value.
        var known = line.StationNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var incoming = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var station in message.Stations ?? new List<StationTicketSales>())
        {
            var id = (string.IsNullOrWhiteSpace(station?.StationId) ? station?.StationName : station.StationId)?.Trim();
            if (string.IsNullOrEmpty(id))
                throw new ArgumentException("Station ticket sales need a station ID.", nameof(message));
            if (station!.TicketsPerHour < 0)
                throw new ArgumentException($"Tickets per hour at '{id}' cannot be negative.", nameof(message));
            if (!incoming.TryAdd(id, station.TicketsPerHour))
                throw new ArgumentException($"Station '{id}' is listed more than once.", nameof(message));
        }

        // Ordering: snapshots replace each other, so only a newer one of the current run may be applied. A run that
        // ended with a system reset is over: its delayed or re-sent snapshots must not restore pre-reset throughput.
        string runId = message.RunId ?? string.Empty;
        if (runId.Length > 0
            && (State.RetiredTicketSalesRuns.Contains(runId)
                || (runId == line.TicketSalesRunId && message.Sequence <= line.TicketSalesSequence)))
        {
            return false;
        }

        line.StationTicketSalesPerHour.Clear();
        if (incoming.Count == 0 && runId.Length == 0)
        {
            // Compatibility path: a line-level total from a sender that reports no stations (an older sender, a TestUI).
            line.TicketSalesPerHour = message.TicketsPerHour;
        }
        else
        {
            // Throughput = the sum of the line's own physical stations. A station this layout does not know (e.g. sent
            // just before a layout change, or another line's) is ignored and never inflates it; the sender's line
            // total is not used.
            long total = 0;
            foreach (var (id, tickets) in incoming.Where(pair => known.Contains(pair.Key)))
            {
                line.StationTicketSalesPerHour[id] = tickets;
                total += tickets;
            }

            line.TicketSalesPerHour = (int)Math.Min(int.MaxValue, total);
        }

        if (runId.Length > 0)
        {
            line.TicketSalesRunId = runId;
            line.TicketSalesSequence = message.Sequence;
        }

        OnStateChanged(CtcStateChangeKind.TicketSales);
        return true;
    }

    /// <summary>Remembers a Track Model run that ended with a system reset (a few recent ones are enough).</summary>
    private void RetireTicketSalesRun(string runId)
    {
        const int Kept = 16;
        if (runId.Length == 0 || State.RetiredTicketSalesRuns.Contains(runId)) return;
        State.RetiredTicketSalesRuns.Add(runId);
        if (State.RetiredTicketSalesRuns.Count > Kept) State.RetiredTicketSalesRuns.RemoveAt(0);
    }

    /// <summary>
    /// Sets CTC's notion of the current time and releases every train that is now due.
    /// </summary>
    /// <remarks>
    /// <para>
    /// CTC deliberately has no clock of its own: every module must agree on one simulation
    /// time, so the time is owned by the shared simulation clock (hosted by the Launcher; the
    /// TestUI during isolated development) and arrives here as SystemTimeMessages, about every
    /// 100 ms. CTC controls that clock from its UI, but never interpolates or advances time itself.
    /// </para>
    /// <para>
    /// A train is due when <c>DepartureTime &lt;= SystemTime</c>, not <c>==</c>: messages can
    /// be delayed or skipped (e.g. 12:00:07 then 12:00:09), and a train due at 12:00:08 must
    /// still leave. A jump forward therefore releases every train it passed, in departure order.
    /// </para>
    /// <para>
    /// Each due train is attempted independently: if one cannot be released (its start block is
    /// not safe), it stays queued and is retried on the next time update while the remaining due
    /// trains are still attempted. Moving the time backwards never un-dispatches a train; pending
    /// trains simply wait.
    /// </para>
    /// <para>
    /// A released train's physical dispatch is sent at once (and resent until it settles, see
    /// <see cref="TrainDispatchCoordinator"/>). A send failure never puts the train back in the queue or
    /// loses its dispatch: it is recorded and retried, so repeated clock ticks never create a second train.
    /// </para>
    /// </remarks>
    public async Task SetSystemTimeAsync(TimeSpan systemTime, CancellationToken cancellationToken = default)
    {
        State.SystemTime = systemTime;
        State.SystemTimeReceivedAtUtc = _clock.GetUtcNow();
        State.TrackingClock.Observe(systemTime, State.SystemTimeReceivedAtUtc.Value);
        OnStateChanged(CtcStateChangeKind.SystemTime);

        // During a system reset (or after a failed one) no train is released and no movement starts.
        if (State.SystemReset.BlocksOperations)
        {
            return;
        }

        using var operation = BeginOperation(cancellationToken);
        cancellationToken = operation.Token;

        // Claim every due entry up front so a dispatch pass started while this one is
        // awaiting a send (another time update, re-entrant on the UI thread) cannot release them again.
        // Manual Mode suspends scheduled releases: the queue is kept as it is, and entries that become
        // due meanwhile are released by the first time update after Automatic Mode resumes, through this
        // same safe path (start block checked, late trains given at most the permitted speed).
        var dueEntries = State.OperatingMode == CtcOperatingMode.Manual
            ? []
            : State.DispatchQueue
                .Where(entry => entry.QueueStatus == DispatchQueueStatus.Queued && entry.DepartureTime <= systemTime)
                .OrderBy(entry => entry.DepartureTime)
                .ToList();

        foreach (var entry in dueEntries)
        {
            entry.QueueStatus = DispatchQueueStatus.Dispatching;
        }

        foreach (var entry in dueEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                string? warning = ReleaseTrain(entry);
                OnStateChanged(CtcStateChangeKind.TrainDispatched, trainId: entry.TrainId, message: warning);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Not released: put the train back so the next time update retries it.
                entry.QueueStatus = DispatchQueueStatus.Queued;
                OnStateChanged(CtcStateChangeKind.DispatchFailed, trainId: entry.TrainId, message: ex.Message);
            }
        }

        // Released trains' physical dispatches go out now; failures are recorded and retried, never thrown.
        await _dispatches.SynchronizeAsync(State, cancellationToken);

        await AdvanceMovementPlansAsync(operation);
    }

    /// <summary>
    /// The time-driven half of the <c>Arrived → Dwelling → EnRoute</c> cycle: ends every dwell
    /// whose time has come and starts each ready train's next movement by issuing its new movement
    /// request (speed planned from the stop's departure to the next stop's arrival; authority along
    /// the unchanged active route). A failed send leaves the train ready and is retried on the next
    /// SystemTime update; other trains are still processed.
    /// </summary>
    private async Task AdvanceMovementPlansAsync(OperationScope operation)
    {
        var cancellationToken = operation.Token;
        var movementsInFlight = _movementsInFlight;
        foreach (var train in State.DispatchedTrains.ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();

            // A send for this train is already awaiting (re-entrant time update); never send twice.
            if (!movementsInFlight.Add(train.TrainId))
            {
                continue;
            }

            try
            {
                bool dwellEnded = MovementPlanner.CompleteDwellIfDue(train, State.SystemTime);

                // Service complete (final destination reached, final dwell over): the train returns to the yard.
                // Planned at most once: the plan changes only after its request was sent, and the train is then
                // no longer Completed, so repeated time updates never start a second yard return.
                if ((train.Phase == TrainMovementPhase.Completed || train.RestoreYardReturn) && !train.RetirementCommitted)
                {
                    string? yardMessage = await TryStartYardReturnAsync(train, cancellationToken);
                    operation.ThrowIfStale();
                    if (yardMessage is not null)
                    {
                        OnStateChanged(CtcStateChangeKind.TrainMovementPhaseChanged, train.CurrentBlockId, train.TrainId, yardMessage);
                    }
                    else if (dwellEnded)
                    {
                        OnStateChanged(CtcStateChangeKind.TrainMovementPhaseChanged, train.CurrentBlockId, train.TrainId, DescribePhase(train));
                    }

                    continue;
                }

                bool ready = train.Phase == TrainMovementPhase.Arrived
                    || (train.Phase == TrainMovementPhase.EnRoute && train.IsLegSuggestionPending);

                if (ready && !train.LocationTracking.SupportsMovementPlanning)
                {
                    // A new movement is planned from the train's current block, which is not supported right now:
                    // the movement waits (the request it holds is unchanged) until tracking recovers.
                    string held = $"{TrainIds.DisplayName(train.TrainId)} is ready to proceed to {NextTargetBlockId(train)}, but its next movement is held: {DescribeTracking(train)}";
                    if (held != train.LocationTracking.HeldMovementReason)
                    {
                        train.LocationTracking.HeldMovementReason = held;
                        OnStateChanged(CtcStateChangeKind.TrainTrackingStatusChanged, train.CurrentBlockId, train.TrainId, held);
                    }
                    else if (dwellEnded)
                    {
                        OnStateChanged(CtcStateChangeKind.TrainMovementPhaseChanged, train.CurrentBlockId, train.TrainId, DescribePhase(train));
                    }
                }
                else if (ready)
                {
                    string message = await StartNextMovementAsync(train, cancellationToken);
                    operation.ThrowIfStale();
                    OnStateChanged(CtcStateChangeKind.TrainMovementPhaseChanged, train.CurrentBlockId, train.TrainId, message);
                }
                else if (dwellEnded)
                {
                    OnStateChanged(CtcStateChangeKind.TrainMovementPhaseChanged, train.CurrentBlockId, train.TrainId, DescribePhase(train));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                OnStateChanged(
                    CtcStateChangeKind.TrainMovementSuggestionFailed,
                    trainId: train.TrainId,
                    message: $"{TrainIds.DisplayName(train.TrainId)} is ready to proceed to {NextTargetBlockId(train)}, but its movement request could not be sent: {ex.Message}");
            }
            finally
            {
                movementsInFlight.Remove(train.TrainId);
            }
        }
    }

    /// <summary>
    /// Plans and starts the automatic return to the yard of a train that completed its service: the nearest yard exit
    /// of its line reachable legally from its supported current block and direction (<see cref="YardReturnPlanner"/>),
    /// a movement request along that route at the permitted speed (there is no dispatcher deadline: the arrival shown
    /// is an estimate), and a route update telling the track this is a yard return. Intermediate stations are passed
    /// through: the yard return carries no service stop. As everywhere else, the plan changes only after the movement
    /// request was sent. When no yard return is possible the train stays put, holding no request, and the reason is
    /// shown ("Awaiting Yard Route"); it is retried on later time updates.
    /// </summary>
    /// <returns>A dispatcher-readable description of what changed; null when nothing did.</returns>
    private async Task<string?> TryStartYardReturnAsync(DispatchedTrainState train, CancellationToken cancellationToken)
    {
        string name = TrainIds.DisplayName(train.TrainId);
        if (!train.CurrentBlockOccupancyObserved)
        {
            return null;
        }

        if (train.YardReturnRetryAfterUtc is { } retryAt && _clock.GetUtcNow() < retryAt)
        {
            return null;
        }

        if (State.FindLine(train.LineId) is not { } line)
        {
            return HoldForYardRoute(train, $"its line '{train.LineId}' is not in the track layout.");
        }

        if (!train.LocationTracking.SupportsMovementPlanning)
        {
            return HoldForYardRoute(train, $"its location does not support a new route: {DescribeTracking(train)}");
        }

        int current = train.ActiveRouteIndex;
        if (current < 0 || current >= train.ActiveRouteBlockIds.Count || train.ActiveRouteBlockIds[current] != train.CurrentBlockId)
        {
            return HoldForYardRoute(train, $"its current block {train.CurrentBlockId} is not on its active route.");
        }

        string? enteredFrom = current > 0 ? train.ActiveRouteBlockIds[current - 1] : train.PreviousBlockId;
        var plan = YardReturnPlanner.Plan(line, train.CurrentBlockId, enteredFrom, out var problem);
        if (plan is null)
        {
            return HoldForYardRoute(train, problem ?? "no yard route could be planned.");
        }

        var routeIds = plan.RouteBlockIds.ToList();
        var routeBlocks = routeIds.Select(id => line.Blocks.FirstOrDefault(block => block.BlockId == id)).ToList();
        if (routeBlocks.Any(block => block is null))
        {
            return HoldForYardRoute(train, "its yard route uses a block that is no longer in the track layout.");
        }

        var blocks = routeBlocks.Select(block => block!).ToList();
        if (blocks.FirstOrDefault(block => block.SpeedLimitKilometersPerHour <= 0) is { } unlimited)
        {
            return HoldForYardRoute(train, $"no speed can be planned through {unlimited.BlockId}: the track layout gives it no speed limit.");
        }

        // No deadline: the permitted speed along the route (the Track Controller and the train still enforce
        // every block limit and safety rule). Authority exactly as for any movement start.
        double speed = SpeedPlanner.GetMaxPermittedSpeedMetersPerSecond(blocks);
        int authorizedBlocks = AuthorityManager.CountAuthorizedBlocks(blocks, trainOccupiesStartBlock: true);
        int movementEnd = authorizedBlocks - 1;
        int authorityLimit = FirstSegmentEnd(line, routeIds, 0, movementEnd, train.PreviousBlockId);
        double authority = blocks.Take(authorityLimit + 1).Sum(block => block.LengthMeters);
        var phase = routeIds.Count == 1 ? TrainMovementPhase.RetirementPending : TrainMovementPhase.EnRoute;
        var request = MovementRequestPlanner.IsEligible(train, phase)
            ? MovementRequestPlanner.Plan(line, train.TrainId, routeIds, 0, authorityLimit, train.PreviousBlockId, speed)
            : null;

        await _movements.ReplaceAsync(train, request, cancellationToken);
        if (!State.DispatchedTrains.Contains(train))
        {
            // Retired meanwhile (the Track Model's confirmation won): whatever was just sent is cancelled.
            MovementRequestCoordinator.HandOverRetiredRequests(State, train);
            return null;
        }

        string fromBlockId = train.CurrentBlockId;
        ReplaceActiveRoute(train, routeIds);
        train.ActiveRouteIndex = 0;
        train.Stops.Clear();
        double toExitEntry = blocks.Take(blocks.Count - 1).Sum(block => block.LengthMeters);
        var stop = MovementPlanner.CreateYardReturnStop(plan.ExitBlockId, routeIds.Count - 1, toExitEntry, speed, State.SystemTime);
        train.Stops.Add(stop);
        train.Purpose = TrainMovementPurpose.ReturnToYard;
        train.YardExitBlockId = plan.ExitBlockId;
        train.YardReturnWaitReason = string.Empty;
        train.YardReturnRetryAfterUtc = null;
        train.ReplacedYardReturn = false;
        train.RestoreYardReturn = false;
        train.Phase = phase;
        train.ActualArrivalTime = phase == TrainMovementPhase.RetirementPending ? State.SystemTime : null;
        train.IsLegSuggestionPending = false;
        train.SuggestedSpeedMetersPerSecond = speed;
        train.SuggestedAuthorityMeters = authority;
        train.AuthorityLimitRouteIndex = authorityLimit;
        train.MovementEndRouteIndex = movementEnd;
        train.NextSegmentWaitReason = string.Empty;

        // The track must know this is a yard return (no service stops; retire at the end).
        _dispatches.QueueRouteUpdate(train, routeIds, serviceStops: [], retireAtRouteEnd: true);
        await _dispatches.SynchronizeAsync(State, cancellationToken);

        string sent = request is null ? "no safe authority yet, so no movement request was issued; it is requested as soon as the route ahead is safe" : "movement request sent";
        string yard = YardExits.YardName(line);
        return routeIds.Count == 1
            ? $"{name} completed its service at {fromBlockId}, which is a yard exit: it continues into the {yard} ({sent})."
            : string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                @"{0} completed its service at {1} and is returning to the {2} via {3} ({4:0} m, estimated arrival {5:hh\:mm\:ss}; generated automatically, {6}).",
                name,
                fromBlockId,
                yard,
                plan.ExitBlockId,
                plan.DistanceMeters,
                stop.ArrivalTime,
                sent);
    }

    /// <summary>Records why a completed train cannot return to the yard yet; the message only when the reason changed.</summary>
    private static string? HoldForYardRoute(DispatchedTrainState train, string reason)
    {
        if (reason == train.YardReturnWaitReason)
        {
            return null;
        }

        train.YardReturnWaitReason = reason;
        train.Phase = TrainMovementPhase.Completed;
        return $"{TrainIds.DisplayName(train.TrainId)} completed its service at {train.CurrentBlockId} but cannot return to the yard yet: {reason} It stays where it is, holding no movement request; CTC retries automatically.";
    }

    /// <summary>
    /// Starts the train's next movement: issues its new movement request (replacing the previous
    /// one) and, only once that was sent, advances the plan: a train
    /// <see cref="TrainMovementPhase.Arrived"/> at a stop departs it toward the next stop; a train
    /// already en route without a planned leg gets one. This is where a movement's authority end is
    /// recalculated, along the remaining route from the train's current block.
    /// </summary>
    /// <returns>Dispatcher-readable description of the change, including any timing warning.</returns>
    private async Task<string> StartNextMovementAsync(DispatchedTrainState train, CancellationToken cancellationToken)
    {
        string trainName = TrainIds.DisplayName(train.TrainId);
        var line = State.FindLine(train.LineId)
            ?? throw new InvalidOperationException($"{trainName} is on unknown line '{train.LineId}'.");

        bool departing = train.Phase == TrainMovementPhase.Arrived;
        var target = train.Stops[departing ? 1 : 0];

        var route = MovementPlanner.ResolveRoute(train, line, train.ActiveRouteIndex, target.RouteIndex)
            ?? throw new InvalidOperationException($"{trainName}'s route to {target.BlockId} uses a block that is no longer in the track layout.");
        var remainingRoute = MovementPlanner.ResolveRoute(train, line, train.ActiveRouteIndex, train.ActiveRouteBlockIds.Count - 1)
            ?? throw new InvalidOperationException($"{trainName}'s route uses a block that is no longer in the track layout.");

        // The movement starts when the dwell ended (or now, if that is later): dwell shortens
        // the time left to reach the next stop, it never moves that stop's arrival.
        var departure = departing ? MovementPlanner.DepartureTimeAfter(train, 0) : State.SystemTime;
        var speed = SpeedPlanner.CalculateLegSpeed(route, departure, target.ArrivalTime, State.SystemTime);
        int authorizedBlocks = AuthorityManager.CountAuthorizedBlocks(remainingRoute, trainOccupiesStartBlock: true);
        int movementEnd = train.ActiveRouteIndex + authorizedBlocks - 1;
        int authorityLimit = FirstSegmentEnd(line, train.ActiveRouteBlockIds.ToList(), train.ActiveRouteIndex, movementEnd, train.ActiveRouteIndex == 0 ? train.PreviousBlockId : null);
        double authority = remainingRoute.Take(authorityLimit - train.ActiveRouteIndex + 1).Sum(block => block.LengthMeters);

        var request = MovementRequestPlanner.IsEligible(train, TrainMovementPhase.EnRoute)
            ? MovementRequestPlanner.Plan(line, train.TrainId, train.ActiveRouteBlockIds.ToList(), train.ActiveRouteIndex, authorityLimit, train.PreviousBlockId, speed.SpeedMetersPerSecond)
            : null;

        // As everywhere else, the plan changes only after the request was actually sent.
        await _movements.ReplaceAsync(train, request, cancellationToken);

        string fromBlockId = train.CurrentBlockId;
        if (departing)
        {
            train.Stops.RemoveAt(0);
            train.Phase = TrainMovementPhase.EnRoute;
            train.ActualArrivalTime = null;
        }

        train.IsLegSuggestionPending = false;
        train.SuggestedSpeedMetersPerSecond = speed.SpeedMetersPerSecond;
        train.SuggestedAuthorityMeters = authority;
        train.AuthorityLimitRouteIndex = authorityLimit;
        train.MovementEndRouteIndex = movementEnd;
        train.NextSegmentWaitReason = string.Empty;
        target.PlannedSpeedMetersPerSecond = speed.SpeedMetersPerSecond;
        target.TimingWarning = speed.ArrivalWarning;
        MovementPlanner.RecalculatePlannedSpeeds(train, line, State.SystemTime);

        string sent = request is null ? "no safe authority, so no movement request was issued" : "movement request sent";
        string message = departing
            ? $"{trainName} departed {fromBlockId} toward {target.BlockId} ({sent})."
            : $"{trainName} is travelling to {target.BlockId} ({sent}).";
        return speed.ArrivalWarning is { } warning ? $"{message} Warning: for {trainName}, {warning}" : message;
    }

    /// <summary>Block the train's next movement goes to: the stop after the current one when it is at a stop.</summary>
    private static string NextTargetBlockId(DispatchedTrainState train) =>
        train.Phase != TrainMovementPhase.EnRoute && train.Stops.Count > 1 ? train.Stops[1].BlockId : train.TargetBlockId;

    /// <summary>Why a train's location does not support new movement planning, for dispatcher messages.</summary>
    private static string DescribeTracking(DispatchedTrainState train)
    {
        var tracking = train.LocationTracking;
        string state = tracking.State == TrainTrackingState.Lost ? "its tracking is lost" : "its location is uncertain";
        return tracking.Explanation.Length > 0
            ? $"{state} ({tracking.Explanation})"
            : $"{state}; {train.CurrentBlockId} is only its last supported block.";
    }

    /// <summary>Dispatcher-readable description of a train's current phase.</summary>
    private static string DescribePhase(DispatchedTrainState train)
    {
        string trainName = TrainIds.DisplayName(train.TrainId);
        return train.Phase switch
        {
            TrainMovementPhase.Dwelling => string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                @"{0} arrived at {1} and is dwelling {2:0} s, until {3:hh\:mm\:ss}.",
                trainName,
                train.TargetBlockId,
                train.TargetDwellTime.TotalSeconds,
                train.ReadyToDepartTime),
            TrainMovementPhase.Arrived => $"{trainName} arrived at {train.TargetBlockId} and is ready to proceed to {NextTargetBlockId(train)}.",
            TrainMovementPhase.Completed when train.YardReturnWaitReason.Length > 0 => $"{trainName} completed its service at {train.TargetBlockId} and is awaiting a yard route: {train.YardReturnWaitReason}",
            TrainMovementPhase.Completed => $"{trainName} completed its movement plan at {train.TargetBlockId}.",
            TrainMovementPhase.RetirementPending => $"{trainName} reached its yard exit {train.TargetBlockId} and is leaving the main line; retirement pending.",
            _ when train.Purpose == TrainMovementPurpose.ReturnToYard => $"{trainName} is returning to the yard via {train.TargetBlockId}.",
            _ => $"{trainName} is travelling to {train.TargetBlockId}.",
        };
    }

    /// <summary>
    /// Releases <paramref name="entry"/>'s train: calculates its initial suggested speed and the
    /// fixed end of its first movement's authority, and moves it from the dispatch queue to the
    /// dispatched trains, awaiting placement.
    /// </summary>
    /// <remarks>
    /// Nothing is sent here. The caller then sends the train's physical dispatch
    /// (<see cref="TrainDispatchRequestMessage"/>: train, line, start block, ordered route) through
    /// <see cref="TrainDispatchCoordinator"/>; the legacy label-only <see cref="MovementRequestMessage"/>
    /// is never sent. The train stays <see cref="TrainReleaseStatus.AwaitingPlacement"/>, and its first
    /// complete movement request is issued only when the start block reports occupied (the Track
    /// Controller authorizes movement only for a train it sees in the request's target block).
    /// </remarks>
    /// <returns>A dispatcher-readable warning (e.g. the train is late), or null.</returns>
    /// <exception cref="DispatchException">The start block is not safe; nothing changed.</exception>
    private string? ReleaseTrain(DispatchQueueEntry entry)
    {
        var scheduledTrain = State.ScheduledTrains.FirstOrDefault(train => train.TrainId == entry.TrainId && train.LineId == entry.LineId)
            ?? throw new InvalidOperationException($"{TrainIds.DisplayName(entry.TrainId)} is queued but no longer scheduled.");

        var line = State.FindLine(scheduledTrain.LineId)
            ?? throw new InvalidOperationException($"{TrainIds.DisplayName(entry.TrainId)} is scheduled on unknown line '{scheduledTrain.LineId}'.");
        var route = ResolveRoute(scheduledTrain, line)
            ?? throw new InvalidOperationException($"{TrainIds.DisplayName(entry.TrainId)} uses a block that is no longer in the track layout.");

        var speed = ReleaseScheduledTrain(scheduledTrain, line, route, entry);
        return speed.IsLate
            ? $"{TrainIds.DisplayName(scheduledTrain.TrainId)} is behind schedule for {speed.TargetBlockId}; suggested the maximum permitted speed."
            : null;
    }

    /// <summary>
    /// The release itself, shared by scheduled (<see cref="ReleaseTrain"/>) and manual
    /// (<see cref="DispatchTrainManuallyAsync"/>) dispatch: checks the start block is safe, plans the initial
    /// suggested speed and the first movement's fixed authority end, removes <paramref name="entry"/> (if any)
    /// from the queue and records the train as dispatched, awaiting placement. Nothing is sent here.
    /// </summary>
    /// <param name="route">The line's blocks for <paramref name="scheduledTrain"/>'s route, aligned with it.</param>
    /// <exception cref="DispatchException">The start block is not safe; nothing changed.</exception>
    private SpeedSuggestion ReleaseScheduledTrain(ScheduledTrain scheduledTrain, CtcLineState line, List<CtcBlockState> route, DispatchQueueEntry? entry)
    {
        // Releasing a train with zero authority would leave it stranded. Hold it in the queue
        // instead; it is retried next tick. Unknown occupancy is as unsafe as occupied.
        int authorizedBlocks = AuthorityManager.CountAuthorizedBlocks(route, trainOccupiesStartBlock: false);
        if (authorizedBlocks == 0)
        {
            throw new DispatchException($"its start block {route[0].BlockId} is occupied, has unknown occupancy, or is closed for maintenance.");
        }

        // A route that revisits blocks or sets a switch two ways is requested segment by segment.
        int movementEnd = authorizedBlocks - 1;
        int segmentEnd = FirstSegmentEnd(line, scheduledTrain.Route.Select(block => block.BlockId).ToList(), 0, movementEnd, null);
        double authority = route.Take(segmentEnd + 1).Sum(block => block.LengthMeters);
        var speed = SpeedPlanner.CalculateInitialSpeed(scheduledTrain, route, State.SystemTime);

        if (entry is not null)
        {
            State.DispatchQueue.Remove(entry);
        }

        var dispatched = State.FindDispatchedTrain(scheduledTrain.TrainId);
        if (dispatched is null)
        {
            dispatched = new DispatchedTrainState { TrainId = scheduledTrain.TrainId };
            State.DispatchedTrains.Add(dispatched);
        }

        scheduledTrain.WasReleased = true;
        dispatched.LineId = scheduledTrain.LineId;
        dispatched.Purpose = TrainMovementPurpose.Service;
        dispatched.YardExitBlockId = string.Empty;
        dispatched.YardReturnWaitReason = string.Empty;
        dispatched.YardReturnRetryAfterUtc = null;
        dispatched.RetirementCommitted = false;
        dispatched.ReplacedYardReturn = false;
        dispatched.RestoreYardReturn = false;
        dispatched.DispatchRequest = null; // a fresh dispatch for this release
        dispatched.RouteUpdate = null;
        dispatched.TrackingStatus = string.Empty;
        dispatched.SuggestedSpeedMetersPerSecond = speed.SpeedMetersPerSecond;
        dispatched.SuggestedAuthorityMeters = authority;
        dispatched.AuthorityLimitRouteIndex = segmentEnd;
        dispatched.MovementEndRouteIndex = movementEnd;
        dispatched.NextSegmentWaitReason = string.Empty;

        // CTC knows where the train enters because it released it there: its starting block, a yard
        // entry checked when the schedule was queued (or when the manual dispatch was validated). From
        // now on the location follows sequential occupancy along the active route (TrainLocationTracker).
        dispatched.CurrentBlockId = scheduledTrain.StartBlockId;
        dispatched.PreviousBlockId = string.Empty;
        dispatched.ActiveRouteIndex = 0;
        dispatched.CurrentBlockOccupancyObserved = false;
        dispatched.LocationTracking.Reset($"Released at {scheduledTrain.StartBlockId}; awaiting occupancy of its start block after the dispatch.");
        ReplaceActiveRoute(dispatched, scheduledTrain.Route.Select(routeBlock => routeBlock.BlockId));

        // The Active Movement Plan starts as the schedule's timed blocks (with their dwell
        // times); its current stop, the schedule's next timed block, is what the speed was
        // planned toward. The dispatcher can change it later (UpdateMovementPlanStopAsync).
        dispatched.Stops.Clear();
        foreach (var stop in MovementPlanner.CreateStops(scheduledTrain))
        {
            dispatched.Stops.Add(stop);
        }

        dispatched.Phase = TrainMovementPhase.EnRoute;
        dispatched.ActualArrivalTime = null;
        dispatched.IsLegSuggestionPending = false;
        dispatched.Stops[0].PlannedSpeedMetersPerSecond = speed.SpeedMetersPerSecond;
        dispatched.Stops[0].TimingWarning = speed.ArrivalWarning;
        MovementPlanner.RecalculatePlannedSpeeds(dispatched, line, State.SystemTime);

        return speed;
    }

    /// <summary>
    /// The line's blocks for <paramref name="train"/>'s route, aligned with <see cref="ScheduledTrain.Route"/>;
    /// null if any scheduled block is not on the line.
    /// </summary>
    private static List<CtcBlockState>? ResolveRoute(ScheduledTrain train, CtcLineState line)
    {
        var route = new List<CtcBlockState>();
        foreach (var routeBlock in train.Route)
        {
            var block = line.Blocks.FirstOrDefault(block => block.BlockId == routeBlock.BlockId);
            if (block is null)
            {
                return null;
            }

            route.Add(block);
        }

        return route;
    }

    /// <inheritdoc />
    public CtcOperatingMode OperatingMode => State.OperatingMode;

    /// <summary>
    /// Switches between Automatic and Manual Mode. Only the mode changes: no movement request, physical
    /// dispatch, queued schedule, dispatched train, block, switch or maintenance state is touched, and the
    /// clock is not involved. The change takes effect on the next time update: in Manual Mode no scheduled
    /// train is released; back in Automatic Mode every queued train that became due meanwhile is released
    /// by the normal queue processing (<see cref="SetSystemTimeAsync"/>), with its start block checked.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="mode"/> is not a defined mode.</exception>
    public void SetOperatingMode(CtcOperatingMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown operating mode.");
        }

        if (State.OperatingMode == mode)
        {
            return;
        }

        // A reset returns CTC to Automatic Mode itself; switching meanwhile would only be undone.
        if (State.SystemReset.Phase == CtcSystemResetPhase.InProgress)
        {
            throw new InvalidOperationException(State.SystemReset.BlockingReason);
        }

        State.OperatingMode = mode;
        int queued = State.DispatchQueue.Count;
        string message = mode == CtcOperatingMode.Manual
            ? $"Manual Mode: scheduled departures are suspended ({queued} queued train(s) kept). Trains already dispatched continue normally."
            : $"Automatic Mode: queued trains are dispatched when System Time reaches their departure time ({queued} queued); any that became due during Manual Mode leave on the next time update if their start block is safe.";
        OnStateChanged(CtcStateChangeKind.OperatingMode, message: message);
    }

    /// <summary>
    /// Checks a manual dispatch against CTC's current state and plans its route and timing, exactly as
    /// <see cref="DispatchTrainManuallyAsync"/> would at this moment. Reserves no track, requests no switch
    /// and sends nothing.
    /// </summary>
    public ManualDispatchPreview PreviewManualDispatch(ManualDispatchRequest request) =>
        ManualDispatchPlanner.Plan(State, request, _clock.GetUtcNow(), _manualDispatchesInFlight);

    /// <summary>
    /// Manual Mode: starts <see cref="ManualDispatchRequest.TrainId"/> now, from a yard entry, toward its
    /// destination, without any schedule or clock tick. Everything is revalidated at this moment
    /// (<see cref="ManualDispatchPlanner"/>): the mode, line, train ID, the start block's yard-entry status and
    /// live safety, the destination, the shared clock, the arrival time and the route.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The departure time is the shared simulation clock's current time (<see cref="CtcSystemState.SystemTime"/>);
    /// the wall clock is never used. A paused clock is not resumed: the train is placed, and starts moving only
    /// once the simulation runs.
    /// </para>
    /// <para>
    /// From here the train follows the automatic release exactly (<see cref="ReleaseScheduledTrain"/>): it is
    /// recorded as dispatched, awaiting placement; its physical dispatch is sent through the Track Controller
    /// at once and retried until it settles (<see cref="TrainDispatchCoordinator"/>); its first movement request
    /// is issued only once its start block reports occupied. A send failure is recorded and retried, never
    /// thrown, so the dispatch is never lost or duplicated. An arrival that cannot be met within permitted
    /// speeds is a warning, never a reason to exceed them.
    /// </para>
    /// </remarks>
    /// <returns>A dispatcher-readable timing warning, or null.</returns>
    /// <exception cref="DispatchException">The dispatch is not allowed (dispatcher-readable reason); nothing changed or was sent.</exception>
    public async Task<string?> DispatchTrainManuallyAsync(ManualDispatchRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // One manual dispatch at a time: a repeated click or an overlapping request cannot start a second one.
        var manualDispatchesInFlight = _manualDispatchesInFlight;
        if (manualDispatchesInFlight.Count > 0)
        {
            throw new DispatchException("Another manual dispatch is still being sent; wait for it to finish.");
        }

        // The planner also refuses while a system reset is in progress or the last one failed.
        var plan = ManualDispatchPlanner.Plan(State, request, _clock.GetUtcNow());
        if (!plan.CanDispatch || plan.Train is not { } train || plan.Line is not { } line || plan.Route is not { } route)
        {
            throw new DispatchException(plan.Problem ?? "The manual dispatch is incomplete.");
        }

        using var operation = BeginOperation(cancellationToken);
        manualDispatchesInFlight.Add(train.TrainId);
        try
        {
            ReleaseScheduledTrain(train, line, route, entry: null);
            OnStateChanged(CtcStateChangeKind.TrainDispatched, train.StartBlockId, train.TrainId, plan.TimingWarning);

            // The physical dispatch goes out now, as for a released scheduled train; failures are recorded and retried.
            await _dispatches.SynchronizeAsync(State, operation.Token);
            operation.ThrowIfStale();
            return plan.TimingWarning;
        }
        finally
        {
            manualDispatchesInFlight.Remove(train.TrainId);
        }
    }

    /// <summary>
    /// Re-plans the CURRENT stop of a train that has already been released: the destination and
    /// arrival time the dispatcher chose for its next movement. The stop keeps its dwell when the
    /// destination is unchanged, and gets the new block's default dwell when it changes. See
    /// <see cref="UpdateMovementPlanStopAsync"/>.
    /// </summary>
    public Task<string?> UpdateDispatchedTrainPlanAsync(string trainId, string destinationBlockId, TimeSpan targetArrivalTime, CancellationToken cancellationToken = default)
    {
        var current = State.FindDispatchedTrain(trainId)?.CurrentStop;
        TimeSpan dwellTime = current is not null && current.BlockId == destinationBlockId
            ? current.DwellTime
            : State.FindBlock(destinationBlockId) is { } block ? DwellTimePolicy.GetDefaultDwellTime(block) : TimeSpan.Zero;

        return UpdateMovementPlanStopAsync(trainId, 0, destinationBlockId, targetArrivalTime, dwellTime, cancellationToken);
    }

    /// <summary>
    /// Changes one stop of a released train's Active Movement Plan (its destination block,
    /// arrival time and dwell time) and recalculates everything that depends on it. Only a new
    /// movement request is ever sent, never a release request.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <paramref name="stopIndex"/> 0 is the current stop (<see cref="DispatchedTrainState.CurrentStop"/>).
    /// Changing a stop's DESTINATION re-routes the movement into it (from the train's current
    /// block for stop 0, otherwise from the previous stop) with <see cref="RouteManager"/>; the
    /// changed stop becomes the end of the plan, so later stops of the old route are dropped. For
    /// stop 0 this re-plans the train from where it is, as before dwell times existed.
    /// </para>
    /// <para>
    /// Changing only the arrival or dwell time never changes the route. Dwell never moves the
    /// stop's own arrival; it delays the next movement, whose speed is planned from this stop's
    /// departure (<c>arrival + dwell</c>) to the next stop's arrival. A plan in which a stop is
    /// not entered after the train departs the previous one is rejected.
    /// </para>
    /// <para>
    /// The movement under way is re-planned only when it changes (stop 0's destination or arrival
    /// while en route: speed recalculated from now) or the route changes (authority end recalculated
    /// along the new route by <see cref="AuthorityManager"/>). For a train already on the track this
    /// replaces its movement request (the old one is cancelled first, the new one has a new request
    /// ID); a train still awaiting placement just keeps the new plan for its first request. Other
    /// edits, e.g. a dwell change, only update the planned timing. The train's state changes only
    /// after a needed send succeeded; the original schedule is never changed.
    /// </para>
    /// </remarks>
    /// <returns>A dispatcher-readable warning (e.g. an arrival time cannot be met), or null.</returns>
    /// <exception cref="ArgumentException">The train or block ID is blank.</exception>
    /// <exception cref="DispatchException">
    /// The train is not dispatched, its current block is unknown, the stop does not exist, the
    /// destination is not on its line or is where the movement starts, no route reaches it, a
    /// block on the route has no speed limit, the dwell is negative, or the times are impossible.
    /// Nothing was sent or changed.
    /// </exception>
    /// <exception cref="Exceptions.MessageSendException">The request could not be delivered; nothing changed.</exception>
    public async Task<string?> UpdateMovementPlanStopAsync(
        string trainId,
        int stopIndex,
        string destinationBlockId,
        TimeSpan arrivalTime,
        TimeSpan dwellTime,
        CancellationToken cancellationToken = default)
    {
        Guard.NotNullOrWhiteSpace(trainId, nameof(trainId));
        Guard.NotNullOrWhiteSpace(destinationBlockId, nameof(destinationBlockId));

        if (State.SystemReset.BlockingReason is { } resetReason)
        {
            throw new DispatchException(resetReason);
        }

        using var operation = BeginOperation(cancellationToken);
        cancellationToken = operation.Token;

        string trainName = TrainIds.DisplayName(trainId);
        var train = State.FindDispatchedTrain(trainId)
            ?? throw new DispatchException($"{trainName} has not been dispatched.");

        var line = State.FindLine(train.LineId)
            ?? throw new DispatchException($"{trainName} is on unknown line '{train.LineId}'.");

        // Once the Track Model reports the train passing its yard boundary, retirement and a re-plan cannot both
        // commit: retirement wins (the Track Model refuses route updates from then on as well).
        if (train.RetirementCommitted)
        {
            throw new DispatchException($"{trainName} is entering the yard at {train.YardExitBlockId}; its retirement is committed and its plan can no longer change.");
        }

        if (string.IsNullOrEmpty(train.CurrentBlockId)
            || !line.Blocks.Any(block => block.BlockId == train.CurrentBlockId)
            || train.ActiveRouteIndex < 0
            || train.ActiveRouteIndex >= train.ActiveRouteBlockIds.Count)
        {
            throw new DispatchException($"{trainName}'s current block is unknown, so no route can be planned from it.");
        }

        // A re-plan routes from the current block, so that block must be supported by the evidence.
        if (train.CurrentBlockOccupancyObserved && !train.LocationTracking.SupportsMovementPlanning)
        {
            throw new DispatchException($"{trainName}'s movement plan cannot be changed now: {DescribeTracking(train)}");
        }

        if (stopIndex < 0 || (stopIndex >= train.Stops.Count && !(stopIndex == 0 && train.Stops.Count == 0)))
        {
            throw new DispatchException($"{trainName}'s movement plan has no stop {stopIndex + 1}.");
        }

        if (!line.Blocks.Any(block => block.BlockId == destinationBlockId))
        {
            throw new DispatchException($"Block {destinationBlockId} is not on {line.Name}.");
        }

        // A yard return is generated: it has no dispatcher time or dwell to edit. A new destination cancels it.
        if (stopIndex < train.Stops.Count && train.Stops[stopIndex].IsYardReturn && train.Stops[stopIndex].BlockId == destinationBlockId)
        {
            throw new DispatchException($"{trainName}'s return to the yard via {destinationBlockId} is generated automatically and has no scheduled time or dwell. Choose a different destination to cancel the yard return.");
        }

        if (DwellTimePolicy.Validate(dwellTime) is { } dwellError)
        {
            throw new DispatchException($"{trainName} at {destinationBlockId}: {dwellError}");
        }

        // Work on copies, normalized so the route starts at the current block, and commit only
        // after any needed send succeeded.
        int offset = train.ActiveRouteIndex;
        var routeIds = train.ActiveRouteBlockIds.Skip(offset).ToList();
        var stops = train.Stops.Select(stop => new MovementPlanStop
        {
            BlockId = stop.BlockId,
            ArrivalTime = stop.ArrivalTime,
            DwellTime = stop.DwellTime,
            RouteIndex = stop.RouteIndex - offset,
            PlannedSpeedMetersPerSecond = stop.PlannedSpeedMetersPerSecond,
            TimingWarning = stop.TimingWarning,
            IsYardReturn = stop.IsYardReturn,
            IsArrivalEstimated = stop.IsArrivalEstimated,
        }).ToList();

        bool destinationChanged = stopIndex >= stops.Count || stops[stopIndex].BlockId != destinationBlockId;
        bool arrivalChanged = destinationChanged || stops[stopIndex].ArrivalTime != arrivalTime;
        bool dwellChanged = destinationChanged || stops[stopIndex].DwellTime != dwellTime;

        // A new destination for a train that completed its service (returning to the yard, or awaiting a yard route)
        // puts it back in service: the yard return is cancelled and planned again after the new final stop.
        bool resumesService = destinationChanged && (train.Purpose == TrainMovementPurpose.ReturnToYard || train.Phase == TrainMovementPhase.Completed);
        bool wasYardReturn = train.Purpose == TrainMovementPurpose.ReturnToYard;
        if (destinationChanged)
        {
            int fromIndex = stopIndex == 0 ? 0 : stops[stopIndex - 1].RouteIndex;
            string fromBlockId = routeIds[fromIndex];
            if (destinationBlockId == fromBlockId)
            {
                throw new DispatchException(stopIndex == 0
                    ? $"{trainName}'s current block is already {destinationBlockId}; choose a destination beyond it."
                    : $"{trainName}'s previous stop is already {destinationBlockId}; choose a different destination.");
            }

            // The train continues in the direction it is travelling: from the block it entered the start from.
            string? enteredFrom = fromIndex > 0 ? routeIds[fromIndex - 1] : train.PreviousBlockId;
            var path = RouteManager.FindRoute(line, fromBlockId, destinationBlockId, enteredFrom)
                ?? throw new DispatchException(stopIndex == 0
                    ? $"No route on {line.Name} connects {trainName}'s current block {fromBlockId} to {destinationBlockId}."
                    : $"No route on {line.Name} connects {trainName}'s stop {fromBlockId} to {destinationBlockId}.");

            routeIds = routeIds.Take(fromIndex).Concat(path.Select(block => block.BlockId)).ToList();
            stops = stops.Take(stopIndex).ToList();
            stops.Add(new MovementPlanStop
            {
                BlockId = destinationBlockId,
                ArrivalTime = arrivalTime,
                DwellTime = dwellTime,
                RouteIndex = routeIds.Count - 1,
            });
        }
        else
        {
            stops[stopIndex].ArrivalTime = arrivalTime;
            stops[stopIndex].DwellTime = dwellTime;
        }

        if (MovementPlanner.ValidateStopTiming(trainId, stops) is { } timingError)
        {
            throw new DispatchException(timingError);
        }

        // A new destination for the current stop re-plans the train from where it is. Otherwise a
        // train at its current stop stays there, dwelling for the (possibly changed) dwell time.
        var phase = train.Phase;
        var actualArrivalTime = train.ActualArrivalTime;
        if (stopIndex == 0 && destinationChanged)
        {
            phase = TrainMovementPhase.EnRoute;
            actualArrivalTime = null;
        }
        else if (stopIndex == 0 && phase != TrainMovementPhase.EnRoute)
        {
            var ready = actualArrivalTime + dwellTime;
            phase = ready is { } readyTime && State.SystemTime < readyTime
                ? TrainMovementPhase.Dwelling
                : stops.Count > 1 ? TrainMovementPhase.Arrived : TrainMovementPhase.Completed;
        }

        var routeBlocks = routeIds.Select(id => line.Blocks.First(block => block.BlockId == id)).ToList();
        // The movement under way ends at stop 0, so only its destination or arrival affects it;
        // its dwell only affects the movement after it.
        bool currentMovementChanged = stopIndex == 0 && phase == TrainMovementPhase.EnRoute && arrivalChanged;
        bool movementReplanned = currentMovementChanged || destinationChanged;

        SpeedSuggestion? speed = null;
        if (currentMovementChanged)
        {
            speed = SpeedPlanner.CalculateSpeedToTarget(routeBlocks.Take(stops[0].RouteIndex + 1).ToList(), stops[0].ArrivalTime, State.SystemTime);
        }

        // Authority follows the route; its end is recalculated (along the unchanged or new route) only
        // when the movement is re-planned anyway. The train occupies its own current block.
        int authorizedBlocks = movementReplanned ? AuthorityManager.CountAuthorizedBlocks(routeBlocks, trainOccupiesStartBlock: true) : 0;
        int movementEnd = movementReplanned ? authorizedBlocks - 1 : Math.Max(train.MovementEndRouteIndex, train.AuthorityLimitRouteIndex) - offset;
        int authorityLimit = movementReplanned ? FirstSegmentEnd(line, routeIds, 0, movementEnd, train.PreviousBlockId) : train.AuthorityLimitRouteIndex - offset;
        double authority = movementReplanned ? routeBlocks.Take(authorityLimit + 1).Sum(block => block.LengthMeters) : train.SuggestedAuthorityMeters;
        double suggestedSpeed = speed?.SpeedMetersPerSecond ?? train.SuggestedSpeedMetersPerSecond;

        if (movementReplanned && MovementRequestPlanner.IsEligible(train, phase))
        {
            var request = MovementRequestPlanner.Plan(line, train.TrainId, routeIds, 0, authorityLimit, train.PreviousBlockId, suggestedSpeed);

            // If sending throws, the exception propagates and the train's plan is deliberately
            // left untouched: CTC must not claim a movement it never requested.
            await _movements.ReplaceAsync(train, request, cancellationToken);

            // A system reset meanwhile removed the train: nothing of this edit may reach the new run.
            operation.ThrowIfStale();

            // The train retired (or its retirement was committed) while the request was being sent: retirement wins,
            // and the request just sent is cancelled with the train's others.
            if (!State.DispatchedTrains.Contains(train) || train.RetirementCommitted)
            {
                if (!State.DispatchedTrains.Contains(train))
                {
                    MovementRequestCoordinator.HandOverRetiredRequests(State, train);
                }

                throw new DispatchException($"{trainName} entered the yard while the new plan was being sent; its retirement is committed and the plan was not applied.");
            }
        }

        train.SuggestedSpeedMetersPerSecond = suggestedSpeed;
        train.SuggestedAuthorityMeters = authority;
        train.AuthorityLimitRouteIndex = authorityLimit;
        train.MovementEndRouteIndex = movementEnd;
        train.NextSegmentWaitReason = string.Empty;

        // From now on occupancy is interpreted along this route. It starts at the current block,
        // so the train stays where it is; whether that block has been seen occupied is unchanged.
        ReplaceActiveRoute(train, routeIds);
        train.ActiveRouteIndex = 0;

        train.Stops.Clear();
        foreach (var stop in stops)
        {
            train.Stops.Add(stop);
        }

        if (resumesService)
        {
            train.Purpose = TrainMovementPurpose.Service;
            train.YardExitBlockId = string.Empty;
            train.YardReturnWaitReason = string.Empty;
            train.YardReturnRetryAfterUtc = null;
            train.RestoreYardReturn = false;
            train.ReplacedYardReturn = wasYardReturn;
        }

        // The track maps a placed train's position along its route and knows where the train is to stop: tell it the
        // new route and stop instructions (old instructions ahead of the train are replaced, so a destination that
        // was removed no longer causes a stop). A train still awaiting placement gets a new dispatch for the new plan
        // on the next pass instead.
        if (destinationChanged || dwellChanged)
        {
            _dispatches.QueueRouteUpdate(train, routeIds, TrainDispatchCoordinator.ServiceStopsOf(train, 0));
        }

        train.Phase = phase;
        train.ActualArrivalTime = actualArrivalTime;
        if (currentMovementChanged)
        {
            train.IsLegSuggestionPending = false;
            stops[0].PlannedSpeedMetersPerSecond = suggestedSpeed;
            stops[0].TimingWarning = speed?.ArrivalWarning;
        }

        var warnings = new List<string>();
        if (speed?.ArrivalWarning is { } arrivalWarning)
        {
            warnings.Add($"For {trainName}, {arrivalWarning}");
        }

        // Later movements: a changed arrival or dwell shifts the time available to the next stop.
        warnings.AddRange(MovementPlanner.RecalculatePlannedSpeeds(train, line, State.SystemTime));

        if (movementReplanned && authority <= 0)
        {
            warnings.Add($"{trainName}'s current block {train.CurrentBlockId} is closed for maintenance, so its suggested authority is 0.");
        }

        string? warning = warnings.Count == 0 ? null : string.Join(" ", warnings);
        OnStateChanged(CtcStateChangeKind.TrainMovementPlanUpdated, trainId: train.TrainId, message: warning);

        // Route update or re-dispatch: recorded and retried on failure, never thrown.
        await _dispatches.SynchronizeAsync(State, cancellationToken);
        return warning;
    }

    /// <summary>
    /// Stores a validated schedule and queues its trains for dispatch. Trains already
    /// scheduled on the same line(s) are replaced; other lines' schedules are kept.
    /// Everything is checked before any state changes, so a bad schedule is never partially queued.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A train is blank, not a supported train (only "001" to "010" can be dispatched),
    /// duplicated, uses an ID a train on another line already has (scheduled, queued or
    /// dispatched), is on an unknown line, has fewer than two route blocks or a block not on its
    /// line, does not start at one of its line's yard entries (<see cref="YardEntries"/>), or its schedule needs a speed above the permitted maximum
    /// (see <see cref="SpeedPlanner.ValidateFeasibility"/>).
    /// </exception>
    public void QueueSchedule(IEnumerable<ScheduledTrain> scheduledTrains)
    {
        ArgumentNullException.ThrowIfNull(scheduledTrains);

        // Dispatcher-readable, so no parameter name.
        if (State.SystemReset.BlockingReason is { } resetReason)
        {
            throw new ArgumentException(resetReason);
        }

        var trains = scheduledTrains.ToList();
        var trainIds = new HashSet<string>();
        var replacedLineIds = trains.Where(train => train is not null).Select(train => train.LineId).ToHashSet();
        foreach (var train in trains)
        {
            if (train is null || string.IsNullOrWhiteSpace(train.TrainId))
            {
                throw new ArgumentException("Every scheduled train needs a train ID.", nameof(scheduledTrains));
            }

            // Only the ten fleet trains (001-010) exist downstream; anything else would be
            // accepted here and then rejected by the Train Controller. Dispatcher-readable, so no parameter name.
            if (!TrainIds.IsSupported(train.TrainId))
            {
                throw new ArgumentException(TrainIds.UnsupportedMessage(train.TrainId));
            }

            if (!trainIds.Add(train.TrainId))
            {
                throw new ArgumentException($"{TrainIds.DisplayName(train.TrainId)} is scheduled more than once.", nameof(scheduledTrains));
            }

            // Train IDs are unique across the whole system, not per line.
            string? otherLineId = FindOtherLineUsingTrainId(train, replacedLineIds);
            if (otherLineId is not null)
            {
                string otherLine = State.FindLine(otherLineId)?.Name ?? otherLineId;
                throw new ArgumentException(
                    $"{TrainIds.DisplayName(train.TrainId)} is already scheduled, queued or dispatched on {otherLine}. Train IDs must be unique across all lines.");
            }

            var line = State.FindLine(train.LineId)
                ?? throw new ArgumentException($"Unknown line '{train.LineId}'.", nameof(scheduledTrains));

            if (train.Route.Count < 2 || !train.Route[0].IsTimed || !train.Route[^1].IsTimed)
            {
                throw new ArgumentException($"{TrainIds.DisplayName(train.TrainId)} needs a timed route start block and at least one later timed block.", nameof(scheduledTrains));
            }

            // A train enters service only from one of its line's yard entries (Route[0] is its
            // starting block). Dispatcher-readable, so no parameter name.
            string? startError = YardEntries.Validate(line, train.StartBlockId, TrainIds.DisplayName(train.TrainId), State.Lines);
            if (startError is not null)
            {
                throw new ArgumentException(startError);
            }

            var route = ResolveRoute(train, line)
                ?? throw new ArgumentException($"{TrainIds.DisplayName(train.TrainId)} uses a block that is not on {line.Name}.", nameof(scheduledTrains));

            for (int i = 0; i + 1 < route.Count; i++)
            {
                if (!route[i].ConnectedBlockIds.Contains(route[i + 1].BlockId))
                {
                    throw new ArgumentException($"{TrainIds.DisplayName(train.TrainId)}'s route goes from {route[i].BlockId} to {route[i + 1].BlockId}, which are not connected.", nameof(scheduledTrains));
                }
            }

            // An impossible schedule is rejected outright; it is never accepted with its speed clamped.
            // No parameter name, so the message stays dispatcher-readable as it is.
            string? infeasible = SpeedPlanner.ValidateFeasibility(train, route);
            if (infeasible is not null)
            {
                throw new ArgumentException(infeasible);
            }
        }

        var lineIds = trains.Select(train => train.LineId).ToHashSet();
        foreach (var replaced in State.ScheduledTrains.Where(train => lineIds.Contains(train.LineId)).ToList())
        {
            State.ScheduledTrains.Remove(replaced);
        }

        foreach (var train in trains)
        {
            State.ScheduledTrains.Add(train);
        }

        // Rebuild only the pending part of the queue. Already-dispatched trains (recorded in
        // DispatchedTrains) are never queued again, and entries being released right now are
        // kept as they are so they cannot be released twice.
        var inFlight = State.DispatchQueue.Where(entry => entry.QueueStatus == DispatchQueueStatus.Dispatching).ToList();
        var pending = State.ScheduledTrains
            .Where(train => State.FindDispatchedTrain(train.TrainId) is null)
            // A trip already run (its train may have retired since) is history, never queued again.
            .Where(train => !train.WasReleased)
            .Where(train => !inFlight.Any(entry => entry.TrainId == train.TrainId && entry.LineId == train.LineId))
            .Select(train => new DispatchQueueEntry
            {
                TrainId = train.TrainId,
                LineId = train.LineId,
                DepartureTime = train.DepartureTime,
            });

        var rebuilt = inFlight.Concat(pending).OrderBy(entry => entry.DepartureTime).ToList();
        State.DispatchQueue.Clear();
        foreach (var entry in rebuilt)
        {
            State.DispatchQueue.Add(entry);
        }

        OnStateChanged(CtcStateChangeKind.Schedule);
        OnStateChanged(CtcStateChangeKind.DispatchQueue);
    }

    /// <summary>
    /// The line of another train that already uses <paramref name="train"/>'s ID and will still
    /// exist once this schedule is queued, or null. Scheduled and pending trains on
    /// <paramref name="replacedLineIds"/> are about to be replaced, so they do not count; trains
    /// already dispatched or being released are never replaced, so they always do.
    /// </summary>
    private string? FindOtherLineUsingTrainId(ScheduledTrain train, IReadOnlySet<string> replacedLineIds)
    {
        bool OtherLine(string lineId) => lineId != train.LineId;

        return State.DispatchedTrains
                .Where(dispatched => dispatched.TrainId == train.TrainId && OtherLine(dispatched.LineId))
                .Select(dispatched => dispatched.LineId)
            .Concat(State.DispatchQueue
                .Where(entry => entry.TrainId == train.TrainId && OtherLine(entry.LineId)
                    && (entry.QueueStatus == DispatchQueueStatus.Dispatching || !replacedLineIds.Contains(entry.LineId)))
                .Select(entry => entry.LineId))
            .Concat(State.ScheduledTrains
                .Where(scheduled => scheduled.TrainId == train.TrainId && OtherLine(scheduled.LineId) && !replacedLineIds.Contains(scheduled.LineId))
                .Select(scheduled => scheduled.LineId))
            .FirstOrDefault();
    }

    /// <summary>
    /// Builds a maintenance request for a known block, with a new request ID that the Track
    /// Controller's acknowledgement will carry. Does not change CTC state; the requested state is
    /// recorded only once a request has actually been sent (see <see cref="CloseBlockAsync"/> and
    /// <see cref="ReopenBlockAsync"/>).
    /// </summary>
    public MaintenanceRequestMessage CreateMaintenanceRequest(string blockId, MaintenanceState requestedState)
    {
        GetBlock(blockId);

        return new MaintenanceRequestMessage
        {
            RequestId = NewRequestId(),
            BlockId = blockId,
            RequestedState = requestedState,
        };
    }

    public SwitchPositionRequestMessage CreateSwitchPositionRequest(string blockId, SwitchPosition requestedPosition)
    {
        var block = GetBlock(blockId);
        if (!block.HasSwitch)
        {
            throw new ArgumentException($"Block '{blockId}' has no switch.", nameof(blockId));
        }

        if (requestedPosition == SwitchPosition.Unknown)
        {
            throw new ArgumentException("A specific switch position must be requested.", nameof(requestedPosition));
        }

        return new SwitchPositionRequestMessage
        {
            RequestId = NewRequestId(),
            BlockId = blockId,
            RequestedPosition = requestedPosition,
        };
    }

    /// <summary>
    /// Builds the legacy label-only release intent. Never sent: physical dispatch uses
    /// <see cref="TrainDispatchRequestMessage"/> (see <see cref="TrainDispatchCoordinator"/>), and the
    /// Track Controller rejects this message. Kept for compatibility.
    /// Switch changes are requested separately via <see cref="CreateSwitchPositionRequest"/>.
    /// </summary>
    public MovementRequestMessage CreateMovementRequest(string trainId)
    {
        Guard.NotNullOrWhiteSpace(trainId, nameof(trainId));

        return new MovementRequestMessage
        {
            TrainId = trainId,
            RequestType = MovementRequestType.ReleaseTrain,
        };
    }

    /// <summary>
    /// Sends a request to the Track Controller to close a block for maintenance.
    /// </summary>
    /// <exception cref="ArgumentException">The block ID is blank or unknown to CTC.</exception>
    /// <exception cref="Exceptions.MessageSendException">The request could not be delivered.</exception>
    public async Task CloseBlockAsync(string blockId, CancellationToken cancellationToken = default)
    {
        var block = GetBlock(blockId);
        ThrowIfResetBlocksOperations();
        var request = CreateMaintenanceRequest(blockId, MaintenanceState.Closed);
        using var operation = BeginOperation(cancellationToken);

        // If sending throws, the exception propagates and the block's requested state
        // is deliberately left untouched: CTC must not claim a request it never issued.
        await _messageSender.SendAsync(request, operation.Token);

        // A system reset meanwhile cleared every pending request; this one must not reappear.
        operation.ThrowIfStale();

        // RequestedMaintenanceState == Closed means "CTC successfully issued a Close
        // request". It does NOT mean the Track Controller confirmed the block is closed;
        // ConfirmedMaintenanceState changes only when a BlockStatusMessage reports it.
        block.RequestedMaintenanceState = MaintenanceState.Closed;
        block.PendingMaintenanceRequestId = request.RequestId;

        OnStateChanged(CtcStateChangeKind.MaintenanceRequest, block.BlockId);
    }

    /// <summary>
    /// Sends a request to the Track Controller to reopen a block closed for maintenance.
    /// </summary>
    /// <exception cref="ArgumentException">The block ID is blank or unknown to CTC.</exception>
    /// <exception cref="Exceptions.MessageSendException">The request could not be delivered.</exception>
    public async Task ReopenBlockAsync(string blockId, CancellationToken cancellationToken = default)
    {
        var block = GetBlock(blockId);
        ThrowIfResetBlocksOperations();
        var request = CreateMaintenanceRequest(blockId, MaintenanceState.Open);
        using var operation = BeginOperation(cancellationToken);

        // As with CloseBlockAsync, a failed send leaves the requested state untouched.
        await _messageSender.SendAsync(request, operation.Token);
        operation.ThrowIfStale();

        // The block stays confirmed Closed (and unsafe for authority) until the Track
        // Controller reports it Open via ApplyBlockStatus.
        block.RequestedMaintenanceState = MaintenanceState.Open;
        block.PendingMaintenanceRequestId = request.RequestId;

        OnStateChanged(CtcStateChangeKind.MaintenanceRequest, block.BlockId);
    }

    /// <summary>
    /// Sends a request to the Track Controller to move a block's switch.
    /// </summary>
    /// <exception cref="ArgumentException">The block is unknown, has no switch, or the position is Unknown.</exception>
    /// <exception cref="Exceptions.MessageSendException">The request could not be delivered.</exception>
    public async Task SetSwitchPositionAsync(string blockId, SwitchPosition requestedPosition, CancellationToken cancellationToken = default)
    {
        var request = CreateSwitchPositionRequest(blockId, requestedPosition);
        ThrowIfResetBlocksOperations();
        using var operation = BeginOperation(cancellationToken);

        // The block's Switch is deliberately left untouched, even on success: it is the
        // wayside-reported position, which changes only through ApplyBlockStatus once the
        // Track Controller has actually moved the switch.
        await _messageSender.SendAsync(request, operation.Token);
        operation.ThrowIfStale();

        GetBlock(blockId).PendingSwitchRequestId = request.RequestId;
    }

    private static string NewRequestId() => Guid.NewGuid().ToString("N");

    /// <summary>The block whose outstanding request this acknowledgement answers; null when stale.</summary>
    private CtcBlockState? FindPendingBlock(RequestAcknowledgementMessage message, Func<CtcBlockState, string> pendingRequestId)
    {
        if (string.IsNullOrEmpty(message.RequestId) || string.IsNullOrEmpty(message.BlockId))
        {
            return null;
        }

        var block = State.FindBlock(message.BlockId);
        return block is not null && pendingRequestId(block) == message.RequestId ? block : null;
    }

    private static void ReplaceActiveRoute(DispatchedTrainState train, IEnumerable<string> blockIds)
    {
        var route = blockIds.ToList();
        train.ActiveRouteBlockIds.Clear();
        foreach (var blockId in route)
        {
            train.ActiveRouteBlockIds.Add(blockId);
        }
    }

    private void OnStateChanged(CtcStateChangeKind kind, string? blockId = null, string? trainId = null, string? message = null) =>
        StateChanged?.Invoke(this, new CtcStateChangedEventArgs(kind, blockId, trainId, message));

    private CtcBlockState GetBlock(string blockId)
    {
        Guard.NotNullOrWhiteSpace(blockId, nameof(blockId));

        return State.FindBlock(blockId) ?? throw new ArgumentException($"Unknown block '{blockId}'.", nameof(blockId));
    }

    /// <summary>
    /// One simulation run of CTC (between system resets). Its token cancels every operation begun in it;
    /// <see cref="Drained"/> completes once it was cancelled and every such operation has stopped.
    /// </summary>
    private sealed class OperationRun
    {
        private readonly CancellationTokenSource _cancellation = new CancellationTokenSource();
        private readonly TaskCompletionSource _drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _active;

        public CancellationToken Token => _cancellation.Token;

        public bool IsCancelled => _cancellation.IsCancellationRequested;

        public Task Drained => _drained.Task;

        public OperationScope Enter(CancellationToken outer)
        {
            Interlocked.Increment(ref _active);
            return new OperationScope(this, CancellationTokenSource.CreateLinkedTokenSource(outer, _cancellation.Token));
        }

        public void Exit()
        {
            if (Interlocked.Decrement(ref _active) == 0 && IsCancelled)
            {
                _drained.TrySetResult();
            }
        }

        public void Cancel()
        {
            _cancellation.Cancel();
            if (Volatile.Read(ref _active) == 0)
            {
                _drained.TrySetResult();
            }
        }
    }

    /// <summary>One asynchronous operation of a run; dispose it when the operation ends.</summary>
    private sealed class OperationScope : IDisposable
    {
        private readonly OperationRun _run;
        private readonly CancellationTokenSource _linked;
        private bool _disposed;

        public OperationScope(OperationRun run, CancellationTokenSource linked)
        {
            _run = run;
            _linked = linked;
        }

        /// <summary>Cancelled by the caller's token or by a system reset.</summary>
        public CancellationToken Token => _linked.Token;

        /// <summary>A system reset ended this operation's run: it must not change CTC's state any more.</summary>
        public bool IsStale => _run.IsCancelled;

        /// <exception cref="OperationCanceledException">A system reset ended this operation's run.</exception>
        public void ThrowIfStale()
        {
            if (IsStale)
            {
                throw new OperationCanceledException("A system reset ended this operation.", _run.Token);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _linked.Dispose();
            _run.Exit();
        }
    }
}
