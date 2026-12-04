using CTC.Core.Interfaces;
using CTC.Core.Services;
using CTC.Core.Tracking;
using CTC.TestUI.Wpf.SampleData;
using CTC.Wpf.Commands;
using CTC.Wpf.Services;
using CTC.Wpf.ViewModels;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace CTC.Wpf.Tests;

/// <summary>
/// The Dispatched Trains view of train location tracking: a Tracking status kept apart from the release and
/// wayside columns, an uncertain location shown as the last supported block (never as a confirmed position), the
/// explanation for the selected train, and plan editing refused (with the reason) until tracking recovers.
/// </summary>
[TestClass]
public class TrainTrackingStatusViewModelTests
{
    private static readonly TimeSpan Now = new(12, 0, 0);

    private sealed class RecordingSender : IMessageSender
    {
        public Task SendAsync<TMessage>(TMessage message, CancellationToken cancellationToken = default)
            where TMessage : class => Task.CompletedTask;
    }

    private sealed class NoClockSender : ISimulationClockControlSender
    {
        public Task SendAsync(SimulationTimeControlMessage request, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static void Report(CTCService service, string blockId, OccupancyState occupancy, BlockStatusMessage? template = null) =>
        service.ApplyBlockStatus(new BlockStatusMessage { BlockId = blockId, Occupancy = occupancy, Movement = template?.Movement });

    /// <summary>Train 001 dispatched manually on the Blue Line from A1 toward B10, selected in the grid.</summary>
    private static async Task<(CTCService Service, MainWindowViewModel ViewModel)> CreateAsync()
    {
        var service = new CTCService(new RecordingSender());
        var viewModel = new MainWindowViewModel(service, new SimulationClockViewModel(new NoClockSender(), () => true));
        service.ApplyTrackLayout(SampleTrackLayout.Create());
        foreach (var block in service.State.Lines.SelectMany(line => line.Blocks).ToList())
        {
            Report(service, block.BlockId, OccupancyState.Clear);
        }

        await service.SetSystemTimeAsync(Now);
        viewModel.IsManualMode = true;
        var form = viewModel.ManualDispatch;
        form.SelectedTrainId = "001";
        form.SelectedDestinationBlockId = "B10";
        form.RequestedArrivalTimeText = "12:05:00";
        await ((AsyncRelayCommand)form.DispatchTrainCommand).ExecuteAsync(null);
        viewModel.SelectedDispatchedTrain = viewModel.DispatchedTrains.Single();
        return (service, viewModel);
    }

    /// <summary>Places the train at A1, then has the wayside withhold its authority, so an occupancy of A2 is unsupported.</summary>
    private static async Task<DispatchedTrainViewModel> UncertainAsync(CTCService service, MainWindowViewModel viewModel)
    {
        Report(service, "A1", OccupancyState.Occupied);
        await service.SynchronizeMovementRequestsAsync();
        var request = service.State.FindDispatchedTrain("001")!.MovementRequest!;
        service.ApplyBlockStatus(new BlockStatusMessage
        {
            BlockId = "A1",
            Occupancy = OccupancyState.Occupied,
            Movement = new MovementAuthorizationReport { RequestId = request.RequestId, TrainId = "001", State = MovementAuthorizationState.Withheld, Reason = "block ahead unsafe" },
        });
        Report(service, "A2", OccupancyState.Occupied);
        return viewModel.SelectedDispatchedTrain!;
    }

    [TestMethod]
    public async Task TrackingStatus_FollowsCoreState_SeparateFromReleaseAndWaysideStatus()
    {
        var (service, viewModel) = await CreateAsync();
        var row = viewModel.SelectedDispatchedTrain!;
        Assert.AreEqual(TrainTrackingState.AwaitingPlacement, row.TrackingState);
        Assert.AreEqual("Awaiting placement", row.TrackingStatus);

        Report(service, "A1", OccupancyState.Occupied);

        Assert.AreEqual(TrainTrackingState.Tracking, row.TrackingState);
        Assert.AreEqual("Tracking", row.TrackingStatus);
        Assert.AreEqual("A1", row.CurrentBlock);
        StringAssert.Contains(row.TrackingExplanation, "detected at its start block A1");
        StringAssert.StartsWith(row.ReleaseStatus, "Detected on track");
        Assert.AreNotEqual(row.TrackingStatus, row.WaysideStatus);
    }

    [TestMethod]
    public async Task UncertainLocation_IsShownAsTheLastSupportedBlock_WithItsExplanation_AndBlocksPlanEditing()
    {
        var (service, viewModel) = await CreateAsync();

        var row = await UncertainAsync(service, viewModel);

        Assert.AreEqual(TrainTrackingState.Uncertain, row.TrackingState);
        Assert.AreEqual("Uncertain (A2 unresolved)", row.TrackingStatus);
        Assert.AreEqual("A1 (last supported)", row.CurrentBlock, "An uncertain location is never shown as a confirmed position.");
        StringAssert.Contains(row.TrackingExplanation, "Unexpected occupancy on next route block A2");
        Assert.IsFalse(row.IsPlanEditable);
        StringAssert.Contains(row.PlanEditBlockedReason, "location is uncertain");
        Assert.IsFalse(viewModel.ApplyTrainPlanCommand.CanExecute(null), "Plan editing is restricted while the location is unsupported.");
        StringAssert.Contains(viewModel.CommunicationStatus, "Unexpected occupancy on next route block A2");
        Assert.AreEqual("Occupied", viewModel.Blocks.Single(block => block.BlockId == "A2").Occupancy, "The territory keeps the reported occupancy.");
    }

    [TestMethod]
    public async Task TrackingWarning_Clears_WhenTrackingRecovers()
    {
        var (service, viewModel) = await CreateAsync();
        var row = await UncertainAsync(service, viewModel);

        Report(service, "A2", OccupancyState.Clear); // the unexpected occupancy went away; the train never left A1

        Assert.AreEqual(TrainTrackingState.Tracking, row.TrackingState);
        Assert.AreEqual("A1", row.CurrentBlock);
        Assert.AreEqual(string.Empty, row.PlanEditBlockedReason);
        Assert.IsTrue(row.IsPlanEditable);
        StringAssert.Contains(row.TrackingExplanation, "Tracking recovered");
        Assert.IsTrue(viewModel.ApplyTrainPlanCommand.CanExecute(null));
    }

    [TestMethod]
    public async Task Reset_RemovesTheTrainAndItsTrackingWarning()
    {
        var (service, viewModel) = await CreateAsync();
        await UncertainAsync(service, viewModel);

        await service.ResetOperationsAsync();

        Assert.IsEmpty(viewModel.DispatchedTrains);
        Assert.IsNull(viewModel.SelectedDispatchedTrain);
    }

    [TestMethod]
    public async Task DispatchedTrainsGrid_StaysInStepWithCoreTrackingAsTheTrainMoves()
    {
        var (service, viewModel) = await CreateAsync();
        var row = viewModel.SelectedDispatchedTrain!;

        Report(service, "A1", OccupancyState.Occupied);
        Report(service, "A2", OccupancyState.Occupied);
        Report(service, "A1", OccupancyState.Clear);

        var core = service.State.FindDispatchedTrain("001")!;
        Assert.AreEqual(core.CurrentBlockId, row.CurrentBlock);
        Assert.AreEqual(core.LocationTracking.State, row.TrackingState);
        Assert.AreEqual(core.LocationTracking.Explanation, row.TrackingExplanation);
        Assert.AreEqual("A2", row.CurrentBlock);
    }
}
