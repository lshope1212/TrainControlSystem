using TrainControl.Contracts.Enums;

namespace TrackController.Tests.Lab10;

/// <summary>Switch, signal, and crossing commands remain separate from reported equipment state.</summary>
[TestClass]
[TestCategory("Lab10")]
public sealed class TrackControllerEquipmentTests
{
    [TestMethod]
    [DataRow("5")]
    [DataRow("6")]
    [DataRow("7")]
    [DataRow("10")]
    public void OccupiedSwitchProtectionZone_RejectsSwitchMovement(string occupied)
    {
        var scenario = new TrackControllerTestFixture();
        scenario.Report(rows =>
        {
            foreach (var row in rows.Values) row.Occupancy = OccupancyState.Clear;
            rows[occupied].Occupancy = OccupancyState.Occupied;
        });

        Assert.ThrowsExactly<InvalidOperationException>(() => scenario.Controller.RequestSwitch(new()
        {
            BlockId = "6", RequestedPosition = SwitchPosition.Reverse,
        }));
        Assert.AreEqual(SwitchPosition.Normal, scenario.Block("6").ReportedSwitch);
        Assert.AreNotEqual(SwitchPosition.Reverse, scenario.Block("6").CommandedSwitch);
    }

    [TestMethod]
    public void SwitchCommand_DoesNotChangeReportedPosition()
    {
        var scenario = new TrackControllerTestFixture();
        scenario.Report(rows => { foreach (var row in rows.Values) row.Occupancy = OccupancyState.Clear; });

        scenario.Controller.RequestSwitch(new() { BlockId = "6", RequestedPosition = SwitchPosition.Reverse });

        Assert.AreEqual(SwitchPosition.Reverse, scenario.Block("6").CommandedSwitch);
        Assert.AreEqual(SwitchPosition.Normal, scenario.Block("6").ReportedSwitch);

        scenario.Report(rows => rows["6"].Switch = SwitchPosition.Reverse);
        Assert.AreEqual(SwitchPosition.Reverse, scenario.Block("6").ReportedSwitch);
    }

    [TestMethod]
    public void MisalignedSwitch_WithholdsRouteUntilAligned()
    {
        var scenario = new TrackControllerTestFixture();
        scenario.Report(rows => rows["6"].Switch = SwitchPosition.Reverse);
        TrackControllerTestFixture.AssertStopped(scenario.Submit());

        scenario.Report(rows => rows["6"].Switch = SwitchPosition.Normal);

        Assert.AreEqual(350d, scenario.Movement.AuthorizedAuthorityMeters, 1e-6);
    }

    [TestMethod]
    [DataRow("7")]
    [DataRow("8")]
    [DataRow("9")]
    public void Crossing_ClosesForOccupancyAndReopensWhenClear(string occupied)
    {
        var scenario = new TrackControllerTestFixture();
        Assert.AreEqual(CrossingState.Open, scenario.Block("8").CommandedCrossing);

        scenario.Report(rows => rows[occupied].Occupancy = OccupancyState.Occupied);
        Assert.AreEqual(CrossingState.Closed, scenario.Block("8").CommandedCrossing);

        scenario.Report(rows => rows[occupied].Occupancy = OccupancyState.Clear);
        Assert.AreEqual(CrossingState.Open, scenario.Block("8").CommandedCrossing);
    }

    [TestMethod]
    public void RedSignal_WithholdsAuthorityUntilProceedFeedback()
    {
        var scenario = new TrackControllerTestFixture();
        scenario.Report(rows => rows["6"].Signal = SignalState.Red);

        TrackControllerTestFixture.AssertStopped(scenario.Submit());
        Assert.AreEqual(SignalState.Red, scenario.Block("6").ReportedSignal);

        scenario.Report(rows => rows["6"].Signal = SignalState.Green);
        Assert.AreEqual(350d, scenario.Movement.AuthorizedAuthorityMeters, 1e-6);
    }

    [TestMethod]
    public void YellowSignal_CapsSpeedWithoutIncreasingAuthority()
    {
        var scenario = new TrackControllerTestFixture();
        Assert.AreEqual(12d, scenario.Submit().AuthorizedSpeedMetersPerSecond);

        scenario.Report(rows => rows["6"].Signal = SignalState.Yellow);

        Assert.AreEqual(5d, scenario.Movement.AuthorizedSpeedMetersPerSecond, 1e-6);
        Assert.AreEqual(350d, scenario.Movement.AuthorizedAuthorityMeters, 1e-6);
    }
}
