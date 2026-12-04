using CTC.Core.Dispatching;
using CTC.Core.Exceptions;
using CTC.Core.Models;
using CTC.Core.Services;
using CTC.Core.Tracking;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrainControl.Tests.CTC;

/// <summary>
/// Evidence-based train tracking (<see cref="TrainLocationTracker"/>, <see cref="TrainLocationTracking"/>): CTC
/// still infers locations only from anonymous occupancy and its own dispatch/route knowledge, but an occupancy the
/// evidence does not support (no recent wayside authority into the block, physically implausible timing, a refused
/// dispatch, several possible trains) no longer produces a definitive location. The Track Controller is played by
/// hand: occupancy and its authorization reports exactly as it would send them.
/// </summary>
[TestClass]
public class CtcTrainTrackingConfidenceTests
{
    private static readonly TimeSpan Noon = new TimeSpan(12, 0, 0);

    private sealed record Harness(CTCService Service, FakeMessageSender Sender, ManualClock Clock, List<CtcStateChangedEventArgs> Changes)
    {
        public DispatchedTrainState Train(string trainId = "001") => Service.State.FindDispatchedTrain(trainId)!;

        public TrainLocationTracking Tracking(string trainId = "001") => Train(trainId).LocationTracking;

        public void Occupy(params string[] blockIds)
        {
            foreach (var id in blockIds)
            {
                BlueLine.Report(Service, id, OccupancyState.Occupied);
            }
        }

        public void Clear(params string[] blockIds)
        {
            foreach (var id in blockIds)
            {
                BlueLine.Report(Service, id, OccupancyState.Clear);
            }
        }

        public List<CtcStateChangedEventArgs> Of(CtcStateChangeKind kind) => Changes.Where(e => e.Kind == kind).ToList();

        public List<MovementSuggestionMessage> Requests() => Sender.SentMessages.OfType<MovementSuggestionMessage>().ToList();

        /// <summary>The wayside's report of <paramref name="blockId"/> with its decision on <paramref name="request"/>.</summary>
        public void Report(string blockId, OccupancyState occupancy, MovementRequestState request, MovementAuthorizationState state = MovementAuthorizationState.Approved, double? authority = null, string superseded = "") =>
            Service.ApplyBlockStatus(Status(blockId, occupancy, request, state, authority, superseded));

        public static BlockStatusMessage Status(string blockId, OccupancyState occupancy, MovementRequestState? request = null, MovementAuthorizationState state = MovementAuthorizationState.Approved, double? authority = null, string superseded = "") => new BlockStatusMessage
        {
            BlockId = blockId,
            Occupancy = occupancy,
            Movement = request is null ? null : new MovementAuthorizationReport
            {
                RequestId = request.RequestId,
                TrainId = request.Plan.TrainId,
                State = state,
                AuthorizedSpeedMetersPerSecond = state is MovementAuthorizationState.Approved or MovementAuthorizationState.Restricted ? request.Plan.SpeedMetersPerSecond : 0,
                AuthorizedAuthorityMeters = state is MovementAuthorizationState.Approved or MovementAuthorizationState.Restricted ? authority ?? request.Plan.AuthorityMeters : 0,
                SupersededRequestId = superseded,
            },
        };

        public void Acknowledge(MovementRequestState request, RequestAcknowledgementOutcome outcome, bool retired = false) =>
            Service.ApplyRequestAcknowledgement(new RequestAcknowledgementMessage
            {
                RequestId = request.RequestId,
                RequestType = nameof(MovementSuggestionMessage),
                Outcome = outcome,
                IsRetiredMovement = retired,
                BlockId = request.Plan.TargetBlockId,
                TrainId = request.Plan.TrainId,
            });

        /// <summary>The wayside accepts and fully grants the train's active request (reported on its target block).</summary>
        public MovementRequestState Grant(string trainId = "001")
        {
            var request = Train(trainId).MovementRequest!;
            Acknowledge(request, RequestAcknowledgementOutcome.AcceptedForEvaluation);
            Report(request.Plan.TargetBlockId, OccupancyState.Occupied, request);
            return request;
        }
    }

    /// <summary>Releases Train 001 (and any extra trains) at noon on the fixture Blue Line, with a manual wall clock.</summary>
    private static async Task<Harness> ReleasedAsync(TrackLayoutMessage? layout = null, params ScheduledTrain[] trains)
    {
        var sender = new FakeMessageSender();
        var clock = new ManualClock();
        var service = new CTCService(sender, clock);
        service.ApplyTrackLayout(layout ?? BlueLine.CreateLayout());
        BlueLine.ReportAllClear(service);
        service.QueueSchedule(trains.Length > 0 ? trains : [BlueLine.Train("001", Noon, timedBlocks: ["A1", "A3", "B10"])]);
        await service.SetSystemTimeAsync(Noon);
        var changes = new List<CtcStateChangedEventArgs>();
        service.StateChanged += (_, e) => changes.Add(e);
        return new Harness(service, sender, clock, changes);
    }

    /// <summary>Train 001 placed at A1 and granted authority along its route.</summary>
    private static async Task<(Harness H, MovementRequestState Active)> GrantedAsync()
    {
        var h = await ReleasedAsync();
        await BlueLine.PlaceTrainAsync(h.Service, "A1");
        var active = h.Grant();
        await h.Service.SynchronizeMovementRequestsAsync();
        h.Changes.Clear();
        return (h, active);
    }

    // ---------------------------------------------------------------- Normal movement

    [TestMethod]
    public async Task Release_StartsAwaitingPlacement_ThenStartBlockOccupancy_IsTracking()
    {
        var h = await ReleasedAsync();
        Assert.AreEqual(TrainTrackingState.AwaitingPlacement, h.Tracking().State);
        StringAssert.Contains(h.Tracking().Explanation, "awaiting occupancy of its start block");

        h.Occupy("A1");

        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
        Assert.IsTrue(h.Train().CurrentBlockOccupancyObserved);
        StringAssert.Contains(h.Tracking().Explanation, "detected at its start block A1");
        Assert.HasCount(1, h.Of(CtcStateChangeKind.TrainDetectedOnTrack));
    }

    [TestMethod]
    public async Task GrantedTransition_IsPrompt_AndStaysTracking()
    {
        var (h, _) = await GrantedAsync();

        h.Occupy("A2");

        Assert.AreEqual("A2", h.Train().CurrentBlockId, "No extra tick or delay: the transition is committed on the report itself.");
        Assert.AreEqual(1, h.Train().ActiveRouteIndex);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
        StringAssert.Contains(h.Tracking().Explanation, "Normal sequential occupancy transition into A2");
        StringAssert.Contains(h.Tracking().Explanation, "authority reached it");
        Assert.IsEmpty(h.Of(CtcStateChangeKind.TrainTrackingStatusChanged), "Normal tracking raises no uncertainty.");
    }

    [TestMethod]
    public async Task LongTrainSpanningThreeBlocks_AdvancesOncePerBlock_AndTrailingClearsNeverMoveIt()
    {
        var h = await ReleasedAsync();
        h.Occupy("A1", "A2", "A3"); // its front reaches A3 while its rear is still in A1
        Assert.AreEqual("A3", h.Train().CurrentBlockId);
        Assert.AreEqual(2, h.Train().ActiveRouteIndex);

        h.Clear("A1");
        h.Clear("A2");
        h.Occupy("A3");

        Assert.AreEqual("A3", h.Train().CurrentBlockId);
        Assert.AreEqual(2, h.Train().ActiveRouteIndex);
        Assert.HasCount(2, h.Of(CtcStateChangeKind.TrainLocationUpdated));
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
    }

    [TestMethod]
    public async Task RepeatedPhysicalVisit_IsTrackedByRouteIndex()
    {
        var h = await ReleasedAsync();
        h.Occupy("A1");
        var route = h.Train().ActiveRouteBlockIds;
        route.Clear();
        foreach (var id in new[] { "A1", "A2", "A3", "A2", "A1" })
        {
            route.Add(id); // a route that comes back through A2 (the tracker follows indexes, not block IDs)
        }

        h.Occupy("A2");
        h.Clear("A1");
        h.Occupy("A3");
        h.Clear("A2");
        h.Occupy("A2");

        Assert.AreEqual("A2", h.Train().CurrentBlockId);
        Assert.AreEqual(3, h.Train().ActiveRouteIndex, "The second visit of A2 is route position 3, not 1.");
    }

    [TestMethod]
    public async Task StationArrivalAndDwell_StartOnlyOnACommittedAdvance()
    {
        var h = await ReleasedAsync();
        await BlueLine.PlaceTrainAsync(h.Service, "A1");
        var withheld = h.Train().MovementRequest!;
        h.Acknowledge(withheld, RequestAcknowledgementOutcome.AcceptedForEvaluation);
        h.Report("A1", OccupancyState.Occupied, withheld, MovementAuthorizationState.Withheld);
        h.Clock.Advance(TimeSpan.FromSeconds(10)); // no recent grant reaching A2
        h.Occupy("A2");
        h.Clear("A1");
        h.Occupy("A3"); // A3 is a timed stop, but the train is only committed as far as A2 so far
        Assert.AreEqual("A2", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainMovementPhase.EnRoute, h.Train().Phase);

        h.Clear("A2");

        Assert.AreEqual("A3", h.Train().CurrentBlockId);
        Assert.AreNotEqual(TrainMovementPhase.EnRoute, h.Train().Phase, "Arrival at the stop counts once the move into it is supported.");
        Assert.IsNotNull(h.Train().ActualArrivalTime);
    }

    // ---------------------------------------------------------------- Fault-related occupancy

    [TestMethod]
    public async Task NextBlockOccupied_WithoutRecentAuthorityIntoIt_IsUncertain_AndNotAdvanced()
    {
        var h = await ReleasedAsync();
        await BlueLine.PlaceTrainAsync(h.Service, "A1");
        var request = h.Train().MovementRequest!;
        h.Acknowledge(request, RequestAcknowledgementOutcome.AcceptedForEvaluation);
        h.Report("A1", OccupancyState.Occupied, request, MovementAuthorizationState.Withheld);
        h.Changes.Clear();

        h.Occupy("A2"); // e.g. a broken rail ahead: it reports Occupied exactly like a train

        var tracking = h.Tracking();
        Assert.AreEqual("A1", h.Train().CurrentBlockId, "The last supported block is kept.");
        Assert.AreEqual(0, h.Train().ActiveRouteIndex);
        Assert.AreEqual(TrainTrackingState.Uncertain, tracking.State);
        Assert.AreEqual("A2", tracking.Pending!.BlockId);
        Assert.AreEqual(1, tracking.Pending.RouteIndex);
        StringAssert.Contains(tracking.Explanation, "Unexpected occupancy on next route block A2");
        Assert.AreEqual(OccupancyState.Occupied, h.Service.State.FindBlock("A2")!.Occupancy, "The block itself stays occupied.");
        Assert.IsEmpty(h.Of(CtcStateChangeKind.TrainLocationUpdated));
        Assert.IsEmpty(h.Of(CtcStateChangeKind.TrainMovementPhaseChanged));
        Assert.HasCount(1, h.Of(CtcStateChangeKind.TrainTrackingStatusChanged));
    }

    [TestMethod]
    public async Task UnexpectedOccupancyBeyondTheNextBlock_StaysAnonymous()
    {
        var (h, _) = await GrantedAsync();

        h.Occupy("A3");

        Assert.AreEqual("A1", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
        Assert.IsNull(h.Tracking().Pending);
    }

    [TestMethod]
    public async Task UncertainNextBlock_RemainsUnsafe_AndNoAuthorityOrSuccessorReachesIt()
    {
        var h = await ReleasedAsync();
        await BlueLine.PlaceTrainAsync(h.Service, "A1");
        var request = h.Train().MovementRequest!;
        h.Acknowledge(request, RequestAcknowledgementOutcome.AcceptedForEvaluation);
        h.Report("A1", OccupancyState.Occupied, request, MovementAuthorizationState.Withheld);
        h.Occupy("A2");
        int sent = h.Requests().Count;

        await h.Service.SynchronizeMovementRequestsAsync();

        var plan = MovementRequestPlanner.Plan(h.Service.State.FindLine(BlueLine.LineId)!, h.Train());
        Assert.IsNotNull(plan, "The train keeps a request for the block it is supported in.");
        Assert.IsEmpty(plan.PathBlockIds, "The occupied (possibly faulted) block is never covered.");
        Assert.IsNull(h.Train().StagedMovementRequest, "No successor is prepared toward an unresolved block.");
        Assert.IsFalse(h.Requests().Skip(sent).Any(m => m.IsActive && (m.TargetBlockId == "A2" || m.PathBlockIds.Contains("A2"))));
    }

    [TestMethod]
    public async Task FaultOnAnotherLine_DoesNotDisturbTheTrain()
    {
        var sender = new FakeMessageSender();
        var service = BlueLine.CreateTwoLineService(sender);
        service.QueueSchedule([BlueLine.Train("001", Noon), BlueLine.GreenTrain("002", Noon)]);
        await service.SetSystemTimeAsync(Noon);
        BlueLine.Report(service, "A1", OccupancyState.Occupied);
        BlueLine.Report(service, "G-A1", OccupancyState.Occupied);

        BlueLine.Report(service, "G-A3", OccupancyState.Occupied); // a fault on the other line

        BlueLine.Report(service, "A2", OccupancyState.Occupied);
        Assert.AreEqual("A2", service.State.FindDispatchedTrain("001")!.CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, service.State.FindDispatchedTrain("001")!.LocationTracking.State);
        Assert.AreEqual(TrainTrackingState.Tracking, service.State.FindDispatchedTrain("002")!.LocationTracking.State);
        Assert.AreEqual("G-A1", service.State.FindDispatchedTrain("002")!.CurrentBlockId);
    }

    [TestMethod]
    public async Task FaultInsideTheOccupiedBlock_CreatesNoSecondMovement()
    {
        var (h, _) = await GrantedAsync();
        h.Occupy("A2");
        h.Changes.Clear();

        // A2 is already occupied by the train; a failure there reports the same Occupied (and may flicker Unknown).
        h.Occupy("A2");
        BlueLine.Report(h.Service, "A2", OccupancyState.Unknown);
        h.Occupy("A2");

        Assert.AreEqual("A2", h.Train().CurrentBlockId);
        Assert.AreEqual(1, h.Train().ActiveRouteIndex);
        Assert.IsEmpty(h.Of(CtcStateChangeKind.TrainLocationUpdated));
    }

    [TestMethod]
    public async Task FaultThatClearsBeforeTheTrainMoves_RestoresTracking_WithoutAPhantomAdvance()
    {
        var h = await ReleasedAsync();
        await BlueLine.PlaceTrainAsync(h.Service, "A1");
        var request = h.Train().MovementRequest!;
        h.Acknowledge(request, RequestAcknowledgementOutcome.AcceptedForEvaluation);
        h.Report("A1", OccupancyState.Occupied, request, MovementAuthorizationState.Withheld);
        h.Occupy("A2");
        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking().State);
        h.Changes.Clear();

        h.Clear("A2");

        Assert.AreEqual("A1", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
        Assert.IsNull(h.Tracking().Pending);
        StringAssert.Contains(h.Tracking().Explanation, "Tracking recovered: the unexpected occupancy of A2 cleared");
        Assert.IsEmpty(h.Of(CtcStateChangeKind.TrainLocationUpdated));
    }

    [TestMethod]
    public async Task IndistinguishableFault_IsAdvancedHonestly_ThenCorrected_WhenTheOccupancyClearsBehindATrainThatNeverLeft()
    {
        // The train holds authority into A2 and A2 reports Occupied at a plausible time: CTC cannot tell a
        // failure from the train, so it advances (any occupancy-based CTC would). When A2 clears while A1 has
        // stayed occupied and A3 stayed clear, the train cannot have entered A2: the advance is taken back.
        var (h, active) = await GrantedAsync();
        var staged = h.Train().StagedMovementRequest!;
        h.Acknowledge(staged, RequestAcknowledgementOutcome.PreparedAsSuccessor);
        var stopsBefore = h.Train().Stops.Select(stop => stop.BlockId).ToList();

        h.Report("A2", OccupancyState.Occupied, staged, superseded: active.RequestId);
        await h.Service.SynchronizeMovementRequestsAsync();
        Assert.AreEqual("A2", h.Train().CurrentBlockId);
        Assert.AreEqual(staged.RequestId, h.Train().MovementRequest!.RequestId, "The handoff is adopted as usual.");
        h.Changes.Clear();
        int sent = h.Requests().Count;

        h.Clear("A2");

        Assert.AreEqual("A1", h.Train().CurrentBlockId);
        Assert.AreEqual(0, h.Train().ActiveRouteIndex);
        Assert.AreEqual(string.Empty, h.Train().PreviousBlockId);
        CollectionAssert.AreEqual(stopsBefore, h.Train().Stops.Select(stop => stop.BlockId).ToList());
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
        StringAssert.Contains(h.Tracking().Explanation, "Tracking corrected: A2 cleared while A1");
        Assert.HasCount(1, h.Of(CtcStateChangeKind.TrainLocationUpdated));

        await h.Service.SynchronizeMovementRequestsAsync();
        var reissued = h.Requests().Skip(sent).Last(m => m.IsActive);
        Assert.AreEqual("A1", reissued.TargetBlockId, "A fresh request from the corrected block.");
        Assert.AreNotEqual(active.RequestId, reissued.RequestId);
        Assert.IsTrue(h.Requests().Skip(sent).Any(m => !m.IsActive && m.RequestId == staged.RequestId), "The request for A2 is cancelled.");
    }

    [TestMethod]
    public async Task UncertainNextBlock_Recovers_WhenTheTrainsBlockClearsWhileTheNextStaysOccupied()
    {
        var h = await ReleasedAsync();
        await BlueLine.PlaceTrainAsync(h.Service, "A1");
        var request = h.Train().MovementRequest!;
        h.Acknowledge(request, RequestAcknowledgementOutcome.AcceptedForEvaluation);
        h.Report("A1", OccupancyState.Occupied, request, MovementAuthorizationState.Withheld);
        h.Occupy("A2");
        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking().State);
        h.Changes.Clear();

        h.Clear("A1"); // a physically plausible movement despite the withdrawn authority (e.g. momentum)

        Assert.AreEqual("A2", h.Train().CurrentBlockId);
        Assert.AreEqual(1, h.Train().ActiveRouteIndex);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
        StringAssert.Contains(h.Tracking().Explanation, "Tracking recovered: A1 cleared while A2 stayed occupied");
        Assert.HasCount(1, h.Of(CtcStateChangeKind.TrainLocationUpdated));
    }

    [TestMethod]
    public async Task UnexpectedOccupancyAtTheStartBlock_BeforeTheDispatchWasDelivered_IsNotAPlacement()
    {
        var sender = new FakeMessageSender { ExceptionToThrow = new MessageSendException("Track Controller is not connected.") };
        var service = new CTCService(sender, new ManualClock());
        service.ApplyTrackLayout(BlueLine.CreateLayout());
        BlueLine.ReportAllClear(service);
        service.QueueSchedule([BlueLine.Train("001", Noon)]);
        await service.SetSystemTimeAsync(Noon);
        var train = service.State.FindDispatchedTrain("001")!;
        Assert.AreEqual(MovementRequestDelivery.Failed, train.DispatchRequest!.Delivery);

        BlueLine.Report(service, "A1", OccupancyState.Occupied);

        Assert.IsFalse(train.CurrentBlockOccupancyObserved);
        Assert.AreEqual(TrainTrackingState.Uncertain, train.LocationTracking.State);
        Assert.AreEqual(PendingObservationKind.Placement, train.LocationTracking.Pending!.Kind);
        Assert.IsNull(train.MovementRequest);

        // The dispatch goes through, and the Track Model reports the placement: now the occupancy is the train.
        sender.ExceptionToThrow = null;
        await service.SynchronizeMovementRequestsAsync();
        service.ApplyTrainDispatchStatus(new TrainDispatchStatusMessage
        {
            RequestId = train.DispatchRequest!.RequestId,
            TrainId = "001",
            StartBlockId = "A1",
            Stage = TrainDispatchStage.Placed,
            ReportedBy = "Track Model",
        });

        Assert.IsTrue(train.CurrentBlockOccupancyObserved);
        Assert.AreEqual(TrainTrackingState.Tracking, train.LocationTracking.State);
    }

    [TestMethod]
    public async Task RefusedDispatch_IsNotTakenAsProofTheOccupancyIsNotTheTrain_ButIsExplained()
    {
        // The Track Model reports "placement withdrawn" (Rejected) also when a train is placed by hand, so a refusal
        // cannot prove the start-block occupancy is not the train: CTC keeps tracking it and states the limitation.
        var h = await ReleasedAsync();
        await BlueLine.PlaceTrainAsync(h.Service, "A1");
        Assert.IsNotNull(h.Train().MovementRequest);

        h.Service.ApplyTrainDispatchStatus(new TrainDispatchStatusMessage
        {
            RequestId = h.Train().DispatchRequest!.RequestId,
            TrainId = "001",
            StartBlockId = "A1",
            Stage = TrainDispatchStage.Rejected,
            IsRetryable = true,
            Detail = "Placement withdrawn: superseded by a manual block placement at A1.",
            ReportedBy = "Track Model",
        });
        await h.Service.SynchronizeMovementRequestsAsync();

        Assert.IsTrue(h.Train().CurrentBlockOccupancyObserved);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
        StringAssert.Contains(h.Tracking().Explanation, "cannot tell whether the occupancy is the train or a failure");
        Assert.IsNotNull(h.Train().MovementRequest);
    }

    // ---------------------------------------------------------------- Movement authorization

    [TestMethod]
    public async Task PromotedSuccessorInTheSameReport_SupportsTheTransition_EvenWithNoEarlierGrantOnRecord()
    {
        // The grant from A1 was never reported to CTC (lost/late), but the report carrying A2's occupancy
        // also carries the successor the Track Controller promoted there: one evaluation, one decision.
        var h = await ReleasedAsync();
        await BlueLine.PlaceTrainAsync(h.Service, "A1");
        var active = h.Train().MovementRequest!;
        h.Acknowledge(active, RequestAcknowledgementOutcome.AcceptedForEvaluation);
        h.Report("A1", OccupancyState.Occupied, active, MovementAuthorizationState.Withheld);
        h.Clock.Advance(TimeSpan.FromSeconds(10));
        var successor = new MovementRequestState("promoted", new MovementRequestPlan("001", "A2", "A1", ["A3"], 5, 100), active.RequestId);
        h.Train().StagedMovementRequest = successor;

        var rejected = h.Service.ApplyBlockStatuses(
        [
            Harness.Status("A1", OccupancyState.Occupied),
            Harness.Status("A2", OccupancyState.Occupied, successor, superseded: active.RequestId),
        ]);

        Assert.IsEmpty(rejected);
        Assert.AreEqual("A2", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
    }

    [TestMethod]
    public async Task DelayedDecision_OnTheCurrentRequest_DoesNotBlockTheTransition()
    {
        // The wayside answered an earlier request, but its decision on the one CTC holds now has not arrived when the
        // train enters the next block; the only decision in the same report is evaluated after the entry (withheld,
        // because the train's own front now occupies the block ahead). Neither counts against the move.
        var h = await ReleasedAsync();
        await BlueLine.PlaceTrainAsync(h.Service, "A1");
        var current = h.Train().MovementRequest!;
        h.Service.ApplyBlockStatuses([Harness.Status("A1", OccupancyState.Occupied)]); // a report with no decision yet

        h.Service.ApplyBlockStatuses(
        [
            Harness.Status("A1", OccupancyState.Occupied, current, MovementAuthorizationState.Withheld),
            Harness.Status("A2", OccupancyState.Occupied),
        ]);

        Assert.AreEqual("A2", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
        StringAssert.Contains(h.Tracking().Explanation, "has not arrived yet");
    }

    [TestMethod]
    public async Task EarlierWithheldDecision_RepeatedInTheEntryReport_StillCountsAsMadeBeforeIt()
    {
        var h = await ReleasedAsync();
        await BlueLine.PlaceTrainAsync(h.Service, "A1");
        var current = h.Train().MovementRequest!;
        h.Report("A1", OccupancyState.Occupied, current, MovementAuthorizationState.Withheld);
        h.Clock.Advance(TimeSpan.FromSeconds(10));

        h.Service.ApplyBlockStatuses(
        [
            Harness.Status("A1", OccupancyState.Occupied, current, MovementAuthorizationState.Withheld),
            Harness.Status("A2", OccupancyState.Occupied),
        ]);

        Assert.AreEqual("A1", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking().State);
    }

    [TestMethod]
    public async Task PreparedSuccessor_IsNotEvidence_OfAGrant()
    {
        var (h, active) = await GrantedAsync();
        var staged = h.Train().StagedMovementRequest!;
        h.Acknowledge(staged, RequestAcknowledgementOutcome.PreparedAsSuccessor);
        h.Report("A1", OccupancyState.Occupied, active, MovementAuthorizationState.Withheld);
        h.Clock.Advance(TimeSpan.FromSeconds(10)); // the earlier grant is no longer recent
        await h.Service.SetSystemTimeAsync(Noon + TimeSpan.FromSeconds(40));

        h.Occupy("A2");

        Assert.AreEqual("A1", h.Train().CurrentBlockId, "A successor that was only prepared grants nothing.");
        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking().State);
    }

    [TestMethod]
    public async Task WithdrawnGrant_NoLongerSupportsAMove_ButAMoveAfterTheWithdrawalIsStillFollowedOnEvidence()
    {
        // The grant reached A2, then the wayside withdrew it (e.g. a fault ahead). An occupancy of A2 now is not
        // supported by the old grant: it could be the fault. If the train really coasted on, its leaving A1 shows it.
        var (h, active) = await GrantedAsync();
        h.Report("A1", OccupancyState.Occupied, active, MovementAuthorizationState.Withheld);
        h.Clock.Advance(TimeSpan.FromSeconds(2));

        h.Occupy("A2");
        Assert.AreEqual("A1", h.Train().CurrentBlockId, "A withdrawn grant is not evidence of a move.");
        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking().State);

        h.Clear("A1");
        Assert.AreEqual("A2", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
    }

    [TestMethod]
    public async Task GrantStillInForce_SupportsTheMove()
    {
        var (h, _) = await GrantedAsync();
        h.Occupy("A2");

        Assert.AreEqual("A2", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
    }

    [TestMethod]
    public async Task PausedClock_DoesNotKeepAWithdrawnGrantAsEvidenceIndefinitely()
    {
        var (h, active) = await GrantedAsync();
        h.Report("A1", OccupancyState.Occupied, active, MovementAuthorizationState.Withheld);

        // Paused: no simulation time passes, but a minute of wall time does. Nothing physical moved meanwhile.
        h.Clock.Advance(TrainLocationTracker.AuthorityEvidenceMaxWallAge + TimeSpan.FromSeconds(1));
        h.Occupy("A2");

        Assert.AreEqual("A1", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking().State);
    }

    [TestMethod]
    public async Task AmbiguousOrUncertainTracking_NeverExtendsAuthority()
    {
        var (h, active) = await GrantedAsync();
        h.Report("A1", OccupancyState.Occupied, active, MovementAuthorizationState.Restricted, authority: BlueLine.BlockLengthMeters); // only within A1
        h.Clock.Advance(TimeSpan.FromSeconds(10));
        await h.Service.SetSystemTimeAsync(Noon + TimeSpan.FromSeconds(40));
        h.Occupy("A2");
        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking().State);
        int sent = h.Requests().Count;

        for (int i = 0; i < 3; i++)
        {
            h.Clock.Advance(MovementRequestCoordinator.DefaultRenewalInterval);
            await h.Service.SynchronizeMovementRequestsAsync();
        }

        foreach (var message in h.Requests().Skip(sent).Where(m => m.IsActive))
        {
            Assert.AreEqual("A1", message.TargetBlockId);
            Assert.IsLessThanOrEqualTo(active.Plan.AuthorityMeters + 1e-9, message.SuggestedAuthorityMeters, "Renewals never add distance.");
            Assert.IsFalse(message.PathBlockIds.Contains("A2"));
        }
    }

    [TestMethod]
    public async Task ImplausiblyEarlyTransition_WithoutAGrantSupportingIt_IsUncertain()
    {
        // No wayside reports (e.g. the TestUI): only the occupancy sequence and its timing are evidence.
        var h = await ReleasedAsync();
        h.Occupy("A1", "A2");
        h.Clear("A1");
        h.Clock.Advance(TimeSpan.FromSeconds(0.1));
        await h.Service.SetSystemTimeAsync(Noon + TimeSpan.FromSeconds(0.1));

        // 0.1 s after entering the 50 m block A2: nothing at 50 km/h crosses it that fast.
        h.Occupy("A3");

        Assert.AreEqual("A2", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking().State);
        StringAssert.Contains(h.Tracking().Explanation, "sooner than it could cross A2");

        h.Clear("A2"); // it really was the train: it left A2
        Assert.AreEqual("A3", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
    }

    [TestMethod]
    public async Task EarlyTransition_SupportedByAGrant_IsNotOverruledByTiming()
    {
        var (h, _) = await GrantedAsync();
        h.Occupy("A2");
        h.Clear("A1");
        h.Clock.Advance(TimeSpan.FromSeconds(0.1));
        await h.Service.SetSystemTimeAsync(Noon + TimeSpan.FromSeconds(0.1));

        h.Occupy("A3"); // the grant from A1 reaches A3

        Assert.AreEqual("A3", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
    }

    [TestMethod]
    public async Task CorrectionBeforeTheNextSync_WithdrawsThePromotedSuccessor_AndReissuesTheRetiredRequest()
    {
        // The wayside promoted the successor on A2's occupancy (a fault it cannot tell from a train either) and
        // retired the request at A1. CTC advanced too, then took the advance back before any synchronization ran.
        // The request it still holds for A1 is the very plan it needs, but it is retired: CTC withdraws the
        // successor for A2 and reissues the A1 request under a new ID instead of waiting for a handoff that cannot come.
        var (h, active) = await GrantedAsync();
        var staged = h.Train().StagedMovementRequest!;
        h.Acknowledge(staged, RequestAcknowledgementOutcome.PreparedAsSuccessor);
        h.Report("A2", OccupancyState.Occupied, staged, superseded: active.RequestId);
        Assert.AreEqual("A2", h.Train().CurrentBlockId);
        h.Acknowledge(active, RequestAcknowledgementOutcome.Rejected, retired: true);
        h.Clear("A2");
        Assert.AreEqual("A1", h.Train().CurrentBlockId, "Corrected.");
        Assert.IsTrue(h.Tracking().RequiresFreshMovementRequest);
        int sent = h.Requests().Count;

        await h.Service.SynchronizeMovementRequestsAsync();

        var fresh = h.Train().MovementRequest!;
        Assert.AreNotEqual(active.RequestId, fresh.RequestId);
        Assert.AreEqual("A1", fresh.Plan.TargetBlockId);
        Assert.IsTrue(h.Requests().Skip(sent).Any(m => !m.IsActive && m.RequestId == staged.RequestId), "The successor promoted for A2 is cancelled.");
        Assert.IsTrue(h.Requests().Skip(sent).Any(m => m.IsActive && m.RequestId == fresh.RequestId), "The fresh request is sent.");
        Assert.IsFalse(h.Tracking().RequiresFreshMovementRequest);
    }

    [TestMethod]
    public async Task TimingIsJudgedOnSimulationTime_SoAFastClockIsNotPenalized()
    {
        var h = await ReleasedAsync();
        h.Occupy("A1", "A2");
        h.Clear("A1");

        // 10x: 0.5 s of wall time is 5 s of simulation time, enough to cross the 50 m block.
        for (int i = 1; i <= 5; i++)
        {
            h.Clock.Advance(TimeSpan.FromSeconds(0.1));
            await h.Service.SetSystemTimeAsync(Noon + TimeSpan.FromSeconds(i));
        }

        h.Occupy("A3");

        Assert.AreEqual("A3", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
    }

    [TestMethod]
    public async Task ClockChange_NeitherMovesATrain_NorMakesItsTimingLookImplausible()
    {
        var (h, _) = await GrantedAsync();
        h.Occupy("A2");
        h.Clear("A1");
        await h.Service.SynchronizeMovementRequestsAsync();
        h.Report("A2", OccupancyState.Occupied, h.Train().MovementRequest!);
        long epoch = h.Service.State.TrackingClock.Epoch;

        await h.Service.SetSystemTimeAsync(new TimeSpan(6, 0, 0)); // deliberately set back
        await h.Service.SetSystemTimeAsync(new TimeSpan(6, 0, 0, 0, 100));
        Assert.AreEqual("A2", h.Train().CurrentBlockId, "A clock change alone never moves a train.");
        Assert.AreNotEqual(epoch, h.Service.State.TrackingClock.Epoch);

        h.Occupy("A3");
        Assert.AreEqual("A3", h.Train().CurrentBlockId, "No elapsed time is computed across the change.");
    }

    // ---------------------------------------------------------------- Multiple trains

    private static TrackLayoutMessage ConvergingLayout()
    {
        var layout = BlueLine.CreateLayout(yardEntries: ["A4", "B6", "C11"]);
        var a5 = layout.Lines[0].Blocks.Single(block => block.BlockId == "A5");
        a5.HasSwitch = true;
        a5.NormalNextBlockId = "B6";
        a5.ReverseNextBlockId = "C11";
        return layout;
    }

    [TestMethod]
    public async Task TwoPossibleTrains_AreBothUncertain_ThenResolved_ByTheTrailingBlockClearing()
    {
        var h = await ReleasedAsync(
            BlueLine.CreateLayout(yardEntries: ["A4", "B6"]),
            BlueLine.Train("001", Noon, route: ["A4", "A5", "C11", "C12"]),
            BlueLine.Train("002", Noon, route: ["B6", "A5", "C11", "C12"]));
        h.Occupy("A4", "B6");

        h.Occupy("A5");

        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking("001").State);
        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking("002").State);
        CollectionAssert.AreEqual(new[] { "002" }, h.Tracking("001").Pending!.CompetingTrainIds.ToArray());
        StringAssert.Contains(h.Tracking("001").Explanation, "multiple trains could explain");
        Assert.AreEqual("A4", h.Train("001").CurrentBlockId);
        Assert.AreEqual("B6", h.Train("002").CurrentBlockId);

        h.Clear("B6"); // Train 002 left B6: A5 is where it went

        Assert.AreEqual("A5", h.Train("002").CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking("002").State);
        Assert.AreEqual("A4", h.Train("001").CurrentBlockId, "The same occupancy is never assigned to both trains.");
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking("001").State);
        StringAssert.Contains(h.Tracking("001").Explanation, "resolved as Train 002");
    }

    [TestMethod]
    public async Task AmbiguityDecision_DoesNotDependOnTrainCollectionOrder()
    {
        async Task<(TrainTrackingState, TrainTrackingState, string, string)> RunAsync(bool reversed)
        {
            var h = await ReleasedAsync(
                BlueLine.CreateLayout(yardEntries: ["A4", "B6"]),
                BlueLine.Train("001", Noon, route: ["A4", "A5", "C11", "C12"]),
                BlueLine.Train("002", Noon, route: ["B6", "A5", "C11", "C12"]));
            if (reversed)
            {
                var trains = h.Service.State.DispatchedTrains.Reverse().ToList();
                h.Service.State.DispatchedTrains.Clear();
                foreach (var train in trains)
                {
                    h.Service.State.DispatchedTrains.Add(train);
                }
            }

            h.Occupy("A4", "B6", "A5");
            return (h.Tracking("001").State, h.Tracking("002").State, h.Train("001").CurrentBlockId, h.Train("002").CurrentBlockId);
        }

        Assert.AreEqual(await RunAsync(false), await RunAsync(true));
    }

    [TestMethod]
    public async Task ReportedSwitchPosition_ExcludesATrain_SoTheOtherIsTracked()
    {
        var h = await ReleasedAsync(
            ConvergingLayout(),
            BlueLine.Train("001", Noon, route: ["B6", "A5", "A4", "A3"]),
            BlueLine.Train("002", Noon, route: ["C11", "A5", "A4", "A3"]));
        h.Occupy("B6", "C11");
        h.Service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A5", Occupancy = OccupancyState.Clear, Switch = SwitchPosition.Normal });

        h.Service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A5", Occupancy = OccupancyState.Occupied, Switch = SwitchPosition.Normal });

        Assert.AreEqual("A5", h.Train("001").CurrentBlockId, "Switch A5 is Normal: only the B6 leg connects.");
        Assert.AreEqual("C11", h.Train("002").CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking("002").State);
        Assert.IsEmpty(h.Of(CtcStateChangeKind.TrainLocationAmbiguous));
    }

    [TestMethod]
    public async Task OnlyPossibleTrain_WithTheSwitchReportedAgainstIt_IsUncertain_UntilItsBlockClears()
    {
        var h = await ReleasedAsync(ConvergingLayout(), BlueLine.Train("001", Noon, route: ["C11", "A5", "A4", "A3"]));
        h.Occupy("C11");
        h.Service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A5", Occupancy = OccupancyState.Clear, Switch = SwitchPosition.Normal });

        h.Service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A5", Occupancy = OccupancyState.Occupied, Switch = SwitchPosition.Normal });

        Assert.AreEqual("C11", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking().State);
        StringAssert.Contains(h.Tracking().Explanation, "switch A5 is reported set away from A5");

        h.Clear("C11"); // it left C11: A5 is the only place it can be, whatever the switch report says

        Assert.AreEqual("A5", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
    }

    [TestMethod]
    public async Task TwoTrainsOnTheSameLine_AreTrackedIndependently()
    {
        var h = await ReleasedAsync(
            BlueLine.CreateLayout(yardEntries: ["A1", "C11"]),
            BlueLine.Train("001", Noon, route: BlueLine.BranchB),
            BlueLine.Train("002", Noon, route: ["C11", "C12", "C13", "C14", "C15"]));

        h.Occupy("A1", "C11");
        h.Occupy("A2", "C12");
        h.Clear("A1", "C11");
        h.Occupy("A3");

        Assert.AreEqual("A3", h.Train("001").CurrentBlockId);
        Assert.AreEqual("C12", h.Train("002").CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking("001").State);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking("002").State);
    }

    // ---------------------------------------------------------------- Communication and time

    [TestMethod]
    public async Task OutOfOrderBlocksInOneReport_AreTrackedAsIfInOrder_WhenTheTrainCanBeThatFast()
    {
        var h = await ReleasedAsync();
        h.Occupy("A1");

        // 10x: half a second of wall time between reports is five simulated seconds, enough to cross a 50 m block.
        for (int i = 1; i <= 5; i++)
        {
            h.Clock.Advance(TimeSpan.FromSeconds(0.1));
            await h.Service.SetSystemTimeAsync(Noon + TimeSpan.FromSeconds(i));
        }

        // One evaluation shows the fast train in A2 and A3; the report lists A3 first.
        h.Service.ApplyBlockStatuses([Harness.Status("A3", OccupancyState.Occupied), Harness.Status("A2", OccupancyState.Occupied)]);

        Assert.AreEqual("A3", h.Train().CurrentBlockId);
        Assert.AreEqual(2, h.Train().ActiveRouteIndex);
    }

    [TestMethod]
    public async Task TwoBlocksInOneReport_ThatNoTrainCouldCross_LeaveTheSecondUnresolved()
    {
        // The train enters A2 and, in the same report, A3 becomes occupied (e.g. a broken rail reported in the same
        // evaluation) while the clock is paused: the train cannot have crossed all of A2 already, grant or not.
        var (h, _) = await GrantedAsync();

        h.Service.ApplyBlockStatuses([Harness.Status("A2", OccupancyState.Occupied), Harness.Status("A3", OccupancyState.Occupied)]);

        Assert.AreEqual("A2", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking().State);
        Assert.AreEqual("A3", h.Tracking().Pending!.BlockId);
        StringAssert.Contains(h.Tracking().Explanation, "no train crosses A2");

        h.Service.ApplyBlockStatuses([Harness.Status("A1", OccupancyState.Clear), Harness.Status("A2", OccupancyState.Clear)]);
        Assert.AreEqual("A3", h.Train().CurrentBlockId, "Once A2 clears too, A3 is where it can only be.");
    }

    [TestMethod]
    public async Task BlockOrderInsideAReport_DoesNotChangeTheDecision()
    {
        foreach (var order in new[] { new[] { "A1", "A2" }, new[] { "A2", "A1" } })
        {
            var h = await ReleasedAsync();
            await BlueLine.PlaceTrainAsync(h.Service, "A1");
            var request = h.Train().MovementRequest!;
            h.Acknowledge(request, RequestAcknowledgementOutcome.AcceptedForEvaluation);
            h.Report("A1", OccupancyState.Occupied, request, MovementAuthorizationState.Withheld);
            h.Clock.Advance(TimeSpan.FromSeconds(10));

            h.Service.ApplyBlockStatuses(order.Select(id => Harness.Status(id, id == "A1" ? OccupancyState.Clear : OccupancyState.Occupied)).ToList());

            Assert.AreEqual("A2", h.Train().CurrentBlockId, $"Order {string.Join(",", order)}: A1 clear and A2 occupied in one evaluation.");
            Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
        }
    }

    [TestMethod]
    public async Task UnknownStatusThenOccupiedAgain_IsNotANewEntry()
    {
        var (h, _) = await GrantedAsync();
        h.Occupy("A2");
        BlueLine.Report(h.Service, "A3", OccupancyState.Unknown);
        h.Changes.Clear();

        BlueLine.Report(h.Service, "A2", OccupancyState.Unknown);
        h.Occupy("A2");

        Assert.AreEqual("A2", h.Train().CurrentBlockId);
        Assert.IsEmpty(h.Of(CtcStateChangeKind.TrainLocationUpdated));
    }

    [TestMethod]
    public async Task StaleFeedback_MakesTrackingUncertainThenLost_AndFreshFeedbackRecoversIt()
    {
        var h = await ReleasedAsync();
        var live = DateTimeOffset.UtcNow;
        BlockStatusMessage Live(string id, OccupancyState occupancy) => new BlockStatusMessage { BlockId = id, Occupancy = occupancy, ReportedAtUtc = live };
        h.Service.ApplyBlockStatus(Live("A1", OccupancyState.Occupied));
        await h.Service.SynchronizeMovementRequestsAsync();
        Assert.IsNotNull(h.Train().MovementRequest);

        h.Clock.Advance(CTCService.BlockStatusStaleAfter + TimeSpan.FromSeconds(1));
        h.Service.RefreshBlockStatusFreshness();
        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking().State);
        StringAssert.Contains(h.Tracking().Explanation, "stale");

        h.Clock.Advance(TrainLocationTracker.LostAfterStaleFeedback);
        h.Service.RefreshBlockStatusFreshness();
        Assert.AreEqual(TrainTrackingState.Lost, h.Tracking().State);
        await h.Service.SynchronizeMovementRequestsAsync();
        Assert.IsNull(h.Train().MovementRequest, "A lost train holds no movement request (the wayside's watchdog withdraws its authority).");
        Assert.AreEqual("A1", h.Train().CurrentBlockId, "Its last known block is kept for the dispatcher.");

        live = live.AddSeconds(10);
        h.Service.ApplyBlockStatus(Live("A1", OccupancyState.Occupied));
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
        StringAssert.Contains(h.Tracking().Explanation, "fresh track feedback");
        await h.Service.SynchronizeMovementRequestsAsync();
        Assert.IsNotNull(h.Train().MovementRequest);
    }

    [TestMethod]
    public async Task LateDuplicateReport_DoesNotMoveATrain()
    {
        var h = await ReleasedAsync();
        var t0 = DateTimeOffset.UtcNow;
        h.Service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A1", Occupancy = OccupancyState.Occupied, ReportedAtUtc = t0 });
        h.Service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A2", Occupancy = OccupancyState.Clear, ReportedAtUtc = t0.AddSeconds(1) });

        h.Service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A2", Occupancy = OccupancyState.Occupied, ReportedAtUtc = t0 }); // older than A2's last

        Assert.AreEqual("A1", h.Train().CurrentBlockId);
        Assert.AreEqual(OccupancyState.Clear, h.Service.State.FindBlock("A2")!.Occupancy);
    }

    [TestMethod]
    public async Task PausedClock_KeepsTrackingState()
    {
        var (h, _) = await GrantedAsync();
        h.Occupy("A2");

        // Paused: the same time keeps arriving.
        for (int i = 0; i < 5; i++)
        {
            h.Clock.Advance(TimeSpan.FromSeconds(0.1));
            await h.Service.SetSystemTimeAsync(Noon);
        }

        Assert.AreEqual("A2", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
    }

    // ---------------------------------------------------------------- Movement planning while uncertain

    [TestMethod]
    public async Task Replan_IsRefusedWhileTheLocationIsUncertain()
    {
        var h = await ReleasedAsync();
        await BlueLine.PlaceTrainAsync(h.Service, "A1");
        var request = h.Train().MovementRequest!;
        h.Acknowledge(request, RequestAcknowledgementOutcome.AcceptedForEvaluation);
        h.Report("A1", OccupancyState.Occupied, request, MovementAuthorizationState.Withheld);
        h.Occupy("A2");

        var error = await Assert.ThrowsExactlyAsync<DispatchException>(() => h.Service.UpdateDispatchedTrainPlanAsync("001", "C13", Noon + TimeSpan.FromMinutes(10)));

        StringAssert.Contains(error.Message, "location is uncertain");
        CollectionAssert.AreEqual(BlueLine.BranchB, h.Train().ActiveRouteBlockIds.ToArray(), "The plan is unchanged.");
    }

    [TestMethod]
    public async Task NextMovementFromAStop_IsHeldWhileUncertain_AndStartsOnceTrackingRecovers()
    {
        var h = await ReleasedAsync(null, BlueLine.Train("001", Noon, timedBlocks: ["A1", "A2", "B10"]));
        h.Occupy("A1", "A2"); // arrives at stop A2 (no dwell: ready to proceed)
        Assert.AreEqual(TrainMovementPhase.Arrived, h.Train().Phase);
        await h.Service.SynchronizeMovementRequestsAsync();
        var atStop = h.Train().MovementRequest!;
        h.Acknowledge(atStop, RequestAcknowledgementOutcome.AcceptedForEvaluation);
        h.Report("A2", OccupancyState.Occupied, atStop, MovementAuthorizationState.Withheld);
        h.Occupy("A3"); // no authority into A3 on record: unresolved
        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking().State);
        int sent = h.Requests().Count;
        h.Changes.Clear();

        await h.Service.SetSystemTimeAsync(Noon + TimeSpan.FromSeconds(1));
        await h.Service.SetSystemTimeAsync(Noon + TimeSpan.FromSeconds(2));

        Assert.AreEqual(TrainMovementPhase.Arrived, h.Train().Phase, "No new movement is started from an unsupported location.");
        Assert.AreEqual("A2", h.Train().CurrentStop!.BlockId);
        Assert.IsEmpty(h.Requests().Skip(sent).Where(m => m.IsActive && m.RequestId != atStop.RequestId).ToList());
        var held = h.Of(CtcStateChangeKind.TrainTrackingStatusChanged);
        Assert.HasCount(1, held, "The hold is reported once, not on every clock update.");
        StringAssert.Contains(held[0].Message, "next movement is held");

        h.Clear("A2"); // the train demonstrably left A2: it is in A3

        Assert.AreEqual("A3", h.Train().CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, h.Tracking().State);
        Assert.AreEqual(TrainMovementPhase.EnRoute, h.Train().Phase);
        await h.Service.SetSystemTimeAsync(Noon + TimeSpan.FromSeconds(3));
        Assert.IsFalse(h.Train().IsLegSuggestionPending, "Its next movement is planned once tracking supports it.");
    }

    // ---------------------------------------------------------------- Reset

    [TestMethod]
    public async Task Reset_ClearsAllTrackingState_AndTheSameTrainIdStartsFresh()
    {
        var h = await ReleasedAsync();
        await BlueLine.PlaceTrainAsync(h.Service, "A1");
        var request = h.Train().MovementRequest!;
        h.Acknowledge(request, RequestAcknowledgementOutcome.AcceptedForEvaluation);
        h.Report("A1", OccupancyState.Occupied, request, MovementAuthorizationState.Withheld);
        h.Occupy("A2");
        Assert.AreEqual(TrainTrackingState.Uncertain, h.Tracking().State);
        var old = h.Train();
        long epoch = h.Service.State.TrackingClock.Epoch;

        await h.Service.ResetOperationsAsync();

        Assert.IsEmpty(h.Service.State.DispatchedTrains);
        Assert.AreNotEqual(epoch, h.Service.State.TrackingClock.Epoch);

        // A delayed pre-reset decision for the old request finds nothing to attach to.
        BlueLine.ReportAllClear(h.Service);
        h.Report("A1", OccupancyState.Clear, request);

        h.Service.QueueSchedule([BlueLine.Train("001", Noon, timedBlocks: ["A1", "A3", "B10"])]);
        await h.Service.SetSystemTimeAsync(Noon);
        var fresh = h.Train();
        Assert.AreNotSame(old, fresh);
        Assert.AreEqual(TrainTrackingState.AwaitingPlacement, fresh.LocationTracking.State);
        Assert.IsNull(fresh.LocationTracking.Pending);
        Assert.IsEmpty(fresh.LocationTracking.AuthorityHistory);
        Assert.IsFalse(fresh.LocationTracking.HasWaysideAuthorizationReports);

        h.Occupy("A1", "A2");
        Assert.AreEqual("A2", fresh.CurrentBlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, fresh.LocationTracking.State);
    }

    [TestMethod]
    public void AuthorityHistory_IsBounded()
    {
        var tracking = new TrainLocationTracking();
        var tracker = typeof(TrainLocationTracking).GetMethod("RecordAuthority", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        for (int i = 0; i < 50; i++)
        {
            tracker.Invoke(tracking, [new AuthorityEvidence($"r{i}", "A1", MovementAuthorizationState.Approved, 5, ["A2"], string.Empty, TimeSpan.Zero, 1, DateTimeOffset.UnixEpoch)]);
        }

        Assert.HasCount(TrainLocationTracking.MaxAuthorityEvidence, tracking.AuthorityHistory);
        Assert.AreEqual("r49", tracking.AuthorityHistory[^1].RequestId);
    }
}
