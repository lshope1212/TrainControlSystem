using CTC.Core.Dispatching;
using CTC.Core.Exceptions;
using CTC.Core.Models;
using CTC.Core.Services;
using CTC.Core.Tracking;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrainControl.Tests.CTC;

/// <summary>
/// CTC's side of the automatic return to the yard and retirement, on the Blue fixture (50 m blocks, bidirectional)
/// with a station at A3 and a yard exit at B10 (unless a test says otherwise): the yard return starts only after
/// the final destination's dwell, is planned once, carries no service stop, is cancelled by a dispatcher re-plan,
/// survives a refused re-plan, is committed by the Track Model's EnteringYard report and ends only with the Track
/// Model's yard retirement, which removes the train and cancels its requests.
/// </summary>
[TestClass]
public sealed class CtcYardReturnLifecycleTests
{
    private static readonly TimeSpan Departure = new(12, 0, 0);
    private static readonly TimeSpan StationDwell = TimeSpan.FromSeconds(45);

    private sealed class Rig
    {
        public FakeMessageSender Sender { get; } = new();

        public ManualClock Clock { get; } = new();

        public CTCService Service { get; private set; } = null!;

        public DispatchedTrainState Train(string id = "001") => Service.State.FindDispatchedTrain(id) ?? throw new AssertFailedException($"Train {id} is not dispatched.");

        public List<CtcStateChangedEventArgs> Events { get; } = [];

        public static Rig Create(string[]? yardExits = null, string station = "A3", Action<TrackLayoutMessage>? edit = null)
        {
            var rig = new Rig();
            var layout = BlueLine.CreateLayout();
            foreach (var block in layout.Lines[0].Blocks)
            {
                block.IsYardExit = (yardExits ?? ["B10"]).Contains(block.BlockId);
                if (block.BlockId == station)
                {
                    block.StationName = "Station " + station;
                }
            }

            edit?.Invoke(layout);
            rig.Service = new CTCService(rig.Sender, rig.Clock);
            rig.Service.ApplyTrackLayout(layout);
            BlueLine.ReportAllClear(rig.Service);
            rig.Service.StateChanged += (_, e) => rig.Events.Add(e);
            return rig;
        }

        /// <summary>Train <paramref name="id"/>: A1 at 12:00, then the given timed stops (block, seconds after departure, dwell s).</summary>
        public async Task DispatchAsync(string id = "001", string[]? route = null, params (string Block, int At, int Dwell)[] stops)
        {
            var blocks = route ?? ["A1", "A2", "A3"];
            var timed = stops.Length == 0 ? [("A3", 60, 45)] : stops;
            var train = new ScheduledTrain { TrainId = id, LineId = BlueLine.LineId };
            foreach (var block in blocks)
            {
                var stop = timed.FirstOrDefault(s => s.Block == block);
                train.Route.Add(new ScheduledRouteBlock
                {
                    BlockId = block,
                    ArrivalTime = block == blocks[0] ? Departure : stop.Block is null ? null : Departure + TimeSpan.FromSeconds(stop.At),
                    DwellTime = stop.Block is null ? TimeSpan.Zero : TimeSpan.FromSeconds(stop.Dwell),
                });
            }

            Service.QueueSchedule([train]);
            await Service.SetSystemTimeAsync(Departure);
            await BlueLine.PlaceTrainAsync(Service, blocks[0]);
        }

        /// <summary>The train moves into <paramref name="blockId"/> (it occupies it, its previous block clears).</summary>
        public async Task MoveAsync(string from, string to)
        {
            BlueLine.Report(Service, to, OccupancyState.Occupied);
            BlueLine.Report(Service, from, OccupancyState.Clear);
            await Service.SynchronizeMovementRequestsAsync();
        }

        public async Task TickAsync(double seconds)
        {
            await Service.SetSystemTimeAsync(Service.State.SystemTime + TimeSpan.FromSeconds(seconds));
            await Service.SynchronizeMovementRequestsAsync();
        }

        /// <summary>Dispatches the default train and runs it to A3, where its final dwell starts.</summary>
        public async Task AtFinalStopAsync(int dwell = 45)
        {
            await DispatchAsync(stops: [("A3", 60, dwell)]);
            await MoveAsync("A1", "A2");
            await MoveAsync("A2", "A3");
        }

        public void Report(DispatchedTrainState train, TrainDispatchStage stage, string yardBlockId = "", string? requestId = null) =>
            Service.ApplyTrainDispatchStatus(new TrainDispatchStatusMessage
            {
                RequestId = requestId ?? train.DispatchRequest!.RequestId,
                TrainId = train.TrainId,
                LineId = train.LineId,
                Stage = stage,
                Detail = stage.ToString(),
                ReportedBy = "Track Model",
                YardBlockId = yardBlockId,
            });

        public List<TrainRouteUpdateMessage> YardRouteUpdates => Sender.DispatchMessages.OfType<TrainRouteUpdateMessage>().Where(update => update.RetireAtRouteEnd).ToList();
    }

    // ---- service completion ----

    [TestMethod]
    public async Task FinalDwell_ThenTheTrainReturnsToTheYard_WithAGeneratedNonServiceDestination()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync();
        var train = rig.Train();
        Assert.AreEqual(TrainMovementPhase.Dwelling, train.Phase, "The final destination is a real stop with its dwell.");

        await rig.TickAsync(30);
        Assert.AreEqual(TrainMovementPhase.Dwelling, train.Phase, "No yard return before the dwell is over.");
        Assert.IsEmpty(rig.YardRouteUpdates);

        await rig.TickAsync(16);

        Assert.AreEqual(TrainMovementPurpose.ReturnToYard, train.Purpose);
        Assert.AreEqual(TrainMovementPhase.EnRoute, train.Phase);
        Assert.AreEqual("B10", train.YardExitBlockId);
        var stop = train.Stops.Single();
        Assert.IsTrue(stop.IsYardReturn && stop.IsArrivalEstimated && !stop.IsServiceStop);
        Assert.AreEqual("B10", stop.BlockId);
        Assert.AreEqual(TimeSpan.Zero, stop.DwellTime, "The yard return generates no dwell.");
        Assert.IsNull(stop.TimingWarning, "An estimated arrival never produces a lateness warning.");
        CollectionAssert.AreEqual(new[] { "A3", "A4", "A5", "B6", "B7", "B8", "B9", "B10" }, train.ActiveRouteBlockIds.ToArray());

        // The track learns it is a yard return without any stop: every station on the way is passed through.
        var update = rig.YardRouteUpdates.Single();
        CollectionAssert.AreEqual(train.ActiveRouteBlockIds.ToArray(), update.RouteBlockIds);
        Assert.IsEmpty(update.ServiceStops);

        // It moves under an ordinary movement request from where it is.
        var request = train.MovementRequest!;
        Assert.AreEqual("A3", request.Plan.TargetBlockId);
        Assert.IsTrue(request.Plan.SpeedMetersPerSecond > 0);
        Assert.IsTrue(rig.Events.Any(e => e.Kind == CtcStateChangeKind.TrainMovementPhaseChanged && e.Message!.Contains("returning to the Blue Line yard via B10")));
    }

    [TestMethod]
    public async Task ZeroFinalDwell_StartsTheYardReturnOnTheNextTimeUpdate()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        var train = rig.Train();
        Assert.AreEqual(TrainMovementPhase.Completed, train.Phase);

        await rig.TickAsync(1);

        Assert.AreEqual(TrainMovementPurpose.ReturnToYard, train.Purpose);
        Assert.HasCount(1, rig.YardRouteUpdates);
    }

    [TestMethod]
    public async Task IntermediateDestination_DoesNotStartAYardReturn()
    {
        var rig = Rig.Create();
        await rig.DispatchAsync(route: ["A1", "A2", "A3", "A4", "A5"], stops: [("A3", 60, 20), ("A5", 200, 0)]);
        await rig.MoveAsync("A1", "A2");
        await rig.MoveAsync("A2", "A3");
        var train = rig.Train();

        await rig.TickAsync(25);

        Assert.AreEqual(TrainMovementPurpose.Service, train.Purpose, "A3 is not the final destination.");
        Assert.AreEqual("A5", train.TargetBlockId);
        Assert.IsEmpty(rig.YardRouteUpdates);
    }

    [TestMethod]
    public async Task RepeatedTimeUpdates_StartExactlyOneYardReturn()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(0.1);
        string yardRequest = rig.Train().MovementRequest!.RequestId;
        int sentBefore = rig.Sender.SentMessages.Count;
        for (int i = 0; i < 10; i++)
        {
            await rig.TickAsync(0.1);
        }

        Assert.HasCount(1, rig.YardRouteUpdates, "One yard return, however many clock updates arrive.");
        Assert.AreEqual(yardRequest, rig.Train().MovementRequest!.RequestId);
        Assert.AreEqual(sentBefore, rig.Sender.SentMessages.Count, "No second yard-return request (renewals only after the renewal interval).");
    }

    [TestMethod]
    public async Task AFinishedTrain_IsNeverRemovedAtItsFinalStation()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(60);

        Assert.HasCount(1, rig.Service.State.DispatchedTrains, "Completing service does not despawn the train.");
        Assert.IsEmpty(rig.Service.State.RetiredTrains);
    }

    // ---- no yard return possible ----

    [TestMethod]
    public async Task LineWithoutYardExits_AwaitsAYardRoute_HoldingNoRequest()
    {
        var rig = Rig.Create(yardExits: []);
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);
        var train = rig.Train();

        Assert.AreEqual(TrainMovementPhase.Completed, train.Phase);
        StringAssert.Contains(train.YardReturnWaitReason, "no yard-exit blocks");
        Assert.IsNull(train.MovementRequest, "A train that cannot return is held safely: no movement request.");
        Assert.IsEmpty(rig.YardRouteUpdates);
        Assert.HasCount(1, rig.Service.State.DispatchedTrains);
        Assert.IsTrue(rig.Events.Any(e => e.Message?.Contains("cannot return to the yard yet") == true));
    }

    [TestMethod]
    public async Task DirectionallyUnreachableExit_IsRejected()
    {
        // A3 is entered from A2, so the exit at A1 is behind the train: it is never reached by reversing.
        var rig = Rig.Create(yardExits: ["A1"]);
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);

        StringAssert.Contains(rig.Train().YardReturnWaitReason, "no legal route");
        Assert.IsEmpty(rig.YardRouteUpdates);
    }

    [TestMethod]
    public async Task LostTracking_PreventsTheYardRoute_UntilFeedbackResumes()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 20);
        var live = DateTimeOffset.UtcNow;
        rig.Service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A3", Occupancy = OccupancyState.Occupied, ReportedAtUtc = live });
        rig.Clock.Advance(CTCService.BlockStatusStaleAfter + TimeSpan.FromSeconds(1));
        rig.Service.RefreshBlockStatusFreshness();
        rig.Clock.Advance(TrainLocationTracker.LostAfterStaleFeedback);
        rig.Service.RefreshBlockStatusFreshness();
        var train = rig.Train();
        Assert.AreEqual(TrainTrackingState.Lost, train.LocationTracking.State);

        await rig.TickAsync(25);
        Assert.AreEqual(TrainMovementPhase.Completed, train.Phase);
        StringAssert.Contains(train.YardReturnWaitReason, "lost");
        Assert.IsEmpty(rig.YardRouteUpdates, "No route is generated from an unsupported location.");

        rig.Service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A3", Occupancy = OccupancyState.Occupied, ReportedAtUtc = live.AddSeconds(20) });
        await rig.TickAsync(1);
        Assert.AreEqual(TrainMovementPurpose.ReturnToYard, train.Purpose, "Retried once tracking recovered.");
    }

    [TestMethod]
    public async Task ObstructedYardRoute_IsPlanned_AndRecoversWhenTheBlockClears()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        BlueLine.Report(rig.Service, "B7", OccupancyState.Occupied);
        await rig.TickAsync(1);
        var train = rig.Train();

        Assert.AreEqual(TrainMovementPurpose.ReturnToYard, train.Purpose);
        Assert.AreEqual("B6", train.ActiveRouteBlockIds[train.MovementEndRouteIndex], "Authority stops short of the occupied block.");

        BlueLine.Report(rig.Service, "B7", OccupancyState.Clear);
        await rig.Service.SynchronizeMovementRequestsAsync();
        Assert.AreEqual("B10", train.ActiveRouteBlockIds[train.MovementEndRouteIndex], "The normal obstruction recovery extends it.");
    }

    [TestMethod]
    public async Task NearestExit_IsChosenByTrackDistance_NotBlockCount()
    {
        // Both branches have 5 blocks after A5; branch B is three times longer.
        var rig = Rig.Create(yardExits: ["B10", "C15"], edit: layout =>
        {
            foreach (var block in layout.Lines[0].Blocks.Where(b => b.BlockId.StartsWith('B')))
            {
                block.LengthMeters = 150;
            }
        });
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);

        Assert.AreEqual("C15", rig.Train().YardExitBlockId);
        Assert.AreEqual("C15", rig.YardRouteUpdates.Single().RouteBlockIds[^1]);
    }

    [TestMethod]
    public void YardReturnPlanner_UsesOnlyTheTrainsOwnLine()
    {
        var service = BlueLine.CreateTwoLineService();
        foreach (var block in service.State.FindLine(BlueLine.GreenLineId)!.Blocks.Where(b => b.BlockId == "G-B10"))
        {
            block.IsYardExit = true;
        }

        var blue = service.State.FindLine(BlueLine.LineId)!;
        Assert.IsNull(YardReturnPlanner.Plan(blue, "A3", "A2", out var problem), "Another line's yard exit is never a destination.");
        StringAssert.Contains(problem, "no yard-exit blocks");

        var plan = YardReturnPlanner.Plan(service.State.FindLine(BlueLine.GreenLineId)!, "G-A3", "G-A2", out _)!;
        Assert.IsTrue(plan.RouteBlockIds.All(id => id.StartsWith("G-", StringComparison.Ordinal)));
    }

    // ---- retirement ----

    [TestMethod]
    public async Task ArrivalAtTheYardExit_IsRetirementPending_NotRetirement()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);
        foreach (var (from, to) in new[] { ("A3", "A4"), ("A4", "A5"), ("A5", "B6"), ("B6", "B7"), ("B7", "B8"), ("B8", "B9"), ("B9", "B10") })
        {
            await rig.MoveAsync(from, to);
        }

        var train = rig.Train();
        Assert.AreEqual(TrainMovementPhase.RetirementPending, train.Phase);
        Assert.IsNotNull(train.MovementRequest, "It keeps its authority to move on into the yard.");

        // Its block clearing (or zero authority, or an ended route) is not a retirement: only the Track Model's confirmation is.
        BlueLine.Report(rig.Service, "B10", OccupancyState.Clear);
        await rig.TickAsync(30);
        Assert.HasCount(1, rig.Service.State.DispatchedTrains);
    }

    [TestMethod]
    public async Task YardRetirement_RemovesTheTrain_CancelsItsRequests_AndRecordsTheService()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);
        var train = rig.Train();
        string requestId = train.MovementRequest!.RequestId;

        rig.Report(train, TrainDispatchStage.EnteringYard, "B10");
        Assert.IsTrue(train.RetirementCommitted);
        Assert.AreEqual(TrainMovementPhase.RetirementPending, train.Phase);

        rig.Report(train, TrainDispatchStage.Retired, "B10");

        Assert.IsEmpty(rig.Service.State.DispatchedTrains);
        var record = rig.Service.State.RetiredTrains.Single();
        Assert.AreEqual("B10", record.YardBlockId);
        Assert.AreEqual("Train 001 completed service and retired to the Blue Line yard (it left the main line at B10).", record.Summary);
        Assert.AreEqual(record.Summary, rig.Events.Last(e => e.Kind == CtcStateChangeKind.TrainRetired).Message);

        await rig.Service.SynchronizeMovementRequestsAsync();
        Assert.IsTrue(rig.Sender.SentMessages.OfType<MovementSuggestionMessage>().Any(m => !m.IsActive && m.RequestId == requestId), "Its authority is withdrawn at the Track Controller.");
        Assert.IsEmpty(rig.Service.State.RetiredTrainCancellations);

        int sent = rig.Sender.AllMessages.Count;
        await rig.TickAsync(10);
        await rig.Service.SynchronizeMovementRequestsAsync();
        Assert.AreEqual(sent, rig.Sender.AllMessages.Count, "Nothing more is sent or renewed for the retired train.");
    }

    [TestMethod]
    public async Task DuplicateAndLateLifecycleReports_AreHarmless()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);
        var train = rig.Train();
        string dispatchId = train.DispatchRequest!.RequestId;

        rig.Report(train, TrainDispatchStage.Retired, "B10");
        rig.Report(train, TrainDispatchStage.Retired, "B10", dispatchId);
        rig.Report(train, TrainDispatchStage.EnteringYard, "B10", dispatchId);

        Assert.IsEmpty(rig.Service.State.DispatchedTrains, "A late report never recreates a retired train.");
        Assert.HasCount(1, rig.Service.State.RetiredTrains);
        Assert.HasCount(1, rig.Events.Where(e => e.Kind == CtcStateChangeKind.TrainRetired).ToList());
    }

    [TestMethod]
    public async Task RetirementWithoutAYard_KeepsTheTrain_AsBefore()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        var train = rig.Train();

        rig.Report(train, TrainDispatchStage.Retired); // manual removal or layout reload: no yard exit named

        Assert.HasCount(1, rig.Service.State.DispatchedTrains);
        StringAssert.StartsWith(train.TrackingStatus, "Retired");
    }

    [TestMethod]
    public async Task ReusedTrainId_IgnoresTheReportsOfItsPreviousLifecycle()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);
        var first = rig.Train();
        string oldDispatch = first.DispatchRequest!.RequestId;
        rig.Report(first, TrainDispatchStage.Retired, "B10");
        BlueLine.ReportAllClear(rig.Service);

        // Same train ID, a new trip.
        await rig.DispatchAsync(stops: [("A3", 60, 45)]);
        var second = rig.Train();
        Assert.AreNotEqual(oldDispatch, second.DispatchRequest!.RequestId);
        Assert.AreEqual(TrainMovementPurpose.Service, second.Purpose);
        Assert.IsFalse(second.RetirementCommitted);

        rig.Report(second, TrainDispatchStage.EnteringYard, "B10", oldDispatch);
        rig.Report(second, TrainDispatchStage.Retired, "B10", oldDispatch);
        Assert.AreSame(second, rig.Train(), "Delayed reports of the previous lifecycle do not touch the new one.");
        Assert.IsFalse(second.RetirementCommitted);
    }

    [TestMethod]
    public async Task ARetiredTrip_IsNotQueuedAgain_WhenTheQueueIsRebuilt()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);
        rig.Report(rig.Train(), TrainDispatchStage.Retired, "B10");

        // Queuing another line's (or another train's) schedule rebuilds the pending queue.
        var other = BlueLine.Train("003", Departure + TimeSpan.FromMinutes(30), route: ["A1", "A2", "A3"]);
        rig.Service.QueueSchedule([.. rig.Service.State.ScheduledTrains, other]);

        Assert.IsFalse(rig.Service.State.DispatchQueue.Any(entry => entry.TrainId == "001"), "Its completed trip is history.");
        Assert.IsTrue(rig.Service.State.DispatchQueue.Any(entry => entry.TrainId == "003"));
    }

    [TestMethod]
    public async Task MultipleTrains_RetireIndependently()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);
        var first = rig.Train();
        await rig.MoveAsync("A3", "A4");
        await rig.MoveAsync("A4", "A5");
        await rig.MoveAsync("A5", "B6");

        var second = new ScheduledTrain { TrainId = "003", LineId = BlueLine.LineId };
        second.Route.Add(new ScheduledRouteBlock { BlockId = "A1", ArrivalTime = rig.Service.State.SystemTime + TimeSpan.FromSeconds(1) });
        second.Route.Add(new ScheduledRouteBlock { BlockId = "A2", ArrivalTime = rig.Service.State.SystemTime + TimeSpan.FromSeconds(120) });
        rig.Service.QueueSchedule([second]);
        await rig.TickAsync(2);
        await BlueLine.PlaceTrainAsync(rig.Service, "A1");
        var other = rig.Train("003");
        var otherRequest = other.MovementRequest;
        Assert.IsNotNull(otherRequest);

        rig.Report(first, TrainDispatchStage.Retired, "B10");
        await rig.Service.SynchronizeMovementRequestsAsync();

        Assert.AreSame(other, rig.Service.State.DispatchedTrains.Single());
        Assert.AreEqual(otherRequest!.RequestId, other.MovementRequest!.RequestId, "The other train's authority is untouched.");
        Assert.IsFalse(rig.Sender.SentMessages.OfType<MovementSuggestionMessage>().Any(m => !m.IsActive && m.RequestId == otherRequest.RequestId));
    }

    // ---- dispatcher overrides ----

    [TestMethod]
    public async Task NewDestination_CancelsTheYardReturn_AndTheTrainReturnsAgainAfterIt()
    {
        var rig = Rig.Create(yardExits: ["B10", "C15"], edit: layout =>
        {
            foreach (var block in layout.Lines[0].Blocks.Where(b => b.BlockId.StartsWith('C')))
            {
                block.LengthMeters = 300; // B10 is the nearer exit from A3
            }
        });
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);
        var train = rig.Train();
        Assert.AreEqual("B10", train.YardExitBlockId);

        string? warning = await rig.Service.UpdateMovementPlanStopAsync("001", 0, "B8", rig.Service.State.SystemTime + TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(30));

        Assert.IsNull(warning);
        Assert.AreEqual(TrainMovementPurpose.Service, train.Purpose, "Back in service: the yard return is cancelled.");
        Assert.AreEqual(string.Empty, train.YardExitBlockId);
        var stop = train.Stops.Single();
        Assert.IsFalse(stop.IsYardReturn);
        var update = rig.Sender.DispatchMessages.OfType<TrainRouteUpdateMessage>().Last();
        Assert.IsFalse(update.RetireAtRouteEnd);
        Assert.AreEqual("B8", update.ServiceStops.Single().BlockId);
        Assert.AreEqual(30.0, update.ServiceStops.Single().DwellSeconds);

        foreach (var (from, to) in new[] { ("A3", "A4"), ("A4", "A5"), ("A5", "B6"), ("B6", "B7"), ("B7", "B8") })
        {
            await rig.MoveAsync(from, to);
        }

        Assert.AreEqual(TrainMovementPhase.Dwelling, train.Phase);
        await rig.TickAsync(31);
        Assert.AreEqual(TrainMovementPurpose.ReturnToYard, train.Purpose, "After the new destination and its dwell it returns again.");
        Assert.AreEqual("B10", train.YardExitBlockId);
        Assert.AreSame(train, rig.Train(), "Same train identity throughout.");
    }

    [TestMethod]
    public async Task InvalidNewDestination_LeavesTheYardReturnInForce()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);
        var train = rig.Train();
        var route = train.ActiveRouteBlockIds.ToArray();

        // A1 is behind the train: no legal route reaches it without reversing.
        await Assert.ThrowsExactlyAsync<DispatchException>(() => rig.Service.UpdateMovementPlanStopAsync("001", 0, "A1", rig.Service.State.SystemTime + TimeSpan.FromMinutes(5), TimeSpan.Zero));

        Assert.AreEqual(TrainMovementPurpose.ReturnToYard, train.Purpose);
        CollectionAssert.AreEqual(route, train.ActiveRouteBlockIds.ToArray());
        Assert.IsTrue(train.Stops.Single().IsYardReturn);
    }

    [TestMethod]
    public async Task EditingTheGeneratedYardStopsTime_IsRefusedWithAnExplanation()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);

        var error = await Assert.ThrowsExactlyAsync<DispatchException>(() => rig.Service.UpdateMovementPlanStopAsync("001", 0, "B10", rig.Service.State.SystemTime + TimeSpan.FromMinutes(9), TimeSpan.Zero));
        StringAssert.Contains(error.Message, "generated automatically");
    }

    [TestMethod]
    public async Task TrackRefusingTheNewRoute_RestoresTheYardReturn()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);
        var train = rig.Train();
        await rig.Service.UpdateMovementPlanStopAsync("001", 0, "B8", rig.Service.State.SystemTime + TimeSpan.FromMinutes(5), TimeSpan.Zero);
        Assert.AreEqual(TrainMovementPurpose.Service, train.Purpose);

        rig.Service.ApplyTrainDispatchStatus(new TrainDispatchStatusMessage
        {
            RequestId = train.RouteUpdate!.RequestId,
            TrainId = "001",
            Stage = TrainDispatchStage.Rejected,
            IsRetryable = false,
            Detail = "the new route does not continue from the train's position",
            ReportedBy = "Track Model",
        });
        StringAssert.Contains(rig.Events.Last(e => e.Kind == CtcStateChangeKind.TrainMovementPhaseChanged).Message, "its return to the yard stays in force");

        await rig.TickAsync(1);
        Assert.AreEqual(TrainMovementPurpose.ReturnToYard, train.Purpose);
        Assert.AreEqual("B10", train.ActiveRouteBlockIds[^1]);
        Assert.HasCount(2, rig.YardRouteUpdates, "The yard return is sent again (from the train's current block).");
    }

    [TestMethod]
    public async Task TrackRefusingTheYardRoute_HoldsTheTrain_AndRetriesLater()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);
        var train = rig.Train();
        rig.Service.ApplyTrainDispatchStatus(new TrainDispatchStatusMessage
        {
            RequestId = train.RouteUpdate!.RequestId,
            TrainId = "001",
            Stage = TrainDispatchStage.Rejected,
            Detail = "B10 is not a yard exit",
            ReportedBy = "Track Model",
        });

        Assert.AreEqual(TrainMovementPhase.Completed, train.Phase);
        StringAssert.Contains(train.YardReturnWaitReason, "refused");
        await rig.Service.SynchronizeMovementRequestsAsync();
        Assert.IsNull(train.MovementRequest, "Held safely while it waits.");

        await rig.TickAsync(1);
        Assert.HasCount(1, rig.YardRouteUpdates, "Not resent on every tick.");
        rig.Clock.Advance(CTCService.YardReturnRetryDelay);
        await rig.TickAsync(1);
        Assert.HasCount(2, rig.YardRouteUpdates, "Retried after the delay.");
        Assert.AreEqual(TrainMovementPurpose.ReturnToYard, train.Purpose);
    }

    [TestMethod]
    public async Task CommittedRetirement_RefusesDispatcherEdits_AndWinsOverACrossingReplan()
    {
        var rig = Rig.Create(yardExits: ["B8"]);
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);
        foreach (var (from, to) in new[] { ("A3", "A4"), ("A4", "A5"), ("A5", "B6"), ("B6", "B7"), ("B7", "B8") })
        {
            await rig.MoveAsync(from, to);
        }

        var train = rig.Train();
        Assert.AreEqual(TrainMovementPhase.RetirementPending, train.Phase);
        Assert.IsFalse(train.RetirementCommitted, "At the yard exit, before the boundary, the dispatcher may still re-plan.");

        // A re-plan is accepted by CTC, then the Track Model reports the train passing the yard boundary before it
        // could apply the new route: retirement wins and the plan returns to the yard exit.
        await rig.Service.UpdateMovementPlanStopAsync("001", 0, "B10", rig.Service.State.SystemTime + TimeSpan.FromMinutes(5), TimeSpan.Zero);
        Assert.AreEqual(TrainMovementPurpose.Service, train.Purpose);
        rig.Report(train, TrainDispatchStage.EnteringYard, "B8");

        Assert.IsTrue(train.RetirementCommitted);
        Assert.AreEqual(TrainMovementPhase.RetirementPending, train.Phase);
        Assert.AreEqual(TrainMovementPurpose.ReturnToYard, train.Purpose);
        Assert.IsTrue(train.Stops.Single().IsYardReturn);
        CollectionAssert.AreEqual(new[] { "B8" }, train.ActiveRouteBlockIds.ToArray(), "No authority is requested beyond the yard exit.");
        Assert.IsNull(train.RouteUpdate, "The crossing re-plan is dropped.");

        var error = await Assert.ThrowsExactlyAsync<DispatchException>(() => rig.Service.UpdateMovementPlanStopAsync("001", 0, "C12", rig.Service.State.SystemTime + TimeSpan.FromMinutes(5), TimeSpan.Zero));
        StringAssert.Contains(error.Message, "retirement is committed");
    }

    [TestMethod]
    public async Task Reset_DuringYardReturnAndRetirement_LeavesCtcClean()
    {
        var rig = Rig.Create();
        await rig.AtFinalStopAsync(dwell: 0);
        await rig.TickAsync(1);
        var train = rig.Train();
        rig.Report(train, TrainDispatchStage.EnteringYard, "B10");

        await rig.Service.ResetOperationsAsync();

        Assert.IsEmpty(rig.Service.State.DispatchedTrains);
        Assert.IsEmpty(rig.Service.State.RetiredTrainCancellations);
        Assert.IsEmpty(rig.Service.State.RetiredTrains);

        // A late retirement of the old run creates nothing.
        rig.Report(train, TrainDispatchStage.Retired, "B10");
        Assert.IsEmpty(rig.Service.State.DispatchedTrains);
        Assert.IsEmpty(rig.Service.State.RetiredTrains);
    }
}
