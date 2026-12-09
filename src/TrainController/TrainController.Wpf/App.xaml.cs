using System.IO;
using System.Windows;
using TrainControl.SystemClock;
using TrainController.Integration;
using TrainController.Integration.Communication;
using TrainController.Integration.Configuration;
using TrainController.Integration.Output;
using TrainController.Integration.Hardware;
using TrainController.Integration.Logging;
using TrainController.Wpf.ViewModels;

namespace TrainController.Wpf;

/// <summary>
/// Composition root of the Train Controller process. Builds exactly ONE
/// <see cref="TrainControllerSubsystem"/> and opens the two PEER windows on it:
/// the Main UI (Driver / Engineer) and the Test UI (Train Model stand-in).
/// Neither window owns the other; the application exits when both are closed.
/// When started by the central Launcher (<c>--no-test-ui</c>) only the Main UI opens; the Test UI can
/// still be opened on demand from the Main UI header.
/// </summary>
public partial class App : Application
{
    /// <summary>Command-line switch the central Launcher passes so only the Main UI opens.</summary>
    private const string NoTestUiArgument = "--no-test-ui";

    private TrainControllerSubsystem? _subsystem;
    private TcpHardwareTrainControllerBackend? _hardware;
    private TrainControllerPipeReceiver? _pipeReceiver;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var log = new InMemoryTrainControllerEventLog();

        // appsettings.json (HardwareLink) gives the Raspberry Pi endpoint; optional per-run
        // overrides: --pi-host <host> --pi-port <port> (e.g. --pi-host 127.0.0.1 for local testing).
        HardwareLinkOptions linkOptions;
        try
        {
            linkOptions = HardwareLinkOptions
                .Load(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
                .WithCommandLineOverrides(e.Args);
        }
        catch (ArgumentException ex)
        {
            MessageBox.Show(ex.Message + "\n\nUsing default Hardware link settings.", "Train Controller", MessageBoxButton.OK, MessageBoxImage.Warning);
            linkOptions = HardwareLinkOptions.Default;
        }

        log.Log(TrainControllerLogLevel.Info, "Hardware", null, $"Raspberry Pi endpoint: {linkOptions.Endpoint}");

        _hardware = new TcpHardwareTrainControllerBackend(linkOptions, log);
        _subsystem = TrainControllerSubsystem.Create(
            hardwareBackend: _hardware,
            trainModelSink: new NamedPipeTrainModelCommandSink(),
            log: log);

        // Global tick clock ("Clock" in appsettings.json). Host = true: this process runs the
        // clock for now; set Host = false once CTC hosts it — nothing else changes.
        var clock = ClockSettings.Load(Path.Combine(AppContext.BaseDirectory, "appsettings.json"));
        if (clock.Host)
        {
            var coordinator = new TickClockCoordinator(new TickClockOptions(
                clock.Participants, _subsystem.Engine.DeltaTimeSeconds, TimeSpan.FromMilliseconds(clock.TickTimeoutMilliseconds)));
            coordinator.Diagnostic += (_, text) => log.Log(TrainControllerLogLevel.Info, "Clock", null, text);
            _subsystem.SystemClock = coordinator;
        }

        var receiver = new TrainControllerPipeReceiver(_subsystem, clock.Host ? null : clock.HostPipe);
        _pipeReceiver = receiver;
        if (_subsystem.SystemClock is { } hosted)
        {
            hosted.LocalReset += ct => receiver.ResetLocalAsync(ct);
            hosted.Start();
            log.Log(TrainControllerLogLevel.Info, "Clock", null, $"Hosting the global tick clock for: {string.Join(", ", clock.Participants)} (interim, until CTC).");
        }

        receiver.Start();

        // Test UI default: simple physics on, so normal scenarios behave without a Train Model
        // (turn it off in the Test UI to hold the speed by hand, e.g. to reproduce failures).
        _subsystem.TestMode.SetSimplePhysics(true);

        var mainWindow = new MainWindow(new MainWindowViewModel(_subsystem));

        MainWindow = mainWindow;
        mainWindow.Show();

        // The central Launcher passes --no-test-ui: integrated operation opens only the Main UI (Test
        // Mode stays off, so model input comes from the Train Model). Run on its own, both windows open.
        // The Test UI can still be opened later from the Main UI header ("Test UI" button).
        if (!e.Args.Contains(NoTestUiArgument, StringComparer.OrdinalIgnoreCase))
        {
            ShowTestWindow();
        }
    }

    private TestWindow? _testWindow;

    /// <summary>
    /// Opens the Test UI as a peer window of the Main UI, or brings it to the front if it is already open.
    /// Only one Test UI exists at a time; closing it does not affect the Main UI or the subsystem.
    /// </summary>
    public void ShowTestWindow()
    {
        if (_subsystem is null)
        {
            return;
        }

        if (_testWindow is { IsLoaded: true })
        {
            if (_testWindow.WindowState == WindowState.Minimized)
            {
                _testWindow.WindowState = WindowState.Normal;
            }

            _testWindow.Activate();
            return;
        }

        _testWindow = new TestWindow(new TestWindowViewModel(_subsystem));
        _testWindow.Closed += (_, _) => _testWindow = null;
        _testWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // The process is exiting: request shutdown of the simulation loop and the Pi link
        // without blocking the UI thread on them.
        _ = _pipeReceiver?.StopAsync();
        _ = _subsystem?.SystemClock?.DisposeAsync().AsTask();
        _ = _subsystem?.Simulation.StopAsync();
        _ = _hardware?.DisposeAsync().AsTask();

        base.OnExit(e);
    }
}
