using TrainControl.Contracts.Messages;
using TrainModel.Core.Services;
using TrainModel.Wpf.Services;
using TrainModel.Wpf.ViewModels;

namespace TrainControl.Integration.Tests;

/// <summary>
/// The Train Model's timing across deliberate clock discontinuities: a Set Time, a clock reset or a system reset
/// re-baselines it, so the jump is never simulated as running time; normal running still produces its steps;
/// and older or stand-in clock states never move it.
/// </summary>
[TestClass]
public sealed class TrainModelTimelineTests
{
    private static SystemTimeMessage Clock(TimeSpan time, long sequence, long timeline, bool paused = false) => new()
    {
        ClockId = "launcher",
        Sequence = sequence,
        TimelineVersion = timeline,
        SystemTime = time,
        IsPaused = paused,
        SpeedMultiplier = 1,
    };

    private static async Task<(DispatcherThread Thread, MainWindowViewModel ViewModel)> StartAsync()
    {
        var thread = new DispatcherThread("Train Model UI");
        string prefix = $"TrainControl.TimelineTest.{Guid.NewGuid():N}";
        var viewModel = await thread.GetAsync(() => new MainWindowViewModel(new TrainFleetService(), new TrainModelOutputPublisher(prefix + ".TrackModel", prefix + ".TrainController")));
        return (thread, viewModel);
    }

    [TestMethod]
    public async Task ADeliberateSmallJump_IsNotSimulated_ButContinuousTimeIs()
    {
        var (thread, viewModel) = await StartAsync();
        using var _ = thread;
        var eight = new TimeSpan(8, 0, 0);

        // One dispatcher turn, so the model's own stepping timer cannot run steps in between.
        var (afterRunning, afterJump, afterResume) = await thread.GetAsync(() =>
        {
            viewModel.ApplySystemTime(Clock(eight, 1, timeline: 1));
            viewModel.ApplySystemTime(Clock(eight + TimeSpan.FromSeconds(2), 2, timeline: 1));
            int running = viewModel.PendingPhysicsSteps;

            // Set Time from 08:00:02 to 08:00:07: within the 10 s catch-up window, but deliberate.
            viewModel.ApplySystemTime(Clock(eight + TimeSpan.FromSeconds(7), 3, timeline: 2));
            int jump = viewModel.PendingPhysicsSteps;

            viewModel.ApplySystemTime(Clock(eight + TimeSpan.FromSeconds(8), 4, timeline: 2));
            return (running, jump, viewModel.PendingPhysicsSteps);
        });

        Assert.AreEqual(20, afterRunning, "2 s of continuous running are 20 steps of 0.1 s.");
        Assert.AreEqual(0, afterJump, "A deliberate time change is never simulated as elapsed time.");
        Assert.AreEqual(10, afterResume, "Running resumes from the new baseline.");
    }

    [TestMethod]
    public async Task AnOlderClockState_IsIgnored()
    {
        var (thread, viewModel) = await StartAsync();
        using var _ = thread;
        var eight = new TimeSpan(8, 0, 0);

        int steps = await thread.GetAsync(() =>
        {
            viewModel.ApplySystemTime(Clock(eight, 10, timeline: 1));
            viewModel.ApplySystemTime(Clock(eight + TimeSpan.FromSeconds(1), 11, timeline: 1));
            viewModel.ApplySystemTime(Clock(new TimeSpan(12, 0, 0), 5, timeline: 0)); // delayed, from before Set Time
            viewModel.ApplySystemTime(Clock(eight + TimeSpan.FromSeconds(2), 12, timeline: 1));
            return viewModel.PendingPhysicsSteps;
        });

        Assert.AreEqual(20, steps, "The delayed state neither moved time back nor re-baselined it.");
    }

    [TestMethod]
    public async Task SystemReset_DropsPendingSteps_AndTheNextTimeOnlyEstablishesABaseline()
    {
        var (thread, viewModel) = await StartAsync();
        using var _ = thread;
        var eight = new TimeSpan(8, 0, 0);

        int steps = await thread.GetAsync(() =>
        {
            viewModel.ApplySystemTime(Clock(eight + TimeSpan.FromSeconds(30), 1, timeline: 1));
            viewModel.ApplySystemTime(Clock(eight + TimeSpan.FromSeconds(31), 2, timeline: 1));
            viewModel.ResetSystem();
            int afterReset = viewModel.PendingPhysicsSteps;
            Assert.AreEqual(0, afterReset);

            // The reset clock state (same timeline) arrives: still no simulation of 08:00:31 -> 08:00:30.
            viewModel.ApplySystemTime(Clock(eight + TimeSpan.FromSeconds(31.5), 3, timeline: 1));
            return viewModel.PendingPhysicsSteps;
        });

        Assert.AreEqual(0, steps, "After a reset, the first clock update only establishes a new baseline.");
    }
}
