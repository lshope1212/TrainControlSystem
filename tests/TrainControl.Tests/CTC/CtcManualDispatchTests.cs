using CTC.Core.Dispatching;
using CTC.Core.Exceptions;
using CTC.Core.Interfaces;
using CTC.Core.Models;
using CTC.Core.Services;
using TrackModel.Core.Services;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrainControl.Tests.CTC;

/// <summary>
/// Manual dispatch (<see cref="CTCService.DispatchTrainManuallyAsync"/>): in Manual Mode the dispatcher starts
/// one train immediately, without a schedule or a clock tick, and it follows exactly the physical dispatch
/// lifecycle of a released scheduled train: one physical dispatch to the Track Controller, retried with the
/// same request ID, awaiting placement until its start block reports occupied, movement requests only then.
/// Every existing restriction applies: yard entries only, safe start blocks only, unique fleet IDs, legal
/// routes, the shared clock, and never more than the permitted speed.
/// </summary>
[TestClass]
public class CtcManualDispatchTests
{
    private static TimeSpan At(int hours, int minutes, int seconds) => new(hours, minutes, seconds);

    private static readonly TimeSpan Now = new(12, 0, 0);

    private static async Task<(CTCService Service, FakeMessageSender Sender, ManualClock Clock)> CreateAsync(IMessageSender? sender = null, Action<TrackLayoutMessage>? editLayout = null)
    {
        var fake = new FakeMessageSender();
        var clock = new ManualClock();
        var service = new CTCService(sender ?? fake, clock);
        var layout = BlueLine.CreateLayout();
        editLayout?.Invoke(layout);
        service.ApplyTrackLayout(layout);
        BlueLine.ReportAllClear(service);
        await service.SetSystemTimeAsync(Now);
        service.SetOperatingMode(CtcOperatingMode.Manual);
        return (service, fake, clock);
    }

    /// <summary>The production course layout (Blue, Red, Green), every block reported clear, the clock at <see cref="Now"/>, Manual Mode.</summary>
    private static async Task<(CTCService Service, FakeMessageSender Sender)> CreateCourseAsync()
    {
        var sender = new FakeMessageSender();
        var service = new CTCService(sender, new ManualClock());
        var model = new TrackService();
        CourseTrackLayout.Load(model);
        service.ApplyTrackLayout(model.CreateLayoutMessage());
        BlueLine.ReportAllClear(service);
        await service.SetSystemTimeAsync(Now);
        service.SetOperatingMode(CtcOperatingMode.Manual);
        return (service, sender);
    }

    private static ManualDispatchRequest Request(string trainId = "001", string start = "A1", string destination = "B10", TimeSpan? arrival = null, string lineId = BlueLine.LineId) =>
        new(trainId, lineId, start, destination, arrival ?? Now + TimeSpan.FromMinutes(5));

    private static List<TrainDispatchRequestMessage> Dispatches(FakeMessageSender sender) => sender.DispatchMessages.OfType<TrainDispatchRequestMessage>().ToList();

    private static async Task<string> RejectedAsync(CTCService service, ManualDispatchRequest request)
    {
        int dispatched = service.State.DispatchedTrains.Count;
        var error = await Assert.ThrowsExactlyAsync<DispatchException>(() => service.DispatchTrainManuallyAsync(request));
        Assert.AreEqual(dispatched, service.State.DispatchedTrains.Count, "A rejected dispatch changes nothing.");
        return error.Message;
    }

    [TestMethod]
    public async Task ValidDispatch_SendsOnePhysicalDispatch_WithoutAScheduleOrAnotherClockTick()
    {
        var (service, sender, _) = await CreateAsync();
        var changes = new List<CtcStateChangedEventArgs>();
        service.StateChanged += (_, e) => changes.Add(e);

        string? warning = await service.DispatchTrainManuallyAsync(Request());

        Assert.IsNull(warning);
        var dispatch = Dispatches(sender).Single();
        Assert.AreEqual("001", dispatch.TrainId);
        Assert.AreEqual(BlueLine.LineId, dispatch.LineId);
        Assert.AreEqual("A1", dispatch.StartBlockId);
        CollectionAssert.AreEqual(BlueLine.BranchB, dispatch.RouteBlockIds.ToArray(), "The route came from CTC's route planner.");
        Assert.IsEmpty(sender.SentMessages.OfType<MovementSuggestionMessage>(), "Dispatch is not movement authorization.");
        Assert.IsEmpty(sender.AllMessages.OfType<MovementRequestMessage>(), "The legacy release intent is never sent.");

        var train = service.State.DispatchedTrains.Single();
        Assert.AreEqual(TrainReleaseStatus.AwaitingPlacement, train.ReleaseStatus, "Sending is not placing.");
        Assert.AreEqual(MovementRequestDelivery.Delivered, train.DispatchRequest!.Delivery);
        Assert.AreEqual("A1", train.CurrentBlockId);
        Assert.AreEqual("B10", train.TargetBlockId);
        Assert.AreEqual(Now + TimeSpan.FromMinutes(5), train.TargetArrivalTime);
        Assert.IsEmpty(service.State.ScheduledTrains, "No schedule was created ...");
        Assert.IsEmpty(service.State.DispatchQueue, "... or queued.");
        Assert.AreEqual(Now, service.State.SystemTime, "The clock was not touched.");
        Assert.IsTrue(changes.Any(change => change.Kind == CtcStateChangeKind.TrainDispatched && change.TrainId == "001"));
    }

    [TestMethod]
    public async Task PlacedTrain_GetsItsFirstMovementRequest_FromStartBlockOccupancyOnly()
    {
        var (service, sender, _) = await CreateAsync();
        await service.DispatchTrainManuallyAsync(Request());
        var train = service.State.DispatchedTrains.Single();

        await service.SynchronizeMovementRequestsAsync();
        Assert.IsNull(train.MovementRequest, "No movement request while awaiting placement.");

        await BlueLine.PlaceTrainAsync(service, "A1");

        Assert.AreEqual(TrainReleaseStatus.DetectedOnTrack, train.ReleaseStatus);
        var request = train.MovementRequest!;
        Assert.AreEqual(MovementRequestDelivery.Delivered, request.Delivery);
        Assert.AreEqual("A1", request.Plan.TargetBlockId);
        double distance = (BlueLine.BranchB.Length - 1) * BlueLine.BlockLengthMeters;
        Assert.AreEqual(distance / 300.0, request.Plan.SpeedMetersPerSecond, 1e-6, "Speed planned from the shared clock's departure to the requested arrival.");
        Assert.HasCount(1, sender.SentMessages.OfType<MovementSuggestionMessage>());
    }

    [TestMethod]
    public async Task AutomaticMode_RejectsManualDispatch()
    {
        var (service, sender, _) = await CreateAsync();
        service.SetOperatingMode(CtcOperatingMode.Automatic);

        string error = await RejectedAsync(service, Request());

        StringAssert.Contains(error, "Manual Mode");
        Assert.IsEmpty(sender.AllMessages);
    }

    [TestMethod]
    public async Task StationDestination_UsesTheStationDwell_AndTheScheduleBuilderRoute()
    {
        var (service, sender) = await CreateCourseAsync();

        await service.DispatchTrainManuallyAsync(new ManualDispatchRequest("001", "Green", "GREEN-63", "GREEN-9", At(13, 0, 0)));

        var train = service.State.DispatchedTrains.Single();
        CollectionAssert.AreEqual(CtcGreenLineRoutingTests.YardToEdgebrook, train.ActiveRouteBlockIds.ToArray(), "Same route as the Schedule Builder gives Edgebrook.");
        CollectionAssert.AreEqual(CtcGreenLineRoutingTests.YardToEdgebrook, Dispatches(sender).Single().RouteBlockIds.ToArray());
        var stop = train.Stops.Single();
        Assert.AreEqual("GREEN-9", stop.BlockId);
        Assert.AreEqual(DwellTimePolicyStation, stop.DwellTime, "Edgebrook is a station: the existing default station dwell.");
        Assert.AreEqual(36, train.AuthorityLimitRouteIndex, "The first authority segment is bounded exactly as for a scheduled train.");
    }

    private static readonly TimeSpan DwellTimePolicyStation = global::CTC.Core.Scheduling.DwellTimePolicy.StationDwellTime;

    [TestMethod]
    public async Task NonStationDestination_HasNoDwell()
    {
        var (service, _) = await CreateCourseAsync();

        await service.DispatchTrainManuallyAsync(new ManualDispatchRequest("001", "Green", "GREEN-63", "GREEN-70", At(12, 10, 0)));

        var stop = service.State.DispatchedTrains.Single().Stops.Single();
        Assert.AreEqual("GREEN-70", stop.BlockId);
        Assert.AreEqual(TimeSpan.Zero, stop.DwellTime);
    }

    [TestMethod]
    [DataRow("Blue", "1", "10")]
    [DataRow("Red", "RED-9", "RED-4")]
    [DataRow("Green", "GREEN-63", "GREEN-68")]
    public async Task ValidDispatch_WorksOnEveryProductionLine(string lineId, string start, string destination)
    {
        var (service, sender) = await CreateCourseAsync();

        await service.DispatchTrainManuallyAsync(new ManualDispatchRequest("003", lineId, start, destination, At(12, 30, 0)));

        var dispatch = Dispatches(sender).Single();
        Assert.AreEqual(lineId, dispatch.LineId);
        Assert.AreEqual(start, dispatch.StartBlockId);
        Assert.AreEqual(destination, dispatch.RouteBlockIds[^1]);
        Assert.AreEqual(lineId, service.State.FindDispatchedTrain("003")!.LineId);
    }

    [TestMethod]
    public async Task TrainIdsStayUniqueAcrossLines()
    {
        var (service, _) = await CreateCourseAsync();
        await service.DispatchTrainManuallyAsync(new ManualDispatchRequest("004", "Red", "RED-9", "RED-4", At(12, 30, 0)));

        string error = await RejectedAsync(service, new ManualDispatchRequest("004", "Green", "GREEN-63", "GREEN-68", At(12, 30, 0)));

        StringAssert.Contains(error, "already in use");
        StringAssert.Contains(error, "Red Line");
    }

    [TestMethod]
    public async Task NonYardStartingBlock_IsRejected()
    {
        var (service, sender, _) = await CreateAsync();

        string error = await RejectedAsync(service, Request(start: "A2"));

        StringAssert.Contains(error, "not a yard entry");
        Assert.IsEmpty(sender.AllMessages);
    }

    [TestMethod]
    public async Task OccupiedStartingBlock_IsRejected()
    {
        var (service, sender, _) = await CreateAsync();
        BlueLine.Report(service, "A1", OccupancyState.Occupied);

        StringAssert.Contains(await RejectedAsync(service, Request()), "is occupied");
        Assert.IsEmpty(sender.AllMessages);
    }

    [TestMethod]
    public async Task MaintenanceClosedStartingBlock_IsRejected()
    {
        var (service, sender, _) = await CreateAsync();
        service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A1", Occupancy = OccupancyState.Clear, Maintenance = MaintenanceState.Closed });

        StringAssert.Contains(await RejectedAsync(service, Request()), "closed for maintenance");
        Assert.IsEmpty(sender.AllMessages);
    }

    [TestMethod]
    public async Task UnknownStartingBlockStatus_IsRejected()
    {
        var (service, _, _) = await CreateAsync();
        BlueLine.Report(service, "A1", OccupancyState.Unknown);

        StringAssert.Contains(await RejectedAsync(service, Request()), "status is unknown");
    }

    [TestMethod]
    public async Task StaleStartingBlockStatus_IsRejected()
    {
        var (service, _, clock) = await CreateAsync();
        service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A1", Occupancy = OccupancyState.Clear, ReportedAtUtc = clock.GetUtcNow() });
        clock.Advance(CTCService.BlockStatusStaleAfter + TimeSpan.FromSeconds(1));
        service.RefreshBlockStatusFreshness();
        await service.SetSystemTimeAsync(Now); // the clock itself is current

        StringAssert.Contains(await RejectedAsync(service, Request()), "stale");
    }

    [TestMethod]
    public async Task StartingBlockAwaitingAnotherTrainsPlacement_IsRejected()
    {
        var (service, _, _) = await CreateAsync();
        await service.DispatchTrainManuallyAsync(Request("001"));

        string error = await RejectedAsync(service, Request("002"));

        StringAssert.Contains(error, "Train 001 is awaiting placement");
    }

    [TestMethod]
    [DataRow("011")]
    [DataRow("000")]
    [DataRow("abc")]
    [DataRow("")]
    public async Task InvalidTrainId_IsRejected(string trainId)
    {
        var (service, sender, _) = await CreateAsync();

        await RejectedAsync(service, Request(trainId));

        Assert.IsEmpty(sender.AllMessages);
    }

    [TestMethod]
    public async Task DispatchedTrainId_IsRejected()
    {
        var (service, _, _) = await CreateAsync();
        await service.DispatchTrainManuallyAsync(Request("001"));
        await BlueLine.PlaceTrainAsync(service, "A1");
        BlueLine.Report(service, "A2", OccupancyState.Occupied);
        BlueLine.Report(service, "A1", OccupancyState.Clear);

        StringAssert.Contains(await RejectedAsync(service, Request("001")), "already in use: it has been dispatched");
    }

    [TestMethod]
    public async Task IdReservedByAQueuedSchedule_IsRejected_AndTheQueueIsUntouched()
    {
        var (service, _, _) = await CreateAsync();
        service.QueueSchedule([BlueLine.Train("002", At(13, 0, 0))]);

        string error = await RejectedAsync(service, Request("002"));

        StringAssert.Contains(error, "reserved by a queued schedule");
        Assert.AreEqual("002", service.State.DispatchQueue.Single().TrainId);
        CollectionAssert.DoesNotContain(TrainIds.AvailableIds(service.State).ToList(), "002");
    }

    [TestMethod]
    public async Task UnreachableDestination_IsRejected()
    {
        var (service, _, _) = await CreateAsync(editLayout: layout => layout.Lines[0].Blocks.Add(new TrackBlockDefinition
        {
            BlockId = "Z99",
            BlockNumber = 99,
            Section = "Z",
            LengthMeters = 50,
            SpeedLimitKilometersPerHour = 50,
        }));
        BlueLine.ReportAllClear(service);

        StringAssert.Contains(await RejectedAsync(service, Request(destination: "Z99")), "No valid route exists");
    }

    [TestMethod]
    public async Task DestinationOnAnotherLineOrAtTheStart_IsRejected()
    {
        var (service, _, _) = await CreateAsync();

        StringAssert.Contains(await RejectedAsync(service, Request(destination: "Q1")), "not on Blue Line");
        StringAssert.Contains(await RejectedAsync(service, Request(destination: "A1")), "different block from the starting block");
    }

    [TestMethod]
    public async Task InvalidArrivalTimes_AreRejected()
    {
        var (service, _, _) = await CreateAsync();

        StringAssert.Contains(await RejectedAsync(service, Request(arrival: Now)), "not later than the departure time");
        StringAssert.Contains(await RejectedAsync(service, Request(arrival: Now - TimeSpan.FromMinutes(1))), "not later than the departure time");
        StringAssert.Contains(await RejectedAsync(service, Request(arrival: TimeSpan.FromSeconds(-1))), "invalid");
        StringAssert.Contains(await RejectedAsync(service, Request(arrival: TimeSpan.FromHours(24))), "invalid");
    }

    [TestMethod]
    public async Task NoOrStaleSimulationClock_PreventsDispatch()
    {
        var sender = new FakeMessageSender();
        var clock = new ManualClock();
        var service = new CTCService(sender, clock);
        service.ApplyTrackLayout(BlueLine.CreateLayout());
        BlueLine.ReportAllClear(service);
        service.SetOperatingMode(CtcOperatingMode.Manual);

        StringAssert.Contains(await RejectedAsync(service, Request()), "simulation clock has not reported a time");

        await service.SetSystemTimeAsync(Now);
        clock.Advance(ManualDispatchPlanner.SystemTimeStaleAfter + TimeSpan.FromSeconds(1));
        StringAssert.Contains(await RejectedAsync(service, Request()), "simulation clock has not reported for");
        Assert.IsEmpty(sender.AllMessages);

        await service.SetSystemTimeAsync(Now); // a paused clock still reports: that is a valid "now"
        await service.DispatchTrainManuallyAsync(Request());
        Assert.HasCount(1, Dispatches(sender));
    }

    [TestMethod]
    public async Task InfeasibleArrival_IsAWarning_AndNeverAnUnsafeSpeed()
    {
        var (service, _, _) = await CreateAsync();

        string? warning = await service.DispatchTrainManuallyAsync(Request(arrival: Now + TimeSpan.FromSeconds(2)));

        Assert.IsNotNull(warning);
        StringAssert.Contains(warning, "may not be achievable within permitted speed limits");
        var train = service.State.DispatchedTrains.Single();
        double max = SpeedPlanner.GetMaxPermittedSpeedMetersPerSecond(service.State.Lines[0].Blocks);
        Assert.AreEqual(max, train.SuggestedSpeedMetersPerSecond, 1e-9, "Capped at the permitted maximum, never above it.");
        Assert.IsNotNull(train.CurrentStop!.TimingWarning);

        await BlueLine.PlaceTrainAsync(service, "A1");
        Assert.IsLessThanOrEqualTo(max + 1e-9, train.MovementRequest!.Plan.SpeedMetersPerSecond);
    }

    [TestMethod]
    public async Task RepeatedOrOverlappingDispatchCommands_CreateOneTrain()
    {
        var gate = new GatedSender();
        var (service, _, _) = await CreateAsync(gate);

        var first = service.DispatchTrainManuallyAsync(Request("001"));
        Assert.IsFalse(first.IsCompleted, "The physical dispatch send is still in flight.");

        var overlapping = await Assert.ThrowsExactlyAsync<DispatchException>(() => service.DispatchTrainManuallyAsync(Request("001")));
        StringAssert.Contains(overlapping.Message, "still being sent");
        await Assert.ThrowsExactlyAsync<DispatchException>(() => service.DispatchTrainManuallyAsync(Request("002")));

        gate.Release();
        await first;
        StringAssert.Contains(await RejectedAsync(service, Request("001")), "already in use");

        Assert.HasCount(1, service.State.DispatchedTrains);
        Assert.HasCount(1, gate.Sent.OfType<TrainDispatchRequestMessage>());
    }

    [TestMethod]
    public async Task UndeliveredDispatch_IsKeptAndRetriedWithTheSameRequestId_AndStagesNeverPlaceTheTrain()
    {
        var (service, sender, clock) = await CreateAsync();
        sender.ExceptionToThrow = new MessageSendException("Track Controller is not connected.");

        await service.DispatchTrainManuallyAsync(Request());

        var train = service.State.DispatchedTrains.Single();
        Assert.AreEqual(MovementRequestDelivery.Failed, train.DispatchRequest!.Delivery, "The failure is recorded, not thrown.");
        sender.ExceptionToThrow = null;
        clock.Advance(TrainDispatchCoordinator.DefaultRetryInterval);
        await service.SynchronizeMovementRequestsAsync();
        var dispatch = Dispatches(sender).Single();
        Assert.AreEqual(train.DispatchRequest.RequestId, dispatch.RequestId);

        service.ApplyTrainDispatchStatus(new TrainDispatchStatusMessage
        {
            RequestId = dispatch.RequestId,
            RequestType = nameof(TrainDispatchRequestMessage),
            TrainId = "001",
            LineId = BlueLine.LineId,
            StartBlockId = "A1",
            Stage = TrainDispatchStage.Placed,
            ReportedBy = "Track Model",
        });
        Assert.AreEqual(TrainDispatchStage.Placed, train.DispatchRequest.Stage);
        Assert.AreEqual(TrainReleaseStatus.AwaitingPlacement, train.ReleaseStatus, "Only start-block occupancy places the train.");

        await BlueLine.PlaceTrainAsync(service, "A1");
        Assert.AreEqual(TrainReleaseStatus.DetectedOnTrack, train.ReleaseStatus);
    }

    [TestMethod]
    public async Task TrackControllerRejection_IsReportedOnTheTrain()
    {
        var (service, sender, _) = await CreateAsync();
        await service.DispatchTrainManuallyAsync(Request());
        var dispatch = Dispatches(sender).Single();

        service.ApplyTrainDispatchStatus(new TrainDispatchStatusMessage
        {
            RequestId = dispatch.RequestId,
            RequestType = nameof(TrainDispatchRequestMessage),
            TrainId = "001",
            LineId = BlueLine.LineId,
            StartBlockId = "A1",
            Stage = TrainDispatchStage.Rejected,
            IsRetryable = false,
            Detail = "start block not in territory",
            ReportedBy = "Track Controller",
        });

        var train = service.State.DispatchedTrains.Single();
        Assert.IsTrue(train.DispatchRequest!.IsSettled);
        StringAssert.Contains(TrainDispatchCoordinator.DescribeStage(train.DispatchRequest), "refused by the Track Controller");
    }

    [TestMethod]
    public async Task ManuallyDispatchedTrain_SupportsActiveMovementPlanUpdates()
    {
        var (service, sender, _) = await CreateAsync();
        await service.DispatchTrainManuallyAsync(Request());
        await BlueLine.PlaceTrainAsync(service, "A1");
        var train = service.State.DispatchedTrains.Single();
        string firstRequest = train.MovementRequest!.RequestId;

        await service.UpdateMovementPlanStopAsync("001", 0, "C15", Now + TimeSpan.FromMinutes(4), TimeSpan.FromSeconds(20));

        CollectionAssert.AreEqual(BlueLine.BranchC, train.ActiveRouteBlockIds.ToArray(), "Re-routed from its current block.");
        Assert.AreEqual("C15", train.TargetBlockId);
        Assert.AreEqual(TimeSpan.FromSeconds(20), train.TargetDwellTime);
        Assert.AreNotEqual(firstRequest, train.MovementRequest!.RequestId, "The movement request was replaced.");
        Assert.HasCount(1, sender.DispatchMessages.OfType<TrainRouteUpdateMessage>(), "The track is told the new route, as for any re-planned train.");
    }

    [TestMethod]
    public async Task Preview_PlansTheRouteAndTiming_AndSendsNothing()
    {
        var (service, sender, _) = await CreateAsync();

        var preview = service.PreviewManualDispatch(Request());

        Assert.IsTrue(preview.CanDispatch, preview.Problem);
        Assert.IsTrue(preview.IsStartBlockAvailable);
        CollectionAssert.AreEqual(BlueLine.BranchB, preview.RouteBlockIds.ToArray());
        Assert.AreEqual(10, preview.BlockVisits);
        Assert.AreEqual(450.0, preview.RouteDistanceMeters, 1e-9);
        double max = SpeedPlanner.GetMaxPermittedSpeedMetersPerSecond(service.State.Lines[0].Blocks);
        Assert.AreEqual(TimeSpan.FromSeconds(Math.Ceiling(450.0 / max)), preview.MinimumTravelTime);
        Assert.AreEqual(450.0 / 300.0, preview.SuggestedSpeedMetersPerSecond!.Value, 1e-9);
        Assert.AreEqual(Now, preview.DepartureTime);
        Assert.IsNull(preview.TimingWarning);
        Assert.IsEmpty(sender.AllMessages, "A preview reserves, requests and sends nothing.");
        Assert.IsEmpty(service.State.DispatchedTrains);

        BlueLine.Report(service, "A1", OccupancyState.Occupied);
        var blocked = service.PreviewManualDispatch(Request());
        Assert.IsFalse(blocked.CanDispatch);
        Assert.IsFalse(blocked.IsStartBlockAvailable);
        StringAssert.Contains(blocked.Problem, "is occupied");
        Assert.IsTrue(blocked.IsRouteValid, "The route is still shown.");

        var late = service.PreviewManualDispatch(Request(arrival: Now + TimeSpan.FromSeconds(5)));
        StringAssert.Contains(late.TimingWarning, "may not be achievable");
    }

    /// <summary>A sender whose sends wait until <see cref="Release"/>, so a dispatch can be caught mid-flight.</summary>
    private sealed class GatedSender : IMessageSender
    {
        private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<object> Sent { get; } = [];

        public void Release() => _open.TrySetResult();

        public async Task SendAsync<TMessage>(TMessage message, CancellationToken cancellationToken = default)
            where TMessage : class
        {
            await _open.Task;
            Sent.Add(message);
        }
    }
}
