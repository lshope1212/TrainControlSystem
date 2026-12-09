using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using TrainControlSystem.Launcher.Wpf.Commands;
using TrainControlSystem.Launcher.Wpf.Models;
using TrainControlSystem.Launcher.Wpf.Services;

namespace TrainControlSystem.Launcher.Wpf.ViewModels;

/// <summary>One module button on the Presentation Mode navigation bar.</summary>
public sealed class PresentationNavigationItem : ViewModelBase
{
    private bool _isActive;

    public PresentationNavigationItem(ModuleInfo module)
    {
        Module = module ?? throw new ArgumentNullException(nameof(module));
    }

    public ModuleInfo Module { get; }

    public string Label => Module.NavigationLabel;

    /// <summary>True for the module the bar last brought to the front (drawn as the selected tab).</summary>
    public bool IsActive
    {
        get => _isActive;
        internal set => SetProperty(ref _isActive, value);
    }
}

/// <summary>
/// Presentation Mode: a thin always-on-top navigation bar that brings each module's EXISTING window to the
/// front, beneath the bar. Its module buttons only move windows: they never start, restart or message a module,
/// so switching leaves the simulation, the modules' communication and every module's UI state untouched. The
/// bar also carries the shared clock's controls (<see cref="Simulation"/>), which act on the clock only.
/// </summary>
public sealed class PresentationModeViewModel : ViewModelBase
{
    /// <summary>Default line under the bar's title when there is nothing to report.</summary>
    public const string DefaultStatus = "Presentation Mode";

    /// <summary>Bar order, by <see cref="ModuleInfo.Name"/>.</summary>
    public static readonly IReadOnlyList<string> NavigationOrder =
        ["CTC Office", "Track Controller", "Track Model", "Train Model", "Train Controller"];

    private readonly Func<ModuleInfo, int?> _processIdOf;
    private readonly IModuleWindowManager _windows;
    private readonly Dictionary<ModuleInfo, (IntPtr Window, SavedPlacement Placement)> _saved = new();
    private PresentationArea _area;
    private bool _isActive;
    private string _statusText = DefaultStatus;

    /// <param name="modules">The Launcher's modules (the same instances, so their running state is shared).</param>
    /// <param name="processIdOf">The running process id of a module the Launcher started, or null.</param>
    /// <param name="windows">Window operations; see <see cref="ModuleWindowManager"/>.</param>
    /// <param name="simulation">Clock controls shown on the bar; null hides them (tests).</param>
    public PresentationModeViewModel(
        IEnumerable<ModuleInfo> modules, Func<ModuleInfo, int?> processIdOf, IModuleWindowManager windows,
        SimulationControlsViewModel? simulation = null)
    {
        Simulation = simulation;
        ArgumentNullException.ThrowIfNull(modules);
        _processIdOf = processIdOf ?? throw new ArgumentNullException(nameof(processIdOf));
        _windows = windows ?? throw new ArgumentNullException(nameof(windows));

        Items = new ObservableCollection<PresentationNavigationItem>(modules
            .OrderBy(module => NavigationIndex(module.Name))
            .Select(module => new PresentationNavigationItem(module)));

        foreach (var item in Items)
        {
            item.Module.PropertyChanged += OnModulePropertyChanged;
        }

        ShowModuleCommand = new RelayCommand(parameter =>
        {
            if (parameter is PresentationNavigationItem item)
            {
                ShowModule(item);
            }
        });
        ExitCommand = new RelayCommand(_ => Exit());
    }

    /// <summary>
    /// Run / Pause / speed / resets on the bar, so the simulation can be paused from whichever module is on
    /// screen. These are the only bar buttons that change the simulation; the module buttons only move windows.
    /// </summary>
    public SimulationControlsViewModel? Simulation { get; }

    /// <summary>True when the bar shows the clock controls.</summary>
    public bool HasSimulationControls => Simulation is not null;

    /// <summary>The five module buttons, in bar order.</summary>
    public ObservableCollection<PresentationNavigationItem> Items { get; }

    public ICommand ShowModuleCommand { get; }

    public ICommand ExitCommand { get; }

    /// <summary>True while the navigation bar is shown.</summary>
    public bool IsActive
    {
        get => _isActive;
        private set => SetProperty(ref _isActive, value);
    }

    /// <summary>A short note under the bar's title, e.g. that a module is not running.</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>Where the bar goes, in physical pixels, on the display chosen when Presentation Mode started.</summary>
    public PixelRect BarBounds => PresentationLayout.BarBounds(_area);

    /// <summary>Where module windows go: the rest of that display's work area, beneath the bar.</summary>
    public PixelRect ModuleBounds => PresentationLayout.ModuleBounds(_area);

    /// <summary>The highlighted module, or null.</summary>
    public PresentationNavigationItem? ActiveItem => Items.FirstOrDefault(item => item.IsActive);

    /// <summary>
    /// Shows the bar on the Launcher's display and brings the first running module (normally CTC) to the front.
    /// Modules that are not running yet are simply unavailable; nothing is started.
    /// </summary>
    public void Enter()
    {
        if (IsActive)
        {
            return;
        }

        _area = _windows.GetPresentationArea();
        OnPropertyChanged(nameof(BarBounds));
        OnPropertyChanged(nameof(ModuleBounds));
        StatusText = DefaultStatus;
        IsActive = true;

        var first = Items.FirstOrDefault(item => item.Module.IsRunning);
        if (first is null)
        {
            StatusText = "No modules running. Use Launch All Modules.";
            return;
        }

        ShowModule(first);
    }

    /// <summary>
    /// Brings the module's existing window to the front beneath the bar. Returns false, with a note in
    /// <see cref="StatusText"/>, if the module is not running or has no window yet.
    /// </summary>
    public bool ShowModule(PresentationNavigationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!IsActive)
        {
            return false;
        }

        var processId = item.Module.IsRunning ? _processIdOf(item.Module) : null;
        if (processId is null)
        {
            StatusText = $"{item.Label} is not running.";
            return false;
        }

        var window = _windows.FindMainWindow(processId.Value);
        if (window == IntPtr.Zero)
        {
            StatusText = $"{item.Label} is still starting.";
            return false;
        }

        // Remember where the window was before Presentation Mode first moves it, so Exit can put it back. A
        // module restarted since then has a new window, which is remembered afresh.
        if (!_saved.TryGetValue(item.Module, out var saved) || saved.Window != window)
        {
            var placement = _windows.CapturePlacement(window);
            if (placement is not null)
            {
                _saved[item.Module] = (window, placement);
            }
        }

        if (!_windows.ShowAt(window, ModuleBounds))
        {
            StatusText = $"{item.Label} is not responding.";
            return false;
        }

        SetActive(item);
        StatusText = DefaultStatus;
        return true;
    }

    /// <summary>
    /// Removes the bar and puts every window Presentation Mode moved back where it was. Modules keep running.
    /// </summary>
    public void Exit()
    {
        if (!IsActive)
        {
            return;
        }

        // The module on screen is restored last, so it stays in front of the others.
        var active = ActiveItem?.Module;
        foreach (var (module, saved) in _saved.OrderBy(entry => ReferenceEquals(entry.Key, active)))
        {
            if (module.IsRunning && _windows.IsWindow(saved.Window))
            {
                _windows.RestorePlacement(saved.Window, saved.Placement);
            }
        }

        _saved.Clear();
        SetActive(null);
        StatusText = DefaultStatus;
        IsActive = false;
    }

    private void SetActive(PresentationNavigationItem? active)
    {
        foreach (var item in Items)
        {
            item.IsActive = ReferenceEquals(item, active);
        }

        OnPropertyChanged(nameof(ActiveItem));
    }

    private void OnModulePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ModuleInfo.IsRunning) || sender is not ModuleInfo { IsRunning: false } module)
        {
            return;
        }

        // A module closed: forget its window. The other modules and the bar carry on.
        _saved.Remove(module);
        var item = Items.FirstOrDefault(candidate => ReferenceEquals(candidate.Module, module));
        if (IsActive && item is not null)
        {
            if (item.IsActive)
            {
                SetActive(null);
            }

            StatusText = $"{item.Label} closed.";
        }
    }

    private static int NavigationIndex(string name)
    {
        for (var index = 0; index < NavigationOrder.Count; index++)
        {
            if (string.Equals(NavigationOrder[index], name, StringComparison.Ordinal))
            {
                return index;
            }
        }

        return NavigationOrder.Count;
    }
}
