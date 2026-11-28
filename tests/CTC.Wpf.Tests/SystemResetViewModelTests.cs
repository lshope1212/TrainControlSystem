using CTC.Core.Interfaces;
using CTC.Core.Models;
using CTC.Core.Services;
using CTC.TestUI.Wpf.SampleData;
using CTC.Wpf.Commands;
using CTC.Wpf.Services;
using CTC.Wpf.ViewModels;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace CTC.Wpf.Tests;

/// <summary>
/// The CTC window after a whole-system reset: every train-related view is empty again (the original bug left
/// the Dispatched Trains grid populated), the forms are back at their startup state, and the clock controls
/// show the reset's progress and outcome while disabling conflicting commands.
/// </summary>
[TestClass]
public class SystemResetViewModelTests
{
    private static readonly TimeSpan Now = new(12, 0, 0);

    private sealed class RecordingSender : IMessageSender
    {
        public List<object> Sent { get; } = [];

        public Task SendAsync<TMessage>(TMessage message, CancellationToken cancellationToken = default)
            where TMessage : class
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingClockSender : ISimulationClockControlSender
    {
        public List<SimulationTimeControlMessage> Requests { get; } = [];

        public Task SendAsync(SimulationTimeControlMessage request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            return Task.CompletedTask;
        }
    }

    private static void ReportAllClear(CTCService service)
    {
        foreach (var block in service.State.Lines.SelectMany(line => line.Blocks).ToList())
        {
            service.ApplyBlockStatus(new BlockStatusMessage { BlockId = block.BlockId, Occupancy = OccupancyState.Clear });
        }
    }

    private static async Task<(CTCService Service, MainWindowViewModel ViewModel, RecordingClockSender Clock)> CreateAsync()
    {
        var service = new CTCService(new RecordingSender());
        var clockSender = new RecordingClockSender();
        var viewModel = new MainWindowViewModel(service, new SimulationClockViewModel(clockSender, () => true));
        service.ApplyTrackLayout(SampleTrackLayout.Create());
        ReportAllClear(service);
        await service.SetSystemTimeAsync(Now);
        return (service, viewModel, clockSender);
    }

    /// <summary>Train 001 dispatched manually on the Blue Line (awaiting placement), and selected in the grid.</summary>
    private static async Task<(CTCService Service, MainWindowViewModel ViewModel, RecordingClockSender Clock)> CreateWithManualTrainAsync()
    {
        var (service, viewModel, clock) = await CreateAsync();
        viewModel.IsManualMode = true;
        var form = viewModel.ManualDispatch;
        form.SelectedTrainId = "001";
        form.SelectedDestinationBlockId = "B10";
        form.RequestedArrivalTimeText = "12:05:00";
        await ((AsyncRelayCommand)form.DispatchTrainCommand).ExecuteAsync(null);
        viewModel.SelectedDispatchedTrain = viewModel.DispatchedTrains.Single();
        return (service, viewModel, clock);
    }

    private static SystemTimeMessage ClockState(SystemResetStatus? reset, TimeSpan? time = null, long sequence = 1) => new SystemTimeMessage
    {
        SystemTime = time ?? Now,
        StartTime = Now,
        IsPaused = true,
        SpeedMultiplier = 1,
        ClockId = "launcher",
        Sequence = sequence,
        SystemReset = reset,
    };

    private static SystemResetStatus Reset(long id, SystemResetStage stage, string participant = "", string detail = "") =>
        new SystemResetStatus { ResetId = id, Stage = stage, Participant = participant, Detail = detail };

    /// <summary>What the CTC receiver does with one clock update: the display, then CTC.Core.</summary>
    private static void Deliver(MainWindowViewModel viewModel, CTCService service, SystemTimeMessage message)
    {
        viewModel.Clock.ApplyClockState(message);
        if (message.SystemReset is { } reset)
        {
            service.ApplySystemResetStatus(reset);
        }
    }

    [TestMethod]
    public async Task Regression_DispatchedTrainsGrid_IsEmptiedByASystemReset()
    {
        var (service, viewModel, _) = await CreateWithManualTrainAsync();
        Assert.HasCount(1, viewModel.DispatchedTrains, "Precondition: the train is listed.");

        service.ResetOperations();

        Assert.IsEmpty(service.State.DispatchedTrains);
        Assert.IsEmpty(viewModel.DispatchedTrains, "The grid must mirror CTC's now empty DispatchedTrains, not keep stale rows.");
        Assert.AreEqual(0, viewModel.DispatchedTrainCount);
        Assert.IsNull(viewModel.SelectedDispatchedTrain);
        Assert.IsNull(viewModel.SelectedStop);
    }

    [TestMethod]
    public async Task Reset_ClearsTheActiveMovementPlanEditor()
    {
        var (service, viewModel, _) = await CreateWithManualTrainAsync();
        Assert.IsNotNull(viewModel.EditedDestinationBlockId);

        service.ResetOperations();

        Assert.IsNull(viewModel.EditedDestinationBlockId);
        Assert.AreEqual(string.Empty, viewModel.EditedArrivalTime);
        Assert.AreEqual(string.Empty, viewModel.EditedDwellTime);
        Assert.IsFalse(viewModel.ApplyTrainPlanCommand.CanExecute(null));
    }

    [TestMethod]
    public async Task Reset_ClearsTheDispatchQueueAndTheScheduleBuilderTemplate()
    {
        var (service, viewModel, _) = await CreateAsync();
        var builder = viewModel.ScheduleBuilder;
        builder.NumberOfTrainsText = "2";
        builder.GenerateTemplateCommand.Execute(null);
        Assert.IsNotEmpty(builder.Rows);
        service.QueueSchedule([new ScheduledTrain
        {
            TrainId = "005",
            LineId = service.State.Lines[0].LineId,
            Route =
            {
                new ScheduledRouteBlock { BlockId = "A1", ArrivalTime = new TimeSpan(13, 0, 0) },
                new ScheduledRouteBlock { BlockId = "A2", ArrivalTime = new TimeSpan(13, 1, 0) },
            },
        }]);
        Assert.HasCount(1, viewModel.DispatchQueue);

        service.ResetOperations();

        Assert.IsEmpty(viewModel.DispatchQueue);
        Assert.AreEqual(0, viewModel.QueuedTrainCount);
        Assert.IsEmpty(builder.Rows);
        Assert.IsEmpty(builder.TrainColumns);
        Assert.IsEmpty(builder.TrainStarts);
        Assert.AreEqual("3", builder.NumberOfTrainsText);
        StringAssert.Contains(builder.StatusMessage, "System reset");
    }

    [TestMethod]
    public async Task Reset_ClearsManualDispatchProgress_FreesTheTrainIds_AndReturnsToAutomaticOnTheScheduleBuilder()
    {
        var (service, viewModel, _) = await CreateWithManualTrainAsync();
        viewModel.ToggleMaintenanceModeCommand.Execute(null);
        Assert.IsFalse(viewModel.ManualDispatch.AvailableTrainIds.Contains("001"));

        service.ResetOperations();

        StringAssert.Contains(viewModel.ManualDispatch.DispatchStatus, "System reset");
        Assert.AreEqual(ManualDispatchStatusKind.Info, viewModel.ManualDispatch.DispatchStatusKind);
        Assert.Contains("001", viewModel.ManualDispatch.AvailableTrainIds);
        Assert.HasCount(10, viewModel.ManualDispatch.AvailableTrainIds);
        Assert.IsNull(viewModel.ManualDispatch.SelectedDestinationBlockId);
        Assert.IsTrue(viewModel.IsAutomaticMode);
        Assert.AreEqual(OperationsTab.ScheduleBuilder, viewModel.SelectedOperationsTab);
        Assert.IsFalse(viewModel.IsMaintenanceMode);
        Assert.AreEqual(0, viewModel.OccupiedBlockCount);
    }

    [TestMethod]
    public async Task AfterReset_TheSameTrainCanBeDispatchedManuallyAgain()
    {
        var (service, viewModel, _) = await CreateWithManualTrainAsync();
        service.ResetOperations();
        ReportAllClear(service);

        viewModel.IsManualMode = true;
        var form = viewModel.ManualDispatch;
        form.SelectedTrainId = "001";
        form.SelectedDestinationBlockId = "B10";
        form.RequestedArrivalTimeText = "12:05:00";
        Assert.IsTrue(form.CanDispatch, form.ValidationStatus);
        await ((AsyncRelayCommand)form.DispatchTrainCommand).ExecuteAsync(null);

        Assert.AreEqual("001", viewModel.DispatchedTrains.Single().TrainId);
    }

    [TestMethod]
    public async Task ResetProgress_DisablesConflictingCommands_AndCompletionRestoresThem()
    {
        var (service, viewModel, clockSender) = await CreateAsync();
        var clock = viewModel.Clock;
        Deliver(viewModel, service, ClockState(null));
        Assert.IsTrue(clock.ResumeSimulationCommand.CanExecute(null));

        await ((AsyncRelayCommand)clock.ResetSystemCommand).ExecuteAsync(null);
        Assert.AreEqual(SimulationClockCommand.ResetSystem, clockSender.Requests.Single().Command);
        Assert.IsTrue(clock.IsSystemResetBusy, "Disabled as soon as the request was delivered.");
        Assert.IsFalse(viewModel.AreOperationsAvailable);
        StringAssert.Contains(clock.SystemResetStatusDisplay, "requested");

        Deliver(viewModel, service, ClockState(Reset(9, SystemResetStage.InProgress, "Track Controller", "Waiting for Track Controller to reset (CTC done)."), sequence: 2));
        Assert.IsFalse(clock.ResumeSimulationCommand.CanExecute(null));
        Assert.IsFalse(clock.SetSimulationTimeCommand.CanExecute(null));
        Assert.IsFalse(clock.SetSimulationSpeedCommand.CanExecute(5.0));
        Assert.IsFalse(clock.ResetSimulationTimeCommand.CanExecute(null));
        Assert.IsFalse(clock.ResetSystemCommand.CanExecute(null), "No second, conflicting reset.");
        Assert.IsFalse(viewModel.ManualDispatch.CanDispatch);
        Assert.IsFalse(viewModel.ScheduleBuilder.QueueScheduleCommand.CanExecute(null));
        StringAssert.Contains(clock.SystemResetStatusDisplay, "Waiting for Track Controller");
        Assert.AreEqual("Resetting", clock.ClockStatusDisplay);

        await service.ResetOperationsAsync(9);
        Deliver(viewModel, service, ClockState(Reset(9, SystemResetStage.Completed, detail: "All 5 modules confirmed their reset."), sequence: 3));
        StringAssert.Contains(clock.SystemResetStatusDisplay, "Waiting for fresh track feedback");
        ReportAllClear(service);
        Assert.AreEqual("System reset complete.", clock.SystemResetStatusDisplay);
        Assert.IsTrue(viewModel.AreOperationsAvailable);
        Assert.IsTrue(clock.ResumeSimulationCommand.CanExecute(null));
        Assert.IsTrue(clock.ResetSystemCommand.CanExecute(null));
    }

    [TestMethod]
    public async Task ResetFailure_NamesTheModule_KeepsDispatchingBlocked_ButAllowsARetry()
    {
        var (service, viewModel, _) = await CreateAsync();
        var clock = viewModel.Clock;
        Deliver(viewModel, service, ClockState(Reset(4, SystemResetStage.InProgress, "CTC")));
        Deliver(viewModel, service, ClockState(Reset(4, SystemResetStage.Failed, "Train Controller", "Train Controller did not confirm its reset within 30 s."), sequence: 2));

        StringAssert.Contains(clock.SystemResetStatusDisplay, "FAILED (Train Controller)");
        Assert.AreEqual(ClockStatusKind.Error, clock.SystemResetStatusKind);
        Assert.IsTrue(clock.ResetSystemCommand.CanExecute(null), "The dispatcher can retry: the controls are not left disabled.");
        Assert.IsFalse(viewModel.AreOperationsAvailable, "No dispatch while another module may still hold old trains.");
        StringAssert.Contains(viewModel.OperatingModeDescription, "did not complete");
    }

    [TestMethod]
    public void UnansweredResetRequest_TimesOut_AndReenablesTheControls()
    {
        var clockSender = new RecordingClockSender();
        var clock = new SimulationClockViewModel(clockSender, () => true);
        clock.ApplyClockState(ClockState(null));

        ((AsyncRelayCommand)clock.ResetSystemCommand).ExecuteAsync(null).GetAwaiter().GetResult();
        Assert.IsTrue(clock.IsSystemResetBusy);

        clock.CheckTimeouts(DateTime.UtcNow + TimeSpan.FromSeconds(10));

        Assert.IsFalse(clock.IsSystemResetBusy);
        StringAssert.Contains(clock.ControlStatus, "did not start the system reset");
    }

    [TestMethod]
    public void DeclinedConfirmation_SendsNothing()
    {
        var clockSender = new RecordingClockSender();
        var clock = new SimulationClockViewModel(clockSender, () => false);

        ((AsyncRelayCommand)clock.ResetSystemCommand).ExecuteAsync(null).GetAwaiter().GetResult();

        Assert.IsEmpty(clockSender.Requests);
        Assert.IsFalse(clock.IsSystemResetBusy);
    }

    // ---- Set Time / Reset Clock feedback ----

    [TestMethod]
    public async Task SetTime_IsConfirmedByTheClock_AndTheStartTimeIsShown()
    {
        var clockSender = new RecordingClockSender();
        var clock = new SimulationClockViewModel(clockSender, () => true);
        clock.ApplyClockState(new SystemTimeMessage { ClockId = "c", Sequence = 1, SystemTime = Now, StartTime = Now, TimelineVersion = 0, IsPaused = true });

        clock.EditedTime = "08:00:00";
        await ((AsyncRelayCommand)clock.SetSimulationTimeCommand).ExecuteAsync(null);
        Assert.AreEqual(SimulationClockCommand.ConfigureStartTime, clockSender.Requests.Single().Command);
        StringAssert.Contains(clock.ControlStatus, "waiting for the clock to confirm");

        var eight = new TimeSpan(8, 0, 0);
        clock.ApplyClockState(new SystemTimeMessage { ClockId = "c", Sequence = 2, SystemTime = eight, StartTime = eight, TimelineVersion = 1, IsPaused = true });

        StringAssert.Contains(clock.ControlStatus, "Time change confirmed");
        Assert.AreEqual(ClockStatusKind.Success, clock.ControlStatusKind);
        Assert.AreEqual("Start 08:00:00", clock.StartTimeDisplay);
        Assert.AreEqual("08:00:00", clock.EditedTime);
    }

    [TestMethod]
    public void LiveClockUpdates_DoNotOverwriteWhatTheDispatcherIsTyping()
    {
        var clock = new SimulationClockViewModel(new RecordingClockSender(), () => true);
        clock.ApplyClockState(new SystemTimeMessage { ClockId = "c", Sequence = 1, SystemTime = Now, StartTime = Now, IsPaused = false });
        Assert.AreEqual("12:00:00", clock.EditedTime, "Untouched, the field shows the start time.");

        clock.EditedTime = "08:3";
        clock.ApplyClockState(new SystemTimeMessage { ClockId = "c", Sequence = 2, SystemTime = Now + TimeSpan.FromSeconds(5), StartTime = Now, IsPaused = false });

        Assert.AreEqual("08:3", clock.EditedTime);
    }

    [TestMethod]
    public async Task InvalidTime_SendsNothing_AndSaysSo()
    {
        var clockSender = new RecordingClockSender();
        var clock = new SimulationClockViewModel(clockSender, () => true);

        clock.EditedTime = "24:00:00";
        await ((AsyncRelayCommand)clock.SetSimulationTimeCommand).ExecuteAsync(null);

        Assert.IsEmpty(clockSender.Requests);
        Assert.AreEqual(ClockStatusKind.Error, clock.ControlStatusKind);
        StringAssert.Contains(clock.ControlStatus, "Nothing was changed");
    }

    [TestMethod]
    public async Task CompletedSystemReset_PutsTheStartTimeBackIntoTheEditor()
    {
        var (service, viewModel, _) = await CreateAsync();
        var eight = new TimeSpan(8, 0, 0);
        Deliver(viewModel, service, new SystemTimeMessage { ClockId = "c", Sequence = 1, SystemTime = eight, StartTime = eight, IsPaused = true });
        viewModel.Clock.EditedTime = "09:15:00";

        Deliver(viewModel, service, new SystemTimeMessage { ClockId = "c", Sequence = 2, SystemTime = eight, StartTime = eight, IsPaused = true, SystemReset = Reset(1, SystemResetStage.InProgress) });
        Deliver(viewModel, service, new SystemTimeMessage { ClockId = "c", Sequence = 3, SystemTime = eight, StartTime = eight, IsPaused = true, SystemReset = Reset(1, SystemResetStage.Completed) });

        Assert.AreEqual("08:00:00", viewModel.Clock.EditedTime);
    }
}
