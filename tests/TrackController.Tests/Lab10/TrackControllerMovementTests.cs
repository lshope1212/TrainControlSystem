using TrainControl.Contracts.Enums;

namespace TrackController.Tests.Lab10;

/// <summary>Movement limits and occupancy protection.</summary>
[TestClass]
[TestCategory("Lab10")]
public sealed class TrackControllerMovementTests
{
    [TestMethod]
    public void ClearRoute_GrantsRequestedSpeedAndAuthority()
    {
        var scenario = new TrackControllerTestFixture();

        var output = scenario.Submit();

        Assert.AreEqual(12d, output.AuthorizedSpeedMetersPerSecond, 1e-6);
        Assert.AreEqual(350d, output.AuthorizedAuthorityMeters, 1e-6);
    }

    [TestMethod]
    [DataRow(150d, 150d)]
    [DataRow(400d, 400d)]
    [DataRow(900d, 400d)]
    public void Authority_IsLimitedByRequestAndRouteLength(double requested, double expected)
    {
        var scenario = new TrackControllerTestFixture();

        var output = scenario.Submit(scenario.Request(authority: requested));

        // Four 100 m blocks, measured from the entry of origin block 5.
        Assert.AreEqual(expected, output.AuthorizedAuthorityMeters, 1e-6);
    }

    [TestMethod]
    public void Speed_UsesLowestCoveredTrackLimit()
    {
        var scenario = new TrackControllerTestFixture(configuration =>
            configuration.Blocks.Single(block => block.BlockId == "7").SpeedLimitMetersPerSecond = 6);

        var output = scenario.Submit(scenario.Request(speed: 20));

        Assert.AreEqual(6d, output.AuthorizedSpeedMetersPerSecond, 1e-6);
        Assert.AreEqual(350d, output.AuthorizedAuthorityMeters, 1e-6);
    }

    [TestMethod]
    [DataRow("6", 100d)]
    [DataRow("7", 200d)]
    [DataRow("8", 300d)]
    public void InitialObstruction_LimitsGrantBeforeOccupiedBlock(string obstruction, double expected)
    {
        var scenario = new TrackControllerTestFixture();
        scenario.Report(rows => rows[obstruction].Occupancy = OccupancyState.Occupied);

        var output = scenario.Submit();

        Assert.AreEqual(expected, output.AuthorizedAuthorityMeters, 1e-6, output.MovementReason);
    }

    [TestMethod]
    [DataRow("6")]
    [DataRow("7")]
    [DataRow("8")]
    public void NewObstruction_RevokesIssuedGrant(string obstruction)
    {
        var scenario = new TrackControllerTestFixture();
        Assert.AreEqual(350d, scenario.Submit().AuthorizedAuthorityMeters, "Precondition: the route was authorized.");

        scenario.Report(rows => rows[obstruction].Occupancy = OccupancyState.Occupied);

        // Authority is encoded from block entry: a new restriction must withdraw an issued
        // grant rather than substitute a smaller number while the train is inside that block.
        TrackControllerTestFixture.AssertStopped(scenario.Movement);

        scenario.Report(rows => rows[obstruction].Occupancy = OccupancyState.Clear);
        Assert.AreEqual(350d, scenario.Movement.AuthorizedAuthorityMeters, 1e-6);
    }

    [TestMethod]
    public void UnknownOccupancy_StopsMovementUntilClearFeedback()
    {
        var scenario = new TrackControllerTestFixture();
        Assert.AreEqual(350d, scenario.Submit().AuthorizedAuthorityMeters);

        scenario.Report(rows => rows["7"].Occupancy = OccupancyState.Unknown);
        TrackControllerTestFixture.AssertStopped(scenario.Movement);

        scenario.Report(rows => rows["7"].Occupancy = OccupancyState.Clear);
        Assert.AreEqual(350d, scenario.Movement.AuthorizedAuthorityMeters, 1e-6);
    }

    [TestMethod]
    public void CtcLimitReduction_UpdatesExistingRequest()
    {
        var scenario = new TrackControllerTestFixture();
        var request = scenario.Request();
        Assert.AreEqual(350d, scenario.Submit(request).AuthorizedAuthorityMeters);

        request.SuggestedSpeedMetersPerSecond = 3;
        request.SuggestedAuthorityMeters = 100;
        var reduced = scenario.Submit(request);

        Assert.AreEqual(3d, reduced.AuthorizedSpeedMetersPerSecond);
        Assert.AreEqual(100d, reduced.AuthorizedAuthorityMeters);
    }

    [TestMethod]
    public void DisconnectedPath_IsRejectedWithoutAuthority()
    {
        var scenario = new TrackControllerTestFixture();
        var request = scenario.Request();
        request.PathBlockIds = ["9"];

        Assert.ThrowsExactly<ArgumentException>(() => scenario.Controller.SubmitMovement(request));
        Assert.IsEmpty(scenario.Controller.GetSnapshot().Authorizations);
    }

    [TestMethod]
    [DataRow(-1d)]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    public void InvalidAuthority_IsRejectedWithoutAuthority(double authority)
    {
        var scenario = new TrackControllerTestFixture();

        Assert.ThrowsExactly<ArgumentException>(() => scenario.Submit(scenario.Request(authority: authority)));
        Assert.IsEmpty(scenario.Controller.GetSnapshot().Authorizations);
    }
}
