using System.Collections.ObjectModel;
using System.Windows.Input;
using CTC.Core.Interfaces;
using CTC.Core.Models;
using CTC.Core.Scheduling;
using CTC.Wpf.Commands;
using CTC.Wpf.Layout;
using CTC.Wpf.Services;
using TrainControl.Contracts.Enums;

namespace CTC.Wpf.ViewModels;

/// <summary>
/// View model for the CTC office window. Translates user intent into CTC service calls;
/// it never builds outgoing contract messages itself.
/// </summary>
/// <remarks>
/// CTC state can change without any user action (messages arriving from other modules),
/// so the view model refreshes from <see cref="ICTCService.StateChanged"/>, which the
/// application always raises on the UI thread.
/// </remarks>
public class MainWindowViewModel : ViewModelBase
{
    private readonly ICTCService _ctc;
    private BlockViewModel? _selectedBlock;
    private CtcLineState? _selectedLine;
    private string _communicationStatus = "No requests sent.";
    private string _inboundStatus = "No messages received.";
    private string _lastTerritoryUpdate = "--";
    private bool _isMaintenanceMode;
    private DispatchedTrainViewModel? _selectedDispatchedTrain;
    private string? _editedDestinationBlockId;
    private string _editedArrivalTime = string.Empty;
    private string _editedDwellTime = string.Empty;
    private MovementPlanStopViewModel? _selectedStop;
    private bool _isRebuildingDispatchedTrains;
    private bool _isLoadingEditedPlan;
    private OperationsTab _selectedOperationsTab = OperationsTab.ScheduleBuilder;
    private TerritoryDisplayMode _territoryDisplayMode = TerritoryDisplayMode.SelectedLine;

    public MainWindowViewModel(ICTCService ctc)
        : this(ctc, new SimulationClockViewModel(new NamedPipeSimulationClockControlSender()))
    {
    }

    public MainWindowViewModel(ICTCService ctc, SimulationClockViewModel clock)
    {
        _ctc = ctc ?? throw new ArgumentNullException(nameof(ctc));
        Clock = clock ?? throw new ArgumentNullException(nameof(clock));

        ToggleMaintenanceModeCommand = new RelayCommand(_ => IsMaintenanceMode = !IsMaintenanceMode);
        CloseSelectedBlockCommand = new AsyncRelayCommand(_ => CloseSelectedBlockAsync(), _ => CanCloseSelectedBlock());
        ReopenSelectedBlockCommand = new AsyncRelayCommand(_ => ReopenSelectedBlockAsync(), _ => CanReopenSelectedBlock());
        ToggleSelectedBlockSwitchCommand = new AsyncRelayCommand(_ => ToggleSelectedBlockSwitchAsync(), _ => CanToggleSelectedBlockSwitch());
        ApplyTrainPlanCommand = new AsyncRelayCommand(_ => ApplyTrainPlanAsync(), _ => CanApplyTrainPlan());

        //TODO other command implementations

        ScheduleBuilder = new ScheduleBuilderViewModel(_ctc);
        ManualDispatch = new ManualDispatchViewModel(_ctc);

        RebuildTerritory();
        RebuildDispatchQueue();
        RebuildDispatchedTrains();
        RefreshOverviewTrainMarkers();
        _ctc.StateChanged += OnCtcStateChanged;

        // Whether a current "now" exists changes what a manual dispatch may do; a reset the dispatcher
        // just requested suspends dispatching before the clock even reports it.
        Clock.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SimulationClockViewModel.IsClockConnected))
            {
                ManualDispatch.Refresh();
            }
            else if (e.PropertyName == nameof(SimulationClockViewModel.IsSystemResetBusy))
            {
                RefreshResetAvailability();
            }
        };
        RefreshResetAvailability();
    }

    /// <summary>
    /// False while a system reset is requested or in progress, or after one failed: dispatching, schedule
    /// queueing, plan edits, mode changes and track commands are unavailable then.
    /// </summary>
    public bool AreOperationsAvailable => !_ctc.State.SystemReset.BlocksOperations && !Clock.IsSystemResetBusy;

    /// <summary>Why operations are unavailable (shown in the operations area); empty when they are available.</summary>
    public string OperationsSuspendedReason =>
        AreOperationsAvailable ? string.Empty
        : _ctc.State.SystemReset.BlockingReason ?? "A system reset was requested; operations resume once it completes.";

    private void RefreshResetAvailability()
    {
        bool suspended = !AreOperationsAvailable;
        ManualDispatch.IsSuspendedByReset = suspended;
        ScheduleBuilder.IsSuspendedByReset = suspended;
        Clock.SetAwaitingFreshTrackFeedback(_ctc.State.SystemReset.IsAwaitingFreshTrackFeedback);
        OnPropertyChanged(nameof(AreOperationsAvailable));
        OnPropertyChanged(nameof(OperationsSuspendedReason));
        OnPropertyChanged(nameof(OperatingModeDescription));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// The whole-system reset cleared CTC's operational state: every view of trains, the queue, the
    /// schedule template, manual dispatch, maintenance and blocks returns to its startup state (the track
    /// layout and line selection are kept).
    /// </summary>
    private void ApplySystemReset(string? message)
    {
        // The selection and every edit of a removed train go with it.
        _selectedDispatchedTrain = null;
        _selectedStop = null;
        OnPropertyChanged(nameof(SelectedDispatchedTrain));
        OnPropertyChanged(nameof(HasSelectedDispatchedTrain));
        OnPropertyChanged(nameof(SelectedStop));
        OnPropertyChanged(nameof(EditedStopLabel));
        RebuildDispatchedTrains();
        RebuildDispatchQueue();

        _isLoadingEditedPlan = true;
        try
        {
            EditedDestinationBlockId = null;
            EditedArrivalTime = string.Empty;
            EditedDwellTime = string.Empty;
        }
        finally
        {
            _isLoadingEditedPlan = false;
        }

        // Blocks keep their adapters (the layout is unchanged) but every live status was cleared.
        foreach (var block in Blocks)
        {
            block.Refresh();
        }

        OnPropertyChanged(nameof(OccupiedBlockCount));
        OnPropertyChanged(nameof(OverviewOccupiedBlockCount));
        IsMaintenanceMode = false;
        RefreshTicketSales();
        ScheduleBuilder.Reset();
        ManualDispatch.Reset();

        // Automatic Mode, on its Schedule Builder tab.
        _selectedOperationsTab = OperationsTab.ScheduleBuilder;
        OnOperatingModeChanged();
        MarkTerritoryUpdated();
        CommunicationStatus = message ?? "System reset: CTC returned to its startup operating state.";
    }

    /// <summary>Manual Dispatch tab, scoped to <see cref="SelectedLine"/>; offered in Manual Mode.</summary>
    public ManualDispatchViewModel ManualDispatch { get; }

    /// <summary>CTC's operating mode (<see cref="CtcSystemState.OperatingMode"/>), the business state the UI shows.</summary>
    public CtcOperatingMode OperatingMode => _ctc.OperatingMode;

    /// <summary>The Automatic option of the mode selector; selecting it switches CTC to Automatic Mode.</summary>
    public bool IsAutomaticMode
    {
        get => OperatingMode == CtcOperatingMode.Automatic;
        set
        {
            // A radio group also writes false to the option being deselected; only a selection acts.
            if (value)
            {
                SetOperatingMode(CtcOperatingMode.Automatic);
            }
        }
    }

    /// <summary>The Manual option of the mode selector; selecting it switches CTC to Manual Mode.</summary>
    public bool IsManualMode
    {
        get => OperatingMode == CtcOperatingMode.Manual;
        set
        {
            if (value)
            {
                SetOperatingMode(CtcOperatingMode.Manual);
            }
        }
    }

    /// <summary>One-line explanation of the active mode, shown beside the selector.</summary>
    public string OperatingModeDescription => !AreOperationsAvailable
        ? $"Operations suspended: {OperationsSuspendedReason}"
        : IsManualMode
        ? $"Manual Mode: dispatch individual trains immediately. Scheduled departures are suspended ({QueuedTrainCountAllLines} queued train(s) kept); trains already dispatched continue normally."
        : "Automatic Mode: queued schedules are dispatched when System Time reaches each train's departure time.";

    /// <summary>Status bar text for the active mode.</summary>
    public string OperatingModeStatusText => IsManualMode
        ? "Mode: Manual. Scheduled departures suspended."
        : "Mode: Automatic. Auto-dispatch follows the received system time.";

    private int QueuedTrainCountAllLines => _ctc.State.DispatchQueue.Count;

    /// <summary>
    /// The bottom area's tabs for the active mode: Automatic offers the Schedule Builder and Dispatch Queue,
    /// Manual replaces them with Manual Dispatch; Dispatched Trains is offered in both.
    /// </summary>
    public IReadOnlyList<OperationsTab> AvailableOperationsTabs => IsManualMode
        ? [OperationsTab.ManualDispatch, OperationsTab.DispatchedTrains]
        : [OperationsTab.ScheduleBuilder, OperationsTab.DispatchQueue, OperationsTab.DispatchedTrains];

    public bool IsScheduleBuilderTabAvailable => AvailableOperationsTabs.Contains(OperationsTab.ScheduleBuilder);

    public bool IsDispatchQueueTabAvailable => AvailableOperationsTabs.Contains(OperationsTab.DispatchQueue);

    public bool IsManualDispatchTabAvailable => AvailableOperationsTabs.Contains(OperationsTab.ManualDispatch);

    public bool IsDispatchedTrainsTabAvailable => AvailableOperationsTabs.Contains(OperationsTab.DispatchedTrains);

    /// <summary>The selected bottom-area tab; never one the active mode does not offer.</summary>
    public OperationsTab SelectedOperationsTab
    {
        get => _selectedOperationsTab;
        set
        {
            if (AvailableOperationsTabs.Contains(value))
            {
                SetProperty(ref _selectedOperationsTab, value);
            }
            else
            {
                // Re-assert the current tab, so the view never shows a tab the mode does not offer.
                OnPropertyChanged();
            }
        }
    }

    private void SetOperatingMode(CtcOperatingMode mode)
    {
        if (mode == OperatingMode)
        {
            return;
        }

        try
        {
            // The view refreshes from the OperatingMode state change.
            _ctc.SetOperatingMode(mode);
        }
        catch (Exception ex)
        {
            CommunicationStatus = $"Unable to change the operating mode: {ex.Message}";
            OnOperatingModeChanged();
        }
    }

    private void OnOperatingModeChanged()
    {
        if (!AvailableOperationsTabs.Contains(_selectedOperationsTab))
        {
            // The tab that replaced it, so the dispatcher lands on that mode's dispatching tab.
            _selectedOperationsTab = IsManualMode ? OperationsTab.ManualDispatch : OperationsTab.ScheduleBuilder;
        }

        OnPropertyChanged(nameof(OperatingMode));
        OnPropertyChanged(nameof(IsAutomaticMode));
        OnPropertyChanged(nameof(IsManualMode));
        OnPropertyChanged(nameof(OperatingModeDescription));
        OnPropertyChanged(nameof(OperatingModeStatusText));
        OnPropertyChanged(nameof(AvailableOperationsTabs));
        OnPropertyChanged(nameof(IsScheduleBuilderTabAvailable));
        OnPropertyChanged(nameof(IsDispatchQueueTabAvailable));
        OnPropertyChanged(nameof(IsManualDispatchTabAvailable));
        OnPropertyChanged(nameof(IsDispatchedTrainsTabAvailable));
        OnPropertyChanged(nameof(SelectedOperationsTab));
    }

    /// <summary>
    /// Simulation clock controls. CTC is the only module that may control the shared clock;
    /// the clock state shown is always the authoritative state the clock reported.
    /// </summary>
    public SimulationClockViewModel Clock { get; }

    /// <summary>Schedule Builder tab, scoped to <see cref="SelectedLine"/>.</summary>
    public ScheduleBuilderViewModel ScheduleBuilder { get; }

    /// <summary>Queued trains on the selected line, ordered by departure time.</summary>
    public ObservableCollection<DispatchQueueEntryViewModel> DispatchQueue { get; } = new ObservableCollection<DispatchQueueEntryViewModel>();

    public int QueuedTrainCount => DispatchQueue.Count;

    /// <summary>
    /// Trains CTC has released on the selected line, with their active movement plan and the
    /// latest speed/authority CTC suggested. Backed by CTC's DispatchedTrains state.
    /// </summary>
    public ObservableCollection<DispatchedTrainViewModel> DispatchedTrains { get; } = new ObservableCollection<DispatchedTrainViewModel>();

    public int DispatchedTrainCount => DispatchedTrains.Count;

    /// <summary>
    /// Dispatched train whose movement plan the dispatcher is editing. Choosing a different
    /// train selects its current stop and loads it into the edit fields.
    /// </summary>
    public DispatchedTrainViewModel? SelectedDispatchedTrain
    {
        get => _selectedDispatchedTrain;
        set
        {
            string? previousTrainId = _selectedDispatchedTrain?.TrainId;
            if (SetProperty(ref _selectedDispatchedTrain, value))
            {
                // A grid rebuild re-selects the same train; keep the dispatcher's unsaved edits then.
                if (!_isRebuildingDispatchedTrains && value?.TrainId != previousTrainId)
                {
                    SelectedStop = value?.Stops.FirstOrDefault();
                    LoadEditedPlan();
                }

                OnPropertyChanged(nameof(HasSelectedDispatchedTrain));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool HasSelectedDispatchedTrain => SelectedDispatchedTrain is not null;

    /// <summary>
    /// Stop of <see cref="SelectedDispatchedTrain"/>'s Active Movement Plan being edited (its
    /// current stop by default). Choosing a different stop loads it into the edit fields.
    /// </summary>
    public MovementPlanStopViewModel? SelectedStop
    {
        get => _selectedStop;
        set
        {
            int? previousIndex = _selectedStop?.StopIndex;
            if (SetProperty(ref _selectedStop, value))
            {
                // A refresh re-selects the same stop; keep the dispatcher's unsaved edits then.
                if (!_isRebuildingDispatchedTrains && value is not null && value.StopIndex != previousIndex)
                {
                    LoadEditedPlan();
                }

                OnPropertyChanged(nameof(EditedStopLabel));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    /// <summary>Which stop the edit fields apply to, e.g. "Stop 2 (A5)".</summary>
    public string EditedStopLabel => SelectedStop is { } stop ? $"Stop {stop.StopNumber} ({stop.BlockId})" : "Current stop";

    /// <summary>Blocks on the selected line the dispatcher can send a dispatched train to.</summary>
    public ObservableCollection<string> DestinationBlockIds { get; } = new ObservableCollection<string>();

    /// <summary>
    /// Destination chosen for the selected stop; applied only by <see cref="ApplyTrainPlanCommand"/>.
    /// Choosing a different block resets <see cref="EditedDwellTime"/> to that block's default
    /// (45 s at a station, otherwise 0 s), which the dispatcher can then change.
    /// </summary>
    public string? EditedDestinationBlockId
    {
        get => _editedDestinationBlockId;
        set
        {
            if (SetProperty(ref _editedDestinationBlockId, value))
            {
                if (!_isLoadingEditedPlan && SelectedLine is not null && value is not null)
                {
                    EditedDwellTime = DwellTimePolicy.FormatSeconds(DwellTimePolicy.GetDefaultDwellTime(SelectedLine, value));
                }

                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    /// <summary>
    /// Dwell typed for the selected stop, in whole seconds; validated (not negative) only by
    /// <see cref="ApplyTrainPlanCommand"/>. Blank means the destination's default.
    /// </summary>
    public string EditedDwellTime
    {
        get => _editedDwellTime;
        set => SetProperty(ref _editedDwellTime, value ?? string.Empty);
    }

    /// <summary>
    /// Arrival time typed for <see cref="SelectedDispatchedTrain"/>, as HH:mm:ss; validated
    /// only by <see cref="ApplyTrainPlanCommand"/>.
    /// </summary>
    public string EditedArrivalTime
    {
        get => _editedArrivalTime;
        set => SetProperty(ref _editedArrivalTime, value ?? string.Empty);
    }

    /// <summary>
    /// Sends <see cref="SelectedDispatchedTrain"/>'s edited destination and arrival time to CTC,
    /// which recalculates the route, speed and authority and sends a new movement suggestion.
    /// </summary>
    public ICommand ApplyTrainPlanCommand { get; }

    /// <summary>The selected line's throughput (tickets sold during the preceding simulation hour): CTC's sum of the
    /// Track Model's station values, i.e. the sum of <see cref="CurrentLineStationTicketSales"/>.</summary>
    public int CurrentLineTicketSalesPerHour => SelectedLine?.TicketSalesPerHour ?? 0;

    /// <summary>The selected line's stations (zero-sale stations included) with their tickets sold per hour.</summary>
    public ObservableCollection<StationTicketSalesViewModel> CurrentLineStationTicketSales { get; } = new ObservableCollection<StationTicketSalesViewModel>();

    public string LineSummaryTitle => SelectedLine is null
        ? "Line Summary"
        : "Line Summary — " + (string.IsNullOrWhiteSpace(SelectedLine.Name) ? SelectedLine.LineId : SelectedLine.Name);

    public string Title => "CTC Office";

    /// <summary>The authoritative simulation time CTC last received and acted on.</summary>
    public string SystemTimeDisplay => _ctc.State.SystemTime.ToString(@"hh\:mm\:ss");

    /// <summary>Every block in the current layout, across all lines.</summary>
    public ObservableCollection<BlockViewModel> Blocks { get; } = new ObservableCollection<BlockViewModel>();

    /// <summary>
    /// Blocks of <see cref="SelectedLine"/> only (the same adapters as in <see cref="Blocks"/>);
    /// shown by the territory map and the block selector.
    /// </summary>
    public ObservableCollection<BlockViewModel> SelectedLineBlocks { get; } = new ObservableCollection<BlockViewModel>();

    public ObservableCollection<CtcLineState> AvailableLines { get; } = new ObservableCollection<CtcLineState>();

    /// <summary>Occupied blocks on the selected line, i.e. on the displayed territory.</summary>
    public int OccupiedBlockCount => SelectedLineBlocks.Count(block => block.IsOccupied);

    /// <summary>
    /// What the Territory Overview panel draws. Purely presentational: changing it never changes the
    /// operating line, the selected block or train, the schedule, the operating or maintenance mode, and
    /// sends nothing to any other module. Starts as <see cref="TerritoryDisplayMode.SelectedLine"/>.
    /// </summary>
    public TerritoryDisplayMode TerritoryDisplayMode
    {
        get => _territoryDisplayMode;
        set
        {
            if (SetProperty(ref _territoryDisplayMode, value))
            {
                OnPropertyChanged(nameof(IsSelectedLineTerritory));
                OnPropertyChanged(nameof(IsRedGreenOverview));
                OnPropertyChanged(nameof(TerritorySubtitle));
            }
        }
    }

    /// <summary>The Selected Line option of the territory display selector.</summary>
    public bool IsSelectedLineTerritory
    {
        get => TerritoryDisplayMode == TerritoryDisplayMode.SelectedLine;
        set
        {
            // A radio group also writes false to the option being deselected; only a selection acts.
            if (value)
            {
                TerritoryDisplayMode = TerritoryDisplayMode.SelectedLine;
            }
        }
    }

    /// <summary>The Red + Green Overview option of the territory display selector.</summary>
    public bool IsRedGreenOverview
    {
        get => TerritoryDisplayMode == TerritoryDisplayMode.RedGreenOverview;
        set
        {
            if (value)
            {
                TerritoryDisplayMode = TerritoryDisplayMode.RedGreenOverview;
            }
        }
    }

    /// <summary>
    /// Red and Green Line blocks for the read-only overview: the same adapters as in <see cref="Blocks"/>
    /// (no copy of any track state), rebuilt only when the track layout changes, never when the operating
    /// line changes. Blue Line blocks are never included.
    /// </summary>
    public ObservableCollection<BlockViewModel> OverviewBlocks { get; } = new ObservableCollection<BlockViewModel>();

    /// <summary>
    /// Presentation-only train labels for the overview: Red and Green Line trains CTC has dispatched and
    /// tracks on the track (whatever the operating line), at the block CTC's tracker places them in.
    /// </summary>
    public ObservableCollection<TerritoryTrainMarker> OverviewTrainMarkers { get; } = new ObservableCollection<TerritoryTrainMarker>();

    /// <summary>Second line of the territory header for the active display mode.</summary>
    public string TerritorySubtitle => IsRedGreenOverview
        ? "Red & Green Lines — Read-only Overview"
        : SelectedLine is null ? "No line selected" : $"{LineName(SelectedLine)} Track Layout";

    /// <summary>Which line the operational panels (inspector, schedule, queue, trains, ticket sales) act on.</summary>
    public string OperationalLineText => $"Operational controls: {(SelectedLine is null ? "no line selected" : LineName(SelectedLine))}";

    /// <summary>Whether the Red and Green Lines are loaded, for the overview's availability note.</summary>
    public bool IsRedLineLoaded => _ctc.State.Lines.Any(line => CombinedTerritoryLayoutProvider.Find(line.LineId)?.LineId == CombinedTerritoryLayoutProvider.RedLineId && line.Blocks.Count > 0);

    public bool IsGreenLineLoaded => _ctc.State.Lines.Any(line => CombinedTerritoryLayoutProvider.Find(line.LineId)?.LineId == CombinedTerritoryLayoutProvider.GreenLineId && line.Blocks.Count > 0);

    /// <summary>Which of the overview's lines are unavailable; empty when both are loaded.</summary>
    public string OverviewAvailabilityText => (IsRedLineLoaded, IsGreenLineLoaded) switch
    {
        (true, true) => string.Empty,
        (true, false) => "Green Line not loaded: showing the Red Line only.",
        (false, true) => "Red Line not loaded: showing the Green Line only.",
        _ => "Neither the Red nor the Green Line is loaded.",
    };

    /// <summary>Shown by the overview map when it has nothing to draw.</summary>
    public string OverviewEmptyMessage => "Neither the Red nor the Green Line is loaded, so there is no overview to show.";

    /// <summary>Occupied blocks across the overview (Red and Green), whatever the operating line.</summary>
    public int OverviewOccupiedBlockCount => OverviewBlocks.Count(block => block.IsOccupied);

    private static string LineName(CtcLineState line) => string.IsNullOrWhiteSpace(line.Name) ? line.LineId : line.Name;

    /// <summary>Wall-clock time CTC state last changed.</summary>
    public string LastTerritoryUpdate
    {
        get => _lastTerritoryUpdate;
        private set => SetProperty(ref _lastTerritoryUpdate, value);
    }

    /// <summary>
    /// Block chosen by the dispatcher, from the territory map or the block selector. Always a
    /// block of <see cref="SelectedLine"/> (or null).
    /// </summary>
    public BlockViewModel? SelectedBlock
    {
        get => _selectedBlock;
        set
        {
            if (SetProperty(ref _selectedBlock, value))
            {
                // Block-control availability depends on the selected block.
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    /// <summary>Result of the most recent request sent to another subsystem.</summary>
    public string CommunicationStatus
    {
        get => _communicationStatus;
        private set => SetProperty(ref _communicationStatus, value);
    }

    /// <summary>Outcome of the most recent message received from another subsystem.</summary>
    public string InboundStatus
    {
        get => _inboundStatus;
        set => SetProperty(ref _inboundStatus, value);
    }

    public CtcLineState? SelectedLine
    {
        get => _selectedLine;
        set
        {
            if (SetProperty(ref _selectedLine, value))
            {
                RebuildSelectedLineBlocks();
                ScheduleBuilder.Line = value;
                ManualDispatch.Line = value;
                RebuildDestinationBlocks();
                RebuildDispatchQueue();
                RebuildDispatchedTrains();
                RefreshTicketSales();
                OnPropertyChanged(nameof(LineSummaryTitle));

                // The overview's blocks and geometry are independent of the operating line; only its labels change.
                OnPropertyChanged(nameof(TerritorySubtitle));
                OnPropertyChanged(nameof(OperationalLineText));
            }
        }
    }

    /// <summary>
    /// Local operator mode that unlocks the Block Controls. Separate from a block's
    /// <see cref="MaintenanceState"/>: toggling it changes no CTC state and sends no messages.
    /// </summary>
    public bool IsMaintenanceMode
    {
        get => _isMaintenanceMode;
        private set
        {
            if (SetProperty(ref _isMaintenanceMode, value))
            {
                OnPropertyChanged(nameof(MaintenanceModeButtonText));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string MaintenanceModeButtonText => IsMaintenanceMode ? "Maintenance Mode: ON" : "Maintenance Mode: OFF";

    public ICommand ToggleMaintenanceModeCommand { get; }

    public ICommand CloseSelectedBlockCommand { get; }

    // Confirmed and requested states differ while a request awaits Track Controller
    // confirmation; Close and Reopen are both disabled then, so no contradictory request is sent.
    private bool CanCloseSelectedBlock() =>
        IsMaintenanceMode
        && AreOperationsAvailable
        && SelectedBlock is not null
        && SelectedBlock.MaintenanceState == MaintenanceState.Open
        && SelectedBlock.RequestedMaintenanceState != MaintenanceState.Closed;

    private async Task CloseSelectedBlockAsync()
    {
        var block = SelectedBlock;
        if (block is null)
        {
            return;
        }

        CommunicationStatus = $"Sending maintenance request for Block {block.BlockId}...";

        try
        {
            await _ctc.CloseBlockAsync(block.BlockId);
            CommunicationStatus = $"Maintenance request sent for Block {block.BlockId}.";
        }
        catch (Exception ex)
        {
            // MessageSendException carries a dispatcher-readable reason (e.g. "Track
            // Controller is not connected."). Everything is caught because this runs
            // from an async void command and must never crash the UI.
            CommunicationStatus = $"Unable to send maintenance request: {ex.Message}";
        }
        finally
        {
            block.Refresh();
        }
    }

    public ICommand ReopenSelectedBlockCommand { get; }

    private bool CanReopenSelectedBlock() =>
        IsMaintenanceMode
        && AreOperationsAvailable
        && SelectedBlock is not null
        && SelectedBlock.MaintenanceState == MaintenanceState.Closed
        && SelectedBlock.RequestedMaintenanceState != MaintenanceState.Open;

    private async Task ReopenSelectedBlockAsync()
    {
        var block = SelectedBlock;
        if (block is null)
        {
            return;
        }

        CommunicationStatus = $"Sending reopen request for Block {block.BlockId}...";

        try
        {
            // The displayed maintenance state stays Closed until the Track Controller
            // reports the block Open in a BlockStatusMessage.
            await _ctc.ReopenBlockAsync(block.BlockId);
            CommunicationStatus = $"Reopen request sent for Block {block.BlockId}.";
        }
        catch (Exception ex)
        {
            // Everything is caught because this runs from an async void command and must
            // never crash the UI.
            CommunicationStatus = $"Unable to send reopen request: {ex.Message}";
        }
        finally
        {
            block.Refresh();
        }
    }

    public ICommand ToggleSelectedBlockSwitchCommand { get; }

    // Unknown means CTC has no reported position to toggle from, so nothing is requested.
    private bool CanToggleSelectedBlockSwitch() =>
        IsMaintenanceMode
        && AreOperationsAvailable
        && SelectedBlock is not null
        && SelectedBlock.HasSwitch
        && SelectedBlock.SwitchPosition != SwitchPosition.Unknown;

    private async Task ToggleSelectedBlockSwitchAsync()
    {
        var block = SelectedBlock;
        if (block is null || !block.HasSwitch || block.SwitchPosition == SwitchPosition.Unknown)
        {
            return;
        }

        var requestedPosition = block.SwitchPosition == SwitchPosition.Normal ? SwitchPosition.Reverse : SwitchPosition.Normal;

        CommunicationStatus = $"Requesting Block {block.BlockId} switch {requestedPosition}...";

        try
        {
            // The displayed switch position is not changed here; it updates only when the
            // Track Controller reports the new position in a BlockStatusMessage.
            await _ctc.SetSwitchPositionAsync(block.BlockId, requestedPosition);
            CommunicationStatus = $"Switch position request sent for Block {block.BlockId}: {requestedPosition}.";
        }
        catch (Exception ex)
        {
            // Everything is caught because this runs from an async void command and must
            // never crash the UI.
            CommunicationStatus = $"Unable to send switch request: {ex.Message}";
        }
    }

    // The arrival time is checked when applying, so a bad entry gets an explanation rather
    // than a silently disabled button.
    private bool CanApplyTrainPlan() =>
        SelectedDispatchedTrain is not null
        && SelectedDispatchedTrain.IsPlanEditable
        && AreOperationsAvailable
        && !string.IsNullOrWhiteSpace(EditedDestinationBlockId);

    private async Task ApplyTrainPlanAsync()
    {
        var train = SelectedDispatchedTrain;
        string? destinationBlockId = EditedDestinationBlockId;
        if (train is null || string.IsNullOrWhiteSpace(destinationBlockId))
        {
            return;
        }

        if (!ScheduleTemplateConverter.TryParseTime(EditedArrivalTime, out var arrivalTime))
        {
            CommunicationStatus = $"Unable to update {train.TrainDisplayName}: enter the arrival time as {ScheduleTemplateConverter.TimeFormat}.";
            return;
        }

        TimeSpan dwellTime = SelectedLine is null ? TimeSpan.Zero : DwellTimePolicy.GetDefaultDwellTime(SelectedLine, destinationBlockId);
        if (!string.IsNullOrWhiteSpace(EditedDwellTime) && DwellTimePolicy.TryParseSeconds(EditedDwellTime, out dwellTime) is { } dwellError)
        {
            CommunicationStatus = $"Unable to update {train.TrainDisplayName}: {dwellError}";
            return;
        }

        int stopIndex = SelectedStop?.StopIndex ?? 0;
        CommunicationStatus = $"Updating {train.TrainDisplayName}'s movement plan...";

        try
        {
            // Route, timing, speed and authority are all calculated by CTC. On success the status
            // is set from the TrainMovementPlanUpdated state change.
            await _ctc.UpdateMovementPlanStopAsync(train.TrainId, stopIndex, destinationBlockId, arrivalTime, dwellTime);
        }
        catch (Exception ex)
        {
            // CTC kept the train's previous plan. Everything is caught because this runs from
            // an async void command and must never crash the UI.
            CommunicationStatus = $"Unable to update {train.TrainDisplayName}'s movement plan: {ex.Message}";
        }
    }

    /// <summary>Loads the selected stop (or the selected train's current stop) into the edit fields.</summary>
    private void LoadEditedPlan()
    {
        var stop = SelectedStop ?? SelectedDispatchedTrain?.Stops.FirstOrDefault();

        // Loading a stop's own dwell must not be replaced by its destination's default.
        _isLoadingEditedPlan = true;
        try
        {
            EditedDestinationBlockId = stop?.BlockId ?? SelectedDispatchedTrain?.TargetBlockId;
            EditedArrivalTime = stop?.ArrivalTimeDisplay ?? SelectedDispatchedTrain?.TargetArrivalTimeDisplay ?? string.Empty;
            EditedDwellTime = stop?.DwellSecondsDisplay ?? SelectedDispatchedTrain?.TargetDwellSecondsDisplay ?? string.Empty;
        }
        finally
        {
            _isLoadingEditedPlan = false;
        }
    }

    /// <summary>
    /// Re-reads one train after CTC changed it in place, keeping the selected stop. When the
    /// selected stop is gone or now refers to a different block (e.g. the train departed its
    /// current stop), the current stop is selected and loaded instead.
    /// </summary>
    private DispatchedTrainViewModel? RefreshDispatchedTrain(string? trainId, bool reloadEdits)
    {
        var train = DispatchedTrains.FirstOrDefault(train => train.TrainId == trainId);
        if (train is null)
        {
            return null;
        }

        bool isSelected = train == SelectedDispatchedTrain;
        var previousStop = SelectedStop;

        _isRebuildingDispatchedTrains = true;
        try
        {
            train.Refresh();
            if (isSelected)
            {
                SelectedStop = previousStop is null ? null : train.Stops.ElementAtOrDefault(previousStop.StopIndex);
            }
        }
        finally
        {
            _isRebuildingDispatchedTrains = false;
        }

        if (isSelected && (reloadEdits || SelectedStop is null || SelectedStop.BlockId != previousStop?.BlockId))
        {
            SelectedStop ??= train.Stops.FirstOrDefault();
            LoadEditedPlan();
        }

        return train;
    }

    /// <summary>Re-reads the selected line's ticket sales: updates rows in place while its stations are unchanged.</summary>
    private void RefreshTicketSales()
    {
        var line = SelectedLine;
        var names = line?.StationNames ?? Array.Empty<string>();
        if (!names.SequenceEqual(CurrentLineStationTicketSales.Select(row => row.StationName)))
        {
            CurrentLineStationTicketSales.Clear();
            foreach (var name in names) CurrentLineStationTicketSales.Add(new StationTicketSalesViewModel(name, 0));
        }

        foreach (var row in CurrentLineStationTicketSales) row.TicketsPerHour = line!.StationTicketSales(row.StationName);
        OnPropertyChanged(nameof(CurrentLineTicketSalesPerHour));
    }

    private void OnCtcStateChanged(object? sender, CtcStateChangedEventArgs e)
    {
        switch (e.Kind)
        {
            case CtcStateChangeKind.TrackLayout:
                // Lines or blocks may have been added, rebuilt or removed, so the adapters are rebuilt.
                RebuildTerritory();
                RebuildDestinationBlocks();
                ScheduleBuilder.OnTrackLayoutChanged();
                MarkTerritoryUpdated();
                RefreshTicketSales(); // the selected line's stations may have changed
                OnPropertyChanged(nameof(LineSummaryTitle));
                break;

            case CtcStateChangeKind.TrackLayoutRejected:
                CommunicationStatus = $"Warning: {e.Message}";
                break;

            case CtcStateChangeKind.BlockStatus:
            case CtcStateChangeKind.MaintenanceRequest:
                // Live statuses arrive continuously for every block; refresh only the one that changed.
                var changedBlock = e.BlockId is null ? null : Blocks.FirstOrDefault(block => block.BlockId == e.BlockId);
                foreach (var block in changedBlock is null ? Blocks : [changedBlock])
                {
                    block.Refresh();
                }

                OnPropertyChanged(nameof(OccupiedBlockCount));
                OnPropertyChanged(nameof(OverviewOccupiedBlockCount));
                MarkTerritoryUpdated();
                break;

            case CtcStateChangeKind.BlockStatusStale:
            case CtcStateChangeKind.RequestAcknowledged:
                CommunicationStatus = e.Message ?? CommunicationStatus;
                break;

            case CtcStateChangeKind.SystemTime:
                // Shows the time CTC actually received; CTC has no display timer of its own.
                OnPropertyChanged(nameof(SystemTimeDisplay));
                break;

            case CtcStateChangeKind.TicketSales:
                // CTCService updated the existing CtcLineState in place; just re-read it.
                RefreshTicketSales();
                break;

            case CtcStateChangeKind.Schedule:
            case CtcStateChangeKind.DispatchQueue:
                RebuildDispatchQueue();
                OnPropertyChanged(nameof(OperatingModeDescription)); // its count of suspended departures
                break;

            case CtcStateChangeKind.OperatingMode:
                OnOperatingModeChanged();
                CommunicationStatus = e.Message ?? CommunicationStatus;
                break;

            case CtcStateChangeKind.TrainDispatched:
                RebuildDispatchQueue();
                RebuildDispatchedTrains();
                CommunicationStatus = $"{TrainIds.DisplayName(e.TrainId ?? string.Empty)} released at {SystemTimeDisplay}; its dispatch goes to the Track Controller. CTC sends its first movement request when its start block reports occupied."
                    + (e.Message is null ? string.Empty : $" Warning: {e.Message}");
                break;

            case CtcStateChangeKind.TrainDetectedOnTrack:
            case CtcStateChangeKind.TrainDispatchRequestUpdated:
            case CtcStateChangeKind.MovementRequestUpdated:
                RefreshDispatchedTrain(e.TrainId, reloadEdits: false);
                if (e.Message is not null)
                {
                    CommunicationStatus = e.Message;
                }

                break;

            case CtcStateChangeKind.DispatchFailed:
                // The train is still queued; CTC retries on the next system time update.
                CommunicationStatus = $"Unable to dispatch {TrainIds.DisplayName(e.TrainId ?? string.Empty)}: {e.Message} Will retry on the next time update.";
                break;

            case CtcStateChangeKind.TrainMovementPlanUpdated:
                // The DispatchedTrainState was updated in place; just re-read it.
                var updated = RefreshDispatchedTrain(e.TrainId, reloadEdits: true);

                CommunicationStatus = $"{TrainIds.DisplayName(e.TrainId ?? string.Empty)} movement plan updated"
                    + (updated is null ? string.Empty : $": {updated.TargetBlockId} at {updated.TargetArrivalTimeDisplay}, dwell {updated.TargetDwellSecondsDisplay} s")
                    + " (timing recalculated)."
                    + (e.Message is null ? string.Empty : $" Warning: {e.Message}");
                break;

            case CtcStateChangeKind.TrainLocationUpdated:
                // Only the current block of one train changed; the dispatcher's edits are kept.
                RefreshDispatchedTrain(e.TrainId, reloadEdits: false);
                break;

            case CtcStateChangeKind.TrainMovementPhaseChanged:
                // Arrived, dwelling, departed or completed. Departing removes the current stop, in
                // which case the edit fields move to the new current stop.
                RefreshDispatchedTrain(e.TrainId, reloadEdits: false);
                if (e.Message is not null)
                {
                    CommunicationStatus = e.Message;
                }

                break;

            case CtcStateChangeKind.TrainRetired:
                // The train left the active list: its row, selection and unsaved edits go with it.
                RebuildDispatchedTrains();
                CommunicationStatus = e.Message ?? CommunicationStatus;
                break;

            case CtcStateChangeKind.TrainMovementSuggestionFailed:
                // The train keeps its plan; CTC retries on the next time update.
                CommunicationStatus = $"{e.Message} Will retry on the next time update.";
                break;

            case CtcStateChangeKind.TrainLocationAmbiguous:
                // Each candidate train's own tracking change arrives as TrainTrackingStatusChanged.
                CommunicationStatus = $"Warning: {e.Message}";
                break;

            case CtcStateChangeKind.TrainTrackingStatusChanged:
                // Tracking confidence only; the dispatcher's unsaved edits are kept.
                RefreshDispatchedTrain(e.TrainId, reloadEdits: false);
                if (e.Message is not null)
                {
                    CommunicationStatus = e.Message;
                }

                break;

            case CtcStateChangeKind.SystemReset:
                ApplySystemReset(e.Message);
                RefreshResetAvailability();
                break;

            case CtcStateChangeKind.SystemResetStatus:
                RefreshResetAvailability();
                CommunicationStatus = e.Message ?? CommunicationStatus;
                break;
        }

        if (AffectsTrainMarkers(e.Kind))
        {
            RefreshOverviewTrainMarkers();
        }

        // After this view model's own rebuilds, so the Manual Dispatch form sees the same state.
        ManualDispatch.OnStateChanged(e);
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// Train location and tracking changes always arrive as their own train events, so the frequent block,
    /// time and ticket reports never rebuild the markers.
    /// </summary>
    private static bool AffectsTrainMarkers(CtcStateChangeKind kind) => kind is not (
        CtcStateChangeKind.BlockStatus
        or CtcStateChangeKind.MaintenanceRequest
        or CtcStateChangeKind.SystemTime
        or CtcStateChangeKind.TicketSales
        or CtcStateChangeKind.BlockStatusStale
        or CtcStateChangeKind.RequestAcknowledged
        or CtcStateChangeKind.TrackLayoutRejected
        or CtcStateChangeKind.Schedule
        or CtcStateChangeKind.DispatchQueue);

    /// <summary>
    /// Re-derives the overview's train markers from CTC's dispatched trains. The collection is only touched
    /// when a marker actually changed, so the map does not redraw for nothing.
    /// </summary>
    private void RefreshOverviewTrainMarkers()
    {
        var markers = _ctc.State.DispatchedTrains
            .Where(train => CombinedTerritoryLayoutProvider.IsOverviewLine(train.LineId))
            .Select(TerritoryTrainMarker.From)
            .OfType<TerritoryTrainMarker>()
            .ToList();

        if (markers.SequenceEqual(OverviewTrainMarkers))
        {
            return;
        }

        OverviewTrainMarkers.Clear();
        foreach (var marker in markers)
        {
            OverviewTrainMarkers.Add(marker);
        }
    }

    private void MarkTerritoryUpdated() => LastTerritoryUpdate = DateTime.Now.ToString("HH:mm:ss");

    /// <summary>Rebuilds lines and block adapters after a new layout, keeping the selections it still has.</summary>
    private void RebuildTerritory()
    {
        // Captured first: clearing the block list makes the bound selector clear SelectedBlock.
        var selectedBlockId = SelectedBlock?.BlockId;

        RebuildBlocks();
        RebuildOverviewBlocks();
        RebuildLines();

        // SelectedLine may not have changed (e.g. still no lines), so filter explicitly.
        RebuildSelectedLineBlocks();
        SelectedBlock = SelectedLineBlocks.FirstOrDefault(block => block.BlockId == selectedBlockId);
    }

    private void RebuildBlocks()
    {
        Blocks.Clear();
        foreach (var line in _ctc.State.Lines)
        {
            foreach (var block in line.Blocks)
            {
                Blocks.Add(new BlockViewModel(block, line.LineId));
            }
        }
    }

    /// <summary>
    /// The overview's Red and Green Line blocks, taken from <see cref="Blocks"/> (the same adapters). Called
    /// only when the layout changed, so switching the operating line never rebuilds the overview.
    /// </summary>
    private void RebuildOverviewBlocks()
    {
        OverviewBlocks.Clear();
        foreach (var block in Blocks.Where(block => CombinedTerritoryLayoutProvider.IsOverviewLine(block.LineId)))
        {
            OverviewBlocks.Add(block);
        }

        OnPropertyChanged(nameof(OverviewOccupiedBlockCount));
        OnPropertyChanged(nameof(IsRedLineLoaded));
        OnPropertyChanged(nameof(IsGreenLineLoaded));
        OnPropertyChanged(nameof(OverviewAvailabilityText));
    }

    /// <summary>
    /// Shows only the selected line's blocks; a selected block of another line is cleared.
    /// </summary>
    private void RebuildSelectedLineBlocks()
    {
        var lineId = SelectedLine?.LineId;

        SelectedLineBlocks.Clear();
        foreach (var block in Blocks.Where(block => lineId is not null && block.LineId == lineId))
        {
            SelectedLineBlocks.Add(block);
        }

        if (SelectedBlock is not null && !SelectedLineBlocks.Contains(SelectedBlock))
        {
            SelectedBlock = null;
        }

        OnPropertyChanged(nameof(OccupiedBlockCount));
    }

    private void RebuildDispatchQueue()
    {
        DispatchQueue.Clear();

        if (SelectedLine is not null)
        {
            // CTC keeps the queue ordered by departure time.
            foreach (var entry in _ctc.State.DispatchQueue.Where(entry => entry.LineId == SelectedLine.LineId))
            {
                DispatchQueue.Add(new DispatchQueueEntryViewModel(entry));
            }
        }

        OnPropertyChanged(nameof(QueuedTrainCount));
    }

    private void RebuildDispatchedTrains()
    {
        var selectedTrainId = SelectedDispatchedTrain?.TrainId;
        var selectedStopIndex = SelectedStop?.StopIndex;

        // Clearing the grid briefly deselects the train; that must not discard the edits.
        _isRebuildingDispatchedTrains = true;
        try
        {
            DispatchedTrains.Clear();

            var lineId = SelectedLine?.LineId;
            foreach (var train in _ctc.State.DispatchedTrains.Where(train => train.LineId == lineId))
            {
                DispatchedTrains.Add(new DispatchedTrainViewModel(train));
            }

            // Keep the dispatcher's selection (and unsaved edits) when the train is still listed.
            SelectedDispatchedTrain = DispatchedTrains.FirstOrDefault(train => train.TrainId == selectedTrainId);
            SelectedStop = selectedStopIndex is { } index ? SelectedDispatchedTrain?.Stops.ElementAtOrDefault(index) : null;
        }
        finally
        {
            _isRebuildingDispatchedTrains = false;
        }

        if (SelectedDispatchedTrain is null)
        {
            LoadEditedPlan();
        }
        else
        {
            SelectedStop ??= SelectedDispatchedTrain.Stops.FirstOrDefault();
        }

        OnPropertyChanged(nameof(DispatchedTrainCount));
    }

    private void RebuildDestinationBlocks()
    {
        DestinationBlockIds.Clear();

        foreach (var block in SelectedLine?.Blocks ?? Enumerable.Empty<CtcBlockState>())
        {
            DestinationBlockIds.Add(block.BlockId);
        }
    }

    private void RebuildLines()
    {
        string? selectedLineId = SelectedLine?.LineId;

        AvailableLines.Clear();

        foreach (var line in _ctc.State.Lines)
        {
            AvailableLines.Add(line);
        }

        // Try to preserve the currently selected line.
        SelectedLine = AvailableLines.FirstOrDefault(line => line.LineId == selectedLineId);

        // If there was no previous selection, automatically select the first imported line.
        SelectedLine ??= AvailableLines.FirstOrDefault();
    }
}
