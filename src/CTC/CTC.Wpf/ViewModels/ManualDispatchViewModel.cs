using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using CTC.Core.Dispatching;
using CTC.Core.Interfaces;
using CTC.Core.Models;
using CTC.Core.Scheduling;
using CTC.Wpf.Commands;
using TrainControl.Common.Utilities;
using TrainControl.Contracts.Enums;

namespace CTC.Wpf.ViewModels;

/// <summary>A block the dispatcher can pick in the Manual Dispatch form, e.g. "GREEN-9 — Edgebrook".</summary>
public sealed record ManualDispatchOption(string BlockId, string Label);

/// <summary>How the Manual Dispatch status line should be read (it is colored by it).</summary>
public enum ManualDispatchStatusKind
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>
/// Manual Dispatch tab: the dispatcher picks a train ID, a yard-entry starting block, a destination and a
/// requested arrival time for <see cref="Line"/> (always the main window's selected line), reviews CTC's
/// route preview and dispatches the train immediately.
/// </summary>
/// <remarks>
/// Presentation only. Every rule (train IDs, yard entries, start-block safety, routing, dwell, speed, the
/// shared clock) is applied by CTC.Core: the preview comes from <see cref="ICTCService.PreviewManualDispatch"/>
/// and the dispatch from <see cref="ICTCService.DispatchTrainManuallyAsync"/>, which revalidates everything.
/// The dispatch progress shown is read from the train's <see cref="DispatchedTrainState"/>, never assumed.
/// </remarks>
public sealed class ManualDispatchViewModel : ViewModelBase
{
    private const string TimeFormat = @"hh\:mm\:ss";

    private readonly ICTCService _ctc;
    private CtcLineState? _line;
    private string? _selectedTrainId;
    private string? _selectedStartBlockId;
    private string? _selectedDestinationBlockId;
    private string _requestedArrivalTimeText = string.Empty;
    private ManualDispatchPreview? _preview;
    private bool _isDispatching;
    private bool _isRebuilding;
    private long _previewSecond = -1;
    private string? _trackedTrainId;
    private string _dispatchStatus = "No train dispatched manually yet.";
    private ManualDispatchStatusKind _dispatchStatusKind = ManualDispatchStatusKind.Info;
    private string? _dispatchWarning;
    private bool _isSuspendedByReset;

    // Increased by Reset: a dispatch begun before a reset must not report into the reset form.
    private int _resetGeneration;

    public ManualDispatchViewModel(ICTCService ctc)
    {
        _ctc = ctc ?? throw new ArgumentNullException(nameof(ctc));
        DispatchTrainCommand = new AsyncRelayCommand(_ => DispatchTrainAsync(), _ => CanDispatch);
        Refresh();
    }

    /// <summary>
    /// The line trains are dispatched on: set by <see cref="MainWindowViewModel"/> from its Current Line, the
    /// single source of truth, so the form can never disagree with the territory map.
    /// </summary>
    public CtcLineState? Line
    {
        get => _line;
        set
        {
            if (SetProperty(ref _line, value))
            {
                OnPropertyChanged(nameof(LineName));
                RebuildLineOptions();
            }
        }
    }

    public string LineName => Line is null ? "No line selected" : string.IsNullOrWhiteSpace(Line.Name) ? Line.LineId : Line.Name;

    /// <summary>Train IDs free for a new train: not scheduled, queued, dispatched or awaiting placement on any line.</summary>
    public ObservableCollection<string> AvailableTrainIds { get; } = new ObservableCollection<string>();

    public string? SelectedTrainId
    {
        get => _selectedTrainId;
        set
        {
            if (SetProperty(ref _selectedTrainId, value) && !_isRebuilding)
            {
                UpdatePreview();
            }
        }
    }

    /// <summary>The selected line's yard entries, the only permitted starting blocks.</summary>
    public ObservableCollection<ManualDispatchOption> StartBlocks { get; } = new ObservableCollection<ManualDispatchOption>();

    public string? SelectedStartBlockId
    {
        get => _selectedStartBlockId;
        set
        {
            if (SetProperty(ref _selectedStartBlockId, value) && !_isRebuilding)
            {
                UpdatePreview();
            }
        }
    }

    /// <summary>Every block of the selected line, station blocks labelled with their station name.</summary>
    public ObservableCollection<ManualDispatchOption> Destinations { get; } = new ObservableCollection<ManualDispatchOption>();

    public string? SelectedDestinationBlockId
    {
        get => _selectedDestinationBlockId;
        set
        {
            if (SetProperty(ref _selectedDestinationBlockId, value) && !_isRebuilding)
            {
                UpdatePreview();
                SuggestArrivalTimeIfEmpty();
            }
        }
    }

    /// <summary>Requested arrival at the destination, as HH:mm:ss (the Schedule Builder's format).</summary>
    public string RequestedArrivalTimeText
    {
        get => _requestedArrivalTimeText;
        set
        {
            if (SetProperty(ref _requestedArrivalTimeText, value ?? string.Empty))
            {
                UpdatePreview();
            }
        }
    }

    /// <summary>Departure is always immediate: the shared simulation clock's time when Dispatch Train is pressed.</summary>
    public string DepartureTimeDisplay => _preview?.DepartureTime is { } departure
        ? $"Immediate (System Time now {departure.ToString(TimeFormat, CultureInfo.InvariantCulture)})"
        : "Immediate (simulation clock unavailable)";

    public bool IsStartBlockAvailable => _preview?.IsStartBlockAvailable ?? false;

    /// <summary>Live availability of the selected starting block, from CTC's start-block safety rule.</summary>
    public string StartBlockAvailability => _preview?.StartBlockStatus ?? "No starting block selected.";

    public bool IsRouteValid => _preview?.IsRouteValid ?? false;

    /// <summary>e.g. "GREEN-63 → GREEN-9 — Edgebrook".</summary>
    public string RouteSummary => _preview is { IsRouteValid: true } preview
        ? $"{preview.RouteBlockIds[0]} → {DestinationLabel(preview.RouteBlockIds[^1])}"
        : "--";

    public string RouteDistanceDisplay => _preview is { IsRouteValid: true } preview
        ? string.Format(CultureInfo.CurrentCulture, "{0:N0} ft ({1:F2} mi)", UnitConversion.MetersToFeet(preview.RouteDistanceMeters), UnitConversion.MetersToFeet(preview.RouteDistanceMeters) / 5280.0)
        : "--";

    public string BlockVisitsDisplay => _preview is { IsRouteValid: true } preview ? preview.BlockVisits.ToString(CultureInfo.CurrentCulture) : "--";

    public string MinimumTravelTimeDisplay => _preview?.MinimumTravelTime is { } time && _preview.MaxPermittedSpeedMetersPerSecond is { } max
        ? string.Format(CultureInfo.CurrentCulture, @"{0:hh\:mm\:ss} (at the {1:F1} mph permitted maximum)", time, UnitConversion.MetersPerSecondToMilesPerHour(max))
        : "--";

    public string SuggestedSpeedDisplay => _preview?.SuggestedSpeedMetersPerSecond is { } speed
        ? string.Format(CultureInfo.CurrentCulture, "{0:F1} mph", UnitConversion.MetersPerSecondToMilesPerHour(speed))
        : "--";

    public string DestinationDwellDisplay => _preview is { IsRouteValid: true } preview
        ? $"{DwellTimePolicy.FormatSeconds(preview.DestinationDwellTime)} s"
        : "--";

    /// <summary>Whether CTC found a legal route, and whether the dispatch is allowed right now.</summary>
    public string RouteValidityDisplay => _preview switch
    {
        null => "--",
        { IsRouteValid: false } => "No valid route",
        { CanDispatch: true } => "Valid route; ready to dispatch",
        _ => "Valid route; dispatch not allowed yet (see status)",
    };

    /// <summary>The arrival cannot be met within permitted speeds (the train would be given the permitted maximum); null otherwise.</summary>
    public string? TimingWarning => _preview?.TimingWarning;

    public bool HasTimingWarning => TimingWarning is not null;

    /// <summary>What is wrong with the form right now, or that it is ready; recomputed from CTC state as it changes.</summary>
    public string ValidationStatus => _preview switch
    {
        null => "Select a line.",
        { CanDispatch: true } preview => $"Ready: {TrainIds.DisplayName(preview.Request.TrainId)} from {preview.Request.StartBlockId} to {preview.Request.DestinationBlockId}, departing now.",
        { } preview => preview.Problem!,
    };

    public bool IsValid => _preview?.CanDispatch ?? false;

    /// <summary>Progress of the last manual dispatch, read from that train's actual CTC state (or why it was rejected).</summary>
    public string DispatchStatus
    {
        get => _dispatchStatus;
        private set => SetProperty(ref _dispatchStatus, value);
    }

    public ManualDispatchStatusKind DispatchStatusKind
    {
        get => _dispatchStatusKind;
        private set => SetProperty(ref _dispatchStatusKind, value);
    }

    /// <summary>True while a dispatch is being sent; the button is disabled meanwhile.</summary>
    public bool IsDispatching
    {
        get => _isDispatching;
        private set
        {
            if (SetProperty(ref _isDispatching, value))
            {
                OnPropertyChanged(nameof(CanDispatch));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    /// <summary>Every field is filled in and valid by CTC's current state, no dispatch is in flight and no reset suspends dispatching.</summary>
    public bool CanDispatch => !IsDispatching && IsValid && !IsSuspendedByReset;

    /// <summary>
    /// True while a system reset is requested or in progress (or the last one failed). Set by
    /// <see cref="MainWindowViewModel"/>; CTC.Core refuses such a dispatch anyway.
    /// </summary>
    public bool IsSuspendedByReset
    {
        get => _isSuspendedByReset;
        set
        {
            if (SetProperty(ref _isSuspendedByReset, value))
            {
                OnPropertyChanged(nameof(CanDispatch));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    /// <summary>
    /// Whole-system reset: the form forgets the previous run (tracked train, progress, warnings, route
    /// preview, chosen destination and arrival) and re-reads the now free train IDs. The line and its
    /// yard entries are kept.
    /// </summary>
    public void Reset()
    {
        _resetGeneration++;
        _trackedTrainId = null;
        _dispatchWarning = null;
        _isRebuilding = true;
        try
        {
            SelectedTrainId = null;
            SelectedDestinationBlockId = null;
            SelectedStartBlockId = StartBlocks.Count == 1 ? StartBlocks[0].BlockId : null;
        }
        finally
        {
            _isRebuilding = false;
        }

        _requestedArrivalTimeText = string.Empty;
        OnPropertyChanged(nameof(RequestedArrivalTimeText));
        SetStatus("System reset: no train dispatched manually in this run yet.", ManualDispatchStatusKind.Info);
        Refresh();
    }

    public ICommand DispatchTrainCommand { get; }

    /// <summary>Re-reads CTC state that the form depends on (called by the main window on every CTC state change).</summary>
    public void OnStateChanged(CtcStateChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);

        switch (e.Kind)
        {
            case CtcStateChangeKind.TrackLayout:
                RebuildLineOptions();
                break;

            case CtcStateChangeKind.Schedule:
            case CtcStateChangeKind.DispatchQueue:
            case CtcStateChangeKind.TrainDispatched:
            case CtcStateChangeKind.TrainRetired:
            case CtcStateChangeKind.SystemReset:
                RebuildTrainIds();
                UpdatePreview();
                break;

            case CtcStateChangeKind.SystemTime:
                // The preview's departure is "now"; refresh it once per displayed second, not every clock message.
                long second = (long)_ctc.State.SystemTime.TotalSeconds;
                if (second != _previewSecond)
                {
                    UpdatePreview();
                }

                break;

            case CtcStateChangeKind.BlockStatus:
            case CtcStateChangeKind.BlockStatusStale:
            case CtcStateChangeKind.MaintenanceRequest:
            case CtcStateChangeKind.RequestAcknowledged:
            case CtcStateChangeKind.OperatingMode:
            case CtcStateChangeKind.SystemResetStatus:
                UpdatePreview();
                break;
        }

        if (_trackedTrainId is not null && e.Kind != CtcStateChangeKind.SystemTime && (e.TrainId == _trackedTrainId || e.TrainId is null))
        {
            UpdateTrackedTrainStatus();
        }
    }

    /// <summary>Re-reads everything (e.g. after the clock connection changed).</summary>
    public void Refresh()
    {
        RebuildTrainIds();
        UpdatePreview();
    }

    private async Task DispatchTrainAsync()
    {
        if (!CanDispatch || BuildRequest() is not { } request)
        {
            return;
        }

        string trainName = TrainIds.DisplayName(request.TrainId);
        string? previouslyTracked = _trackedTrainId;
        int generation = _resetGeneration;
        IsDispatching = true;
        _dispatchWarning = null;
        _trackedTrainId = request.TrainId;
        SetStatus($"Dispatching {trainName} from {request.StartBlockId} to {request.DestinationBlockId}...", ManualDispatchStatusKind.Info);

        try
        {
            // CTC revalidates the mode, train ID, start block, destination, clock, arrival and route right now.
            var warning = await _ctc.DispatchTrainManuallyAsync(request);
            if (generation == _resetGeneration)
            {
                _dispatchWarning = warning;
                UpdateTrackedTrainStatus();
            }
        }
        catch (Exception ex)
        {
            // Nothing was dispatched (or a system reset removed it). Everything is caught because this runs
            // from an async void command; a reset meanwhile already reset the form, so it is left as it is.
            if (generation == _resetGeneration)
            {
                _trackedTrainId = previouslyTracked;
                SetStatus($"Dispatch rejected: {ex.Message}", ManualDispatchStatusKind.Error);
            }
        }
        finally
        {
            IsDispatching = false;
            Refresh();
        }
    }

    private ManualDispatchRequest? BuildRequest()
    {
        if (Line is null)
        {
            return null;
        }

        // Unparseable text becomes an invalid (negative) time, which CTC reports as such.
        var arrival = ScheduleTemplateConverter.TryParseTime(RequestedArrivalTimeText, out var parsed) ? parsed : TimeSpan.FromTicks(-1);
        return new ManualDispatchRequest(SelectedTrainId ?? string.Empty, Line.LineId, SelectedStartBlockId ?? string.Empty, SelectedDestinationBlockId ?? string.Empty, arrival);
    }

    private void UpdatePreview()
    {
        _previewSecond = (long)_ctc.State.SystemTime.TotalSeconds;
        _preview = BuildRequest() is { } request ? _ctc.PreviewManualDispatch(request) : null;

        OnPropertyChanged(nameof(DepartureTimeDisplay));
        OnPropertyChanged(nameof(IsStartBlockAvailable));
        OnPropertyChanged(nameof(StartBlockAvailability));
        OnPropertyChanged(nameof(IsRouteValid));
        OnPropertyChanged(nameof(RouteSummary));
        OnPropertyChanged(nameof(RouteDistanceDisplay));
        OnPropertyChanged(nameof(BlockVisitsDisplay));
        OnPropertyChanged(nameof(MinimumTravelTimeDisplay));
        OnPropertyChanged(nameof(SuggestedSpeedDisplay));
        OnPropertyChanged(nameof(DestinationDwellDisplay));
        OnPropertyChanged(nameof(RouteValidityDisplay));
        OnPropertyChanged(nameof(TimingWarning));
        OnPropertyChanged(nameof(HasTimingWarning));
        OnPropertyChanged(nameof(ValidationStatus));
        OnPropertyChanged(nameof(IsValid));
        OnPropertyChanged(nameof(CanDispatch));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Proposes an arrival the train can meet (minimum travel time plus a margin, on the next whole minute) when none is entered.</summary>
    private void SuggestArrivalTimeIfEmpty()
    {
        if (RequestedArrivalTimeText.Length > 0 || _preview?.MinimumTravelTime is not { } minimum || _preview.DepartureTime is not { } departure)
        {
            return;
        }

        var earliest = departure + TimeSpan.FromSeconds(minimum.TotalSeconds * 1.25);
        var suggested = TimeSpan.FromMinutes(Math.Ceiling(earliest.TotalMinutes));
        if (suggested < TimeSpan.FromDays(1))
        {
            RequestedArrivalTimeText = suggested.ToString(TimeFormat, CultureInfo.InvariantCulture);
        }
    }

    private void RebuildLineOptions()
    {
        _isRebuilding = true;
        try
        {
            string? start = SelectedStartBlockId;
            string? destination = SelectedDestinationBlockId;

            StartBlocks.Clear();
            Destinations.Clear();
            if (Line is not null)
            {
                foreach (var entry in YardEntries.For(Line))
                {
                    StartBlocks.Add(new ManualDispatchOption(entry.BlockId, YardEntries.Label(entry)));
                }

                foreach (var block in Line.Blocks)
                {
                    Destinations.Add(new ManualDispatchOption(block.BlockId, DestinationLabel(block)));
                }
            }

            // A single permitted start is selected for convenience; with several the dispatcher chooses.
            SelectedStartBlockId = StartBlocks.Any(option => option.BlockId == start) ? start
                : StartBlocks.Count == 1 ? StartBlocks[0].BlockId
                : null;
            SelectedDestinationBlockId = Destinations.Any(option => option.BlockId == destination) ? destination : null;
            RebuildTrainIds();
        }
        finally
        {
            _isRebuilding = false;
        }

        UpdatePreview();
    }

    private void RebuildTrainIds()
    {
        bool wasRebuilding = _isRebuilding;
        _isRebuilding = true;
        try
        {
            string? selected = SelectedTrainId;
            var available = TrainIds.AvailableIds(_ctc.State);
            if (!available.SequenceEqual(AvailableTrainIds))
            {
                AvailableTrainIds.Clear();
                foreach (string id in available)
                {
                    AvailableTrainIds.Add(id);
                }
            }

            SelectedTrainId = selected is not null && AvailableTrainIds.Contains(selected) ? selected : AvailableTrainIds.FirstOrDefault();
        }
        finally
        {
            _isRebuilding = wasRebuilding;
        }
    }

    private void UpdateTrackedTrainStatus()
    {
        if (_trackedTrainId is null || IsDispatching && _ctc.State.FindDispatchedTrain(_trackedTrainId) is null)
        {
            return;
        }

        if (_ctc.State.FindDispatchedTrain(_trackedTrainId) is not { } train)
        {
            SetStatus($"{TrainIds.DisplayName(_trackedTrainId)} is no longer dispatched (system reset).", ManualDispatchStatusKind.Info);
            _trackedTrainId = null;
            return;
        }

        var (text, kind) = DescribeProgress(train);
        if (_dispatchWarning is not null && train.ReleaseStatus == TrainReleaseStatus.AwaitingPlacement)
        {
            text += $" Warning: {_dispatchWarning}";
            kind = kind == ManualDispatchStatusKind.Error ? kind : ManualDispatchStatusKind.Warning;
        }

        SetStatus(text, kind);
    }

    /// <summary>What CTC actually knows about the train's physical dispatch and movement authorization.</summary>
    internal static (string Text, ManualDispatchStatusKind Kind) DescribeProgress(DispatchedTrainState train)
    {
        string name = TrainIds.DisplayName(train.TrainId);
        if (train.ReleaseStatus == TrainReleaseStatus.DetectedOnTrack)
        {
            string start = train.DispatchRequest?.Plan.StartBlockId ?? train.ActiveRouteBlockIds.FirstOrDefault() ?? train.CurrentBlockId;
            string wayside = new DispatchedTrainViewModel(train).WaysideStatus;
            return ($"{name} successfully placed: detected at {start} (inferred from occupancy); now at {train.CurrentBlockId}. Movement request: {wayside}.", ManualDispatchStatusKind.Success);
        }

        if (train.DispatchRequest is not { } dispatch)
        {
            return ($"{name} registered for dispatch; sending its physical dispatch to the Track Controller...", ManualDispatchStatusKind.Info);
        }

        return dispatch switch
        {
            { Stage: TrainDispatchStage.Rejected, IsRetryable: false } =>
                ($"Dispatch rejected by the {dispatch.StageReportedBy}: {dispatch.StageDetail}", ManualDispatchStatusKind.Error),
            { Stage: TrainDispatchStage.Rejected } =>
                ($"Dispatch refused for now by the {dispatch.StageReportedBy} ({dispatch.StageDetail}); CTC retries automatically.", ManualDispatchStatusKind.Warning),
            { Delivery: MovementRequestDelivery.Failed, Stage: null } =>
                ($"Dispatch request could not be delivered to the Track Controller ({dispatch.DeliveryError}); CTC keeps it and retries automatically.", ManualDispatchStatusKind.Warning),
            { Delivery: MovementRequestDelivery.NotSent } =>
                ($"{name} registered for dispatch; its physical dispatch has not been sent yet.", ManualDispatchStatusKind.Info),
            _ => ($"Dispatch request sent; awaiting physical placement of {name} at {dispatch.Plan.StartBlockId} ({TrainDispatchCoordinator.DescribeStage(dispatch)}).", ManualDispatchStatusKind.Info),
        };
    }

    private void SetStatus(string text, ManualDispatchStatusKind kind)
    {
        DispatchStatus = text;
        DispatchStatusKind = kind;
    }

    private string DestinationLabel(string blockId) =>
        Line?.Blocks.FirstOrDefault(block => block.BlockId == blockId) is { } block ? DestinationLabel(block) : blockId;

    /// <summary>"GREEN-9 — Edgebrook" for a station block, otherwise just the block ID.</summary>
    internal static string DestinationLabel(CtcBlockState block) =>
        string.IsNullOrWhiteSpace(block.StationName) ? block.BlockId : $"{block.BlockId} — {block.StationName}";
}
