using TrackModel.Core.Services;
using TrackModel.Wpf.ViewModels;

namespace TrackModel.Wpf.Tests;

[STATestClass]
public class EnvironmentTemperatureUiTests
{
    [TestMethod]
    public void ApplyTemperatureUpdatesAllLines_AndHeatersFollowFreezingAndPower()
    {
        var track = new TrackService();
        CourseTrackLayout.Load(track);
        var vm = new MainWindowViewModel(track);
        foreach (var (input, celsius, heater) in new[]
            { ("14", -10d, true), ("32", 0d, true), ("32.1", (32.1 - 32) / 1.8, false), ("68", 20d, false) })
        {
            int changes = 0;
            EventHandler handler = (_, _) => changes++;
            track.StateChanged += handler;
            vm.EnvironmentTemperatureFahrenheit = input;
            vm.ApplyEnvironmentTemperatureCommand.Execute(null);
            track.StateChanged -= handler;
            Assert.AreEqual(1, changes, "One atomic update publishes the new environment.");
            Assert.IsTrue(track.Layout.Blocks.All(b => b.TemperatureCelsius == celsius));
            Assert.IsTrue(track.Layout.Blocks.All(b => b.HeaterOn == (b.HasHeater && heater)));
            Assert.AreEqual(heater ? "On" : "Off", vm.SelectedBlock!.Heater);
        }
        vm.EnvironmentTemperatureFahrenheit = "20";
        vm.ApplyEnvironmentTemperatureCommand.Execute(null);
        track.ApplyFailures(new() { BlockId = vm.SelectedBlock!.Id, PowerFailure = true });
        Assert.AreEqual("Off", vm.SelectedBlock.Heater);
        track.ApplyFailures(new() { BlockId = vm.SelectedBlock.Id });
        Assert.AreEqual("On", vm.SelectedBlock.Heater);
        track.ResetToStartupState();
        Assert.AreEqual("68", vm.EnvironmentTemperatureFahrenheit);
        Assert.AreEqual("Off", vm.SelectedBlock.Heater);
    }

    [TestMethod]
    public void InvalidTemperatureLeavesEveryBlockUnchanged_AndAbsoluteZeroIsAccepted()
    {
        var track = new TrackService();
        CourseTrackLayout.Load(track);
        var vm = new MainWindowViewModel(track);
        foreach (var input in new[] { "", "abc", "NaN", "Infinity", "1e999", "-460", "-459.68" })
        {
            vm.EnvironmentTemperatureFahrenheit = input;
            vm.ApplyEnvironmentTemperatureCommand.Execute(null);
            Assert.IsTrue(track.Layout.Blocks.All(b => b.TemperatureCelsius == 20));
            StringAssert.Contains(vm.Status, "finite temperature");
        }
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, -274d })
            Assert.Throws<ArgumentException>(() => track.SetEnvironmentTemperature(invalid));
        Assert.IsTrue(track.Layout.Blocks.All(b => b.TemperatureCelsius == 20));

        vm.EnvironmentTemperatureFahrenheit = "-459.67";
        vm.ApplyEnvironmentTemperatureCommand.Execute(null);
        Assert.IsTrue(track.Layout.Blocks.All(b => b.TemperatureCelsius == -273.15));
    }
}
