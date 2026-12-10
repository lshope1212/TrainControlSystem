using TrainControl.Contracts.Enums;

namespace TrackController.Tests.Lab10;

[TestClass]
[TestCategory("Lab10")]
public sealed class TrackControllerMaintenanceTests
{
    [TestMethod]
    public void CloseClearBlock_ConfirmsClosure()
    {
        var fixture = new TrackControllerTestFixture();

        fixture.Controller.RequestMaintenance(new() { BlockId = "7", RequestedState = MaintenanceState.Closed });

        Assert.AreEqual("Closed", fixture.Block("7").Maintenance);
        Assert.AreEqual("Open", fixture.Block("9").Maintenance);
    }

    [TestMethod]
    public void CloseOccupiedBlock_RemainsPendingUntilClear()
    {
        var fixture = new TrackControllerTestFixture();

        fixture.Controller.RequestMaintenance(new() { BlockId = "5", RequestedState = MaintenanceState.Closed });
        Assert.AreEqual("Pending closure", fixture.Block("5").Maintenance);

        fixture.Report(rows => rows["5"].Occupancy = OccupancyState.Clear);

        Assert.AreEqual("Closed", fixture.Block("5").Maintenance);
    }

    [TestMethod]
    public void CloseAuthorizedRoute_StopsMovementUntilReopened()
    {
        var fixture = new TrackControllerTestFixture();
        Assert.AreEqual(350d, fixture.Submit().AuthorizedAuthorityMeters);

        fixture.Controller.RequestMaintenance(new() { BlockId = "7", RequestedState = MaintenanceState.Closed });
        TrackControllerTestFixture.AssertStopped(fixture.Movement);

        fixture.Controller.RequestMaintenance(new() { BlockId = "7", RequestedState = MaintenanceState.Open });

        Assert.AreEqual("Open", fixture.Block("7").Maintenance);
        Assert.AreEqual(350d, fixture.Movement.AuthorizedAuthorityMeters);
    }

    [TestMethod]
    public void MaintenanceMode_StopsMovementAndKeepsSignalsRed()
    {
        var fixture = new TrackControllerTestFixture();
        Assert.AreEqual(350d, fixture.Submit().AuthorizedAuthorityMeters);

        fixture.Controller.SetMaintenanceMode(true);

        TrackControllerTestFixture.AssertStopped(fixture.Movement);
        var snapshot = fixture.Controller.GetSnapshot();
        Assert.IsTrue(snapshot.IsMaintenanceMode);
        Assert.IsTrue(snapshot.Blocks.Where(block => block.HasSignal).All(block => block.CommandedSignal == SignalState.Red));
    }
}
