using TrackController.Contracts.Messages;
using TrackController.Core.Models;
using TrackController.Core.Services;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrackController.Tests.Lab10;

/// <summary>
/// Hardware-mode controller with controlled feedback and time.
/// Demo blocks are 100 m long; the test route is 5 -> 6 -> 7 -> 8.
/// </summary>
internal sealed class TrackControllerTestFixture
{
    internal sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; private set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public void Advance(double seconds) => Now = Now.AddSeconds(seconds);
    }

    public static string PlcSource => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "PiSamples", "wayside.plc"));
    public TestClock Clock { get; } = new();
    public TrackControllerService Controller { get; }
    private readonly Dictionary<string, TrackModelBlockStateMessage> _feedback;

    public TrackControllerTestFixture(Action<WaysideConfigurationMessage>? configure = null)
    {
        var configuration = WaysideConfiguration.CreateDemo();
        configure?.Invoke(configuration);
        Controller = new TrackControllerService(configuration, Clock);
        Controller.LoadPlc("wayside.plc", PlcSource);
        _feedback = configuration.Blocks.ToDictionary(block => block.BlockId, block => new TrackModelBlockStateMessage
        {
            BlockId = block.BlockId,
            Occupancy = block.BlockId == "5" ? OccupancyState.Occupied : OccupancyState.Clear,
            Signal = SignalState.Green,
            Switch = SwitchPosition.Normal,
            Crossing = CrossingState.Closed,
            IsReservedByCtc = false,
        });
        Report();
        Controller.SetSimulation(false, 1);
        Assert.IsTrue(Controller.GetSnapshot().IsHardwareMode, "Hardware mode must be enabled.");
    }

    public void Report(Action<Dictionary<string, TrackModelBlockStateMessage>>? change = null)
    {
        change?.Invoke(_feedback);
        Clock.Advance(0.01);
        Controller.ApplyFeedback(_feedback.Values.Select(row => row with { ObservedAtUtc = Clock.Now }).ToList());
    }

    public MovementSuggestionMessage Request(double speed = 12, double authority = 350) => new()
    {
        RequestId = Guid.NewGuid().ToString("N"),
        TrainId = "T01",
        TargetBlockId = "5",
        PathBlockIds = ["6", "7", "8"],
        SuggestedSpeedMetersPerSecond = speed,
        SuggestedAuthorityMeters = authority,
    };

    public WaysideBlockStatus Submit(MovementSuggestionMessage? request = null)
    {
        Controller.SubmitMovement(request ?? Request());
        return Movement;
    }

    public WaysideBlockStatus Movement => Controller.GetSnapshot().Authorizations.Single();
    public WaysideBlockStatus Block(string id) => Controller.GetSnapshot().Blocks.Single(block => block.BlockId == id);

    public static void AssertStopped(WaysideBlockStatus movement)
    {
        Assert.AreEqual(0d, movement.AuthorizedAuthorityMeters, movement.MovementReason);
        Assert.AreEqual(0d, movement.AuthorizedSpeedMetersPerSecond, movement.MovementReason);
    }
}
