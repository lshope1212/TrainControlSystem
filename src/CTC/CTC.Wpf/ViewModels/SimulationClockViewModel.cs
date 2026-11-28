using System.Globalization;
using System.Windows.Input;
using System.Windows.Threading;
using CTC.Core.Scheduling;
using CTC.Wpf.Commands;
using CTC.Wpf.Services;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace CTC.Wpf.ViewModels;

/// <summary>How the clock controls' status line should be read (it is colored by it).</summary>
public enum ClockStatusKind
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>
/// The dispatcher's simulation-clock controls. CTC is the only module allowed to control the
/// shared clock, but it does not own it: every button sends a
/// <see cref="SimulationTimeControlMessage"/> request, and everything displayed here comes from
/// the authoritative <see cref="SystemTimeMessage"/> the clock distributes afterwards
/// (<see cref="ApplyClockState"/>), never from what was requested.
/// </summary>
/// <remarks>
/// <para>
/// Three times are kept apart: the live simulation time (shown by the main window), the configured
/// start time the clock reports (<see cref="StartTimeDisplay"/>: where Reset Clock and Reset System
/// return to), and the editable <see cref="EditedTime"/>. Live updates never overwrite what the
/// dispatcher is typing; the field follows the clock only when the clock confirms a Set Time, a Reset
/// Clock or a completed system reset.
/// </para>
/// <para>
/// Set Time sends <see cref="SimulationClockCommand.ConfigureStartTime"/>: the time becomes the start
/// time for the rest of the session and the clock moves to it, keeping its speed and paused state.
/// </para>
/// <para>
/// While a system reset is requested or in progress, Run, Set Time, speed changes, Reset Clock and a
/// second Reset System are disabled; they are enabled again when the reset completes or fails.
/// </para>
/// </remarks>
public sealed class SimulationClockViewModel : ViewModelBase
{
    private const string TimeFormat = @"hh\:mm\:ss";

    /// <summary>No clock state for this long means the clock (Launcher) is not running.</summary>
    private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(2);

    /// <summary>A delivered Reset System request the clock has not started within this time was not accepted.</summary>
    private static readonly TimeSpan ResetStartTimeout = TimeSpan.FromSeconds(5);

    private readonly ISimulationClockControlSender _sender;
    private readonly Func<bool> _confirmSystemReset;
    private SystemTimeMessage? _state;
    private DateTime _lastReceivedUtc;
    private bool _isClockConnected;
    private string _editedTime = "12:00:00";
    private bool _isEditedTimeFromClock = true;
    private string _controlStatus = "Waiting for the simulation clock.";
    private ClockStatusKind _controlStatusKind = ClockStatusKind.Info;

    // A clock change CTC requested and waits for the clock to confirm (TimelineVersion moves past it).
    private PendingTimeChange? _pendingTimeChange;

    // Reset System was delivered; the clock has not reported that reset yet.
    private DateTime? _resetRequestedAtUtc;
    private long? _resetIdBeforeRequest;
    private SystemResetStatus? _resetStatus;
    private bool _isAwaitingFreshTrackFeedback;

    public SimulationClockViewModel(ISimulationClockControlSender sender)
        : this(sender, null)
    {
    }

    /// <param name="confirmSystemReset">Asks the dispatcher to confirm Reset System; a dialog by default (tests answer directly).</param>
    public SimulationClockViewModel(ISimulationClockControlSender sender, Func<bool>? confirmSystemReset)
    {
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _confirmSystemReset = confirmSystemReset ?? ConfirmWithDialog;

        ResumeSimulationCommand = new AsyncRelayCommand(
            _ => RequestAsync(new SimulationTimeControlMessage { Command = SimulationClockCommand.Run }, "run"),
            _ => IsSimulationPaused && !IsSystemResetBusy);
        PauseSimulationCommand = new AsyncRelayCommand(
            _ => RequestAsync(new SimulationTimeControlMessage { Command = SimulationClockCommand.Pause }, "pause"),
            _ => IsClockConnected && !IsSimulationPaused);
        SetSimulationSpeedCommand = new AsyncRelayCommand(SetSpeedAsync, _ => !IsSystemResetBusy);
        SetSimulationTimeCommand = new AsyncRelayCommand(_ => SetTimeAsync(), _ => !IsSystemResetBusy);
        ResetSimulationTimeCommand = new AsyncRelayCommand(_ => ResetClockAsync(), _ => !IsSystemResetBusy);
        ResetSystemCommand = new AsyncRelayCommand(_ => ResetSystemAsync(), _ => !IsSystemResetBusy);

        // Only notices that clock updates stopped arriving (and that a reset request went unanswered);
        // it never advances any time itself.
        var connectionCheck = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        connectionCheck.Tick += (_, _) => CheckTimeouts(DateTime.UtcNow);
        connectionCheck.Start();
    }

    /// <summary>Speeds offered to the dispatcher (the clock supports 1x..10x).</summary>
    public IReadOnlyList<double> SpeedOptions { get; } = new[] { 1.0, 2.0, 5.0, 10.0 };

    /// <summary>True while authoritative clock state is arriving.</summary>
    public bool IsClockConnected
    {
        get => _isClockConnected;
        private set
        {
            if (SetProperty(ref _isClockConnected, value))
            {
                OnPropertyChanged(nameof(ClockStatusDisplay));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    /// <summary>Paused as last reported by the clock; also true before any state has arrived.</summary>
    public bool IsSimulationPaused => _state?.IsPaused ?? true;

    public double? SimulationSpeed => _state?.SpeedMultiplier;

    public string SimulationSpeedDisplay => _state is null ? "--" : $"{_state.SpeedMultiplier:0.#}x";

    public string ClockStatusDisplay =>
        !IsClockConnected ? "Clock not connected"
        : IsSystemResetInProgress ? "Resetting"
        : IsSimulationPaused ? "Paused"
        : "Running";

    /// <summary>The configured start time the clock reports (where Reset Clock and Reset System return to).</summary>
    public TimeSpan? StartTime => _state?.StartTime;

    public string StartTimeDisplay => StartTime is { } start ? $"Start {start.ToString(TimeFormat, CultureInfo.InvariantCulture)}" : "Start --";

    /// <summary>Time for <see cref="SetSimulationTimeCommand"/>, typed as HH:mm:ss.</summary>
    public string EditedTime
    {
        get => _editedTime;
        set
        {
            if (SetProperty(ref _editedTime, value ?? string.Empty))
            {
                _isEditedTimeFromClock = false;
            }
        }
    }

    /// <summary>Outcome of the latest clock request: sent, confirmed by the clock, rejected or failed.</summary>
    public string ControlStatus
    {
        get => _controlStatus;
        private set => SetProperty(ref _controlStatus, value);
    }

    public ClockStatusKind ControlStatusKind
    {
        get => _controlStatusKind;
        private set => SetProperty(ref _controlStatusKind, value);
    }

    /// <summary>The latest whole-system reset the clock reported; null before any.</summary>
    public SystemResetStatus? SystemReset => _resetStatus;

    /// <summary>The clock reports a whole-system reset in progress.</summary>
    public bool IsSystemResetInProgress => _resetStatus?.Stage == SystemResetStage.InProgress;

    /// <summary>A reset is in progress or was just requested: the clock controls that would conflict with it are disabled.</summary>
    public bool IsSystemResetBusy => IsSystemResetInProgress || _resetRequestedAtUtc is not null;

    /// <summary>One line on the reset's progress or outcome; empty when there is nothing to report.</summary>
    public string SystemResetStatusDisplay
    {
        get
        {
            if (_resetRequestedAtUtc is not null && !IsSystemResetInProgress)
            {
                return "System reset requested; waiting for the clock to start it...";
            }

            return _resetStatus switch
            {
                null => string.Empty,
                { Stage: SystemResetStage.InProgress } status => $"System reset in progress. {status.Detail}",
                { Stage: SystemResetStage.Failed } status => $"System reset FAILED ({(status.Participant.Length > 0 ? status.Participant : "unknown module")}): {status.Detail}",
                _ when _isAwaitingFreshTrackFeedback => "System reset complete. Waiting for fresh track feedback...",
                _ => "System reset complete.",
            };
        }
    }

    public ClockStatusKind SystemResetStatusKind => _resetStatus?.Stage switch
    {
        SystemResetStage.Failed => ClockStatusKind.Error,
        SystemResetStage.InProgress => ClockStatusKind.Warning,
        SystemResetStage.Completed when _isAwaitingFreshTrackFeedback => ClockStatusKind.Warning,
        SystemResetStage.Completed => ClockStatusKind.Success,
        _ => _resetRequestedAtUtc is null ? ClockStatusKind.Info : ClockStatusKind.Warning,
    };

    public ICommand ResumeSimulationCommand { get; }

    public ICommand PauseSimulationCommand { get; }

    /// <summary>Parameter: the requested speed multiplier (e.g. "5").</summary>
    public ICommand SetSimulationSpeedCommand { get; }

    /// <summary>Makes <see cref="EditedTime"/> the configured start time and moves the clock to it.</summary>
    public ICommand SetSimulationTimeCommand { get; }

    /// <summary>Reset Clock: back to the configured start time, paused, 1x (the modules are not reset).</summary>
    public ICommand ResetSimulationTimeCommand { get; }

    /// <summary>Whole-system reset (clock + every module back to its startup state), after confirmation.</summary>
    public ICommand ResetSystemCommand { get; }

    /// <summary>Whether CTC still waits for post-reset Track Controller feedback (set by the main window).</summary>
    public void SetAwaitingFreshTrackFeedback(bool awaiting)
    {
        if (_isAwaitingFreshTrackFeedback != awaiting)
        {
            _isAwaitingFreshTrackFeedback = awaiting;
            OnResetPropertiesChanged();
        }
    }

    /// <summary>Adopts the clock's authoritative state. Called on the UI thread for every accepted SystemTimeMessage.</summary>
    public void ApplyClockState(SystemTimeMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        bool wasPaused = IsSimulationPaused;
        var previousStart = _state?.StartTime;
        _state = message;
        _lastReceivedUtc = DateTime.UtcNow;
        IsClockConnected = true;

        OnPropertyChanged(nameof(SimulationSpeed));
        OnPropertyChanged(nameof(SimulationSpeedDisplay));
        if (previousStart != message.StartTime)
        {
            OnPropertyChanged(nameof(StartTime));
            OnPropertyChanged(nameof(StartTimeDisplay));
        }

        if (wasPaused != IsSimulationPaused)
        {
            OnPropertyChanged(nameof(IsSimulationPaused));
            OnPropertyChanged(nameof(ClockStatusDisplay));
            CommandManager.InvalidateRequerySuggested();
        }

        // Until the dispatcher types something, the field shows the clock's start time.
        if (_isEditedTimeFromClock && message.StartTime is { } start)
        {
            ShowTimeInEditor(start);
        }

        ConfirmPendingTimeChange(message);
        ApplyResetStatus(message.SystemReset);
    }

    private void ConfirmPendingTimeChange(SystemTimeMessage message)
    {
        if (_pendingTimeChange is not { } pending || message.TimelineVersion <= pending.TimelineVersionBefore)
        {
            return;
        }

        _pendingTimeChange = null;
        string time = message.SystemTime.ToString(TimeFormat, CultureInfo.InvariantCulture);
        string start = (message.StartTime ?? message.SystemTime).ToString(TimeFormat, CultureInfo.InvariantCulture);
        ShowTimeInEditor(message.StartTime ?? message.SystemTime);
        if (pending.IsReset)
        {
            SetStatus($"Clock reset confirmed: {time}, paused, {message.SpeedMultiplier:0.#}x.", ClockStatusKind.Success);
        }
        else if (message.SystemTime == pending.Requested)
        {
            SetStatus($"Time change confirmed: the clock is at {time}, now the start time (Reset Clock and Reset System return to {start}).", ClockStatusKind.Success);
        }
        else
        {
            // Another clock change overtook this one; show what the clock actually did.
            SetStatus($"The clock reports {time} (start time {start}), not the requested {pending.Requested.ToString(TimeFormat, CultureInfo.InvariantCulture)}.", ClockStatusKind.Warning);
        }
    }

    private void ApplyResetStatus(SystemResetStatus? status)
    {
        if (status is null)
        {
            return;
        }

        var previous = _resetStatus;
        bool isNewReset = previous is null || previous.ResetId != status.ResetId;
        bool changed = isNewReset || previous!.Stage != status.Stage || previous.Detail != status.Detail || previous.Participant != status.Participant;
        if (_resetRequestedAtUtc is not null && status.ResetId != _resetIdBeforeRequest)
        {
            // The reset CTC asked for has started (or already finished).
            _resetRequestedAtUtc = null;
            changed = true;
        }

        if (!changed)
        {
            return;
        }

        _resetStatus = status;
        if (status.Stage == SystemResetStage.Completed && (isNewReset || previous!.Stage != SystemResetStage.Completed) && _state?.StartTime is { } start)
        {
            // The clock is back at its start time: the field shows it again.
            ShowTimeInEditor(start);
        }

        OnResetPropertiesChanged();
    }

    private void OnResetPropertiesChanged()
    {
        OnPropertyChanged(nameof(SystemReset));
        OnPropertyChanged(nameof(IsSystemResetInProgress));
        OnPropertyChanged(nameof(IsSystemResetBusy));
        OnPropertyChanged(nameof(SystemResetStatusDisplay));
        OnPropertyChanged(nameof(SystemResetStatusKind));
        OnPropertyChanged(nameof(ClockStatusDisplay));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Connection loss and unanswered reset requests (public for tests; the 1 s timer calls it).</summary>
    public void CheckTimeouts(DateTime nowUtc)
    {
        IsClockConnected = _state is not null && nowUtc - _lastReceivedUtc < ConnectionTimeout;

        if (_resetRequestedAtUtc is { } requested && nowUtc - requested > ResetStartTimeout)
        {
            _resetRequestedAtUtc = null;
            SetStatus("The clock did not start the system reset. Check that the Launcher is running, then press Reset System again.", ClockStatusKind.Error);
            OnResetPropertiesChanged();
        }
    }

    private Task ResetSystemAsync()
    {
        if (!_confirmSystemReset())
        {
            return Task.CompletedTask;
        }

        return RequestSystemResetAsync();
    }

    private async Task RequestSystemResetAsync()
    {
        try
        {
            await _sender.SendAsync(new SimulationTimeControlMessage { Command = SimulationClockCommand.ResetSystem });
        }
        catch (Exception ex)
        {
            // Everything is caught because this runs from an async void command and must never crash the UI.
            SetStatus($"Unable to request the system reset (clock unavailable): {ex.Message}", ClockStatusKind.Error);
            return;
        }

        // Delivered only: the clock reports the reset (in progress, then completed or failed) itself.
        _resetIdBeforeRequest = _resetStatus?.ResetId;
        _resetRequestedAtUtc = DateTime.UtcNow;
        SetStatus("System reset requested.", ClockStatusKind.Info);
        OnResetPropertiesChanged();
    }

    private static bool ConfirmWithDialog()
    {
        var answer = System.Windows.MessageBox.Show(
            "Reset the WHOLE system?\n\nThe clock pauses and every module returns to its startup state: all trains " +
            "(including trains awaiting placement) are removed, the schedule and dispatch queue are cleared, and all " +
            "requests, closures and failures are cleared. The track layout, PLC programs and hardware setup are kept.\n\n" +
            "When every module has confirmed, the clock returns to its start time, paused at 1x.",
            "Reset system", System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning);
        return answer == System.Windows.MessageBoxResult.OK;
    }

    private Task SetSpeedAsync(object? parameter)
    {
        double speed;
        try
        {
            speed = Convert.ToDouble(parameter, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException)
        {
            SetStatus("Choose a simulation speed.", ClockStatusKind.Warning);
            return Task.CompletedTask;
        }

        return RequestAsync(new SimulationTimeControlMessage { Command = SimulationClockCommand.SetSpeed, SpeedMultiplier = speed }, $"speed {speed:0.#}x");
    }

    private async Task SetTimeAsync()
    {
        if (!ScheduleTemplateConverter.TryParseTime(EditedTime, out var time) || time >= TimeSpan.FromDays(1))
        {
            SetStatus($"Invalid time '{EditedTime}': enter the simulation time as {ScheduleTemplateConverter.TimeFormat} (00:00:00 to 23:59:59). Nothing was changed.", ClockStatusKind.Error);
            return;
        }

        string text = time.ToString(TimeFormat, CultureInfo.InvariantCulture);
        var pending = new PendingTimeChange(time, _state?.TimelineVersion ?? 0, IsReset: false);
        if (await RequestAsync(new SimulationTimeControlMessage { Command = SimulationClockCommand.ConfigureStartTime, SystemTime = time }, $"time {text}"))
        {
            _pendingTimeChange = pending;
            SetStatus($"Time change to {text} requested; waiting for the clock to confirm.", ClockStatusKind.Info);
        }
    }

    private async Task ResetClockAsync()
    {
        var pending = new PendingTimeChange(_state?.StartTime ?? TimeSpan.Zero, _state?.TimelineVersion ?? 0, IsReset: true);
        if (await RequestAsync(new SimulationTimeControlMessage { Command = SimulationClockCommand.Reset }, "clock reset"))
        {
            _pendingTimeChange = pending;
            SetStatus("Clock reset requested; waiting for the clock to confirm.", ClockStatusKind.Info);
        }
    }

    /// <returns>True when the request reached the clock (which is not yet its confirmation).</returns>
    private async Task<bool> RequestAsync(SimulationTimeControlMessage request, string description)
    {
        try
        {
            await _sender.SendAsync(request);

            // Only the request was delivered; the displayed state changes when the clock reports it.
            SetStatus($"Requested {description}.", ClockStatusKind.Info);
            return true;
        }
        catch (Exception ex)
        {
            // Everything is caught because this runs from an async void command and must never crash the UI.
            SetStatus($"Unable to request {description} (clock unavailable): {ex.Message}", ClockStatusKind.Error);
            return false;
        }
    }

    private void ShowTimeInEditor(TimeSpan time)
    {
        string text = time.ToString(TimeFormat, CultureInfo.InvariantCulture);
        if (_editedTime != text)
        {
            _editedTime = text;
            OnPropertyChanged(nameof(EditedTime));
        }

        _isEditedTimeFromClock = true;
    }

    private void SetStatus(string text, ClockStatusKind kind)
    {
        ControlStatus = text;
        ControlStatusKind = kind;
    }

    private sealed record PendingTimeChange(TimeSpan Requested, long TimelineVersionBefore, bool IsReset);
}
