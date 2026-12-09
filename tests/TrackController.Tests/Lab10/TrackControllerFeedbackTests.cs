using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrackController.Tests.Lab10;

[TestClass]
[TestCategory("Lab10")]
public sealed class TrackControllerFeedbackTests
{
    private static TrackModelBlockStateMessage Report(DateTimeOffset timestamp, OccupancyState occupancy) => new()
    {
        BlockId = "5",
        ObservedAtUtc = timestamp,
        Occupancy = occupancy,
        Signal = SignalState.Green,
        Switch = SwitchPosition.Normal,
        Crossing = CrossingState.Closed,
        IsReservedByCtc = false,
    };

    [TestMethod]
    [DataRow(-1d)]
    [DataRow(0d)]
    public void OlderOrRepeatedReport_DoesNotOverwriteOccupancy(double seconds)
    {
        var fixture = new TrackControllerTestFixture();

        fixture.Controller.ApplyFeedback([Report(fixture.Clock.Now.AddSeconds(seconds), OccupancyState.Clear)]);

        Assert.AreEqual(OccupancyState.Occupied, fixture.Block("5").Occupancy);
    }

    [TestMethod]
    public void NewerReport_UpdatesOccupancy()
    {
        var fixture = new TrackControllerTestFixture();
        fixture.Clock.Advance(0.1);

        fixture.Controller.ApplyFeedback([Report(fixture.Clock.Now, OccupancyState.Clear)]);

        Assert.AreEqual(OccupancyState.Clear, fixture.Block("5").Occupancy);
        Assert.IsTrue(fixture.Block("5").IsFresh);
    }

    [TestMethod]
    public void ReplayedFeedback_DoesNotRefreshTheWatchdog()
    {
        var fixture = new TrackControllerTestFixture();
        var oldReport = Report(fixture.Clock.Now, OccupancyState.Occupied);
        Assert.AreEqual(350d, fixture.Submit().AuthorizedAuthorityMeters);
        fixture.Clock.Advance(5.1);

        fixture.Controller.ApplyFeedback([oldReport]);

        Assert.IsFalse(fixture.Block("5").IsFresh);
        TrackControllerTestFixture.AssertStopped(fixture.Movement);
    }

    [TestMethod]
    public void FutureReport_IsRejectedWithoutChangingOccupancy()
    {
        var fixture = new TrackControllerTestFixture();

        Assert.ThrowsExactly<ArgumentException>(() => fixture.Controller.ApplyFeedback([
            Report(fixture.Clock.Now.AddSeconds(2), OccupancyState.Clear),
        ]));

        Assert.AreEqual(OccupancyState.Occupied, fixture.Block("5").Occupancy);
    }
}
