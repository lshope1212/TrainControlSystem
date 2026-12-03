using CTC.Core.Dispatching;
using CTC.Core.Models;
using TrackController.Core.Services;
using TrainControl.Common.Communication;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;
using TrainControl.SystemClock;
using TrainControlSystem.Launcher.Wpf.Services;
using TrackControllerViewModel = TrackController.Wpf.ViewModels.MainWindowViewModel;

namespace TrainControl.Integration.Tests;

/// <summary>
/// Every production module plus the Launcher's real clock host over isolated pipes: the Track Controller runs
/// through its operator view model (which owns its reset), and Reset System is requested exactly as CTC sends
/// it. A train runs, the whole system is reset while it operates, every module is verified clean, and the
/// same train ID is dispatched again and runs normally, repeatedly, with no module restarted.
/// </summary>
internal sealed class ResetRig : IAsyncDisposable
{
    public static readonly TimeSpan StartTime = new(8, 0, 0);

    /// <summary>Green, from the yard entry in the direction of travel, no switches or crossings.</summary>
    public static readonly string[] GreenToGreen68 = ["GREEN-63", "GREEN-64", "GREEN-65", "GREEN-66", "GREEN-67", "GREEN-68"];

    private readonly CancellationTokenSource _clockStop = new();
    private Task? _clockRun;

    public required LiveSystem System { get; init; }
    public required DispatcherThread WaysideThread { get; init; }
    public required TrackControllerViewModel Wayside { get; init; }
    public required LiveTrainModel TrainModel { get; init; }
    public required LiveTrainController? TrainController { get; init; }
    public required SimulationClockHost Clock { get; init; }
    public required string ClockPipe { get; init; }

    /// <param name="withTrainController">False: the Train Controller module is not running (a reset must fail).</param>
    public static async Task<ResetRig> StartAsync(bool withTrainController = true)
    {
        var system = new LiveSystem();
        string clockPipe = system.TrackModelPipe + ".Clock"; // where the isolated Track Model confirms its reset
        var waysideThread = new DispatcherThread("Track Controller UI");
        string[] waysidePipes = [system.TrackControllerPipe, system.CtcPipe, system.TrackModelPipe, system.TrackControllerPipe + ".Monitor"];
        var wayside = await waysideThread.GetAsync(() => new TrackControllerViewModel(new TrackControllerService(), waysidePipes, clockPipe));
        await waysideThread.StartAsync(() => wayside.LoadDeploymentAsync(LiveSystem.CourseDeployment));
        StringAssert.Contains(await waysideThread.GetAsync(() => wayside.Status), "loaded", "The course deployment loads as in TrackController.Wpf's App.");

        await system.StartCtcAsync(clockPipe: clockPipe);
        await system.StartTrackModelAsync(allLines: true);
        var trainModel = await LiveTrainModel.StartAsync(system, clockPipe);
        var trainController = withTrainController ? new LiveTrainController(system, clockPipe) : null;
        trainController?.Subsystem.Registry.Get("TRAIN-001").SetEngineerSettings(kp: 20_000, ki: 0);
        trainController?.Subsystem.Registry.Get("TRAIN-002").SetEngineerSettings(kp: 20_000, ki: 0);

        var clock = new SimulationClockHost(
            new SimulationClockEndpoints(
                clockPipe,
                [("CTC", system.CtcPipe), ("Train Model", system.TrainModelPipe)],
                [
                    new SystemResetTarget("CTC", system.CtcPipe),
                    new SystemResetTarget("Track Controller", system.TrackControllerPipe),
                    new SystemResetTarget("Track Model", system.TrackModelPipe),
                    new SystemResetTarget("Train Model", system.TrainModelPipe),
                    new SystemResetTarget("Train Controller", system.TrainControllerPipe),
                ],
                SingleInstanceMutexName: null),
            resetTimeout: TimeSpan.FromSeconds(30));
        var rig = new ResetRig
        {
            System = system, WaysideThread = waysideThread, Wayside = wayside, TrainModel = trainModel,
            TrainController = trainController, Clock = clock, ClockPipe = clockPipe,
        };
        rig._clockRun = Task.Run(() => clock.RunAsync(rig._clockStop.Token));

        await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.FindBlock("GREEN-63") is { Occupancy: OccupancyState.Clear } && ctc.State.SystemTimeReceivedAtUtc is not null),
            "CTC has the layout, live wayside feedback and the shared clock.", TimeSpan.FromSeconds(30));
        return rig;
    }

    /// <summary>A clock request exactly as CTC's clock controls send it.</summary>
    public Task ClockAsync(SimulationClockCommand command, TimeSpan? time = null, double? speed = null) =>
        NamedPipeTransport.SendAsync(ClockPipe, new SimulationTimeControlMessage { Command = command, SystemTime = time, SpeedMultiplier = speed });

    public Task<DispatchedTrainState?> Train(string trainId = "001") => System.OnCtc(ctc => ctc.State.FindDispatchedTrain(trainId));

    /// <summary>Manual Mode, then Train 001 (or <paramref name="trainId"/>) from a yard entry, now.</summary>
    public Task DispatchManuallyAsync(string trainId = "001", string line = "Green", string start = "GREEN-63", string destination = "GREEN-68") =>
        System.OnCtcAsync(async ctc =>
        {
            ctc.SetOperatingMode(CtcOperatingMode.Manual);
            await ctc.DispatchTrainManuallyAsync(new ManualDispatchRequest(trainId, line, start, destination, ctc.State.SystemTime + TimeSpan.FromSeconds(150)));
        });

    public async Task UntilTrainReachesAsync(string blockId, TimeSpan timeout, string trainId = "001") =>
        await LiveSystem.UntilAsync(async () => (await Train(trainId))?.CurrentBlockId == blockId, $"CTC tracks Train {trainId} into {blockId}.", timeout);

    /// <summary>Reset System, as the dispatcher's button sends it; returns once the clock host reports the outcome.</summary>
    public async Task<SystemResetStatus> ResetSystemAsync()
    {
        long? before = Clock.SystemReset?.ResetId;
        await ClockAsync(SimulationClockCommand.ResetSystem);
        await LiveSystem.UntilAsync(() => Task.FromResult(Clock.SystemReset is { Stage: not SystemResetStage.InProgress } reset && reset.ResetId != before),
            "the system reset finishes (completed or failed).", TimeSpan.FromSeconds(90));
        return Clock.SystemReset!;
    }

    /// <summary>Asserts every module holds no train, request or reservation of the previous run, and the clock's startup state.</summary>
    public async Task AssertCleanAsync(params string[] trainIds)
    {
        // CTC (the completion reaches it with the clock's next update).
        await LiveSystem.UntilAsync(() => System.OnCtc(ctc => ctc.State.SystemReset.Phase == CtcSystemResetPhase.None), "CTC receives the reset's completion.");
        var ctc = await System.OnCtc(ctc => (
            Dispatched: ctc.State.DispatchedTrains.Count,
            Queue: ctc.State.DispatchQueue.Count,
            Schedule: ctc.State.ScheduledTrains.Count,
            Mode: ctc.OperatingMode,
            Phase: ctc.State.SystemReset.Phase,
            Time: ctc.State.SystemTime));
        Assert.AreEqual(0, ctc.Dispatched, "No dispatched train remains in CTC.");
        Assert.AreEqual(0, ctc.Queue);
        Assert.AreEqual(0, ctc.Schedule);
        Assert.AreEqual(CtcOperatingMode.Automatic, ctc.Mode);
        Assert.AreEqual(CtcSystemResetPhase.None, ctc.Phase);

        // Train Model.
        Assert.IsEmpty(await TrainModel.RosterAsync(), "No train remains in the Train Model.");
        foreach (string id in trainIds)
        {
            Assert.IsNull(await TrainModel.StateAsync(id), $"Train {id} was removed from the Train Model's fleet.");
        }

        // Track Model.
        var track = await System.OnTrackModel(track => (Tracked: track.TrackedTrains.Count, Occupied: track.Layout.Blocks.Where(block => block.IsOccupied).Select(block => block.Id).ToList()));
        Assert.AreEqual(0, track.Tracked, "No tracked train remains in the Track Model.");
        Assert.IsEmpty(track.Occupied, "No train footprint remains on the track.");

        // Track Controller: the new deployment holds no request, reservation or prepared successor.
        await LiveSystem.UntilAsync(() => WaysideThread.GetAsync(() => Wayside.Snapshot.Blocks.All(block => block.Request is null && block.Continuation is null)),
            "the Track Controller holds no movement request after the reset.");
        Assert.IsFalse(await WaysideThread.GetAsync(() => Wayside.Snapshot.IsMaintenanceMode));

        // Train Controller: the previous train's runtime is gone.
        foreach (string id in trainIds)
        {
            var slot = TrainController!.Subsystem.Registry.Get($"TRAIN-{id}");
            Assert.IsNull(slot.LastOutput, $"Train {id}'s controller output was cleared.");
            Assert.IsNull(slot.LastModelInput, $"Train {id}'s last Train Model state was cleared.");
        }

        // Clock: paused at the configured start time, 1x.
        var state = Clock.Current;
        Assert.IsTrue(state.IsPaused);
        Assert.AreEqual(1.0, state.SpeedMultiplier);
        Assert.AreEqual(StartTime, state.SystemTime);
        await LiveSystem.UntilAsync(() => System.OnCtc(c => c.State.SystemTime == StartTime), "CTC shows the start time again.");
    }

    /// <summary>The start block reports fresh, clear feedback from the reset track.</summary>
    public Task UntilFreshClearFeedbackAsync(string blockId = "GREEN-63") =>
        LiveSystem.UntilAsync(() => System.OnCtc(ctc => !ctc.State.SystemReset.IsAwaitingFreshTrackFeedback && ctc.State.FindBlock(blockId)!.Occupancy == OccupancyState.Clear),
            $"CTC receives fresh, clear feedback for {blockId} after the reset.", TimeSpan.FromSeconds(30));

    public async ValueTask DisposeAsync()
    {
        await _clockStop.CancelAsync();
        try
        {
            await (_clockRun ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException)
        {
        }

        if (TrainController is not null)
        {
            await TrainController.DisposeAsync();
        }

        await TrainModel.DisposeAsync();
        await WaysideThread.StartAsync(() => Wayside.DisposeAsync().AsTask());
        WaysideThread.Dispose();
        await System.DisposeAsync();
        _clockStop.Dispose();
    }
}

[TestClass]
public sealed class SystemResetIntegrationTests
{
    [TestMethod]
    [Timeout(600_000, CooperativeCancellation = true)]
    public async Task ManualMode_ResetWhileOperating_LeavesEveryModuleClean_AndTheSameTrainRunsAgain_Repeatedly()
    {
        await using var rig = await ResetRig.StartAsync();

        // Set Time 08:00:00: the clock moves there and it becomes the start time.
        await rig.ClockAsync(SimulationClockCommand.ConfigureStartTime, ResetRig.StartTime);
        await LiveSystem.UntilAsync(() => rig.System.OnCtc(ctc => ctc.State.SystemTime == ResetRig.StartTime), "CTC shows 08:00:00 while paused.");
        Assert.AreEqual(ResetRig.StartTime, rig.Clock.Current.StartTime);
        Assert.IsTrue(rig.Clock.Current.IsPaused, "Set Time does not run the clock.");

        for (int cycle = 1; cycle <= 2; cycle++)
        {
            await rig.DispatchManuallyAsync();
            await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 10);
            await rig.ClockAsync(SimulationClockCommand.Run);
            await rig.UntilTrainReachesAsync("GREEN-65", TimeSpan.FromSeconds(120));
            Assert.IsGreaterThan(ResetRig.StartTime, rig.Clock.Current.SystemTime, $"Cycle {cycle}: the simulation advanced from 08:00:00.");

            // Reset while the train operates.
            var reset = await rig.ResetSystemAsync();
            Assert.AreEqual(SystemResetStage.Completed, reset.Stage, $"Cycle {cycle}: {reset.Detail}");
            await rig.AssertCleanAsync("001");
            await rig.UntilFreshClearFeedbackAsync();
        }

        // After the resets, the same train ID is dispatched again and reaches its destination.
        await rig.DispatchManuallyAsync();
        await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 10);
        await rig.ClockAsync(SimulationClockCommand.Run);
        await rig.UntilTrainReachesAsync("GREEN-68", TimeSpan.FromSeconds(180));
        var placed = await rig.System.OnTrackModel(track => track.FindTrackedTrain("001"));
        Assert.IsNotNull(placed);
        CollectionAssert.AreEqual(ResetRig.GreenToGreen68, placed.PlannedRoute.ToArray());
    }

    [TestMethod]
    [Timeout(600_000, CooperativeCancellation = true)]
    public async Task AutomaticMode_ResetWhileOperating_ThenTheSameScheduledTrainRunsAgain()
    {
        await using var rig = await ResetRig.StartAsync();
        await rig.ClockAsync(SimulationClockCommand.ConfigureStartTime, ResetRig.StartTime);
        await LiveSystem.UntilAsync(() => rig.System.OnCtc(ctc => ctc.State.SystemTime == ResetRig.StartTime), "CTC shows 08:00:00.");

        for (int cycle = 1; cycle <= 2; cycle++)
        {
            await rig.System.OnCtc(ctc =>
            {
                ctc.QueueSchedule([Scheduled("001", ResetRig.StartTime + TimeSpan.FromSeconds(5))]);
                return 0;
            });
            await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 10);
            await rig.ClockAsync(SimulationClockCommand.Run);
            await rig.UntilTrainReachesAsync(cycle == 1 ? "GREEN-65" : "GREEN-68", TimeSpan.FromSeconds(180));

            var reset = await rig.ResetSystemAsync();
            Assert.AreEqual(SystemResetStage.Completed, reset.Stage, $"Cycle {cycle}: {reset.Detail}");
            await rig.AssertCleanAsync("001");
            await rig.UntilFreshClearFeedbackAsync();
        }
    }

    [TestMethod]
    [Timeout(600_000, CooperativeCancellation = true)]
    public async Task ResetWhileATrainAwaitsPlacement_AndWithSeveralTrainsAt10x_LeavesNothingBehind()
    {
        await using var rig = await ResetRig.StartAsync();
        await rig.ClockAsync(SimulationClockCommand.ConfigureStartTime, ResetRig.StartTime);
        await LiveSystem.UntilAsync(() => rig.System.OnCtc(ctc => ctc.State.SystemTime == ResetRig.StartTime), "CTC shows 08:00:00.");

        // 1. Reset immediately after the dispatch: the train is still awaiting placement (or only just placed).
        await rig.DispatchManuallyAsync();
        Assert.IsNotNull(await rig.Train());
        var first = await rig.ResetSystemAsync();
        Assert.AreEqual(SystemResetStage.Completed, first.Stage, first.Detail);
        await rig.AssertCleanAsync("001");
        await rig.UntilFreshClearFeedbackAsync();
        await rig.UntilFreshClearFeedbackAsync("RED-9");

        // 2. Two trains on two lines, running at 10x, reset while both operate.
        await rig.DispatchManuallyAsync("001");
        await rig.DispatchManuallyAsync("002", "Red", "RED-9", "RED-4");
        await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 10);
        await rig.ClockAsync(SimulationClockCommand.Run);
        await rig.UntilTrainReachesAsync("GREEN-65", TimeSpan.FromSeconds(120));
        await LiveSystem.UntilAsync(async () => (await rig.Train("002"))?.ReleaseStatus == TrainReleaseStatus.DetectedOnTrack, "Train 002 is on the track.", TimeSpan.FromSeconds(60));
        Assert.AreEqual(10.0, rig.Clock.Current.SpeedMultiplier);

        var second = await rig.ResetSystemAsync();
        Assert.AreEqual(SystemResetStage.Completed, second.Stage, second.Detail);
        await rig.AssertCleanAsync("001", "002");
        await rig.UntilFreshClearFeedbackAsync();

        // 3. And it runs again.
        await rig.DispatchManuallyAsync();
        await rig.ClockAsync(SimulationClockCommand.SetSpeed, speed: 10);
        await rig.ClockAsync(SimulationClockCommand.Run);
        await rig.UntilTrainReachesAsync("GREEN-65", TimeSpan.FromSeconds(120));
    }

    [TestMethod]
    [Timeout(300_000, CooperativeCancellation = true)]
    public async Task DuringAReset_ClockCommandsAreRefused_AndAMissingModuleFailsItWithoutPretendingSuccess()
    {
        // Without the Train Controller the reset cannot complete: it fails, naming it, and the clock stays paused.
        await using var rig = await ResetRig.StartAsync(withTrainController: false);
        await rig.ClockAsync(SimulationClockCommand.ResetSystem);
        await LiveSystem.UntilAsync(() => Task.FromResult(rig.Clock.IsSystemResetInProgress), "the reset starts.");
        await rig.ClockAsync(SimulationClockCommand.Run);
        await Task.Delay(300);
        Assert.IsTrue(rig.Clock.Current.IsPaused, "Run is refused while the system is being reset.");

        await LiveSystem.UntilAsync(() => Task.FromResult(rig.Clock.SystemReset is { Stage: SystemResetStage.Failed }), "the reset fails.", TimeSpan.FromSeconds(90));
        Assert.AreEqual("Train Controller", rig.Clock.SystemReset!.Participant);
        Assert.IsTrue(rig.Clock.Current.IsPaused);
        await LiveSystem.UntilAsync(() => rig.System.OnCtc(ctc => ctc.State.SystemReset.Phase == CtcSystemResetPhase.Failed), "CTC shows the failure.");
        Assert.IsFalse(await rig.System.OnCtc(ctc =>
        {
            ctc.SetOperatingMode(CtcOperatingMode.Manual);
            return ctc.PreviewManualDispatch(new ManualDispatchRequest("001", "Green", "GREEN-63", "GREEN-68", ctc.State.SystemTime + TimeSpan.FromMinutes(3))).CanDispatch;
        }), "No dispatch after a failed reset.");
    }

    private static ScheduledTrain Scheduled(string trainId, TimeSpan departure)
    {
        var train = new ScheduledTrain { TrainId = trainId, LineId = "Green" };
        for (int i = 0; i < ResetRig.GreenToGreen68.Length; i++)
        {
            train.Route.Add(new ScheduledRouteBlock
            {
                BlockId = ResetRig.GreenToGreen68[i],
                ArrivalTime = i == 0 ? departure : i == ResetRig.GreenToGreen68.Length - 1 ? departure + TimeSpan.FromSeconds(150) : null,
            });
        }

        return train;
    }
}
