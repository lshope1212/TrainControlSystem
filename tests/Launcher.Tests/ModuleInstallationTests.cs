using System.Windows.Threading;
using TrainControlSystem.Launcher.Wpf.Models;
using TrainControlSystem.Launcher.Wpf.Services;
using TrainControlSystem.Launcher.Wpf.ViewModels;

namespace Launcher.Tests;

/// <summary>
/// Installed-module detection: a module whose executable is not found (left out of a Custom installation, or
/// not built) is shown as not installed, and neither Launch nor Launch All starts it.
/// </summary>
[TestClass]
public sealed class ModuleInstallationTests
{
    [TestMethod]
    public void Status_ReportsRunningStoppedAndNotInstalled()
    {
        var module = new ModuleInfo { Name = "CTC Office", ExecutableName = "CTC.Wpf.exe", ProjectDirectory = "src/CTC/CTC.Wpf" };
        Assert.IsTrue(module.IsInstalled, "A module counts as installed until detection says otherwise.");
        Assert.AreEqual("Stopped", module.Status);

        module.IsInstalled = false;
        Assert.AreEqual("Not installed", module.Status);

        module.IsRunning = true;
        Assert.AreEqual("Running", module.Status);
    }

    [TestMethod]
    public void ModulesWhoseExecutableIsMissing_AreNotInstalled_AndAreNeverLaunched()
    {
        // The test output folder holds no module executables (neither a module build tree nor an installed
        // layout), so every module resolves to "not found".
        var launcher = new ModuleLauncherService();
        var viewModel = new MainWindowViewModel(
            launcher, new SimulationClockHost(), Dispatcher.CurrentDispatcher,
            new ModuleWindowManager(() => IntPtr.Zero));
        Assert.IsTrue(viewModel.Modules.All(module => launcher.ResolveExecutablePath(module) is null),
            "Precondition: no module executable next to the test assembly.");

        Assert.HasCount(5, viewModel.Modules, "The list still names all five production modules.");
        Assert.AreEqual(0, viewModel.InstalledCount);
        Assert.IsTrue(viewModel.Modules.All(module => !module.IsInstalled && module.Status == "Not installed"));
        Assert.AreEqual("0 of 0 running", viewModel.RunningSummary);
        Assert.IsFalse(viewModel.LaunchAllCommand.CanExecute(null));
        Assert.IsFalse(viewModel.Modules.Any(module => viewModel.LaunchModuleCommand.CanExecute(module)));
        StringAssert.StartsWith(viewModel.StatusMessage, "No modules are installed");
    }
}
