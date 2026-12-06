using CTC.Core.Models;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace CTC.Core.Interfaces;

/// <summary>
/// Boundary between shared contract messages and CTC's own domain state.
/// Outgoing messages are transmitted only through an injected <see cref="IMessageSender"/>.
/// </summary>
public interface ICTCService
{
    /// <summary>
    /// Whole-system reset, local part: back to the startup operating state. Removes every dispatched
    /// train (on the track or awaiting placement), the dispatch queue and the loaded schedule, every
    /// movement and dispatch request, pending maintenance/switch requests and ticket sales; returns to
    /// Automatic Mode; marks every block Unknown until fresh Track Controller feedback arrives; keeps the
    /// track layout. Operations still running from before the reset are cancelled and can no longer
    /// change CTC's state. Raises <see cref="CtcStateChangeKind.SystemReset"/> once.
    /// </summary>
    void ResetOperations() { } // default: no-op, so test doubles need not implement it

    /// <summary>
    /// <see cref="ResetOperations"/>, then waits (bounded) until every operation started before the reset
    /// has stopped, so nothing it sends can reach another module after this returns.
    /// </summary>
    /// <param name="resetId">The coordinated reset this belongs to (its ResetMessage), if any.</param>
    Task ResetOperationsAsync(long? resetId = null, CancellationToken cancellationToken = default)
    {
        ResetOperations();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Applies the shared clock's report of the coordinated whole-system reset (carried on every clock
    /// update; repeated reports change nothing). While it is in progress, or after it failed, operations
    /// are refused; once it completed they are allowed again.
    /// </summary>
    void ApplySystemResetStatus(SystemResetStatus status) { } // default: no-op, so test doubles need not implement it

    CtcSystemState State { get; }

    /// <summary>
    /// Raised synchronously, on the calling thread, after any method changes <see cref="State"/>.
    /// Lets presentation layers refresh without the domain models knowing about UI.
    /// </summary>
    event EventHandler<CtcStateChangedEventArgs>? StateChanged;

    // Inbound: map shared contracts into CTC state.

    /// <summary>
    /// Brings CTC's territory in line with the Track Model's layout, line by line: an equivalent
    /// repeated layout changes nothing (live status, schedules, queue and train tracking survive),
    /// attribute changes are applied in place, and an incompatible topology change is applied only
    /// to a line with no released trains (otherwise that line keeps its topology and the refusal is
    /// reported). Block IDs are used verbatim and must be unique across all lines.
    /// </summary>
    /// <exception cref="ArgumentException">Blank or duplicate line/block IDs; nothing changed.</exception>
    TrackLayoutSyncResult ApplyTrackLayout(TrackLayoutMessage message);

    /// <summary>
    /// Records an anonymous block status report. When a block becomes occupied that is the next
    /// active-route block of exactly one dispatched train, that train's current block moves
    /// forward (raising <see cref="CtcStateChangeKind.TrainLocationUpdated"/>); the report itself
    /// never identifies a train.
    /// </summary>
    /// <remarks>
    /// A live report (with <see cref="BlockStatusMessage.ReportedAtUtc"/>) older than the one
    /// already applied is ignored, and its movement decision is applied only to the request it names.
    /// </remarks>
    void ApplyBlockStatus(BlockStatusMessage message);

    /// <summary>
    /// Applies one wayside report (e.g. a <see cref="BlockStatusBatchMessage"/>): all statuses and movement
    /// decisions first, then one train tracking evaluation over the report's occupancy changes, so tracking never
    /// depends on the order of blocks inside it. A status that cannot be applied is skipped, not thrown.
    /// </summary>
    /// <returns>Why each skipped status was not applied; empty when all were.</returns>
    IReadOnlyList<string> ApplyBlockStatuses(IReadOnlyList<BlockStatusMessage> messages);

    /// <summary>
    /// Records the Track Controller's answer (accepted for evaluation or rejected) to a CTC
    /// movement, maintenance or switch request. Stale or repeated answers are ignored.
    /// </summary>
    void ApplyRequestAcknowledgement(RequestAcknowledgementMessage message);

    /// <summary>
    /// Records a stage of one of CTC's physical dispatches or route updates, relayed by the Track
    /// Controller. Stale stages are ignored; none of them moves or identifies a train.
    /// </summary>
    void ApplyTrainDispatchStatus(TrainDispatchStatusMessage message);

    /// <summary>
    /// Treats every live block status not refreshed within the freshness window as Unknown (and
    /// unsafe for authority). Call periodically on wall time. Returns how many blocks went stale.
    /// </summary>
    int RefreshBlockStatusFreshness();

    /// <summary>
    /// Sends every due physical dispatch (and resends unsettled ones), then brings every released
    /// train's movement request at the Track Controller in line with its plan and tracked location:
    /// issues, replaces (cancelling the old request first) or cancels requests, and renews still-valid
    /// ones on wall time so the Track Controller's request watchdog keeps them alive. Renewal never
    /// changes a request's limits. Failures are reported, not thrown.
    /// </summary>
    Task SynchronizeMovementRequestsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies the Track Model's ticket sales for one line. A station snapshot REPLACES the line's station values
    /// and the line's throughput becomes the sum of its known, unique stations (the incoming line total is not
    /// used). A repeated or older snapshot of the same run, or one of a run that ended with a system reset, is
    /// ignored (returns false). A message without stations from a sender without a run ID is the line-level
    /// compatibility path: it sets the line total directly.
    /// </summary>
    /// <returns>True when the message was applied.</returns>
    /// <exception cref="ArgumentException">Unknown line, negative values, a station without an ID or listed twice; nothing changes.</exception>
    bool ApplyTicketSales(TicketSalesMessage message);

    /// <summary>
    /// Records the time reported by the external system clock, then releases every queued
    /// train whose departure time has been reached and whose start block is safe: the train leaves
    /// the queue awaiting placement, its physical dispatch is sent to the Track Controller, and its
    /// first movement request is issued once its start block reports occupied. Also starts the next
    /// movement of trains whose dwell ended.
    /// Dispatch failures are reported through <see cref="StateChanged"/>, not thrown.
    /// </summary>
    Task SetSystemTimeAsync(TimeSpan systemTime, CancellationToken cancellationToken = default);

    // Scheduling.

    /// <summary>
    /// Replaces the schedule for every line in <paramref name="scheduledTrains"/> and
    /// rebuilds the pending dispatch queue from it, ordered by departure time. Trains that
    /// have already been dispatched are never queued again. Does not dispatch by itself.
    /// A schedule that needs more than the permitted speed on any segment is rejected, as is
    /// one with a train ID outside the supported fleet ("001" to "010") or an ID another line
    /// already uses: train IDs are unique across the whole system.
    /// </summary>
    void QueueSchedule(IEnumerable<ScheduledTrain> scheduledTrains);

    // Operating mode and manual dispatch.

    /// <summary>
    /// How trains are started (<see cref="CtcSystemState.OperatingMode"/>). <see cref="CtcOperatingMode.Automatic"/>
    /// at start-up, and again after a whole-system reset (<see cref="ResetOperations"/>).
    /// </summary>
    CtcOperatingMode OperatingMode { get; }

    /// <summary>
    /// Switches between Automatic and Manual Mode while running. Only the mode changes: queued schedules,
    /// dispatched trains, movement requests, physical dispatches and their retries, the clock, the layout,
    /// train tracking and maintenance are untouched. In Manual Mode <see cref="SetSystemTimeAsync"/> releases
    /// no scheduled train; back in Automatic Mode overdue trains are released by the normal, safety-checked
    /// queue processing on the next time update. Raises <see cref="CtcStateChangeKind.OperatingMode"/> when it changes.
    /// </summary>
    void SetOperatingMode(CtcOperatingMode mode);

    /// <summary>
    /// Validates a manual dispatch and plans its route and timing with the rules
    /// <see cref="DispatchTrainManuallyAsync"/> applies, for the dispatcher's preview. Changes nothing and
    /// sends nothing (no track reserved, no switch requested, no authority).
    /// </summary>
    Dispatching.ManualDispatchPreview PreviewManualDispatch(Dispatching.ManualDispatchRequest request);

    /// <summary>
    /// Manual Mode only: immediately dispatches one train from a yard entry toward a destination block, departing
    /// at the shared clock's current time, through the same release and physical dispatch path as a scheduled
    /// train (physical dispatch via the Track Controller, retried until it settles; movement requests once the
    /// start block reports occupied). Everything is revalidated when called.
    /// </summary>
    /// <returns>A dispatcher-readable timing warning (e.g. the arrival cannot be met within permitted speeds), or null.</returns>
    /// <exception cref="Exceptions.DispatchException">The dispatch is not allowed (dispatcher-readable reason); nothing changed or was sent.</exception>
    Task<string?> DispatchTrainManuallyAsync(Dispatching.ManualDispatchRequest request, CancellationToken cancellationToken = default);

    // Outbound: build shared contracts for dispatcher actions (not sent).

    MaintenanceRequestMessage CreateMaintenanceRequest(string blockId, MaintenanceState requestedState);

    SwitchPositionRequestMessage CreateSwitchPositionRequest(string blockId, SwitchPosition requestedPosition);

    MovementRequestMessage CreateMovementRequest(string trainId);

    // Dispatcher actions that are actually sent to the Track Controller.

    /// <summary>
    /// Requests that the Track Controller close <paramref name="blockId"/> for maintenance.
    /// </summary>
    Task CloseBlockAsync(string blockId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Requests that the Track Controller reopen <paramref name="blockId"/> after maintenance.
    /// Records only the request; the block's confirmed maintenance state changes when the
    /// Track Controller reports it via <see cref="ApplyBlockStatus"/>.
    /// </summary>
    Task ReopenBlockAsync(string blockId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Requests that the Track Controller move the switch in <paramref name="blockId"/> to
    /// <paramref name="requestedPosition"/>. Does not change the block's switch state; that
    /// changes only when the Track Controller reports it via <see cref="ApplyBlockStatus"/>.
    /// </summary>
    Task SetSwitchPositionAsync(string blockId, SwitchPosition requestedPosition, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes an already-dispatched train's destination and/or arrival time: CTC routes it
    /// from its current (occupancy-inferred) block to <paramref name="destinationBlockId"/>, recalculates its
    /// suggested speed and authority, and (for a train on the track) replaces its movement request.
    /// The train's state changes only if any needed send succeeded.
    /// </summary>
    /// <returns>A dispatcher-readable warning (e.g. the arrival time cannot be met), or null.</returns>
    /// <exception cref="Exceptions.DispatchException">The plan cannot be applied (dispatcher-readable reason); nothing was sent.</exception>
    /// <exception cref="Exceptions.MessageSendException">The suggestion could not be delivered; nothing changed.</exception>
    Task<string?> UpdateDispatchedTrainPlanAsync(string trainId, string destinationBlockId, TimeSpan targetArrivalTime, CancellationToken cancellationToken = default);

    /// <summary>
    /// Changes one stop (<paramref name="stopIndex"/> 0 = current stop) of an already-dispatched
    /// train's Active Movement Plan: its destination, arrival time and dwell time. CTC validates
    /// the timing (each stop entered after the previous stop's arrival + dwell), recalculates the
    /// dependent suggested speeds, and replaces the movement request only when the movement under
    /// way or the route changed. A dwell change alone never changes the route or authority.
    /// </summary>
    /// <returns>A dispatcher-readable warning (e.g. an arrival time cannot be met), or null.</returns>
    /// <exception cref="Exceptions.DispatchException">The change cannot be applied (dispatcher-readable reason); nothing was sent or changed.</exception>
    /// <exception cref="Exceptions.MessageSendException">The suggestion could not be delivered; nothing changed.</exception>
    Task<string?> UpdateMovementPlanStopAsync(string trainId, int stopIndex, string destinationBlockId, TimeSpan arrivalTime, TimeSpan dwellTime, CancellationToken cancellationToken = default);
}
