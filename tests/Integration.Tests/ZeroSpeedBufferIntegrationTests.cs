using CTC.Core.Models;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrainControl.Integration.Tests;

public sealed partial class FailureRecoveryIntegrationTests
{
    [TestMethod]
    [Timeout(240_000, CooperativeCancellation = true)]
    [DataRow(false, 5d)]
    [DataRow(true, 5d)]
    [DataRow(false, 10d)]
    public async Task ZeroSpeedBuffer_PreservesCtcTracking_StopsBeforeObstruction_AndReleases(bool maintenance, double multiplier)
    {
        const string obstruction = "GREEN-69";
        var timeout = TimeSpan.FromSeconds(65);
        await using var run = await DispatchedRun.StartAsync("Green", Route, schedule: ScheduleOf(DirectStops), clockMultiplier: multiplier,
            prepareTrack: maintenance ? null : track => track.ApplyFailures(new TrackModelFailureCommandMessage { BlockId = obstruction, BrokenRail = true }),
            beforeResume: maintenance ? async system =>
            {
                await system.OnCtcAsync(ctc => ctc.CloseBlockAsync(obstruction));
                await LiveSystem.UntilAsync(() => system.OnCtc(ctc => ctc.State.FindBlock(obstruction)!.ConfirmedMaintenanceState == MaintenanceState.Closed),
                    "maintenance is confirmed before dispatch");
            } : null);
        await using var observer = new Observer(run);
        await observer.MarkFaultAsync(obstruction, maintenance ? "maintenance" : "broken rail");
        await LiveSystem.UntilAsync(async () => (await PhysicalAsync(run)).Velocity > 1,
            "the train approaches the buffer", timeout);
        await LiveSystem.UntilAsync(async () => (await CtcTrain(run)).MovementRequest is
            { IsMovementAuthorized: true, AuthorizedAuthorityMeters: > 0, AuthorizedSpeedMetersPerSecond: 0 },
            "CTC receives positive authority and zero commanded speed", timeout);
        await UntilStandingAsync(run, timeout, "zero commanded speed stops the train before the obstruction");
        await AssertHeldShortOfAsync(run, observer, obstruction, faultReportsOccupancy: !maintenance);
        var waiting = await CtcTrain(run);
        Assert.IsTrue(waiting.LocationTracking.SupportsMovementPlanning, "The unmodified CTC must retain supported tracking.");
        Assert.IsNotNull(waiting.MovementRequest);
        Assert.AreEqual(MovementAuthorizationState.Restricted, waiting.MovementRequest.Authorization);
        Assert.IsGreaterThan(0d, waiting.MovementRequest.AuthorizedAuthorityMeters);
        var physical = await PhysicalAsync(run);
        Assert.AreEqual(physical.Head, waiting.CurrentBlockId);
        Assert.AreNotEqual(obstruction, physical.Head);

        int sentBefore = run.TrainController.Sink.Sent.Count;
        if (maintenance) await run.System.OnCtcAsync(ctc => ctc.ReopenBlockAsync(obstruction));
        else await InjectAsync(run.System, obstruction, null);
        observer.ClearFault(obstruction);
        await UntilTractionAsync(run, sentBefore, timeout, "clearing the obstruction releases the speed hold");
        await LiveSystem.UntilAsync(async () => (await PhysicalAsync(run)).Position > physical.Position + 10,
            "the train moves again without a manual replan", timeout);
        await UntilCtcAtAsync(run, obstruction, timeout);
        Assert.IsEmpty(observer.Violations, string.Join(" | ", observer.Violations));
    }
}
