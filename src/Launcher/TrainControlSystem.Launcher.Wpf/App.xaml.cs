using System.Windows;
using System.Windows.Interop;
using TrainControlSystem.Launcher.Wpf.Services;
using TrainControlSystem.Launcher.Wpf.ViewModels;
using TrainControlSystem.Launcher.Wpf.Views;

namespace TrainControlSystem.Launcher.Wpf;

/// <summary>
/// Composition root of the Launcher process. Besides starting modules, the Launcher hosts the
/// system's single shared simulation clock for as long as it runs (see <see cref="SimulationClockHost"/>).
/// </summary>
public partial class App : Application
{
    private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
    private PresentationBarWindow? _presentationBar;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var clockHost = new SimulationClockHost();

        // Presentation Mode uses the display the Launcher's own window is on.
        var windowManager = new ModuleWindowManager(
            () => MainWindow is null ? IntPtr.Zero : new WindowInteropHelper(MainWindow).Handle);
        var viewModel = new MainWindowViewModel(new ModuleLauncherService(), clockHost, Dispatcher, windowManager);
        var window = new MainWindow(viewModel);

        // The navigation bar exists only while Presentation Mode is on. Closing the Launcher ends Presentation
        // Mode first, so module windows go back where they were (the modules themselves keep running).
        viewModel.Presentation.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(PresentationModeViewModel.IsActive))
            {
                OnPresentationModeChanged(viewModel.Presentation, windowManager);
            }
        };
        window.Closing += (_, _) => viewModel.Presentation.Exit();

        // Modules built or installed while the launcher is open become available when it is next activated.
        window.Activated += (_, _) => viewModel.RefreshInstalledModules();

        // Subscribed before starting, so the first published state is shown. Runs until OnExit.
        _ = clockHost.RunAsync(_shutdown.Token);

        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shutdown.Cancel();

        base.OnExit(e);
    }

    private void OnPresentationModeChanged(PresentationModeViewModel presentation, IModuleWindowManager windows)
    {
        if (presentation.IsActive && _presentationBar is null)
        {
            _presentationBar = new PresentationBarWindow(presentation, windows);
            _presentationBar.Show();
        }
        else if (!presentation.IsActive && _presentationBar is not null)
        {
            var bar = _presentationBar;
            _presentationBar = null;
            bar.CloseFromHost();
        }
    }
}
