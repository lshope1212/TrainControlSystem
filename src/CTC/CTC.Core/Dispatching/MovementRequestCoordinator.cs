using CTC.Core.Interfaces;
using CTC.Core.Models;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace CTC.Core.Dispatching;

/// <summary>
/// Owns CTC's movement requests at the Track Controller: the only code that sends, renews or
/// cancels a <see cref="MovementSuggestionMessage"/>.
/// </summary>
/// <remarks>
/// <para>
/// Each pass reconciles what every train SHOULD hold (<see cref="MovementRequestPlanner"/>) with
/// what CTC issued (<see cref="DispatchedTrainState.MovementRequest"/>), under one async lock, so
/// rapid status or clock messages and dispatcher actions can never interleave two updates for a
/// train. The result is idempotent: repeating a pass changes nothing.
/// </para>
/// <list type="bullet">
///   <item>Same plan: a true renewal. The same request ID and the same target, path, speed and
///   authority are resent once <see cref="RenewalInterval"/> of wall time has passed, so the Track
///   Controller's wall-clock request watchdog (10 s) keeps a still-valid request alive. A renewal
///   never adds distance. A request the Track Controller rejected is not renewed.</item>
///   <item>Block-to-block handoff (prepare, transfer, retire): while the Track Controller grants the
///   active request with authority reaching into the next block, a successor for that block (new
///   request ID, entry = the current block, the same fixed end point) is prepared behind it
///   (<see cref="DispatchedTrainState.StagedMovementRequest"/>). The Track Controller only stages it
///   (<see cref="RequestAcknowledgementOutcome.PreparedAsSuccessor"/>, never a grant) and, when it
///   observes the train entering that block, promotes it and retires the predecessor in one step.
///   When CTC then tracks the train into the block and the successor is exactly the plan it needs,
///   CTC adopts it as the active request: no cancel-then-request gap. The predecessor is cancelled
///   afterwards only as an idempotent clean-up. If the carried grant is shorter than the desired route,
///   CTC requests one fresh evaluation from the confirmed new block to advance the wayside window.</item>
///   <item>Extension or re-speed of a granted request (a block ahead became safe again, the movement's
///   end was extended after an obstruction cleared, or the departure from a stop sets a new speed; same
///   target and entry, the path unchanged or only continued):
///   the replacement, under a new request ID, is sent while the current grant stays in force, and the
///   Track Controller swaps it in for that target block in one evaluation, so recovery never puts a
///   false zero in front of a moving train (<see cref="CanReplaceInPlace"/>).</item>
///   <item>Different plan (the route was re-planned, a block ahead became unsafe, or no valid
///   successor was prepared): the old request (and any prepared successor) is cancelled first,
///   then a new request ID is issued, so no conflicting old request stays active.</item>
///   <item>No plan (awaiting placement, completed, no safe authority): the old request and any
///   prepared successor are cancelled.</item>
/// </list>
/// <para>
/// Renewal runs on wall time because the watchdog does: it does not speed up with the simulation
/// and continues while the simulation is paused. Pausing therefore neither expires a valid request
/// nor extends one, since no renewal ever changes a request's limits. If CTC stops (or loses its
/// pipe), renewals stop and the Track Controller's watchdog withdraws the authorization; prepared
/// successors expire under the same watchdog.
/// </para>
/// <para>
/// A send failure is recorded on the request and retried with the same request ID, so a retry can
/// never create a duplicate movement. Periodic passes retry a failed delivery at most once per
/// <see cref="RenewalInterval"/>, so an unreachable Track Controller cannot tie up every pass in
/// connection timeouts; a dispatcher action retries at once.
/// </para>
/// </remarks>
public sealed class MovementRequestCoordinator
{
    /// <summary>Wall time between renewals: well inside the Track Controller's 10 s request watchdog.</summary>
    public static readonly TimeSpan DefaultRenewalInterval = TimeSpan.FromSeconds(3);

    private readonly IMessageSender _sender;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

    public MovementRequestCoordinator(IMessageSender sender, TimeProvider? clock = null, TimeSpan? renewalInterval = null)
    {
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _clock = clock ?? TimeProvider.System;
        RenewalInterval = renewalInterval ?? DefaultRenewalInterval;
        if (RenewalInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(renewalInterval), "The renewal interval must be positive.");
        }
    }

    public TimeSpan RenewalInterval { get; }

    /// <summary>Raised (on the caller's thread) when a train's request changed, with a dispatcher-readable description.</summary>
    public event Action<DispatchedTrainState, string>? RequestChanged;

    /// <summary>
    /// Brings every dispatched train's request in line with its plan and renews the ones that are
    /// due. Send failures are recorded on the train and retried on the next pass, never thrown.
    /// </summary>
    public async Task SynchronizeAsync(CtcSystemState state, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await CancelRetiredAsync(state, cancellationToken);
            foreach (var train in state.DispatchedTrains.ToList())
            {
                // A system reset cancels the pass: no train of the previous run is sent after it.
                cancellationToken.ThrowIfCancellationRequested();
                var line = state.FindLine(train.LineId);
                var desired = line is null ? null : MovementRequestPlanner.Plan(line, train);
                try
                {
                    await ApplyAsync(train, line, desired, renewIfDue: true, rollBackOnFailure: false, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Recorded on the request; the next pass retries.
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Replaces <paramref name="train"/>'s request with <paramref name="desired"/> (cancelling the old
    /// one, and any prepared successor, first) for a plan the caller commits only if this succeeds.
    /// </summary>
    /// <exception cref="Exceptions.MessageSendException">A send failed. The train then holds no new request.</exception>
    public async Task ReplaceAsync(DispatchedTrainState train, MovementRequestPlan? desired, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(train);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            // A dispatcher re-plan sets a new end point: it never adopts a successor prepared for the old one.
            await ApplyAsync(train, line: null, desired, renewIfDue: false, rollBackOnFailure: true, cancellationToken, allowHandoff: false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// A train retired: every request it holds (active, prepared successor, pending clean-ups) is handed to
    /// <see cref="CtcSystemState.RetiredTrainCancellations"/>, cancelled at the Track Controller on the next pass
    /// and retried until delivered, so no authority or reservation of the retired train is renewed or left behind.
    /// The train itself no longer holds any request.
    /// </summary>
    public static void HandOverRetiredRequests(CtcSystemState state, DispatchedTrainState train)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(train);

        foreach (var request in new[] { train.MovementRequest, train.StagedMovementRequest }.OfType<MovementRequestState>().Concat(train.UncancelledRequests))
        {
            if (request.HasBeenAttempted && !state.RetiredTrainCancellations.Any(pending => pending.RequestId == request.RequestId))
            {
                state.RetiredTrainCancellations.Add(request);
            }
        }

        train.MovementRequest = null;
        train.StagedMovementRequest = null;
        train.UncancelledRequests.Clear();
    }

    /// <summary>Cancels retired trains' requests; a failed send stays queued for the next pass (never thrown).</summary>
    private async Task CancelRetiredAsync(CtcSystemState state, CancellationToken cancellationToken)
    {
        foreach (var retired in state.RetiredTrainCancellations.ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _sender.SendAsync(retired.Plan.ToCancellation(retired.RequestId), cancellationToken);
                state.RetiredTrainCancellations.Remove(retired);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The Track Controller's watchdog withdraws an unrenewed request anyway; retry on the next pass.
                return;
            }
        }
    }

    /// <summary>
    /// Records the Track Controller's acknowledgement of a movement request (active or prepared
    /// successor). Returns the train it belongs to, or null when it is stale (not a request CTC still
    /// holds) or a repeat.
    /// </summary>
    public DispatchedTrainState? ApplyAcknowledgement(CtcSystemState state, RequestAcknowledgementMessage acknowledgement)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(acknowledgement);

        var (train, request) = FindByRequestId(state, acknowledgement.RequestId);
        bool retired = acknowledgement.Outcome == RequestAcknowledgementOutcome.Rejected && acknowledgement.IsRetiredMovement;
        if (request is null || request.IsRetired
            || (!retired && request.Acknowledgement == acknowledgement.Outcome && request.AcknowledgementDetail == acknowledgement.Detail))
        {
            return null;
        }

        request.Acknowledgement = acknowledgement.Outcome;
        request.IsRetired = retired;
        request.AcknowledgementDetail = acknowledgement.Detail ?? string.Empty;
        if (acknowledgement.Outcome == RequestAcknowledgementOutcome.Rejected)
        {
            // A rejected request authorizes nothing, whatever an earlier report said.
            SetAuthorization(request, MovementAuthorizationState.None, 0, 0, string.Empty);
        }

        return train;
    }

    /// <summary>
    /// Records the Track Controller's authorization for the request targeting <paramref name="blockId"/>.
    /// A live report without a decision means the wayside holds no request there. Returns the
    /// affected train, or null when nothing changed or the report is for a request CTC does not hold.
    /// </summary>
    /// <remarks>
    /// A report may name a prepared successor CTC has not adopted yet (the Track Controller promoted
    /// it at the train's transition, and the report arrived before CTC moved the train): it is
    /// recorded on that successor, which CTC adopts on its next pass.
    /// </remarks>
    public DispatchedTrainState? ApplyAuthorization(CtcSystemState state, string blockId, MovementAuthorizationReport? report, bool isLiveReport)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (report is null)
        {
            if (!isLiveReport)
            {
                return null;
            }

            var holder = state.DispatchedTrains.FirstOrDefault(train => train.MovementRequest is { } held
                && held.Plan.TargetBlockId == blockId
                && held.Authorization != MovementAuthorizationState.None);
            if (holder?.MovementRequest is not { } lost)
            {
                return null;
            }

            SetAuthorization(lost, MovementAuthorizationState.None, 0, 0, "The Track Controller reports no request for this block.");
            return holder;
        }

        var (train, request) = FindByRequestId(state, report.RequestId);
        if (request is null || request.IsRetired || request.Plan.TargetBlockId != blockId)
        {
            return null;
        }

        bool changed = request.Authorization != report.State
            || Math.Abs(request.AuthorizedSpeedMetersPerSecond - report.AuthorizedSpeedMetersPerSecond) > 1e-9
            || Math.Abs(request.AuthorizedAuthorityMeters - report.AuthorizedAuthorityMeters) > 1e-9
            || request.AuthorizationReason != (report.Reason ?? string.Empty)
            || request.SupersededRequestId != (report.SupersededRequestId ?? string.Empty);

        // The wayside evaluating it means it accepted it, even if that acknowledgement was lost.
        request.Acknowledgement ??= RequestAcknowledgementOutcome.AcceptedForEvaluation;
        if (!changed)
        {
            return null;
        }

        request.SupersededRequestId = report.SupersededRequestId ?? string.Empty;
        SetAuthorization(request, report.State, report.AuthorizedSpeedMetersPerSecond, report.AuthorizedAuthorityMeters, report.Reason ?? string.Empty);
        return train;
    }

    /// <summary>Dispatcher-readable summary of a train's request, e.g. for status text.</summary>
    public static string Describe(DispatchedTrainState train)
    {
        ArgumentNullException.ThrowIfNull(train);

        string name = TrainIds.DisplayName(train.TrainId);
        if (train.MovementRequest is not { } request)
        {
            return train.ReleaseStatus == TrainReleaseStatus.AwaitingPlacement
                ? $"{name} holds no movement request: it is awaiting placement on the track."
                : $"{name} holds no movement request.";
        }

        string route = request.Plan.PathBlockIds.Count == 0
            ? $"block {request.Plan.TargetBlockId}"
            : $"blocks {request.Plan.TargetBlockId} to {request.Plan.PathBlockIds[^1]}";
        string state = request.IsRetired ? "ended at the Track Controller, waiting for current block authority" : request.Delivery switch
        {
            MovementRequestDelivery.Failed => $"not delivered ({request.DeliveryError})",
            MovementRequestDelivery.NotSent => "not sent yet",
            _ => request.Acknowledgement switch
            {
                null => "delivered, awaiting Track Controller acknowledgement",
                RequestAcknowledgementOutcome.Rejected => $"rejected by the Track Controller: {request.AcknowledgementDetail}",
                _ => request.Authorization switch
                {
                    MovementAuthorizationState.Approved => "authorized by the Track Controller",
                    MovementAuthorizationState.Restricted => $"authorized with restrictions: {request.AuthorizationReason}",
                    MovementAuthorizationState.Withheld => $"accepted, but authority withheld: {request.AuthorizationReason}",
                    _ => request.Acknowledgement == RequestAcknowledgementOutcome.PreparedAsSuccessor ? "prepared as a successor" : "accepted for evaluation",
                },
            },
        };
        string handoff = request.SupersededRequestId.Length > 0 && request.IsMovementAuthorized
            ? " Authority was handed over from the previous block's request."
            : string.Empty;
        string successor = train.StagedMovementRequest is { } staged
            ? staged.IsRetired ? $" The request for block {staged.Plan.TargetBlockId} ended." : staged.Acknowledgement switch
            {
                RequestAcknowledgementOutcome.Rejected => $" The successor for block {staged.Plan.TargetBlockId} was rejected: {staged.AcknowledgementDetail}",
                RequestAcknowledgementOutcome.PreparedAsSuccessor => $" Successor for block {staged.Plan.TargetBlockId} prepared (not a grant; it takes over when the train enters that block).",
                _ => $" Successor for block {staged.Plan.TargetBlockId} sent, awaiting preparation.",
            }
            : string.Empty;
        return $"{name} movement request for {route} ({request.Plan.AuthorityMeters:0} m): {state}.{handoff}{successor}";
    }

    private async Task ApplyAsync(DispatchedTrainState train, CtcLineState? line, MovementRequestPlan? desired, bool renewIfDue, bool rollBackOnFailure, CancellationToken cancellationToken, bool allowHandoff = true)
    {
        await RetryCleanupAsync(train, cancellationToken);

        var current = train.MovementRequest;
        var staged = train.StagedMovementRequest;

        // Adopt only a successor the Track Controller reports taking over. If it was still staged,
        // cancelling the predecessor can retire its ID. The ordinary replacement below then needs
        // a fresh ID so the wayside can evaluate it from the newly occupied block.
        if (allowHandoff && current is not null && desired is not null && staged is not null && !current.Plan.Matches(desired)
            && staged.Plan.Matches(desired) && staged.SupersededRequestId == current.RequestId
            && staged.Acknowledgement != RequestAcknowledgementOutcome.Rejected)
        {
            train.MovementRequest = staged;
            train.StagedMovementRequest = null;
            staged.PredecessorRequestId = null; // renewed from now on as an ordinary request
            QueueCleanup(train, current);
            Notify(train, $"{TrainIds.DisplayName(train.TrainId)}'s movement authority passed from block {current.Plan.TargetBlockId} to block {staged.Plan.TargetBlockId} under the prepared request.");
            await RetryCleanupAsync(train, cancellationToken);
            current = staged;
            staged = null;

            // A prepared handoff carries only the old grant's endpoint. Once CTC has
            // confirmed the new block, request a fresh evaluation of its desired route.
            // This advances a wayside's bounded window without extending a handoff or
            // repeatedly renewing a larger allowance inside the same block.
            current.RefreshAfterHandoff = current.IsMovementAuthorized && current.AuthorizedAuthorityMeters > 0
                && desired.AuthorityMeters > current.AuthorizedAuthorityMeters + 1e-6;
        }

        // CTC corrected the train's location back to a block whose request the wayside had already ended (it
        // acted on the same occupancy CTC has now taken back, promoting the successor for a block the train is not
        // in). No handoff can follow: that successor is withdrawn and the request reissued under a new ID from the
        // corrected block, as an ordinary request the Track Controller evaluates from scratch.
        if (current is not null && desired is not null && current.Plan.Matches(desired) && current.IsRetired
            && train.LocationTracking.RequiresFreshMovementRequest)
        {
            train.LocationTracking.RequiresFreshMovementRequest = false;
            train.MovementRequest = null;
            QueueCleanup(train, current);
            await WithdrawSuccessorAsync(train, cancellationToken);
            await RetryCleanupAsync(train, cancellationToken);
            current = null;
        }

        if (current is not null && desired is not null && current.Plan.Matches(desired))
        {
            // Retain the flag if delivery fails, so a later pass retries the fresh evaluation.
            if (current.RefreshAfterHandoff && !current.IsRetired && current.IsMovementAuthorized)
            {
                await ReplaceInPlaceAsync(train, line, current, desired, cancellationToken);
                return;
            }

            if (current.Acknowledgement == RequestAcknowledgementOutcome.Rejected)
            {
                // The wayside may already have promoted the successor. Keep it until CTC observes
                // the new block, then adopt it through the normal handoff path above.
                if (!current.IsRetired)
                    await WithdrawSuccessorAsync(train, cancellationToken);
                return;
            }

            if (IsDue(current, renewIfDue))
            {
                await SendAsync(train, current, cancellationToken);
            }

            if (line is not null && !current.IsRetired)
            {
                await SynchronizeSuccessorAsync(train, line, current, renewIfDue, cancellationToken);
            }

            return;
        }

        if (current is not null && desired is not null && CanReplaceInPlace(current, desired, staged))
        {
            await ReplaceInPlaceAsync(train, line, current, desired, cancellationToken);
            return;
        }

        if (current is not null)
        {
            if (current.HasBeenAttempted)
            {
                // Throws on failure: the old request stays recorded and is cancelled on a later pass,
                // and the replacement is not sent while the old one may still be active.
                await _sender.SendAsync(current.Plan.ToCancellation(current.RequestId), cancellationToken);
            }

            train.MovementRequest = null;
            await WithdrawSuccessorAsync(train, cancellationToken);
            if (desired is null)
            {
                Notify(train, $"{TrainIds.DisplayName(train.TrainId)}'s movement request for block {current.Plan.TargetBlockId} was cancelled.");
                return;
            }
        }
        else
        {
            await WithdrawSuccessorAsync(train, cancellationToken);
        }

        if (desired is null)
        {
            return;
        }

        var request = new MovementRequestState(Guid.NewGuid().ToString("N"), desired);
        train.MovementRequest = request;
        train.LocationTracking.RequiresFreshMovementRequest = false; // this is the fresh request
        try
        {
            await SendAsync(train, request, cancellationToken);
        }
        catch (Exception ex) when (rollBackOnFailure && ex is not OperationCanceledException)
        {
            train.MovementRequest = null;
            throw;
        }
    }

    /// <summary>
    /// Whether <paramref name="desired"/> may replace the granted <paramref name="current"/> request without a
    /// cancellation first: same train, target and entry block, its path the current path or a continuation of it
    /// (never shorter, never another route), with at least the current authority, and a different plan (more
    /// blocks, e.g. a block ahead became safe again or the movement's end was extended after an obstruction cleared,
    /// or a new speed, e.g. the departure from a stop). The current request must be delivered, accepted, not retired
    /// and actually granted, and no prepared successor may have taken over from it. Shortening, re-routing or a new
    /// target still cancel first.
    /// </summary>
    private static bool CanReplaceInPlace(MovementRequestState current, MovementRequestPlan desired, MovementRequestState? staged)
    {
        const double tolerance = 1e-9;
        var plan = current.Plan;
        return current.Delivery == MovementRequestDelivery.Delivered
            && current.Acknowledgement is not (null or RequestAcknowledgementOutcome.Rejected)
            && !current.IsRetired
            && current.IsMovementAuthorized
            && current.PredecessorRequestId is null
            && desired.TrainId == plan.TrainId
            && desired.TargetBlockId == plan.TargetBlockId
            && desired.EntryBlockId == plan.EntryBlockId
            && desired.PathBlockIds.Count >= plan.PathBlockIds.Count
            && desired.PathBlockIds.Take(plan.PathBlockIds.Count).SequenceEqual(plan.PathBlockIds)
            && desired.AuthorityMeters >= plan.AuthorityMeters - tolerance
            && desired.SpeedMetersPerSecond > 0
            && (desired.PathBlockIds.Count > plan.PathBlockIds.Count || Math.Abs(desired.SpeedMetersPerSecond - plan.SpeedMetersPerSecond) >= tolerance)
            && (staged is null || (!staged.IsRetired && !staged.IsMovementAuthorized && staged.SupersededRequestId.Length == 0));
    }

    /// <summary>
    /// Extends (or re-speeds) a granted movement without a zero-authority gap: the replacement (a NEW request ID, evaluated by the
    /// Track Controller from scratch) is sent for the same target block while the current grant stays in force, and
    /// the Track Controller swaps it in for that block's current request in one evaluation (it holds one request per
    /// target block). Cancelling first, as an ordinary re-plan does, would withdraw the moving train's authority until
    /// the replacement is granted. Only the prepared successor, which re-expressed the old end point, is withdrawn
    /// first (by its own ID; that never touches the active grant), and a new one is prepared once the extension is
    /// granted.
    /// </summary>
    /// <remarks>
    /// If the replacement cannot be delivered, the current (shorter, still valid) request remains the train's request,
    /// the send failure is thrown, and the extension is retried on a later pass. The replaced request is not cancelled afterwards: the Track
    /// Controller no longer holds it under that ID, so a cancellation would only be refused.
    /// </remarks>
    private async Task ReplaceInPlaceAsync(DispatchedTrainState train, CtcLineState? line, MovementRequestState current, MovementRequestPlan desired, CancellationToken cancellationToken)
    {
        await WithdrawSuccessorAsync(train, cancellationToken);
        var request = new MovementRequestState(Guid.NewGuid().ToString("N"), desired);
        // Throws on failure (never delivered): the shorter grant is still the train's request, and callers that
        // committed a longer plan for this request roll it back.
        await SendAsync(train, request, cancellationToken);

        train.MovementRequest = request;
        train.LocationTracking.RequiresFreshMovementRequest = false;
        string change = desired.PathBlockIds.Count > current.Plan.PathBlockIds.Count
            ? $"was extended from {current.Plan.AuthorityMeters:0} m to {desired.AuthorityMeters:0} m (through {desired.PathBlockIds[^1]})"
            : $"was re-planned at {desired.SpeedMetersPerSecond * 3.6:0.#} km/h over the same route";
        Notify(train, $"{TrainIds.DisplayName(train.TrainId)}'s movement request at block {desired.TargetBlockId} {change}; the previous grant stays in force until the Track Controller evaluates the replacement.");

        // Prepare the handoff at once (the Track Controller promotes it only if it grants the replacement into the next
        // block): a train restarting just short of a boundary would otherwise cross it before CTC saw the grant.
        if (line is not null && MovementRequestPlanner.PlanSuccessor(line, train, request, anticipateGrant: true) is { } successor)
        {
            var staged = new MovementRequestState(Guid.NewGuid().ToString("N"), successor, request.RequestId);
            train.StagedMovementRequest = staged;
            try
            {
                await SendAsync(train, staged, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Recorded on the successor and retried (or re-planned) on the next pass; the replacement itself was sent.
            }
        }
    }

    /// <summary>
    /// Keeps the prepared successor in line with the active request: prepares it once the Track
    /// Controller grants authority reaching into the next block, renews it like any request, replaces
    /// it when the plan for the next block changes, and withdraws it when no valid successor exists
    /// (the grant was withheld or no longer reaches the next block).
    /// </summary>
    private async Task SynchronizeSuccessorAsync(DispatchedTrainState train, CtcLineState line, MovementRequestState current, bool renewIfDue, CancellationToken cancellationToken)
    {
        var plan = MovementRequestPlanner.PlanSuccessor(line, train, current);
        var staged = train.StagedMovementRequest;

        // A successor staged together with an in-place replacement waits for the replacement's first decision; the
        // Track Controller cannot promote it before granting the replacement into the successor's block anyway.
        if (plan is null && staged is not null && staged.PredecessorRequestId == current.RequestId && current.IsAwaitingFirstDecision
            && MovementRequestPlanner.PlanSuccessor(line, train, current, anticipateGrant: true) is { } anticipated && staged.Plan.Matches(anticipated))
        {
            return;
        }

        if (staged is not null && (plan is null || !staged.Plan.Matches(plan) || staged.PredecessorRequestId != current.RequestId))
        {
            await WithdrawSuccessorAsync(train, cancellationToken);
            staged = null;
        }

        if (plan is null)
        {
            return;
        }

        if (staged is null)
        {
            staged = new MovementRequestState(Guid.NewGuid().ToString("N"), plan, current.RequestId);
            train.StagedMovementRequest = staged;
            await SendAsync(train, staged, cancellationToken);
            return;
        }

        if (staged.Acknowledgement != RequestAcknowledgementOutcome.Rejected && IsDue(staged, renewIfDue))
        {
            await SendAsync(train, staged, cancellationToken);
        }
    }

    /// <summary>Drops the prepared successor; one the Track Controller may hold is cancelled (idempotent).</summary>
    private async Task WithdrawSuccessorAsync(DispatchedTrainState train, CancellationToken cancellationToken)
    {
        if (train.StagedMovementRequest is not { } staged)
        {
            return;
        }

        train.StagedMovementRequest = null;
        QueueCleanup(train, staged);
        await RetryCleanupAsync(train, cancellationToken);
    }

    private static void QueueCleanup(DispatchedTrainState train, MovementRequestState retired)
    {
        if (retired.HasBeenAttempted && !train.UncancelledRequests.Any(request => request.RequestId == retired.RequestId))
        {
            train.UncancelledRequests.Add(retired);
        }
    }

    /// <summary>Sends pending clean-up cancellations. Never throws for a send failure: they are retried on the next pass.</summary>
    private async Task RetryCleanupAsync(DispatchedTrainState train, CancellationToken cancellationToken)
    {
        foreach (var retired in train.UncancelledRequests.ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _sender.SendAsync(retired.Plan.ToCancellation(retired.RequestId), cancellationToken);
                train.UncancelledRequests.Remove(retired);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The Track Controller's watchdog withdraws an unrenewed request anyway; retry later.
                return;
            }
        }
    }

    private bool IsDue(MovementRequestState request, bool renewIfDue) => request.Delivery switch
    {
        MovementRequestDelivery.Delivered => renewIfDue && IsAtLeastRenewalIntervalAgo(request.LastDeliveredAtUtc),
        MovementRequestDelivery.Failed => !renewIfDue || IsAtLeastRenewalIntervalAgo(request.LastAttemptAtUtc),
        _ => true,
    };

    private async Task SendAsync(DispatchedTrainState train, MovementRequestState request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        bool initial = request.Delivery != MovementRequestDelivery.Delivered;
        request.HasBeenAttempted = true;
        request.LastAttemptAtUtc = _clock.GetUtcNow();
        try
        {
            await _sender.SendAsync(request.Plan.ToMessage(request.RequestId, request.PredecessorRequestId), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            bool newlyFailed = request.Delivery != MovementRequestDelivery.Failed || request.DeliveryError != ex.Message;
            request.Delivery = MovementRequestDelivery.Failed;
            request.DeliveryError = ex.Message;
            if (newlyFailed)
            {
                Notify(train, Describe(train));
            }

            throw;
        }

        request.Delivery = MovementRequestDelivery.Delivered;
        request.DeliveryError = string.Empty;
        request.LastDeliveredAtUtc = _clock.GetUtcNow();
        if (initial)
        {
            // Renewals are routine and silent.
            Notify(train, Describe(train));
        }
    }

    private bool IsAtLeastRenewalIntervalAgo(DateTimeOffset? time) => time is not { } at || _clock.GetUtcNow() - at >= RenewalInterval;

    private static void SetAuthorization(MovementRequestState request, MovementAuthorizationState state, double speed, double authority, string reason)
    {
        request.Authorization = state;
        request.AuthorizedSpeedMetersPerSecond = speed;
        request.AuthorizedAuthorityMeters = authority;
        request.AuthorizationReason = reason;
    }

    /// <summary>The train and request (active or prepared successor) CTC holds with <paramref name="requestId"/>; both null when none.</summary>
    public static (DispatchedTrainState? Train, MovementRequestState? Request) FindRequest(CtcSystemState state, string? requestId)
    {
        ArgumentNullException.ThrowIfNull(state);
        return FindByRequestId(state, requestId);
    }

    /// <summary>The train and request (active or prepared successor) with <paramref name="requestId"/>.</summary>
    private static (DispatchedTrainState? Train, MovementRequestState? Request) FindByRequestId(CtcSystemState state, string? requestId)
    {
        if (string.IsNullOrEmpty(requestId))
        {
            return (null, null);
        }

        foreach (var train in state.DispatchedTrains)
        {
            if (train.MovementRequest?.RequestId == requestId)
            {
                return (train, train.MovementRequest);
            }

            if (train.StagedMovementRequest?.RequestId == requestId)
            {
                return (train, train.StagedMovementRequest);
            }
        }

        return (null, null);
    }

    private void Notify(DispatchedTrainState train, string message) => RequestChanged?.Invoke(train, message);
}
