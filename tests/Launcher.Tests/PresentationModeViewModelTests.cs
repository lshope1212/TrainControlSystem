using System.Windows.Threading;
using TrainControlSystem.Launcher.Wpf.Models;
using TrainControlSystem.Launcher.Wpf.Services;
using TrainControlSystem.Launcher.Wpf.ViewModels;

namespace Launcher.Tests;

[TestClass]
public sealed class PresentationModeViewModelTests
{
    private static readonly PresentationArea Display = new(new PixelRect(0, 0, 1920, 1032), 1.0);

    private List<ModuleInfo> _modules = null!;
    private Dictionary<string, int> _processIds = null!;
    private FakeWindowManager _windows = null!;
    private PresentationModeViewModel _presentation = null!;

    [TestInitialize]
    public void SetUp()
    {
        // The Launcher's launch order, which differs from the bar's order.
        _modules =
        [
            Module("Train Model"),
            Module("Track Model"),
            Module("Train Controller"),
            Module("Track Controller"),
            Module("CTC Office", "CTC")
        ];
        _processIds = new Dictionary<string, int>();
        _windows = new FakeWindowManager(Display);
        _presentation = new PresentationModeViewModel(
            _modules, module => _processIds.TryGetValue(module.Name, out var id) ? id : null, _windows);
    }

    [TestMethod]
    public void TheBarListsTheFiveModulesInPresentationOrder()
    {
        CollectionAssert.AreEqual(
            new[] { "CTC", "Track Controller", "Track Model", "Train Model", "Train Controller" },
            _presentation.Items.Select(item => item.Label).ToArray());
    }

    [TestMethod]
    public void Enter_ShowsTheBarOnTheLaunchersDisplay_AndBringsCtcToTheFront()
    {
        RunAll();

        _presentation.Enter();

        Assert.IsTrue(_presentation.IsActive);
        Assert.AreEqual(PresentationLayout.BarBounds(Display), _presentation.BarBounds);
        Assert.AreEqual("CTC", _presentation.ActiveItem?.Label);
        Assert.AreEqual((WindowOf("CTC Office"), PresentationLayout.ModuleBounds(Display)), _windows.Shown.Single());
    }

    [TestMethod]
    public void EachButton_BringsItsOwnExistingWindowBeneathTheBar_AndHighlightsOnlyIt()
    {
        RunAll();
        _presentation.Enter();

        foreach (var item in _presentation.Items)
        {
            Assert.IsTrue(_presentation.ShowModule(item), item.Label);

            Assert.AreEqual((WindowOf(item.Module.Name), _presentation.ModuleBounds), _windows.Shown[^1]);
            Assert.AreSame(item, _presentation.ActiveItem);
            Assert.AreEqual(1, _presentation.Items.Count(candidate => candidate.IsActive));
        }
    }

    [TestMethod]
    public void RepeatedNavigation_ReusesTheSameWindows_AndRemembersEachOriginalPlacementOnce()
    {
        RunAll();
        _presentation.Enter();

        for (var round = 0; round < 3; round++)
        {
            foreach (var item in _presentation.Items)
            {
                _presentation.ShowModule(item);
            }
        }

        Assert.HasCount(5, _windows.Captured, "Each window's original placement is captured only once.");
        CollectionAssert.AreEquivalent(_modules.Select(module => WindowOf(module.Name)).ToArray(),
            _windows.Shown.Select(shown => shown.Window).Distinct().ToArray());
    }

    [TestMethod]
    public void AModuleThatIsNotRunning_IsReportedAndNothingIsStartedOrMoved()
    {
        Run("CTC Office");
        _presentation.Enter();
        var trainModel = Item("Train Model");

        Assert.IsFalse(_presentation.ShowModule(trainModel));

        Assert.AreEqual("Train Model is not running.", _presentation.StatusText);
        Assert.AreEqual("CTC", _presentation.ActiveItem?.Label, "The module on screen stays highlighted.");
        Assert.HasCount(1, _windows.Shown);
    }

    [TestMethod]
    public void AModuleWhoseWindowIsNotUpYet_IsReportedAsStarting()
    {
        RunAll();
        _windows.MainWindows.Remove(_processIds["Track Model"]);
        _presentation.Enter();

        Assert.IsFalse(_presentation.ShowModule(Item("Track Model")));

        Assert.AreEqual("Track Model is still starting.", _presentation.StatusText);
    }

    [TestMethod]
    public void AWindowThatCannotBeShown_IsReported_AndDoesNotBecomeActive()
    {
        RunAll();
        _presentation.Enter();
        _windows.Unresponsive.Add(WindowOf("Train Controller"));

        Assert.IsFalse(_presentation.ShowModule(Item("Train Controller")));

        Assert.AreEqual("Train Controller is not responding.", _presentation.StatusText);
        Assert.AreEqual("CTC", _presentation.ActiveItem?.Label);
    }

    [TestMethod]
    public void EnterWithNoModulesRunning_ShowsTheBarAndSaysSo()
    {
        _presentation.Enter();

        Assert.IsTrue(_presentation.IsActive);
        Assert.IsNull(_presentation.ActiveItem);
        Assert.AreEqual("No modules running. Use Launch All Modules.", _presentation.StatusText);
        Assert.IsEmpty(_windows.Shown);
    }

    [TestMethod]
    public void Exit_PutsEveryMovedWindowBack_WithTheModuleOnScreenLast()
    {
        RunAll();
        _presentation.Enter();
        _presentation.ShowModule(Item("Track Model"));
        _presentation.ShowModule(Item("Train Model"));
        _presentation.ShowModule(Item("Track Controller"));

        _presentation.Exit();

        Assert.IsFalse(_presentation.IsActive);
        Assert.IsNull(_presentation.ActiveItem);
        CollectionAssert.AreEquivalent(
            new[] { "CTC Office", "Track Model", "Train Model", "Track Controller" }.Select(WindowOf).ToArray(),
            _windows.Restored.ToArray());
        Assert.AreEqual(WindowOf("Track Controller"), _windows.Restored[^1]);
    }

    [TestMethod]
    public void Exit_SkipsAWindowThatNoLongerExists()
    {
        RunAll();
        _presentation.Enter();
        _presentation.ShowModule(Item("Track Model"));
        _windows.Destroyed.Add(WindowOf("Track Model"));

        _presentation.Exit();

        CollectionAssert.AreEqual(new[] { WindowOf("CTC Office") }, _windows.Restored.ToArray());
    }

    [TestMethod]
    public void AModuleClosingWhilePresented_IsForgotten_AndTheOthersCarryOn()
    {
        RunAll();
        _presentation.Enter();
        _presentation.ShowModule(Item("Train Model"));
        var closedWindow = WindowOf("Train Model");

        Stop("Train Model");

        Assert.IsTrue(_presentation.IsActive);
        Assert.IsNull(_presentation.ActiveItem);
        Assert.AreEqual("Train Model closed.", _presentation.StatusText);
        Assert.IsTrue(_presentation.ShowModule(Item("CTC Office")));

        _presentation.Exit();
        CollectionAssert.DoesNotContain(_windows.Restored, closedWindow);
    }

    [TestMethod]
    public void ARestartedModule_IsFoundByItsNewWindow()
    {
        RunAll();
        _presentation.Enter();
        _presentation.ShowModule(Item("Train Model"));
        var oldWindow = WindowOf("Train Model");

        Stop("Train Model");
        Run("Train Model", processId: 999);
        Assert.IsTrue(_presentation.ShowModule(Item("Train Model")));

        Assert.AreNotEqual(oldWindow, _windows.Shown[^1].Window);
        Assert.AreEqual(WindowOf("Train Model"), _windows.Shown[^1].Window);
    }

    [TestMethod]
    public void PresentationMode_CanBeEnteredAndExitedRepeatedly()
    {
        RunAll();

        for (var round = 0; round < 3; round++)
        {
            _presentation.Enter();
            _presentation.Enter(); // A second Enter while active is ignored.
            Assert.IsTrue(_presentation.ShowModule(Item("Train Controller")));
            _presentation.Exit();
            _presentation.Exit();

            Assert.IsFalse(_presentation.IsActive);
            Assert.IsFalse(_presentation.ShowModule(Item("CTC Office")), "Nothing is moved once it has ended.");
        }

        Assert.HasCount(6, _windows.Restored, "CTC and the Train Controller restored each round.");
    }

    private ModuleInfo Module(string name, string? label = null) => new()
    {
        Name = name,
        NavigationLabel = label ?? name,
        ExecutableName = name.Replace(" ", string.Empty) + ".exe",
        ProjectDirectory = "src/" + name
    };

    private PresentationNavigationItem Item(string name) =>
        _presentation.Items.Single(item => item.Module.Name == name);

    private void RunAll()
    {
        foreach (var module in _modules)
        {
            Run(module.Name);
        }
    }

    private void Run(string name, int? processId = null)
    {
        var id = processId ?? 100 + _modules.FindIndex(module => module.Name == name);
        _processIds[name] = id;
        _windows.MainWindows[id] = new IntPtr(id * 10);
        _modules.Single(module => module.Name == name).IsRunning = true;
    }

    private void Stop(string name)
    {
        _windows.Destroyed.Add(WindowOf(name));
        _windows.MainWindows.Remove(_processIds[name]);
        _processIds.Remove(name);
        _modules.Single(module => module.Name == name).IsRunning = false;
    }

    private IntPtr WindowOf(string name) => new(_processIds[name] * 10);

    private sealed class FakeWindowManager(PresentationArea area) : IModuleWindowManager
    {
        public Dictionary<int, IntPtr> MainWindows { get; } = new();
        public HashSet<IntPtr> Destroyed { get; } = new();
        public HashSet<IntPtr> Unresponsive { get; } = new();
        public List<IntPtr> Captured { get; } = new();
        public List<(IntPtr Window, PixelRect Bounds)> Shown { get; } = new();
        public List<IntPtr> Restored { get; } = new();

        public PresentationArea GetPresentationArea() => area;

        public IntPtr FindMainWindow(int processId) =>
            MainWindows.TryGetValue(processId, out var window) ? window : IntPtr.Zero;

        public bool IsWindow(IntPtr window) => window != IntPtr.Zero && !Destroyed.Contains(window);

        public SavedPlacement? CapturePlacement(IntPtr window)
        {
            Captured.Add(window);
            return new SavedPlacement(window);
        }

        public void RestorePlacement(IntPtr window, SavedPlacement placement) => Restored.Add(window);

        public bool ShowAt(IntPtr window, PixelRect visibleBounds)
        {
            if (!IsWindow(window) || Unresponsive.Contains(window))
            {
                return false;
            }

            Shown.Add((window, visibleBounds));
            return true;
        }

        public bool Activate(IntPtr window) => IsWindow(window);

        public void PositionBar(IntPtr barWindow, PixelRect bounds)
        {
        }
    }
}

[TestClass]
public sealed class LauncherModuleListTests
{
    [TestMethod]
    public void LaunchAll_CoversExactlyTheFiveProductionModules_AndNoTestUi()
    {
        var viewModel = new MainWindowViewModel(
            new ModuleLauncherService(), new SimulationClockHost(), Dispatcher.CurrentDispatcher,
            new ModuleWindowManager(() => IntPtr.Zero));

        CollectionAssert.AreEquivalent(
            new[] { "CTC.Wpf.exe", "TrackController.Wpf.exe", "TrackModel.Wpf.exe", "TrainModel.Wpf.exe", "TrainController.Wpf.exe" },
            viewModel.Modules.Select(module => module.ExecutableName).ToArray());
        Assert.IsFalse(viewModel.Modules.Any(module => module.ExecutableName.Contains("TestUI", StringComparison.OrdinalIgnoreCase)));
        Assert.AreEqual(MainWindowViewModel.NoTestUiArgument,
            viewModel.Modules.Single(module => module.Name == "Train Controller").Arguments);
    }

    [TestMethod]
    public void ThePresentationModeButton_TogglesTheBar_AndNeverLaunchesAnything()
    {
        var viewModel = new MainWindowViewModel(
            new ModuleLauncherService(), new SimulationClockHost(), Dispatcher.CurrentDispatcher,
            new ModuleWindowManager(() => IntPtr.Zero));
        Assert.AreEqual("Presentation Mode", viewModel.PresentationButtonText);

        viewModel.TogglePresentationModeCommand.Execute(null);
        Assert.IsTrue(viewModel.Presentation.IsActive);
        Assert.AreEqual("Exit Presentation Mode", viewModel.PresentationButtonText);
        Assert.AreEqual(0, viewModel.RunningCount, "Entering Presentation Mode starts no module.");

        viewModel.TogglePresentationModeCommand.Execute(null);
        Assert.IsFalse(viewModel.Presentation.IsActive);
        Assert.AreEqual("Presentation Mode", viewModel.PresentationButtonText);
        StringAssert.StartsWith(viewModel.StatusMessage, "Presentation Mode ended");
    }
}
