using TrainControl.Common.Communication;
using TrainControl.Contracts.Enums;
using static TrainControl.Integration.Tests.FailureRecoveryIntegrationTests;

namespace TrainControl.Integration.Tests;

[TestClass]
[DoNotParallelize]
public sealed class MaintenanceAuthorityRefreshIntegrationTests
{
    [TestMethod]
    [Timeout(180_000, CooperativeCancellation = true)]
    public async Task MaintenanceToggle_BeforeClosedBlock_KeepsTrainStoppedUntilBlockReopens()
    {
        const string obstruction = "GREEN-69";
        var timeout = TimeSpan.FromSeconds(65);
        await using var run = await DispatchedRun.StartAsync("Green", Route,
            schedule: ScheduleOf(DirectStops), clockMultiplier: 5,
            beforeResume: async system =>
            {
                await system.OnCtcAsync(ctc => ctc.CloseBlockAsync(obstruction));
                await LiveSystem.UntilAsync(() => system.OnCtc(ctc =>
                    ctc.State.FindBlock(obstruction)!.ConfirmedMaintenanceState == MaintenanceState.Closed),
                    "the obstruction is closed before dispatch");
            });
        run.TrainController.Subsystem.Registry.Get("TRAIN-001").SetEngineerSettings(kp: 100_000, ki: 10_000);
        await using var observer = new Observer(run);
        await observer.MarkFaultAsync(obstruction, "maintenance");
        await LiveSystem.UntilAsync(async () => (await PhysicalAsync(run)).Velocity > 1,
            "the train approaches the obstruction", timeout);
        await UntilStandingAsync(run, timeout, "the train initially stops before the closed block");
        await AssertHeldShortOfAsync(run, observer, obstruction, faultReportsOccupancy: false);
        var initial = await PhysicalAsync(run);

        // Scenario 2 enables global maintenance for a manual switch on another line.
        // Leaving that mode restores the block-entry authority while this train is mid-block.
        await run.System.SendToTrackControllerAsync(MessageSerializer.CreateEnvelope("SetMaintenanceMode", new { enabled = true }));
        await LiveSystem.UntilAsync(() => Task.FromResult(run.System.Wayside!.LatestSnapshot.IsMaintenanceMode),
            "Track Controller maintenance mode is enabled");
        await LiveSystem.UntilAsync(async () => (await PhysicalAsync(run)).Authority == 0,
            "maintenance removes the train's authority");
        await run.System.SendToTrackControllerAsync(MessageSerializer.CreateEnvelope("SetMaintenanceMode", new { enabled = false }));
        await LiveSystem.UntilAsync(() => Task.FromResult(!run.System.Wayside!.LatestSnapshot.IsMaintenanceMode),
            "Track Controller maintenance ends while the obstruction remains closed");
        await LiveSystem.UntilAsync(async () => (await PhysicalAsync(run)).Authority > 0,
            "authority is restored to the train's block");
        await Task.Delay(TimeSpan.FromSeconds(3));

        var held = await PhysicalAsync(run);
        Assert.IsLessThan(0.05, held.Velocity, "Restoring authority must not restart the train toward the closed block.");
        Assert.IsLessThan(0.1, Math.Abs(held.Position - initial.Position), "The standing train must remain in place.");
        await AssertHeldShortOfAsync(run, observer, obstruction, faultReportsOccupancy: false);
        Assert.IsTrue((await CtcTrain(run)).LocationTracking.SupportsMovementPlanning,
            "CTC must retain the train's location after maintenance mode is toggled.");

        int sentBefore = run.TrainController.Sink.Sent.Count;
        await run.System.OnCtcAsync(ctc => ctc.ReopenBlockAsync(obstruction));
        observer.ClearFault(obstruction);
        await UntilTractionAsync(run, sentBefore, timeout, "reopening the obstruction releases the train");
        await UntilCtcAtAsync(run, obstruction, timeout);
        Assert.IsEmpty(observer.Violations, string.Join(" | ", observer.Violations));
    }
}
