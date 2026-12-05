using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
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
/// The Territory Overview's display mode (Selected Line / Red + Green Overview): a presentation choice that
/// never touches the operating line, the operator's selections or any other module, and an overview fed by the
/// same block adapters and CTC train state as the rest of the window.
/// </summary>
[TestClass]
public class TerritoryDisplayModeViewModelTests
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

    private sealed record Setup(CTCService Service, MainWindowViewModel ViewModel, RecordingSender Sender, RecordingClockSender Clock);

    private static async Task<Setup> CreateAsync(TrackLayoutMessage? layout = null)
    {
        var sender = new RecordingSender();
        var service = new CTCService(sender);
        var clock = new RecordingClockSender();
        var viewModel = new MainWindowViewModel(service, new SimulationClockViewModel(clock, () => true));
        service.ApplyTrackLayout(layout ?? SampleTrackLayout.Create());
        foreach (var block in service.State.Lines.SelectMany(line => line.Blocks).ToList())
        {
            Report(service, block.BlockId, OccupancyState.Clear);
        }

        await service.SetSystemTimeAsync(Now);
        return new Setup(service, viewModel, sender, clock);
    }

    private static void Report(CTCService service, string blockId, OccupancyState occupancy) =>
        service.ApplyBlockStatus(new BlockStatusMessage { BlockId = blockId, Occupancy = occupancy });

    private static void SelectLine(MainWindowViewModel viewModel, string lineId) =>
        viewModel.SelectedLine = viewModel.AvailableLines.Single(line => line.LineId == lineId);

    /// <summary>Train 001 dispatched manually on the Green Line from its yard entry GREEN-K63 toward GREEN-K68.</summary>
    private static async Task DispatchGreenTrainAsync(MainWindowViewModel viewModel, string trainId = "001")
    {
        SelectLine(viewModel, "GREEN");
        viewModel.IsManualMode = true;
        var form = viewModel.ManualDispatch;
        form.SelectedTrainId = trainId;
        form.SelectedDestinationBlockId = "GREEN-K68";
        form.RequestedArrivalTimeText = "12:10:00";
        Assert.IsTrue(form.CanDispatch, form.ValidationStatus);
        await ((AsyncRelayCommand)form.DispatchTrainCommand).ExecuteAsync(null);
    }

    private static TrackLayoutMessage LayoutWith(params string[] lineIds)
    {
        var layout = SampleTrackLayout.Create();
        layout.Lines.RemoveAll(line => !lineIds.Contains(line.LineId));
        return layout;
    }

    private static int HandlerCount(object source, string eventFieldName, Type declaringType) =>
        (declaringType.GetField(eventFieldName, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(source) as Delegate)?.GetInvocationList().Length ?? 0;

    [TestMethod]
    public async Task SelectedLine_IsTheDefaultDisplayMode()
    {
        var setup = await CreateAsync();

        Assert.AreEqual(TerritoryDisplayMode.SelectedLine, setup.ViewModel.TerritoryDisplayMode);
        Assert.IsTrue(setup.ViewModel.IsSelectedLineTerritory);
        Assert.IsFalse(setup.ViewModel.IsRedGreenOverview);
        Assert.AreEqual("Blue Line Track Layout", setup.ViewModel.TerritorySubtitle);
    }

    [TestMethod]
    public async Task SwitchingToTheOverview_KeepsTheOperatingLineAndSelectedBlock()
    {
        var setup = await CreateAsync();
        var viewModel = setup.ViewModel;
        SelectLine(viewModel, "GREEN");
        var line = viewModel.SelectedLine;
        var block = viewModel.SelectedLineBlocks.Single(b => b.BlockId == "GREEN-K65");
        viewModel.SelectedBlock = block;

        viewModel.IsRedGreenOverview = true;

        Assert.AreEqual(TerritoryDisplayMode.RedGreenOverview, viewModel.TerritoryDisplayMode);
        Assert.AreSame(line, viewModel.SelectedLine);
        Assert.AreSame(block, viewModel.SelectedBlock);
        Assert.AreEqual("Red & Green Lines — Read-only Overview", viewModel.TerritorySubtitle);
        Assert.AreEqual("Operational controls: Green Line", viewModel.OperationalLineText);

        viewModel.IsSelectedLineTerritory = true;

        Assert.AreEqual(TerritoryDisplayMode.SelectedLine, viewModel.TerritoryDisplayMode);
        Assert.AreSame(line, viewModel.SelectedLine);
        Assert.AreSame(block, viewModel.SelectedBlock);
    }

    [TestMethod]
    public async Task SwitchingModes_PreservesTheSelectedTrain_Schedule_OperatingAndMaintenanceModes()
    {
        var setup = await CreateAsync();
        var viewModel = setup.ViewModel;
        await DispatchGreenTrainAsync(viewModel);
        viewModel.SelectedDispatchedTrain = viewModel.DispatchedTrains.Single();
        var train = viewModel.SelectedDispatchedTrain;
        var stop = viewModel.SelectedStop;
        viewModel.EditedArrivalTime = "12:30:00";
        viewModel.ToggleMaintenanceModeCommand.Execute(null);
        viewModel.SelectedOperationsTab = OperationsTab.DispatchedTrains;
        int queued = viewModel.QueuedTrainCount;
        int dispatched = setup.Service.State.DispatchedTrains.Count;
        var builderLine = viewModel.ScheduleBuilder.Line;
        int builderRows = viewModel.ScheduleBuilder.Rows.Count;

        viewModel.IsRedGreenOverview = true;
        viewModel.IsSelectedLineTerritory = true;
        viewModel.IsRedGreenOverview = true;

        Assert.AreSame(train, viewModel.SelectedDispatchedTrain);
        Assert.AreSame(stop, viewModel.SelectedStop);
        Assert.AreEqual("12:30:00", viewModel.EditedArrivalTime, "Unsaved plan edits are kept.");
        Assert.IsTrue(viewModel.IsManualMode);
        Assert.IsTrue(viewModel.IsMaintenanceMode);
        Assert.AreEqual(OperationsTab.DispatchedTrains, viewModel.SelectedOperationsTab);
        Assert.AreEqual(queued, viewModel.QueuedTrainCount);
        Assert.AreEqual(dispatched, setup.Service.State.DispatchedTrains.Count);
        Assert.AreSame(builderLine, viewModel.ScheduleBuilder.Line);
        Assert.AreEqual(builderRows, viewModel.ScheduleBuilder.Rows.Count);
    }

    [TestMethod]
    public async Task ChangingTheOperatingLine_KeepsTheOverview_WithoutRebuildingIt()
    {
        var setup = await CreateAsync();
        var viewModel = setup.ViewModel;
        viewModel.IsRedGreenOverview = true;
        var adapters = viewModel.OverviewBlocks.ToList();
        int collectionChanges = 0;
        viewModel.OverviewBlocks.CollectionChanged += (_, _) => collectionChanges++;

        SelectLine(viewModel, "GREEN");
        SelectLine(viewModel, "RED");
        SelectLine(viewModel, "BLUE");

        Assert.IsTrue(viewModel.IsRedGreenOverview, "The overview stays on, even with the Blue Line operational.");
        Assert.AreEqual(0, collectionChanges, "The overview's blocks (and so its geometry) are not rebuilt.");
        CollectionAssert.AreEqual(adapters, viewModel.OverviewBlocks.ToList());
        Assert.AreEqual("Operational controls: Blue Line", viewModel.OperationalLineText);
    }

    [TestMethod]
    public async Task InTheOverview_OperationalPanels_StayScopedToTheOperatingLine()
    {
        var setup = await CreateAsync();
        var viewModel = setup.ViewModel;
        viewModel.IsRedGreenOverview = true;

        SelectLine(viewModel, "GREEN");

        Assert.HasCount(150, viewModel.SelectedLineBlocks);
        Assert.IsTrue(viewModel.SelectedLineBlocks.All(block => block.LineId == "GREEN"));
        Assert.AreSame(viewModel.SelectedLine, viewModel.ScheduleBuilder.Line);
        Assert.AreSame(viewModel.SelectedLine, viewModel.ManualDispatch.Line);
        Assert.HasCount(150, viewModel.DestinationBlockIds);
        CollectionAssert.AreEqual(viewModel.SelectedLine!.StationNames.ToArray(), viewModel.CurrentLineStationTicketSales.Select(row => row.StationName).ToArray());
        Assert.AreEqual("Line Summary — Green Line", viewModel.LineSummaryTitle);

        SelectLine(viewModel, "RED");

        Assert.HasCount(76, viewModel.SelectedLineBlocks);
        Assert.AreSame(viewModel.SelectedLine, viewModel.ScheduleBuilder.Line);
        Assert.HasCount(76, viewModel.DestinationBlockIds);
        Assert.AreEqual("Line Summary — Red Line", viewModel.LineSummaryTitle);
        Assert.HasCount(226, viewModel.OverviewBlocks);
    }

    [TestMethod]
    public async Task OverviewBlocks_AreTheExistingAdapters_ForRedAndGreenOnly()
    {
        var setup = await CreateAsync();
        var viewModel = setup.ViewModel;

        Assert.HasCount(226, viewModel.OverviewBlocks);
        Assert.IsTrue(viewModel.OverviewBlocks.All(block => viewModel.Blocks.Contains(block)), "No copies of block state.");
        Assert.IsFalse(viewModel.OverviewBlocks.Any(block => block.LineId == "BLUE"));
        Assert.HasCount(76, viewModel.OverviewBlocks.Where(block => block.LineId == "RED").ToList());
        Assert.HasCount(150, viewModel.OverviewBlocks.Where(block => block.LineId == "GREEN").ToList());

        SelectLine(viewModel, "GREEN");
        var green = viewModel.SelectedLineBlocks.First();
        Assert.Contains(green, viewModel.OverviewBlocks, "The overview and the selected-line map share adapters.");
    }

    [TestMethod]
    public async Task StatusUpdatesOfEitherLine_ReachTheOverview_WhateverTheOperatingLine()
    {
        var setup = await CreateAsync();
        var viewModel = setup.ViewModel;
        viewModel.IsRedGreenOverview = true;
        SelectLine(viewModel, "GREEN");
        var redBlock = viewModel.OverviewBlocks.Single(block => block.BlockId == "RED-H27");
        var greenBlock = viewModel.OverviewBlocks.Single(block => block.BlockId == "GREEN-K65");
        int redChanges = 0;
        redBlock.PropertyChanged += (_, _) => redChanges++;

        Report(setup.Service, "RED-H27", OccupancyState.Occupied);
        setup.Service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "GREEN-K65", Occupancy = OccupancyState.Clear, Maintenance = MaintenanceState.Closed });

        Assert.IsGreaterThan(0, redChanges, "The map redraws from the adapter's PropertyChanged.");
        Assert.AreEqual(OccupancyState.Occupied, redBlock.OccupancyState, "A Red Line train shows while the Green Line is operational.");
        Assert.AreEqual(MaintenanceState.Closed, greenBlock.MaintenanceState);
        Assert.AreEqual(OccupancyState.Clear, greenBlock.OccupancyState, "A closure is not occupancy.");
        Assert.AreEqual(1, viewModel.OverviewOccupiedBlockCount);
        Assert.AreEqual(0, viewModel.OccupiedBlockCount, "The selected-line count is still the Green Line's.");

        setup.Service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "GREEN-K65", Occupancy = OccupancyState.Clear, Maintenance = MaintenanceState.Open });
        Assert.AreEqual(MaintenanceState.Open, greenBlock.MaintenanceState, "A confirmed reopening shows too.");
    }

    [TestMethod]
    public async Task LayoutReload_RebuildsTheOverview_AndReportsMissingLines()
    {
        var setup = await CreateAsync();
        var viewModel = setup.ViewModel;
        viewModel.IsRedGreenOverview = true;
        var before = viewModel.OverviewBlocks.ToList();
        Assert.AreEqual(string.Empty, viewModel.OverviewAvailabilityText);

        setup.Service.ApplyTrackLayout(LayoutWith("BLUE", "GREEN"));

        Assert.HasCount(150, viewModel.OverviewBlocks);
        Assert.IsTrue(viewModel.OverviewBlocks.All(block => viewModel.Blocks.Contains(block)), "The overview follows the rebuilt adapters.");
        Assert.IsFalse(viewModel.OverviewBlocks.Any(before.Contains), "No obsolete adapters are kept.");
        Assert.IsTrue(viewModel.IsRedGreenOverview);
        Assert.IsFalse(viewModel.IsRedLineLoaded);
        Assert.IsTrue(viewModel.IsGreenLineLoaded);
        Assert.AreEqual("Red Line not loaded: showing the Green Line only.", viewModel.OverviewAvailabilityText);

        setup.Service.ApplyTrackLayout(LayoutWith("BLUE"));

        Assert.IsEmpty(viewModel.OverviewBlocks);
        Assert.AreEqual("Neither the Red nor the Green Line is loaded.", viewModel.OverviewAvailabilityText);
    }

    [TestMethod]
    public async Task SystemReset_ClearsTheOverviewsTrains_AndRefreshesItsBlocks()
    {
        var setup = await CreateAsync();
        var viewModel = setup.ViewModel;
        viewModel.IsRedGreenOverview = true;
        await DispatchGreenTrainAsync(viewModel);
        Report(setup.Service, "GREEN-K63", OccupancyState.Occupied);
        Report(setup.Service, "RED-H27", OccupancyState.Occupied);
        Assert.HasCount(1, viewModel.OverviewTrainMarkers, "Precondition: the Green train is shown.");
        var redBlock = viewModel.OverviewBlocks.Single(block => block.BlockId == "RED-H27");
        int changes = 0;
        redBlock.PropertyChanged += (_, _) => changes++;

        setup.Service.ResetOperations();

        Assert.IsEmpty(viewModel.OverviewTrainMarkers);
        Assert.IsGreaterThan(0, changes, "Every overview block re-reads its cleared status.");
        Assert.AreNotEqual(OccupancyState.Occupied, redBlock.OccupancyState);
        Assert.AreEqual(0, viewModel.OverviewOccupiedBlockCount);
        Assert.HasCount(226, viewModel.OverviewBlocks, "The layout (and so the overview) is kept.");
        Assert.IsTrue(viewModel.IsRedGreenOverview, "The display choice is the operator's, not operational state.");
    }

    [TestMethod]
    public async Task SwitchingDisplayModes_SendsNothing()
    {
        var setup = await CreateAsync();
        var viewModel = setup.ViewModel;
        await DispatchGreenTrainAsync(viewModel);
        int sent = setup.Sender.Sent.Count;
        int clockRequests = setup.Clock.Requests.Count;
        string status = viewModel.CommunicationStatus;

        for (int i = 0; i < 5; i++)
        {
            viewModel.TerritoryDisplayMode = TerritoryDisplayMode.RedGreenOverview;
            viewModel.TerritoryDisplayMode = TerritoryDisplayMode.SelectedLine;
        }

        Assert.AreEqual(sent, setup.Sender.Sent.Count, "No message to any module.");
        Assert.AreEqual(clockRequests, setup.Clock.Requests.Count, "No clock request (no pause, reset or speed change).");
        Assert.AreEqual(status, viewModel.CommunicationStatus);
    }

    [TestMethod]
    public async Task RepeatedModeSwitching_AddsNoSubscriptions()
    {
        var setup = await CreateAsync();
        var viewModel = setup.ViewModel;
        var block = viewModel.OverviewBlocks.First();
        int blockHandlers = HandlerCount(block, nameof(ViewModelBase.PropertyChanged), typeof(ViewModelBase));
        int collectionHandlers = HandlerCount(viewModel.OverviewBlocks, "CollectionChanged", typeof(System.Collections.ObjectModel.ObservableCollection<BlockViewModel>));

        for (int i = 0; i < 50; i++)
        {
            viewModel.IsRedGreenOverview = true;
            viewModel.IsSelectedLineTerritory = true;
        }

        Assert.AreEqual(blockHandlers, HandlerCount(block, nameof(ViewModelBase.PropertyChanged), typeof(ViewModelBase)));
        Assert.AreEqual(collectionHandlers, HandlerCount(viewModel.OverviewBlocks, "CollectionChanged", typeof(System.Collections.ObjectModel.ObservableCollection<BlockViewModel>)));
    }

    [TestMethod]
    public async Task TrainMarkers_FollowCtcTracking_ForRedAndGreenTrainsOnly()
    {
        var setup = await CreateAsync();
        var viewModel = setup.ViewModel;
        await DispatchGreenTrainAsync(viewModel);

        Assert.IsEmpty(viewModel.OverviewTrainMarkers, "Awaiting placement: CTC has not seen the train on the track yet.");

        Report(setup.Service, "GREEN-K63", OccupancyState.Occupied);

        var marker = viewModel.OverviewTrainMarkers.Single();
        Assert.AreEqual("001", marker.TrainId);
        Assert.AreEqual("GREEN-K63", marker.BlockId);
        Assert.AreEqual(TrainTrackingState.Tracking, marker.TrackingState);
        Assert.AreEqual("001", marker.Label);

        // Another operating line: the operational grid changes, the overview's trains do not.
        SelectLine(viewModel, "RED");
        Assert.IsEmpty(viewModel.DispatchedTrains);
        Assert.AreEqual("GREEN-K63", viewModel.OverviewTrainMarkers.Single().BlockId);

        // Anonymous occupancy (e.g. a failure reporting occupied) is never labelled as a train.
        Report(setup.Service, "RED-H27", OccupancyState.Occupied);
        Report(setup.Service, "GREEN-L70", OccupancyState.Occupied);
        Assert.IsFalse(viewModel.OverviewTrainMarkers.Any(m => m.BlockId is "RED-H27" or "GREEN-L70"));
        Assert.HasCount(1, viewModel.OverviewTrainMarkers);
    }

    [TestMethod]
    public async Task TrainMarkers_ExcludeBlueLineTrains()
    {
        var setup = await CreateAsync();
        var viewModel = setup.ViewModel;
        viewModel.IsManualMode = true;
        var form = viewModel.ManualDispatch;
        form.SelectedTrainId = "001";
        form.SelectedDestinationBlockId = "B10";
        form.RequestedArrivalTimeText = "12:05:00";
        await ((AsyncRelayCommand)form.DispatchTrainCommand).ExecuteAsync(null);
        Report(setup.Service, "A1", OccupancyState.Occupied);

        Assert.AreEqual(TrainTrackingState.Tracking, setup.Service.State.FindDispatchedTrain("001")!.LocationTracking.State, "Precondition: tracked on the Blue Line.");
        Assert.IsEmpty(viewModel.OverviewTrainMarkers);
    }

    [TestMethod]
    public async Task UncertainTrain_IsMarkedAtItsLastSupportedBlock()
    {
        var setup = await CreateAsync();
        var viewModel = setup.ViewModel;
        await DispatchGreenTrainAsync(viewModel);
        Report(setup.Service, "GREEN-K63", OccupancyState.Occupied);
        await setup.Service.SynchronizeMovementRequestsAsync();
        var request = setup.Service.State.FindDispatchedTrain("001")!.MovementRequest!;
        setup.Service.ApplyBlockStatus(new BlockStatusMessage
        {
            BlockId = "GREEN-K63",
            Occupancy = OccupancyState.Occupied,
            Movement = new MovementAuthorizationReport { RequestId = request.RequestId, TrainId = "001", State = MovementAuthorizationState.Withheld, Reason = "block ahead unsafe" },
        });

        Report(setup.Service, "GREEN-K64", OccupancyState.Occupied);

        Assert.AreEqual(TrainTrackingState.Uncertain, setup.Service.State.FindDispatchedTrain("001")!.LocationTracking.State, "Precondition: the unauthorized advance is unresolved.");
        var marker = viewModel.OverviewTrainMarkers.Single();
        Assert.AreEqual("GREEN-K63", marker.BlockId, "The last supported block, not the unexplained occupancy.");
        Assert.AreEqual(TrainTrackingState.Uncertain, marker.TrackingState);
        Assert.AreEqual("001 · last supported", marker.Label);
        StringAssert.Contains(marker.Description, "last supported location");
    }

    [TestMethod]
    public void MarkerText_NeverPresentsAnUnsupportedLocationAsConfirmed()
    {
        var tracking = new TerritoryTrainMarker("003", "RED", "RED-H27", TrainTrackingState.Tracking);
        var uncertain = tracking with { TrackingState = TrainTrackingState.Uncertain };
        var lost = tracking with { TrackingState = TrainTrackingState.Lost };

        Assert.AreEqual("003", tracking.Label);
        Assert.AreEqual("Train 003 (tracking)", tracking.Description);
        Assert.AreEqual("003 · last supported", uncertain.Label);
        Assert.AreEqual("003 · last known", lost.Label);
        StringAssert.Contains(lost.Description, "last known location only");
        StringAssert.Contains(lost.Description, "tracking lost");
    }

    [TestMethod]
    public async Task OverviewProperties_RaiseChangeNotifications()
    {
        var setup = await CreateAsync();
        var viewModel = setup.ViewModel;
        var changed = new List<string?>();
        ((INotifyPropertyChanged)viewModel).PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        viewModel.IsRedGreenOverview = true;
        SelectLine(viewModel, "RED");

        CollectionAssert.IsSubsetOf(
            new[] { nameof(MainWindowViewModel.TerritoryDisplayMode), nameof(MainWindowViewModel.IsRedGreenOverview), nameof(MainWindowViewModel.IsSelectedLineTerritory), nameof(MainWindowViewModel.TerritorySubtitle), nameof(MainWindowViewModel.OperationalLineText) },
            changed.ToArray());
    }
}
