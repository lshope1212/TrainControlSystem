using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using TrainControlSystem.Launcher.Wpf.Services;
using TrainControlSystem.Launcher.Wpf.ViewModels;

namespace TrainControlSystem.Launcher.Wpf.Views;

/// <summary>
/// The Presentation Mode navigation bar: an independent, always-on-top Launcher window across the top of the
/// display. It hosts no module UI; its buttons only bring the modules' own windows to the front.
/// </summary>
public partial class PresentationBarWindow : Window
{
    private readonly PresentationModeViewModel _viewModel;
    private readonly IModuleWindowManager _windows;
    private bool _closingFromHost;
    private bool _closing;

    public PresentationBarWindow(PresentationModeViewModel viewModel, IModuleWindowManager windows)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _windows = windows ?? throw new ArgumentNullException(nameof(windows));
        DataContext = viewModel;

        // Placed once the window handle exists, and again once laid out in case WPF applied its own size.
        SourceInitialized += (_, _) => PositionOnDisplay();
        Loaded += (_, _) => PositionOnDisplay();
    }

    /// <summary>Closes the bar because Presentation Mode has already ended.</summary>
    public void CloseFromHost()
    {
        // Already closing (the presenter pressed Alt+F4, which ended Presentation Mode): WPF forbids a second Close.
        if (_closing)
        {
            return;
        }

        _closingFromHost = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
        {
            return;
        }

        _closing = true;

        // Closed some other way (Alt+F4): treat it as Exit Presentation so module windows are put back.
        if (!_closingFromHost)
        {
            _viewModel.Exit();
        }
    }

    private void PositionOnDisplay() =>
        _windows.PositionBar(new WindowInteropHelper(this).Handle, _viewModel.BarBounds);
}
