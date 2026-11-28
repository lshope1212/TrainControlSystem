using CTC.Core.Dispatching;
using CTC.Core.Exceptions;
using CTC.Core.Interfaces;
using CTC.Core.Models;
using CTC.Core.Services;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrainControl.Tests.CTC;

/// <summary>
/// Whole-system reset of the CTC office: every piece of operational state of the previous run is cleared
/// (trains on the track and awaiting placement, schedule, queue, requests, live block history), the mode
/// returns to Automatic, the layout is kept, nothing from before the reset can change the new run, and the
/// coordinated reset's progress (from the shared clock) suspends and resumes operations.
/// </summary>
[TestClass]
public class CtcSystemResetTests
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

    private static ManualDispatchRequest Manual(string trainId = "001") =>
        new ManualDispatchRequest(trainId, BlueLine.LineId, "A1", "B10", At(12, 5, 0));

    /// <summary>A live Track Controller report (with a wayside evaluation time).</summary>
    private static void ReportLive(CTCService service, ManualClock clock, string blockId, OccupancyState occupancy) =>
        service.ApplyBlockStatus(new BlockStatusMessage { BlockId = blockId, Occupancy = occupancy, ReportedAtUtc = clock.GetUtcNow() });

    private static SystemResetStatus Status(long id, SystemResetStage stage, string participant = "", string detail = "") =>
        new SystemResetStatus { ResetId = id, Stage = stage, Participant = participant, Detail = detail };

    /// <summary>A train on the track (detected, holding a movement request), a train awaiting placement and a queued train.</summary>
    private static async Task<(CTCService Service, FakeMessageSender Sender, ManualClock Clock)> CreateBusyAsync()
    {
        var (service, sender, clock) = Create();
        service.QueueSchedule([
            BlueLine.Train("001", At(12, 0, 0)),
            BlueLine.Train("002", At(12, 0, 10), route: BlueLine.BranchC),
            BlueLine.Train("003", At(13, 0, 0)),
        ]);
        await service.SetSystemTimeAsync(At(12, 0, 0));
        await BlueLine.PlaceTrainAsync(service, "A1");
        BlueLine.Report(service, "A2", OccupancyState.Occupied);
        await service.SynchronizeMovementRequestsAsync();
        BlueLine.Report(service, "A1", OccupancyState.Clear);
        await service.SetSystemTimeAsync(At(12, 0, 10));
        return (service, sender, clock);
    }

    [TestMethod]
    public async Task Reset_ClearsDispatchedAwaitingPlacementQueuedAndScheduledTrains()
    {
        var (service, _, _) = await CreateBusyAsync();
        Assert.AreEqual(TrainReleaseStatus.DetectedOnTrack, service.State.FindDispatchedTrain("001")!.ReleaseStatus);
        Assert.AreEqual(TrainReleaseStatus.AwaitingPlacement, service.State.FindDispatchedTrain("002")!.ReleaseStatus);
        Assert.HasCount(1, service.State.DispatchQueue);

        service.ResetOperations();

        Assert.IsEmpty(service.State.DispatchedTrains);
        Assert.IsEmpty(service.State.DispatchQueue);
        Assert.IsEmpty(service.State.ScheduledTrains);
    }

    [TestMethod]
    public async Task Reset_ReleasesEveryPreviouslyUsedTrainId()
    {
        var (service, _, _) = await CreateBusyAsync();
        Assert.IsFalse(TrainIds.AvailableIds(service.State).Contains("001"));

        service.ResetOperations();

        CollectionAssert.AreEqual(Enumerable.Range(1, 10).Select(TrainIds.Format).ToArray(), TrainIds.AvailableIds(service.State).ToArray());
    }

    [TestMethod]
    public async Task Reset_ClearsMovementRequestsAndTrainLocationHistory()
    {
        var (service, _, _) = await CreateBusyAsync();
        var block = service.State.FindBlock("A2")!;
        Assert.IsNotNull(service.State.FindDispatchedTrain("001")!.MovementRequest);
        Assert.AreEqual(OccupancyState.Occupied, block.LastDefiniteOccupancy);

        service.ResetOperations();

        foreach (var reset in service.State.Lines.SelectMany(line => line.Blocks))
        {
            Assert.AreEqual(OccupancyState.Unknown, reset.Occupancy, $"{reset.BlockId}: CTC never assumes a reset track is clear.");
            Assert.IsNull(reset.LastDefiniteOccupancy, reset.BlockId);
            Assert.IsNull(reset.StatusReportedAtUtc, reset.BlockId);
            Assert.IsNull(reset.LiveStatusReceivedAtUtc, reset.BlockId);
            Assert.IsFalse(reset.IsStatusStale, reset.BlockId);
            Assert.AreEqual(SignalState.Unknown, reset.Signal, reset.BlockId);
        }
    }

    [TestMethod]
    public async Task Reset_ClearsPendingMaintenanceAndSwitchRequests()
    {
        var (service, _, _) = Create();
        await service.CloseBlockAsync("B8");
        service.State.FindBlock("A5")!.HasSwitch = true;
        service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A5", Occupancy = OccupancyState.Clear, Switch = SwitchPosition.Normal });
        await service.SetSwitchPositionAsync("A5", SwitchPosition.Reverse);
        Assert.AreNotEqual(string.Empty, service.State.FindBlock("B8")!.PendingMaintenanceRequestId);
        Assert.AreNotEqual(string.Empty, service.State.FindBlock("A5")!.PendingSwitchRequestId);

        service.ResetOperations();

        var b8 = service.State.FindBlock("B8")!;
        Assert.AreEqual(string.Empty, b8.PendingMaintenanceRequestId);
        Assert.AreEqual(MaintenanceState.Open, b8.RequestedMaintenanceState);
        Assert.AreEqual(MaintenanceState.Open, b8.ConfirmedMaintenanceState);
        Assert.AreEqual(string.Empty, service.State.FindBlock("A5")!.PendingSwitchRequestId);
    }

    [TestMethod]
    public async Task Reset_ReturnsToAutomaticMode()
    {
        var (service, _, _) = Create();
        service.SetOperatingMode(CtcOperatingMode.Manual);
        await service.SetSystemTimeAsync(At(12, 0, 0));

        service.ResetOperations();

        Assert.AreEqual(CtcOperatingMode.Automatic, service.OperatingMode);
    }

    [TestMethod]
    public async Task Reset_PreservesTheTrackLayout()
    {
        var (service, _, _) = await CreateBusyAsync();
        var lines = service.State.Lines.ToList();
        var blocks = lines.SelectMany(line => line.Blocks).Select(block => (block.BlockId, block.LengthMeters, block.SpeedLimitKilometersPerHour, block.IsYardEntry)).ToList();

        service.ResetOperations();

        CollectionAssert.AreEqual(lines, service.State.Lines.ToList(), "The same line objects are kept.");
        CollectionAssert.AreEqual(blocks, service.State.Lines.SelectMany(line => line.Blocks).Select(block => (block.BlockId, block.LengthMeters, block.SpeedLimitKilometersPerHour, block.IsYardEntry)).ToList());
    }

    [TestMethod]
    public async Task Reset_RaisesOneExplicitSystemResetNotification()
    {
        var (service, _, _) = await CreateBusyAsync();
        var changes = new List<CtcStateChangedEventArgs>();
        service.StateChanged += (_, e) => changes.Add(e);

        service.ResetOperations();

        Assert.HasCount(1, changes);
        Assert.AreEqual(CtcStateChangeKind.SystemReset, changes[0].Kind);
        StringAssert.Contains(changes[0].Message, "2 dispatched train(s)");
    }

    [TestMethod]
    public void Reset_ClearsTicketSales()
    {
        var (service, _, _) = Create();
        var line = service.State.Lines.Single();
        line.TicketSalesPerHour = 40;

        service.ResetOperations();

        Assert.AreEqual(0, line.TicketSalesPerHour);
    }

    [TestMethod]
    public async Task AfterReset_DispatchWaitsForFreshTrackFeedback()
    {
        var (service, _, clock) = Create();
        ReportLive(service, clock, "A1", OccupancyState.Clear);
        service.SetOperatingMode(CtcOperatingMode.Manual);
        await service.SetSystemTimeAsync(At(12, 0, 0));
        service.ResetOperations();
        service.SetOperatingMode(CtcOperatingMode.Manual);

        Assert.IsTrue(service.State.SystemReset.IsAwaitingFreshTrackFeedback);
        var before = service.PreviewManualDispatch(Manual());
        Assert.IsFalse(before.CanDispatch, "The start block is Unknown until the Track Controller reports the reset track.");

        foreach (var block in service.State.Lines.SelectMany(line => line.Blocks).ToList())
        {
            ReportLive(service, clock, block.BlockId, OccupancyState.Clear);
        }

        Assert.IsFalse(service.State.SystemReset.IsAwaitingFreshTrackFeedback);
        Assert.IsTrue(service.PreviewManualDispatch(Manual()).CanDispatch, service.PreviewManualDispatch(Manual()).Problem);
    }

    [TestMethod]
    public async Task AfterReset_TheSameTrainIdCanBeDispatchedAgain()
    {
        var (service, sender, _) = Create();
        service.SetOperatingMode(CtcOperatingMode.Manual);
        await service.SetSystemTimeAsync(At(12, 0, 0));
        await service.DispatchTrainManuallyAsync(Manual("001"));
        var firstRequest = service.State.FindDispatchedTrain("001")!.DispatchRequest!.RequestId;

        service.ResetOperations();
        BlueLine.ReportAllClear(service);
        service.SetOperatingMode(CtcOperatingMode.Manual);
        await service.SetSystemTimeAsync(At(12, 0, 1));
        await service.DispatchTrainManuallyAsync(Manual("001"));

        var again = service.State.FindDispatchedTrain("001")!;
        Assert.AreEqual(TrainReleaseStatus.AwaitingPlacement, again.ReleaseStatus);
        Assert.AreNotEqual(firstRequest, again.DispatchRequest!.RequestId, "A new run's dispatch has its own request ID.");
        Assert.HasCount(2, sender.DispatchMessages.OfType<TrainDispatchRequestMessage>());
    }

    [TestMethod]
    public async Task AfterReset_ScheduledTrainsCanBeQueuedAndReleasedAgain()
    {
        var (service, sender, _) = await CreateBusyAsync();
        service.ResetOperations();
        BlueLine.ReportAllClear(service);

        service.QueueSchedule([BlueLine.Train("001", At(12, 30, 0))]);
        await service.SetSystemTimeAsync(At(12, 30, 0));

        Assert.AreEqual("001", service.State.DispatchedTrains.Single().TrainId);
        Assert.AreEqual(TrainReleaseStatus.AwaitingPlacement, service.State.DispatchedTrains.Single().ReleaseStatus);
    }

    [TestMethod]
    public async Task PreResetSend_ThatCompletesAfterTheReset_CannotRestoreItsPendingRequest()
    {
        var sender = new GatedSender { HonorCancellation = false };
        var service = new CTCService(sender, new ManualClock());
        service.ApplyTrackLayout(BlueLine.CreateLayout());
        BlueLine.ReportAllClear(service);

        var close = service.CloseBlockAsync("B8");
        Assert.IsFalse(close.IsCompleted, "The maintenance request is still being sent.");

        service.ResetOperations();
        sender.Release();
        await Assert.ThrowsAsync<OperationCanceledException>(() => close);

        Assert.AreEqual(string.Empty, service.State.FindBlock("B8")!.PendingMaintenanceRequestId, "The reset cleared every pending request; this one must not reappear.");
        Assert.AreEqual(MaintenanceState.Open, service.State.FindBlock("B8")!.RequestedMaintenanceState);
    }

    [TestMethod]
    public async Task PreResetDispatchPass_SendsNothingForTheRemovedTrains_AfterTheReset()
    {
        var sender = new GatedSender { HonorCancellation = false };
        var service = new CTCService(sender, new ManualClock());
        service.ApplyTrackLayout(BlueLine.CreateLayout());
        BlueLine.ReportAllClear(service);
        service.QueueSchedule([BlueLine.Train("001", At(12, 0, 0)), BlueLine.Train("002", At(12, 0, 0), route: BlueLine.BranchC)]);

        // Both are released; the pass blocks while sending the first one's dispatch.
        var pass = service.SetSystemTimeAsync(At(12, 0, 0));
        Assert.IsFalse(pass.IsCompleted);
        Assert.HasCount(1, sender.Started);

        service.ResetOperations();
        sender.Release();
        await Assert.ThrowsAsync<OperationCanceledException>(() => pass);

        Assert.HasCount(1, sender.Started, "The second removed train's dispatch was never sent after the reset.");
        Assert.IsEmpty(service.State.DispatchedTrains);
    }

    [TestMethod]
    public async Task PreResetManualDispatch_CannotBlockOrReleaseTheReservationOfANewTrainWithTheSameId()
    {
        var sender = new GatedSender { HonorCancellation = false };
        var service = new CTCService(sender, new ManualClock());
        service.ApplyTrackLayout(BlueLine.CreateLayout());
        BlueLine.ReportAllClear(service);
        service.SetOperatingMode(CtcOperatingMode.Manual);
        await service.SetSystemTimeAsync(At(12, 0, 0));

        var old = service.DispatchTrainManuallyAsync(Manual("001"));
        Assert.IsFalse(old.IsCompleted);

        service.ResetOperations();
        BlueLine.ReportAllClear(service);
        service.SetOperatingMode(CtcOperatingMode.Manual);

        // The new run's dispatch of 001 is not refused by the old one still unwinding...
        var renewed = service.DispatchTrainManuallyAsync(Manual("001"));
        Assert.IsFalse(renewed.IsCompleted);

        // ...and when the old one completes, it does not release the new one's reservation.
        sender.Release(first: true);
        await Assert.ThrowsAsync<OperationCanceledException>(() => old);
        var overlapping = await Assert.ThrowsExactlyAsync<DispatchException>(() => service.DispatchTrainManuallyAsync(Manual("002")));
        StringAssert.Contains(overlapping.Message, "still being sent");

        sender.Release();
        await renewed;
        Assert.AreEqual("001", service.State.DispatchedTrains.Single().TrainId);
    }

    [TestMethod]
    public async Task ResetOperationsAsync_WaitsUntilEveryPreResetOperationHasStopped()
    {
        var sender = new GatedSender { HonorCancellation = true };
        var service = new CTCService(sender, new ManualClock());
        service.ApplyTrackLayout(BlueLine.CreateLayout());
        BlueLine.ReportAllClear(service);
        var close = service.CloseBlockAsync("B8");

        await service.ResetOperationsAsync(resetId: 7);

        Assert.IsTrue(close.IsCompleted, "The pre-reset send was cancelled and unwound before the reset completed.");
        await Assert.ThrowsAsync<OperationCanceledException>(() => close);
        Assert.AreEqual(7L, service.State.SystemReset.LocalResetId);
    }

    [TestMethod]
    public async Task ResetInProgress_BlocksDispatchQueueingAndTrackCommands_AndIgnoresLiveReports()
    {
        var (service, sender, clock) = Create();
        service.State.FindBlock("A5")!.HasSwitch = true;
        await service.SetSystemTimeAsync(At(12, 0, 0));

        service.ApplySystemResetStatus(Status(1, SystemResetStage.InProgress, "Track Controller", "Waiting for Track Controller to reset."));

        Assert.AreEqual(CtcSystemResetPhase.InProgress, service.State.SystemReset.Phase);
        Assert.ThrowsExactly<ArgumentException>(() => service.QueueSchedule([BlueLine.Train("001", At(12, 1, 0))]));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.CloseBlockAsync("B8"));
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => service.SetSwitchPositionAsync("A5", SwitchPosition.Reverse));
        Assert.ThrowsExactly<InvalidOperationException>(() => service.SetOperatingMode(CtcOperatingMode.Manual));
        StringAssert.Contains(service.PreviewManualDispatch(Manual()).Problem, "system reset is in progress");

        ReportLive(service, clock, "A1", OccupancyState.Occupied);
        Assert.AreNotEqual(OccupancyState.Occupied, service.State.FindBlock("A1")!.Occupancy, "A report from the run being reset is not applied.");
        Assert.IsEmpty(sender.AllMessages);
    }

    [TestMethod]
    public async Task ResetInProgress_SuspendsScheduledReleases()
    {
        var (service, sender, _) = Create();
        service.QueueSchedule([BlueLine.Train("001", At(12, 0, 5))]);
        service.ApplySystemResetStatus(Status(1, SystemResetStage.InProgress));

        await service.SetSystemTimeAsync(At(12, 0, 30));

        Assert.IsEmpty(service.State.DispatchedTrains);
        Assert.IsEmpty(sender.AllMessages);
    }

    [TestMethod]
    public async Task ResetCompleted_ResumesOperations()
    {
        var (service, _, _) = Create();
        service.ApplySystemResetStatus(Status(5, SystemResetStage.InProgress));
        await service.ResetOperationsAsync(5);
        service.ApplySystemResetStatus(Status(5, SystemResetStage.Completed));
        BlueLine.ReportAllClear(service);

        Assert.AreEqual(CtcSystemResetPhase.None, service.State.SystemReset.Phase);
        service.QueueSchedule([BlueLine.Train("001", At(12, 0, 0))]);
        await service.SetSystemTimeAsync(At(12, 0, 0));
        Assert.HasCount(1, service.State.DispatchedTrains);
    }

    [TestMethod]
    public async Task ResetFailed_KeepsOperationsBlocked_NamesTheModule_AndARetryCanSucceed()
    {
        var (service, _, _) = Create();
        service.ApplySystemResetStatus(Status(5, SystemResetStage.InProgress));
        await service.ResetOperationsAsync(5);
        service.ApplySystemResetStatus(Status(5, SystemResetStage.Failed, "Train Controller", "Train Controller did not confirm its reset within 20 s."));

        Assert.AreEqual(CtcSystemResetPhase.Failed, service.State.SystemReset.Phase);
        StringAssert.Contains(service.State.SystemReset.BlockingReason, "Train Controller did not confirm");
        Assert.ThrowsExactly<ArgumentException>(() => service.QueueSchedule([BlueLine.Train("001", At(12, 1, 0))]));

        service.ApplySystemResetStatus(Status(6, SystemResetStage.InProgress));
        await service.ResetOperationsAsync(6);
        service.ApplySystemResetStatus(Status(6, SystemResetStage.Completed));
        Assert.AreEqual(CtcSystemResetPhase.None, service.State.SystemReset.Phase);
    }

    [TestMethod]
    public void ResetStatus_RepeatedOrOlderReports_ChangeNothing()
    {
        var (service, _, _) = Create();
        var changes = new List<CtcStateChangedEventArgs>();
        service.StateChanged += (_, e) => changes.Add(e);

        service.ApplySystemResetStatus(Status(5, SystemResetStage.InProgress, "CTC", "Waiting for CTC to reset."));
        service.ApplySystemResetStatus(Status(5, SystemResetStage.InProgress, "CTC", "Waiting for CTC to reset."));
        service.ApplySystemResetStatus(Status(5, SystemResetStage.Completed));
        service.ApplySystemResetStatus(Status(5, SystemResetStage.Completed));
        service.ApplySystemResetStatus(Status(4, SystemResetStage.Failed, "Track Model", "late report of an older reset"));
        service.ApplySystemResetStatus(Status(5, SystemResetStage.InProgress));

        Assert.HasCount(2, changes, "Started and completed, each once.");
        Assert.AreEqual(CtcSystemResetPhase.None, service.State.SystemReset.Phase);
    }

    [TestMethod]
    public void ResetCompletedBeforeCtcStarted_DoesNotBlockOrAnnounceAnything()
    {
        var (service, _, _) = Create();
        var changes = new List<CtcStateChangedEventArgs>();
        service.StateChanged += (_, e) => changes.Add(e);

        service.ApplySystemResetStatus(Status(3, SystemResetStage.Completed));

        Assert.AreEqual(CtcSystemResetPhase.None, service.State.SystemReset.Phase);
        Assert.IsEmpty(changes);
    }

    [TestMethod]
    public async Task ResetStarted_CancelsOperationsAlreadyInFlight()
    {
        var sender = new GatedSender { HonorCancellation = true };
        var service = new CTCService(sender, new ManualClock());
        service.ApplyTrackLayout(BlueLine.CreateLayout());
        BlueLine.ReportAllClear(service);
        var close = service.CloseBlockAsync("B8");

        service.ApplySystemResetStatus(Status(1, SystemResetStage.InProgress));

        await Assert.ThrowsAsync<OperationCanceledException>(() => close);
        Assert.AreEqual(string.Empty, service.State.FindBlock("B8")!.PendingMaintenanceRequestId);
    }

    /// <summary>Holds each send until released, recording which were started.</summary>
    private sealed class GatedSender : IMessageSender
    {
        private readonly Queue<TaskCompletionSource> _gates = new Queue<TaskCompletionSource>();

        /// <summary>False: a send completes when released even if its token was cancelled (a send already on the wire).</summary>
        public bool HonorCancellation { get; init; }

        public List<object> Started { get; } = new List<object>();

        public async Task SendAsync<TMessage>(TMessage message, CancellationToken cancellationToken = default)
            where TMessage : class
        {
            Started.Add(message);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _gates.Enqueue(gate);
            await (HonorCancellation ? gate.Task.WaitAsync(cancellationToken) : gate.Task);
        }

        /// <summary>Releases the oldest waiting send (<paramref name="first"/>) or every waiting send.</summary>
        public void Release(bool first = false)
        {
            do
            {
                if (_gates.Count == 0)
                {
                    return;
                }

                _gates.Dequeue().TrySetResult();
            }
            while (!first);
        }
    }
}
