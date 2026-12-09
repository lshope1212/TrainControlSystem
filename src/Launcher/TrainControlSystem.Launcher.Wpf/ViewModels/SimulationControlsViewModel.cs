using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using TrainControl.Common.Timing;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;
using TrainControlSystem.Launcher.Wpf.Commands;
using TrainControlSystem.Launcher.Wpf.Services;

namespace TrainControlSystem.Launcher.Wpf.ViewModels;

/// <summary>
/// Run / Pause / speed / Reset Clock / Reset System for the shared simulation clock this Launcher hosts,
/// shared by the Launcher window and the Presentation Mode bar, so the simulation can be paused from
/// whichever module is on screen. Requests go through <see cref="SimulationClockHost.RequestControl"/>: the
/// same validated path as the CTC's clock requests, so the CTC and the Launcher always show the same state.
/// </summary>
public sealed class SimulationControlsViewModel : ViewModelBase
{
    private readonly SimulationClockHost _clockHost;
    private readonly Dispatcher _dispatcher;
    private readonly Func<string, bool> _confirm;
    private SimulationClockState _clockState;
    private SystemResetStatus? _resetStatus;
    private bool _wasHostingClock;
    private string _lastRefusal = string.Empty;

    /// <param name="confirm">Asks the user to confirm a reset; a dialog by default (tests substitute it).</param>
    public SimulationControlsViewModel(SimulationClockHost clockHost, Dispatcher dispatcher, Func<string, bool>? confirm = null)
    {
        _clockHost = clockHost ?? throw new ArgumentNullException(nameof(clockHost));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _confirm = confirm ?? ConfirmWithDialog;
        _clockState = clockHost.Current;

        // Clock events arrive on background threads.
        clockHost.StatePublished += (_, state) => _dispatcher.BeginInvoke(() => Apply(state, clockHost.SystemReset));

        RunCommand = new RelayCommand(_ => Send(SimulationClockCommand.Run), _ => CanControl && ClockState.IsPaused);
        // Pause is accepted at any time, also during a system reset (the clock host enforces the same rule).
        PauseCommand = new RelayCommand(_ => Send(SimulationClockCommand.Pause), _ => _clockHost.IsHostingClock && !ClockState.IsPaused);
        ResetClockCommand = new RelayCommand(_ => ResetClock(), _ => CanControl);
        ResetSystemCommand = new RelayCommand(_ => ResetSystem(), _ => CanControl);
    }

    public ICommand RunCommand { get; }

    public ICommand PauseCommand { get; }

    /// <summary>Back to the configured start time, paused, 1x (the clock only; module state is kept).</summary>
    public ICommand ResetClockCommand { get; }

    /// <summary>Whole-system reset: every module returns to its start-up state, then the clock does.</summary>
    public ICommand ResetSystemCommand { get; }

    /// <summary>Same choices as the CTC Office's clock panel.</summary>
    public IReadOnlyList<double> SpeedOptions { get; } = new[] { 1.0, 2.0, 5.0, 10.0 };

    /// <summary>The clock's actual speed; choosing another value sends a SetSpeed request.</summary>
    public double SelectedSpeed
    {
        get => ClockState.SpeedMultiplier;
        set
        {
            if (Math.Abs(value - ClockState.SpeedMultiplier) < 1e-9)
            {
                return;
            }

            Send(SimulationClockCommand.SetSpeed, speed: value);

            // Show the authoritative speed again if the request was refused (e.g. during a reset).
            _dispatcher.BeginInvoke(() => OnPropertyChanged(nameof(SelectedSpeed)));
        }
    }

    public SimulationClockState ClockState
    {
        get => _clockState;
        private set
        {
            if (SetProperty(ref _clockState, value))
            {
                OnPropertyChanged(nameof(SystemTimeDisplay));
                OnPropertyChanged(nameof(StatusDisplay));
                OnPropertyChanged(nameof(IsRunning));
                OnPropertyChanged(nameof(SelectedSpeed));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string SystemTimeDisplay => ClockState.SystemTime.ToString(@"hh\:mm\:ss");

    public bool IsRunning => !ClockState.IsPaused;

    public bool IsSystemResetInProgress => _resetStatus?.Stage == SystemResetStage.InProgress;

    /// <summary>"Running", "Paused", "Resetting…" or "No clock" (another Launcher owns the clock).</summary>
    public string StatusDisplay =>
        !_clockHost.IsHostingClock ? "No clock"
        : IsSystemResetInProgress ? "Resetting…"
        : ClockState.IsPaused ? "Paused"
        : "Running";

    /// <summary>Why the last request was refused; empty when it was applied.</summary>
    public string LastRefusal
    {
        get => _lastRefusal;
        private set => SetProperty(ref _lastRefusal, value);
    }

    private bool CanControl => _clockHost.IsHostingClock && !IsSystemResetInProgress;

    private void ResetClock()
    {
        var start = ClockState.StartTime.ToString(@"hh\:mm\:ss");
        if (_confirm($"Reset the simulation clock to its start time ({start}), paused, 1x?\n\n"
            + "Trains, schedules and module states are NOT reset (use Reset System for that)."))
        {
            Send(SimulationClockCommand.Reset);
        }
    }

    private void ResetSystem()
    {
        if (_confirm("Reset the WHOLE system?\n\nEvery module returns to its start-up state (no trains, schedules, "
            + "requests or failures), then the clock returns to its start time, paused."))
        {
            Send(SimulationClockCommand.ResetSystem);
        }
    }

    private void Send(SimulationClockCommand command, double? speed = null)
    {
        string? refused = _clockHost.RequestControl(new SimulationTimeControlMessage { Command = command, SpeedMultiplier = speed });
        LastRefusal = refused is null ? string.Empty : $"{command} refused: {refused}";
    }

    private void Apply(SimulationClockState state, SystemResetStatus? reset)
    {
        bool resetChanged = _resetStatus?.Stage != reset?.Stage || _resetStatus?.ResetId != reset?.ResetId;
        bool hostingChanged = _wasHostingClock != _clockHost.IsHostingClock;
        _wasHostingClock = _clockHost.IsHostingClock;
        _resetStatus = reset;
        ClockState = state;
        if (resetChanged || hostingChanged)
        {
            OnPropertyChanged(nameof(IsSystemResetInProgress));
            OnPropertyChanged(nameof(StatusDisplay));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// Owned by the active Launcher window (the Presentation Mode bar is always on top), so the question is
    /// never hidden behind a module window.
    /// </summary>
    private static bool ConfirmWithDialog(string question)
    {
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive)
            ?? Application.Current?.MainWindow;
        var answer = owner is null
            ? MessageBox.Show(question, "Train Control System", MessageBoxButton.OKCancel, MessageBoxImage.Warning)
            : MessageBox.Show(owner, question, "Train Control System", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        return answer == MessageBoxResult.OK;
    }
}
