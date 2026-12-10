using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using System.Windows.Threading;
using TrainControl.Common.Timing;
using TrainControlSystem.Launcher.Wpf.Commands;
using TrainControlSystem.Launcher.Wpf.Models;
using TrainControlSystem.Launcher.Wpf.Services;

namespace TrainControlSystem.Launcher.Wpf.ViewModels;

/// <summary>
/// View model for the central launcher window. Holds the list of subsystem
/// applications and delegates all process work to <see cref="ModuleLauncherService"/>.
/// It also shows the shared simulation clock hosted by this process and, through
/// <see cref="Simulation"/>, runs, pauses, speeds up and resets it (the same controls appear on the
/// Presentation Mode bar). The CTC Office keeps its own clock controls; both act on the one clock.
/// </summary>
public class MainWindowViewModel : ViewModelBase
{
    /// <summary>
    /// Passed to the Train Controller when the launcher starts it: integrated operation opens only its
    /// production (Driver / Engineer) window, not its Test UI. Run on its own, it still opens both.
    /// </summary>
    public const string NoTestUiArgument = "--no-test-ui";

    private readonly ModuleLauncherService _launcher;
    private readonly Dispatcher _dispatcher;
    private SimulationClockState _clockState;
    private string _clockNotice = string.Empty;
    private string _statusMessage = "Ready. Select Launch All Modules to start the system.";
    private bool _statusIsError;

    public MainWindowViewModel(
        ModuleLauncherService launcher, SimulationClockHost clockHost, Dispatcher dispatcher,
        IModuleWindowManager windowManager)
    {
        ArgumentNullException.ThrowIfNull(windowManager);
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        ArgumentNullException.ThrowIfNull(clockHost);
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _launcher.ModuleExited += OnModuleExited;

        _clockState = clockHost.Current;
        ClockDelivery = new ObservableCollection<ClockDeliveryRow>(
            clockHost.SubscriberNames.Select(name => new ClockDeliveryRow(name, "waiting")));

        // Clock events arrive on background threads.
        clockHost.StatePublished += (_, state) => _dispatcher.BeginInvoke(() => ClockState = state);
        clockHost.DeliveryStatusChanged += (_, status) => _dispatcher.BeginInvoke(() => ApplyDelivery(status));
        clockHost.StatusReported += (_, notice) => _dispatcher.BeginInvoke(() => ClockNotice = notice);

        // The five production subsystems, and only these: Launch All never starts a Test UI or other
        // development tool. Launch order is the list order.
        Modules = new ObservableCollection<ModuleInfo>
        {
            new()
            {
                Name = "Train Model",
                Description = "Train physics, passengers and on-board systems",
                ExecutableName = "TrainModel.Wpf.exe",
                ProjectDirectory = "src/TrainModel/TrainModel.Wpf"
            },
            new()
            {
                Name = "Track Model",
                Description = "Track layout, occupancy, stations and ticket sales",
                ExecutableName = "TrackModel.Wpf.exe",
                ProjectDirectory = "src/TrackModel/TrackModel.Wpf"
            },
            new()
            {
                Name = "Train Controller",
                Description = "Automatic and manual train control",
                ExecutableName = "TrainController.Wpf.exe",
                ProjectDirectory = "src/TrainController/TrainController.Wpf",
                Arguments = NoTestUiArgument
            },
            new()
            {
                Name = "Track Controller",
                Description = "Wayside safety logic, switches, signals and crossings",
                ExecutableName = "TrackController.Wpf.exe",
                ProjectDirectory = "src/TrackController/TrackController.Wpf"
            },
            new()
            {
                Name = "CTC Office",
                NavigationLabel = "CTC",
                Description = "Dispatching, scheduling and simulation-time control",
                ExecutableName = "CTC.Wpf.exe",
                ProjectDirectory = "src/CTC/CTC.Wpf"
            }
        };

        foreach (var module in Modules)
        {
            module.PropertyChanged += OnModulePropertyChanged;
        }

        // A Custom installation may leave modules out: those are shown as not installed and never launched.
        RefreshInstalledModules();
        if (InstalledCount < Modules.Count)
        {
            _statusMessage = InstalledCount == 0
                ? "No modules are installed. Run the Train Control System setup again to add modules."
                : $"Ready. {InstalledCount} of {Modules.Count} modules are installed. Select Launch All Modules to start them.";
        }

        LaunchModuleCommand = new RelayCommand(
            execute: parameter => LaunchModule(parameter as ModuleInfo),
            canExecute: parameter => parameter is ModuleInfo { IsRunning: false, IsInstalled: true });

        LaunchAllCommand = new RelayCommand(_ => LaunchAll(), _ => Modules.Any(module => module.IsInstalled && !module.IsRunning));

        Simulation = new SimulationControlsViewModel(clockHost, dispatcher);
        Presentation = new PresentationModeViewModel(Modules, _launcher.GetProcessId, windowManager, Simulation);
        Presentation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PresentationModeViewModel.IsActive))
            {
                OnPropertyChanged(nameof(PresentationButtonText));
                if (!Presentation.IsActive)
                {
                    // However it ended: the Launcher's button, the bar's Exit button or closing the Launcher.
                    SetStatus("Presentation Mode ended. Module windows are back where they were.", isError: false);
                }
            }
        };
        TogglePresentationModeCommand = new RelayCommand(_ => TogglePresentationMode());
    }

    /// <summary>Run / Pause / speed / Reset Clock / Reset System, shared with the Presentation Mode bar.</summary>
    public SimulationControlsViewModel Simulation { get; }

    /// <summary>Presentation Mode's navigation bar: switches between the running module windows.</summary>
    public PresentationModeViewModel Presentation { get; }

    public ICommand TogglePresentationModeCommand { get; }

    public string PresentationButtonText => Presentation.IsActive ? "Exit Presentation Mode" : "Presentation Mode";

    public string Title => "Train Control System";

    public string Subtitle => "Integrated railway control and simulation";

    public ObservableCollection<ModuleInfo> Modules { get; }

    public ICommand LaunchModuleCommand { get; }

    public ICommand LaunchAllCommand { get; }

    /// <summary>Number of modules this launcher started that are still running.</summary>
    public int RunningCount => Modules.Count(module => module.IsRunning);

    /// <summary>Number of modules whose executable was found (all five in a full installation or build).</summary>
    public int InstalledCount => Modules.Count(module => module.IsInstalled);

    /// <summary>E.g. "3 of 5 running" (out of the installed modules).</summary>
    public string RunningSummary => $"{RunningCount} of {InstalledCount} running";

    /// <summary>
    /// Re-checks which module executables exist, so modules built (or installed) while the launcher is open
    /// become available. A running module always counts as installed.
    /// </summary>
    public void RefreshInstalledModules()
    {
        foreach (var module in Modules)
        {
            module.IsInstalled = module.IsRunning || _launcher.ResolveExecutablePath(module) is not null;
        }

        OnPropertyChanged(nameof(InstalledCount));
        OnPropertyChanged(nameof(RunningSummary));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Authoritative state of the shared simulation clock, as last distributed.</summary>
    public SimulationClockState ClockState
    {
        get => _clockState;
        private set
        {
            if (SetProperty(ref _clockState, value))
            {
                OnPropertyChanged(nameof(SystemTimeDisplay));
                OnPropertyChanged(nameof(StartTimeDisplay));
                OnPropertyChanged(nameof(SimulationSpeedDisplay));
                OnPropertyChanged(nameof(ClockStatusDisplay));
                OnPropertyChanged(nameof(IsClockRunning));
            }
        }
    }

    public string SystemTimeDisplay => ClockState.SystemTime.ToString(@"hh\:mm\:ss");

    /// <summary>Configured start time: where Reset Clock and Reset System return to.</summary>
    public string StartTimeDisplay => ClockState.StartTime.ToString(@"hh\:mm\:ss");

    public string SimulationSpeedDisplay => $"{ClockState.SpeedMultiplier:0.#}x";

    public string ClockStatusDisplay => ClockState.IsPaused ? "Paused" : "Running";

    /// <summary>True while the shared clock is advancing (drives the clock status badge colour).</summary>
    public bool IsClockRunning => !ClockState.IsPaused;

    /// <summary>Whether each subscribed module is receiving clock updates, e.g. "CTC: receiving".</summary>
    public ObservableCollection<ClockDeliveryRow> ClockDelivery { get; }

    /// <summary>Latest clock notice (e.g. the last control request CTC sent).</summary>
    public string ClockNotice
    {
        get => _clockNotice;
        private set => SetProperty(ref _clockNotice, value);
    }

    /// <summary>Last message shown to the user (launch results and failures).</summary>
    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>True when <see cref="StatusMessage"/> reports a launch failure.</summary>
    public bool StatusIsError
    {
        get => _statusIsError;
        private set => SetProperty(ref _statusIsError, value);
    }

    private void LaunchModule(ModuleInfo? module)
    {
        if (module is null)
        {
            return;
        }

        var started = _launcher.LaunchModule(module, out var error);
        SetStatus(started ? $"Started {module.Name}." : error ?? $"{module.Name} could not be started.", isError: !started);
    }

    private void LaunchAll()
    {
        var alreadyRunning = RunningCount;
        if (alreadyRunning == InstalledCount)
        {
            SetStatus(InstalledCount == 0 ? "No modules are installed." : "All installed modules are already running.", isError: false);
            return;
        }

        // Starts only the installed modules that are not running; one failure does not stop the others.
        var errors = _launcher.LaunchAll(Modules.Where(module => module.IsInstalled));
        var started = RunningCount - alreadyRunning;

        var summary = started == 1 ? "Started 1 module." : $"Started {started} modules.";
        if (alreadyRunning > 0)
        {
            summary += $" {alreadyRunning} already running.";
        }

        SetStatus(errors.Count == 0 ? summary : $"{summary}  {string.Join("  ", errors)}", isError: errors.Count > 0);
    }

    private void TogglePresentationMode()
    {
        if (Presentation.IsActive)
        {
            Presentation.Exit();
            return;
        }

        Presentation.Enter();
        SetStatus(RunningCount == Modules.Count
            ? "Presentation Mode: use the bar at the top of the screen to switch modules."
            : $"Presentation Mode: {RunningSummary}. Modules that are not running are unavailable on the bar.",
            isError: false);
    }

    private void SetStatus(string message, bool isError)
    {
        StatusMessage = message;
        StatusIsError = isError;
    }

    private void ApplyDelivery(ClockDeliveryStatus status)
    {
        var row = ClockDelivery.FirstOrDefault(candidate => candidate.ModuleName == status.ModuleName);
        if (row is null)
        {
            row = new ClockDeliveryRow(status.ModuleName, status.Detail);
            ClockDelivery.Add(row);
        }

        row.Detail = status.Detail;
        row.IsReceiving = status.IsReachable;
    }

    private void OnModulePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ModuleInfo.IsRunning) or nameof(ModuleInfo.IsInstalled))
        {
            OnPropertyChanged(nameof(RunningCount));
            OnPropertyChanged(nameof(RunningSummary));
        }
    }

    private void OnModuleExited(object? sender, ModuleInfo module)
    {
        // Process.Exited fires on a background thread; marshal back to the UI thread. Re-query the
        // commands at once so the module's Launch button re-enables without waiting for user input.
        _dispatcher.BeginInvoke(() =>
        {
            module.IsRunning = false;
            CommandManager.InvalidateRequerySuggested();
        });
    }
}
