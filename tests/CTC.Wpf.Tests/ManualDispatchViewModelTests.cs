using CTC.Core.Exceptions;
using CTC.Core.Interfaces;
using CTC.Core.Models;
using CTC.Core.Services;
using CTC.TestUI.Wpf.SampleData;
using CTC.Wpf.Commands;
using CTC.Wpf.ViewModels;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace CTC.Wpf.Tests;

/// <summary>
/// The operating-mode selector, the tabs each mode offers, and the Manual Dispatch form: it follows the
/// window's Current Line, offers only yard entries and free train IDs, previews CTC's route, disables
/// Dispatch Train while anything is invalid, and reports the dispatch's actual state.
/// </summary>
[TestClass]
public class ManualDispatchViewModelTests
{
    private static readonly TimeSpan Now = new(12, 0, 0);

    private sealed class RecordingSender : IMessageSender
    {
        public List<object> Sent { get; } = [];

        public Exception? ExceptionToThrow { get; set; }

        public Task SendAsync<TMessage>(TMessage message, CancellationToken cancellationToken = default)
            where TMessage : class
        {
            if (ExceptionToThrow is not null)
            {
                throw ExceptionToThrow;
            }

            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    /// <summary>The course sample layout, every block reported clear, the shared clock at <see cref="Now"/>.</summary>
    private static async Task<(CTCService Service, MainWindowViewModel ViewModel, RecordingSender Sender)> CreateAsync(TrackLayoutMessage? layout = null)
    {
        var sender = new RecordingSender();
        var service = new CTCService(sender);
        var viewModel = new MainWindowViewModel(service);
        service.ApplyTrackLayout(layout ?? SampleTrackLayout.Create());
        foreach (var block in service.State.Lines.SelectMany(line => line.Blocks).ToList())
        {
            service.ApplyBlockStatus(new BlockStatusMessage { BlockId = block.BlockId, Occupancy = OccupancyState.Clear });
        }

        await service.SetSystemTimeAsync(Now);
        return (service, viewModel, sender);
    }

    /// <summary>Manual Mode, Blue Line, Train 001 from A1 to Station B at 12:05:00.</summary>
    private static async Task<(CTCService Service, MainWindowViewModel ViewModel, RecordingSender Sender)> CreateFilledInAsync()
    {
        var (service, viewModel, sender) = await CreateAsync();
        viewModel.IsManualMode = true;
        var form = viewModel.ManualDispatch;
        form.SelectedDestinationBlockId = "B10";
        form.RequestedArrivalTimeText = "12:05:00";
        return (service, viewModel, sender);
    }

    private static Task DispatchAsync(ManualDispatchViewModel form) => ((AsyncRelayCommand)form.DispatchTrainCommand).ExecuteAsync(null);

    private static TrackLayoutMessage TwoYardEntryLayout()
    {
        TrackBlockDefinition Block(string id, int number, bool yard, params string[] connected) => new()
        {
            BlockId = id, BlockNumber = number, Section = id[..1], LengthMeters = 100, SpeedLimitKilometersPerHour = 50,
            ConnectedBlockIds = [.. connected], IsYardEntry = yard,
        };

        return new TrackLayoutMessage
        {
            Lines =
            {
                new TrackLineDefinition
                {
                    LineId = "TEST", Name = "Test Line",
                    Blocks = { Block("A1", 1, true, "A2"), Block("A2", 2, false, "A1", "A3"), Block("A3", 3, false, "A2", "B4", "C5"), Block("B4", 4, true, "A3"), Block("C5", 5, false, "A3") },
                },
            },
        };
    }

    [TestMethod]
    public async Task AutomaticMode_OffersScheduleBuilderQueueAndDispatchedTrains_ManualReplacesTheFirstTwo()
    {
        var (service, viewModel, _) = await CreateAsync();

        Assert.IsTrue(viewModel.IsAutomaticMode, "Automatic at start-up.");
        Assert.IsFalse(viewModel.IsManualMode);
        CollectionAssert.AreEqual(new[] { OperationsTab.ScheduleBuilder, OperationsTab.DispatchQueue, OperationsTab.DispatchedTrains }, viewModel.AvailableOperationsTabs.ToArray());
        Assert.IsFalse(viewModel.IsManualDispatchTabAvailable);
        viewModel.SelectedOperationsTab = OperationsTab.DispatchQueue;

        viewModel.IsManualMode = true;

        Assert.AreEqual(CtcOperatingMode.Manual, service.OperatingMode, "The mode is CTC state, not a view setting.");
        CollectionAssert.AreEqual(new[] { OperationsTab.ManualDispatch, OperationsTab.DispatchedTrains }, viewModel.AvailableOperationsTabs.ToArray());
        Assert.IsFalse(viewModel.IsScheduleBuilderTabAvailable);
        Assert.IsFalse(viewModel.IsDispatchQueueTabAvailable);
        Assert.IsTrue(viewModel.IsManualDispatchTabAvailable);
        Assert.IsTrue(viewModel.IsDispatchedTrainsTabAvailable);
        Assert.AreEqual(OperationsTab.ManualDispatch, viewModel.SelectedOperationsTab, "A hidden tab never stays selected.");
        StringAssert.Contains(viewModel.OperatingModeStatusText, "Manual");

        viewModel.SelectedOperationsTab = OperationsTab.ScheduleBuilder;
        Assert.AreEqual(OperationsTab.ManualDispatch, viewModel.SelectedOperationsTab, "A tab the mode does not offer cannot be selected.");

        viewModel.SelectedOperationsTab = OperationsTab.DispatchedTrains;
        viewModel.IsAutomaticMode = true;
        Assert.AreEqual(CtcOperatingMode.Automatic, service.OperatingMode);
        Assert.AreEqual(OperationsTab.DispatchedTrains, viewModel.SelectedOperationsTab, "Dispatched Trains is offered in both modes.");
        Assert.IsTrue(viewModel.IsScheduleBuilderTabAvailable);
    }

    [TestMethod]
    public async Task ModeChangedInCtc_IsReflected_AndADeselectedRadioButtonChangesNothing()
    {
        var (service, viewModel, _) = await CreateAsync();

        viewModel.IsAutomaticMode = false; // what a radio group writes to the option being deselected
        Assert.AreEqual(CtcOperatingMode.Automatic, service.OperatingMode);

        service.SetOperatingMode(CtcOperatingMode.Manual);
        Assert.IsTrue(viewModel.IsManualMode);
        Assert.AreEqual(OperationsTab.ManualDispatch, viewModel.SelectedOperationsTab);
        StringAssert.Contains(viewModel.CommunicationStatus, "Manual Mode");
    }

    [TestMethod]
    public async Task Form_FollowsTheSelectedLine_WithItsYardEntryPreselectedAndStationNamesShown()
    {
        var (_, viewModel, _) = await CreateAsync();
        var form = viewModel.ManualDispatch;
        Assert.AreSame(viewModel.SelectedLine, form.Line);
        Assert.AreEqual("A1", form.SelectedStartBlockId, "The Blue Line's only yard entry is selected for convenience.");

        viewModel.SelectedLine = viewModel.AvailableLines.Single(line => line.LineId == "GREEN");

        Assert.AreEqual("Green Line", form.LineName);
        CollectionAssert.AreEqual(new[] { "GREEN-K63" }, form.StartBlocks.Select(option => option.BlockId).ToArray(), "Only yard entries are offered.");
        Assert.AreEqual("GREEN-K63", form.SelectedStartBlockId);
        Assert.HasCount(150, form.Destinations);
        Assert.AreEqual("GREEN-C9 — Edgebrook", form.Destinations.Single(option => option.BlockId == "GREEN-C9").Label);
        Assert.AreEqual("GREEN-B5", form.Destinations.Single(option => option.BlockId == "GREEN-B5").Label, "A non-station block is just its ID.");
        Assert.IsNull(form.SelectedDestinationBlockId);
    }

    [TestMethod]
    public async Task LineWithSeveralYardEntries_OffersThemAll_AndSelectsNone()
    {
        var (_, viewModel, _) = await CreateAsync(TwoYardEntryLayout());
        var form = viewModel.ManualDispatch;

        CollectionAssert.AreEqual(new[] { "A1", "B4" }, form.StartBlocks.Select(option => option.BlockId).ToArray());
        Assert.IsNull(form.SelectedStartBlockId, "With several permitted starts the dispatcher chooses.");

        form.SelectedStartBlockId = "B4";
        StringAssert.Contains(form.StartBlockAvailability, "available");
    }

    [TestMethod]
    public async Task AvailableTrainIds_ExcludeQueuedAndDispatchedTrains_AndRefresh()
    {
        var (service, viewModel, _) = await CreateFilledInAsync();
        var form = viewModel.ManualDispatch;
        CollectionAssert.AreEqual(TrainIds.AvailableIds(service.State).ToArray(), form.AvailableTrainIds.ToArray());
        Assert.AreEqual("001", form.SelectedTrainId);

        var queued = new ScheduledTrain { TrainId = "001", LineId = "BLUE" };
        queued.Route.Add(new ScheduledRouteBlock { BlockId = "A1", ArrivalTime = new TimeSpan(13, 0, 0) });
        queued.Route.Add(new ScheduledRouteBlock { BlockId = "A2", ArrivalTime = new TimeSpan(13, 1, 0) });
        service.QueueSchedule([queued]);

        CollectionAssert.DoesNotContain(form.AvailableTrainIds.ToList(), "001", "Reserved by the queued schedule.");
        Assert.AreEqual("002", form.SelectedTrainId);

        await DispatchAsync(form);

        CollectionAssert.DoesNotContain(form.AvailableTrainIds.ToList(), "002", "Dispatched.");
        Assert.AreEqual("003", form.SelectedTrainId);
    }

    [TestMethod]
    public async Task InvalidOrMissingFields_DisableDispatchTrain()
    {
        var (service, viewModel, _) = await CreateAsync();
        viewModel.IsManualMode = true;
        var form = viewModel.ManualDispatch;

        Assert.IsFalse(form.DispatchTrainCommand.CanExecute(null), "No destination yet.");
        StringAssert.Contains(form.ValidationStatus, "destination");

        form.SelectedDestinationBlockId = "B10";
        form.RequestedArrivalTimeText = "12:5";
        Assert.IsFalse(form.DispatchTrainCommand.CanExecute(null));
        StringAssert.Contains(form.ValidationStatus, "HH:mm:ss");

        form.RequestedArrivalTimeText = "11:59:00";
        Assert.IsFalse(form.DispatchTrainCommand.CanExecute(null));
        StringAssert.Contains(form.ValidationStatus, "not later than the departure time");

        form.RequestedArrivalTimeText = "12:05:00";
        Assert.IsTrue(form.DispatchTrainCommand.CanExecute(null), form.ValidationStatus);

        service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A1", Occupancy = OccupancyState.Occupied });
        Assert.IsFalse(form.DispatchTrainCommand.CanExecute(null), "An occupied starting block disables the dispatch as soon as it is reported.");
        Assert.IsFalse(form.IsStartBlockAvailable);
        StringAssert.Contains(form.StartBlockAvailability, "occupied");

        service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A1", Occupancy = OccupancyState.Clear, Maintenance = MaintenanceState.Closed });
        Assert.IsFalse(form.DispatchTrainCommand.CanExecute(null));
        StringAssert.Contains(form.StartBlockAvailability, "closed for maintenance");

        service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A1", Occupancy = OccupancyState.Clear });
        Assert.IsTrue(form.DispatchTrainCommand.CanExecute(null));

        viewModel.IsAutomaticMode = true;
        Assert.IsFalse(form.DispatchTrainCommand.CanExecute(null), "No manual dispatch in Automatic Mode.");
    }

    [TestMethod]
    public async Task RoutePreview_UpdatesWhenTheDestinationOrArrivalChanges()
    {
        var (_, viewModel, _) = await CreateFilledInAsync();
        var form = viewModel.ManualDispatch;

        Assert.AreEqual("A1 → B10 — Station B", form.RouteSummary);
        Assert.AreEqual("10", form.BlockVisitsDisplay);
        Assert.IsTrue(form.IsRouteValid);
        Assert.AreEqual("Valid route; ready to dispatch", form.RouteValidityDisplay);
        Assert.AreEqual("45 s", form.DestinationDwellDisplay, "Station B: the default station dwell.");
        Assert.IsFalse(form.HasTimingWarning);
        string speed = form.SuggestedSpeedDisplay;

        form.SelectedDestinationBlockId = "A3";
        Assert.AreEqual("A1 → A3", form.RouteSummary);
        Assert.AreEqual("3", form.BlockVisitsDisplay);
        Assert.AreEqual("0 s", form.DestinationDwellDisplay);
        Assert.AreNotEqual(speed, form.SuggestedSpeedDisplay);

        form.RequestedArrivalTimeText = "12:00:01";
        Assert.IsTrue(form.HasTimingWarning);
        StringAssert.Contains(form.TimingWarning, "may not be achievable");
        Assert.IsTrue(form.DispatchTrainCommand.CanExecute(null), "An unachievable arrival is a warning; the train gets the permitted maximum speed.");
    }

    [TestMethod]
    public async Task ArrivalTime_IsProposedWhenADestinationIsChosen()
    {
        var (_, viewModel, _) = await CreateAsync();
        viewModel.IsManualMode = true;
        var form = viewModel.ManualDispatch;

        form.SelectedDestinationBlockId = "B10";

        Assert.IsTrue(CTC.Core.Scheduling.ScheduleTemplateConverter.TryParseTime(form.RequestedArrivalTimeText, out var proposed));
        Assert.IsGreaterThan(Now, proposed);
        Assert.IsTrue(form.DispatchTrainCommand.CanExecute(null), form.ValidationStatus);
        Assert.IsFalse(form.HasTimingWarning, "The proposal is achievable.");
    }

    [TestMethod]
    public async Task DispatchStatus_ReflectsThePhysicalDispatchState()
    {
        var (service, viewModel, sender) = await CreateFilledInAsync();
        var form = viewModel.ManualDispatch;

        await DispatchAsync(form);

        var dispatch = sender.Sent.OfType<TrainDispatchRequestMessage>().Single();
        StringAssert.Contains(form.DispatchStatus, "Dispatch request sent; awaiting physical placement");
        Assert.AreEqual(ManualDispatchStatusKind.Info, form.DispatchStatusKind);

        service.ApplyTrainDispatchStatus(new TrainDispatchStatusMessage
        {
            RequestId = dispatch.RequestId,
            RequestType = nameof(TrainDispatchRequestMessage),
            TrainId = "001",
            LineId = "BLUE",
            StartBlockId = "A1",
            Stage = TrainDispatchStage.Placed,
            ReportedBy = "Track Model",
        });
        StringAssert.Contains(form.DispatchStatus, "awaiting physical placement", "A placement report is not proof of placement.");

        service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A1", Occupancy = OccupancyState.Occupied });
        await service.SynchronizeMovementRequestsAsync();
        StringAssert.Contains(form.DispatchStatus, "successfully placed");
        Assert.AreEqual(ManualDispatchStatusKind.Success, form.DispatchStatusKind);
        StringAssert.Contains(form.DispatchStatus, "awaiting acknowledgement", "The movement request is shown as sent, not as authorized.");
    }

    [TestMethod]
    public async Task DispatchRejectedByTheTrackController_IsShownAsSuch()
    {
        var (service, viewModel, sender) = await CreateFilledInAsync();
        var form = viewModel.ManualDispatch;
        await DispatchAsync(form);
        var dispatch = sender.Sent.OfType<TrainDispatchRequestMessage>().Single();

        service.ApplyTrainDispatchStatus(new TrainDispatchStatusMessage
        {
            RequestId = dispatch.RequestId,
            RequestType = nameof(TrainDispatchRequestMessage),
            TrainId = "001",
            LineId = "BLUE",
            StartBlockId = "A1",
            Stage = TrainDispatchStage.Rejected,
            Detail = "start block is not in any territory",
            ReportedBy = "Track Controller",
        });

        StringAssert.Contains(form.DispatchStatus, "Dispatch rejected by the Track Controller");
        Assert.AreEqual(ManualDispatchStatusKind.Error, form.DispatchStatusKind);
    }

    [TestMethod]
    public async Task UndeliveredDispatch_IsShownAsRetried_NotAsSent()
    {
        var (_, viewModel, sender) = await CreateFilledInAsync();
        var form = viewModel.ManualDispatch;
        sender.ExceptionToThrow = new MessageSendException("Track Controller is not connected.");

        await DispatchAsync(form);

        StringAssert.Contains(form.DispatchStatus, "could not be delivered");
        StringAssert.Contains(form.DispatchStatus, "retries");
        Assert.AreEqual(ManualDispatchStatusKind.Warning, form.DispatchStatusKind);
    }

    [TestMethod]
    public async Task ManuallyDispatchedTrain_IsInDispatchedTrains_WithItsMovementPlanEditable_InBothModes()
    {
        var (service, viewModel, _) = await CreateFilledInAsync();
        await DispatchAsync(viewModel.ManualDispatch);
        service.ApplyBlockStatus(new BlockStatusMessage { BlockId = "A1", Occupancy = OccupancyState.Occupied });
        await service.SynchronizeMovementRequestsAsync();

        var train = viewModel.DispatchedTrains.Single();
        Assert.AreEqual("Train 001", train.TrainDisplayName);
        Assert.AreEqual("A1", train.CurrentBlock);
        Assert.AreEqual("B10", train.TargetBlockId);
        Assert.IsTrue(viewModel.IsDispatchedTrainsTabAvailable);

        viewModel.SelectedDispatchedTrain = train;
        viewModel.EditedDestinationBlockId = "C15";
        viewModel.EditedArrivalTime = "12:06:00";
        Assert.IsTrue(viewModel.ApplyTrainPlanCommand.CanExecute(null));
        await ((AsyncRelayCommand)viewModel.ApplyTrainPlanCommand).ExecuteAsync(null);
        Assert.AreEqual("C15", service.State.FindDispatchedTrain("001")!.TargetBlockId, "Re-routed like any dispatched train.");

        viewModel.IsAutomaticMode = true;
        Assert.IsTrue(viewModel.IsDispatchedTrainsTabAvailable);
        Assert.AreEqual("001", viewModel.DispatchedTrains.Single().TrainId, "Switching mode leaves the train where it is.");
    }
}
