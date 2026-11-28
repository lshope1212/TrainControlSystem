using CTC.Core.Dispatching;
using CTC.Core.Exceptions;
using CTC.Core.Models;
using CTC.Core.Services;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrainControl.Tests.CTC;

/// <summary>
/// Automatic and Manual operating modes: Automatic is the start-up default and keeps the scheduled behavior;
/// Manual suspends scheduled releases without touching the queue, the trains already running, their
/// requests, physical dispatch retries, the clock or maintenance; returning to Automatic releases overdue
/// trains only through the normal, safety-checked queue processing.
/// </summary>
[TestClass]
public class CtcOperatingModeTests
{
    private static TimeSpan At(int hours, int minutes, int seconds) => new(hours, minutes, seconds);

    private static (CTCService Service, FakeMessageSender Sender, ManualClock Clock) Create()
    {
        var sender = new FakeMessageSender();
        var clock = new ManualClock();
        var service = new CTCService(sender, clock);
        service.ApplyTrackLayout(BlueLine.CreateLayout());
        BlueLine.ReportAllClear(service);
        return (service, sender, clock);
    }

    private static List<TrainDispatchRequestMessage> Dispatches(FakeMessageSender sender) => sender.DispatchMessages.OfType<TrainDispatchRequestMessage>().ToList();

    [TestMethod]
    public void NewService_StartsInAutomaticMode()
    {
        var (service, _, _) = Create();

        Assert.AreEqual(CtcOperatingMode.Automatic, service.OperatingMode);
        Assert.AreEqual(CtcOperatingMode.Automatic, service.State.OperatingMode);
    }

    [TestMethod]
    public void SetOperatingMode_ChangesTheMode_AndReportsEachChangeOnce()
    {
        var (service, sender, _) = Create();
        var changes = new List<CtcStateChangedEventArgs>();
        service.StateChanged += (_, e) => changes.Add(e);

        service.SetOperatingMode(CtcOperatingMode.Manual);
        service.SetOperatingMode(CtcOperatingMode.Manual);

        Assert.AreEqual(CtcOperatingMode.Manual, service.OperatingMode);
        Assert.HasCount(1, changes, "Selecting the current mode again changes nothing.");
        Assert.AreEqual(CtcStateChangeKind.OperatingMode, changes[0].Kind);
        StringAssert.Contains(changes[0].Message, "Manual Mode");

        service.SetOperatingMode(CtcOperatingMode.Automatic);
        Assert.AreEqual(CtcOperatingMode.Automatic, service.OperatingMode);
        Assert.HasCount(2, changes);
        Assert.IsEmpty(sender.AllMessages, "Changing mode sends nothing.");
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => service.SetOperatingMode((CtcOperatingMode)42));
    }

    [TestMethod]
    public async Task AutomaticMode_ReleasesDueTrainsExactlyAsBefore()
    {
        var (service, sender, _) = Create();
        service.QueueSchedule([BlueLine.Train("001", At(12, 0, 5))]);

        await service.SetSystemTimeAsync(At(12, 0, 4));
        Assert.HasCount(1, service.State.DispatchQueue, "Not due yet.");

        await service.SetSystemTimeAsync(At(12, 0, 5));
        Assert.IsEmpty(service.State.DispatchQueue);
        Assert.AreEqual("A1", Dispatches(sender).Single().StartBlockId);
        Assert.AreEqual(TrainReleaseStatus.AwaitingPlacement, service.State.DispatchedTrains.Single().ReleaseStatus);
    }

    [TestMethod]
    public async Task ManualMode_SuspendsScheduledReleases_AndKeepsTheQueueAndSchedule()
    {
        var (service, sender, _) = Create();
        service.QueueSchedule([BlueLine.Train("001", At(12, 0, 5))]);
        service.SetOperatingMode(CtcOperatingMode.Manual);

        for (int second = 5; second <= 30; second++)
        {
            await service.SetSystemTimeAsync(At(12, 0, second));
            await service.SynchronizeMovementRequestsAsync();
        }

        Assert.AreEqual(At(12, 0, 30), service.State.SystemTime, "The clock keeps being followed.");
        Assert.IsEmpty(service.State.DispatchedTrains, "No scheduled train is released in Manual Mode.");
        Assert.IsEmpty(sender.AllMessages);
        var entry = service.State.DispatchQueue.Single();
        Assert.AreEqual("001", entry.TrainId);
        Assert.AreEqual(DispatchQueueStatus.Queued, entry.QueueStatus);
        Assert.AreEqual("001", service.State.ScheduledTrains.Single().TrainId, "The schedule is kept intact.");
    }

    [TestMethod]
    public async Task ReturningToAutomatic_ReleasesOverdueTrainsOnTheNextTimeUpdate_OnlyWhenTheStartBlockIsSafe()
    {
        var (service, sender, _) = Create();
        service.QueueSchedule([BlueLine.Train("001", At(12, 0, 5))]);
        service.SetOperatingMode(CtcOperatingMode.Manual);
        await service.SetSystemTimeAsync(At(12, 0, 20));
        BlueLine.Report(service, "A1", OccupancyState.Occupied);

        service.SetOperatingMode(CtcOperatingMode.Automatic);
        Assert.HasCount(1, service.State.DispatchQueue, "Switching itself releases nothing.");
        Assert.IsEmpty(sender.AllMessages);

        await service.SetSystemTimeAsync(At(12, 0, 21));
        Assert.HasCount(1, service.State.DispatchQueue, "The overdue train still waits for its occupied start block.");
        Assert.IsEmpty(service.State.DispatchedTrains);

        BlueLine.Report(service, "A1", OccupancyState.Clear);
        await service.SetSystemTimeAsync(At(12, 0, 22));

        Assert.IsEmpty(service.State.DispatchQueue);
        var train = service.State.DispatchedTrains.Single();
        Assert.AreEqual("A1", Dispatches(sender).Single().StartBlockId);
        double max = SpeedPlanner.GetMaxPermittedSpeedMetersPerSecond(service.State.Lines[0].Blocks);
        Assert.IsLessThanOrEqualTo(max + 1e-9, train.SuggestedSpeedMetersPerSecond, "A late train is never given more than the permitted maximum.");
    }

    [TestMethod]
    public async Task SwitchingModes_DoesNotInterruptATrainThatIsMoving()
    {
        var (service, sender, _) = Create();
        service.QueueSchedule([BlueLine.Train("001", At(12, 0, 5))]);
        await service.SetSystemTimeAsync(At(12, 0, 5));
        await BlueLine.PlaceTrainAsync(service, "A1");
        var train = service.State.DispatchedTrains.Single();
        var request = train.MovementRequest!;
        int sent = sender.AllMessages.Count;
        var stops = train.Stops.Select(stop => (stop.BlockId, stop.ArrivalTime)).ToList();

        service.SetOperatingMode(CtcOperatingMode.Manual);

        Assert.AreSame(request, train.MovementRequest, "The movement request is not cancelled or replaced.");
        Assert.AreEqual(sent, sender.AllMessages.Count, "Nothing is sent or cancelled by the switch.");
        CollectionAssert.AreEqual(stops, train.Stops.Select(stop => (stop.BlockId, stop.ArrivalTime)).ToList());
        Assert.AreEqual(At(12, 0, 5), service.State.SystemTime);

        // The train keeps moving under Manual Mode: tracked by occupancy, with its requests following it.
        BlueLine.Report(service, "A2", OccupancyState.Occupied);
        await service.SetSystemTimeAsync(At(12, 0, 9));
        await service.SynchronizeMovementRequestsAsync();
        Assert.AreEqual("A2", train.CurrentBlockId);
        Assert.AreEqual("A2", train.MovementRequest!.Plan.TargetBlockId);

        service.SetOperatingMode(CtcOperatingMode.Automatic);
        BlueLine.Report(service, "A3", OccupancyState.Occupied);
        await service.SynchronizeMovementRequestsAsync();
        Assert.AreEqual("A3", train.CurrentBlockId);
        Assert.HasCount(1, service.State.DispatchedTrains);
    }

    [TestMethod]
    public async Task ManualMode_StillEndsDwellsAndStartsTheNextMovement()
    {
        var (service, sender, _) = Create();
        var scheduled = BlueLine.Train("001", At(12, 0, 0), secondsPerBlock: 10, timedBlocks: ["A1", "A3", "B10"]);
        scheduled.Route[2].DwellTime = TimeSpan.FromSeconds(30);
        service.QueueSchedule([scheduled]);
        await service.SetSystemTimeAsync(At(12, 0, 0));
        await BlueLine.PlaceTrainAsync(service, "A1");
        var train = service.State.DispatchedTrains.Single();
        BlueLine.Report(service, "A2", OccupancyState.Occupied);
        await service.SetSystemTimeAsync(At(12, 0, 15));
        BlueLine.Report(service, "A3", OccupancyState.Occupied);
        await service.SetSystemTimeAsync(At(12, 0, 20));
        Assert.AreEqual(TrainMovementPhase.Dwelling, train.Phase);

        service.SetOperatingMode(CtcOperatingMode.Manual);
        int suggestions = sender.SentMessages.OfType<MovementSuggestionMessage>().Count();
        await service.SetSystemTimeAsync(At(12, 0, 51));

        Assert.AreEqual(TrainMovementPhase.EnRoute, train.Phase, "The dwell ends and the train departs, whatever the mode.");
        Assert.AreEqual("B10", train.TargetBlockId);
        Assert.IsGreaterThan(suggestions, sender.SentMessages.OfType<MovementSuggestionMessage>().Count(), "The next movement's request was sent.");
    }

    [TestMethod]
    public async Task SwitchingModes_DoesNotInterruptRetriesOfAnInitiatedPhysicalDispatch()
    {
        var (service, sender, clock) = Create();
        service.QueueSchedule([BlueLine.Train("001", At(12, 0, 5))]);
        sender.ExceptionToThrow = new MessageSendException("Track Controller is not connected.");
        await service.SetSystemTimeAsync(At(12, 0, 5));
        var train = service.State.DispatchedTrains.Single();
        Assert.AreEqual(MovementRequestDelivery.Failed, train.DispatchRequest!.Delivery);
        string requestId = train.DispatchRequest.RequestId;

        service.SetOperatingMode(CtcOperatingMode.Manual);
        sender.ExceptionToThrow = null;
        clock.Advance(TrainDispatchCoordinator.DefaultRetryInterval);
        await service.SynchronizeMovementRequestsAsync();

        Assert.AreEqual(requestId, Dispatches(sender).Single().RequestId, "The initiated dispatch is retried with its own request ID in Manual Mode.");
        Assert.AreEqual(MovementRequestDelivery.Delivered, train.DispatchRequest.Delivery);
        Assert.HasCount(1, service.State.DispatchedTrains);

        await BlueLine.PlaceTrainAsync(service, "A1");
        Assert.AreEqual(TrainReleaseStatus.DetectedOnTrack, train.ReleaseStatus);
        Assert.AreEqual(MovementRequestDelivery.Delivered, train.MovementRequest!.Delivery, "Placement starts its movement requests as usual.");
    }

    [TestMethod]
    public async Task MaintenanceIsIndependentOfTheOperatingMode()
    {
        var (service, sender, _) = Create();
        await service.CloseBlockAsync("B8");
        var b8 = service.State.FindBlock("B8")!;

        service.SetOperatingMode(CtcOperatingMode.Manual);
        Assert.AreEqual(MaintenanceState.Closed, b8.RequestedMaintenanceState, "Changing mode does not touch maintenance.");
        Assert.AreEqual(MaintenanceState.Open, b8.ConfirmedMaintenanceState);

        // Maintenance still works in Manual Mode, and is still a restriction there.
        await service.CloseBlockAsync("A1");
        Assert.HasCount(2, sender.SentMessages.OfType<MaintenanceRequestMessage>());
        await service.SetSystemTimeAsync(At(12, 0, 0));
        var error = await Assert.ThrowsExactlyAsync<DispatchException>(() =>
            service.DispatchTrainManuallyAsync(new ManualDispatchRequest("001", BlueLine.LineId, "A1", "B10", At(12, 5, 0))));
        StringAssert.Contains(error.Message, "maintenance closure pending");

        service.SetOperatingMode(CtcOperatingMode.Automatic);
        Assert.AreEqual(MaintenanceState.Closed, b8.RequestedMaintenanceState);
        await service.ReopenBlockAsync("A1");
        Assert.AreEqual(MaintenanceState.Open, service.State.FindBlock("A1")!.RequestedMaintenanceState);
    }

    /// <summary>
    /// Intentional change (coordinated system reset): a whole-system reset returns CTC to its startup
    /// operating state, which is Automatic Mode; it no longer keeps the dispatcher's mode.
    /// </summary>
    [TestMethod]
    public async Task ResetOperations_ReturnsToAutomaticMode()
    {
        var (service, _, _) = Create();
        service.SetOperatingMode(CtcOperatingMode.Manual);
        await service.SetSystemTimeAsync(At(12, 0, 0));

        service.ResetOperations();

        Assert.AreEqual(CtcOperatingMode.Automatic, service.OperatingMode);
    }
}
