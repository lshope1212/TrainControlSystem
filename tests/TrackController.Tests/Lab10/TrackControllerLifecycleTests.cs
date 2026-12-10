using TrackController.Core.Services;
using TrainControl.Contracts.Enums;

namespace TrackController.Tests.Lab10;

/// <summary>Startup, watchdogs, pause, and PLC replacement. Test time advances without sleeps.</summary>
[TestClass]
[TestCategory("Lab10")]
public sealed class TrackControllerLifecycleTests
{
    [TestMethod]
    public void Startup_IsPausedUntilValidPlcIsLoaded()
    {
        var controller = new TrackControllerService();
        var snapshot = controller.GetSnapshot();

        Assert.IsTrue(snapshot.IsHardwareMode);
        Assert.IsTrue(snapshot.IsPaused);
        Assert.IsEmpty(snapshot.Authorizations);
        Assert.IsTrue(snapshot.Blocks.Where(block => block.HasSignal).All(block => block.CommandedSignal == SignalState.Red));
        Assert.AreEqual(CrossingState.Closed, snapshot.Blocks.Single(block => block.HasCrossing).CommandedCrossing);
        Assert.ThrowsExactly<InvalidOperationException>(() => controller.SetSimulation(false, 1));
    }

    [TestMethod]
    public void FeedbackTimeout_StopsMovementUntilFreshFeedback()
    {
        var scenario = new TrackControllerTestFixture();
        Assert.AreEqual(350d, scenario.Submit().AuthorizedAuthorityMeters);

        scenario.Clock.Advance(5.1); // Feedback timeout is 5 s; the CTC request lasts 10 s.
        TrackControllerTestFixture.AssertStopped(scenario.Movement);
        Assert.IsFalse(scenario.Block("5").IsFresh);

        scenario.Report();
        Assert.IsTrue(scenario.Block("5").IsFresh);
        Assert.AreEqual(350d, scenario.Movement.AuthorizedAuthorityMeters, 1e-6);
    }

    [TestMethod]
    public void ExpiredRequest_IsNotRestoredByTrackFeedback()
    {
        var scenario = new TrackControllerTestFixture();
        Assert.AreEqual(350d, scenario.Submit().AuthorizedAuthorityMeters);

        scenario.Clock.Advance(10.1);
        scenario.Report();

        Assert.IsTrue(scenario.Block("5").IsFresh, "Feedback is fresh, so the request watchdog must cause the stop.");
        TrackControllerTestFixture.AssertStopped(scenario.Movement);
        StringAssert.Contains(scenario.Movement.MovementReason, "expired");
    }

    [TestMethod]
    public void Pause_StopsMovementAndResumeRestoresValidRequest()
    {
        var scenario = new TrackControllerTestFixture();
        Assert.AreEqual(350d, scenario.Submit().AuthorizedAuthorityMeters);

        scenario.Controller.SetSimulation(true, 1);
        TrackControllerTestFixture.AssertStopped(scenario.Movement);

        scenario.Controller.SetSimulation(false, 1);
        Assert.AreEqual(350d, scenario.Movement.AuthorizedAuthorityMeters, 1e-6);
    }

    [TestMethod]
    public void InvalidPlcReplacement_StopsMovementAndBlocksResume()
    {
        var scenario = new TrackControllerTestFixture();
        Assert.AreEqual(350d, scenario.Submit().AuthorizedAuthorityMeters);

        Assert.ThrowsExactly<ArgumentException>(() => scenario.Controller.LoadPlc("invalid.plc", "allow_route = 42"));

        TrackControllerTestFixture.AssertStopped(scenario.Movement);
        Assert.ThrowsExactly<InvalidOperationException>(() => scenario.Controller.SetSimulation(false, 1));
    }

    [TestMethod]
    public void ValidPlcReplacement_RequiresResume()
    {
        var scenario = new TrackControllerTestFixture();
        Assert.AreEqual(350d, scenario.Submit().AuthorizedAuthorityMeters);

        scenario.Controller.LoadPlc("replacement.plc", TrackControllerTestFixture.PlcSource);
        Assert.IsTrue(scenario.Controller.GetSnapshot().IsPaused);
        TrackControllerTestFixture.AssertStopped(scenario.Movement);

        scenario.Controller.SetSimulation(false, 1);
        Assert.AreEqual(350d, scenario.Movement.AuthorizedAuthorityMeters, 1e-6);
    }

    [TestMethod]
    public void ReoccupiedOrigin_CannotReuseRetiredRequest()
    {
        var scenario = new TrackControllerTestFixture();
        var request = scenario.Request();
        Assert.AreEqual(350d, scenario.Submit(request).AuthorizedAuthorityMeters);

        scenario.Report(rows => rows["5"].Occupancy = OccupancyState.Clear);
        scenario.Report(rows => rows["5"].Occupancy = OccupancyState.Occupied);

        TrackControllerTestFixture.AssertStopped(scenario.Movement);
        Assert.ThrowsExactly<RetiredMovementRequestException>(() => scenario.Controller.SubmitMovement(request));
    }

    [TestMethod]
    public void InvalidFeedbackBatch_DoesNotPartiallyApply()
    {
        var scenario = new TrackControllerTestFixture();
        Assert.AreEqual(350d, scenario.Submit().AuthorizedAuthorityMeters);
        scenario.Clock.Advance(0.1);

        Assert.ThrowsExactly<ArgumentException>(() => scenario.Controller.ApplyFeedback([
            new() { BlockId = "5", ObservedAtUtc = scenario.Clock.Now, Occupancy = OccupancyState.Clear },
            new() { BlockId = "not-owned", ObservedAtUtc = scenario.Clock.Now, Occupancy = OccupancyState.Clear },
        ]));

        Assert.AreEqual(OccupancyState.Occupied, scenario.Block("5").Occupancy);
        Assert.AreEqual(350d, scenario.Movement.AuthorizedAuthorityMeters, 1e-6);
    }
}
