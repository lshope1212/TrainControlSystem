using TrackController.Contracts.Messages;
using TrackController.Core.Services;
using TrackController.Runtime;
using TrainControl.Common.Communication;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrackController.Tests;

[TestClass]
public sealed class ObstructionBufferTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static WaysideConfigurationMessage Map(double speed, params double[] lengths) => new()
    {
        WaysideId = "buffer-test", LineName = "Buffer line", MaxAuthorityBlocksAhead = 50,
        Blocks = lengths.Select((length, i) => new WaysideBlockDefinition
        {
            BlockId = (i + 1).ToString(), LengthMeters = length, SpeedLimitMetersPerSecond = speed,
            NextBlockIds = i + 1 < lengths.Length ? [(i + 2).ToString()] : []
        }).ToList()
    };

    private static MovementSuggestionMessage Request(WaysideConfigurationMessage map, int from, int through, string? predecessor = null) => new()
    {
        RequestId = Guid.NewGuid().ToString("N"), TrainId = "001", TargetBlockId = from.ToString(),
        EntryBlockId = from > 1 ? (from - 1).ToString() : null,
        PathBlockIds = Enumerable.Range(from + 1, through - from).Select(i => i.ToString()).ToList(),
        SuggestedAuthorityMeters = map.Blocks.Skip(from - 1).Take(through - from + 1).Sum(b => b.LengthMeters),
        SuggestedSpeedMetersPerSecond = map.Blocks[0].SpeedLimitMetersPerSecond, PredecessorRequestId = predecessor
    };

    private static List<TrackModelBlockStateMessage> Feedback(WaysideConfigurationMessage map, DateTimeOffset time, string train, string? obstacle, bool closed = false) => map.Blocks.Select(b => new TrackModelBlockStateMessage
    {
        BlockId = b.BlockId, ObservedAtUtc = time,
        Occupancy = b.BlockId == train || (!closed && b.BlockId == obstacle) ? OccupancyState.Occupied : OccupancyState.Clear,
        IsClosed = closed && b.BlockId == obstacle, Signal = SignalState.Green,
        Switch = SwitchPosition.Normal, Crossing = CrossingState.Closed, IsReservedByCtc = false
    }).ToList();

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void VariableLengths_BufferSurvivesHandoffsAndClearsWithoutChangingAuthority(bool plc, bool maintenance)
    {
        var map = Map(8, 300, 50, 50, 50, 50, 50, 50, 100);
        var clock = new Clock();
        var service = new TrackControllerService(map, clock);
        if (plc) service.LoadPlc("wayside.plc", PiRuntimeTests.ProgramSource); else service.SetHardwareMode(false);
        service.ApplyFeedback(Feedback(map, clock.Now, "1", "8", maintenance));
        service.SetSimulation(false, 1);
        var request = Request(map, 1, 7); // CTC has already omitted the obstruction.
        service.SubmitMovement(request);
        var next = Request(map, 2, 7, request.RequestId);
        service.SubmitMovement(next);
        var first = service.GetSnapshot().Blocks.Single(b => b.BlockId == "1");
        Assert.AreEqual(600d, first.AuthorizedAuthorityMeters);
        Assert.AreEqual(8d, first.CommandedSpeedMetersPerSecond);
        var prepared = service.GetSnapshot().Blocks.Single(b => b.BlockId == "2").Continuation!;
        Assert.IsNotNull(prepared);
        Assert.AreEqual(300d, prepared.AuthorizedAuthorityMeters);
        Assert.AreEqual(0d, prepared.CommandedSpeedMetersPerSecond);

        clock.Now += TimeSpan.FromMilliseconds(100);
        service.ApplyFeedback(Feedback(map, clock.Now, "2", "8", maintenance));
        var stopped = service.GetSnapshot().Blocks.Single(b => b.BlockId == "2");
        Assert.AreEqual(next.RequestId, stopped.Request!.RequestId);
        Assert.AreEqual("Restricted", stopped.MovementStatus);
        Assert.AreEqual(300d, stopped.AuthorizedAuthorityMeters);
        Assert.AreEqual(0d, stopped.CommandedSpeedMetersPerSecond, "Entering a shorter block must not shrink the 300 m buffer.");
        var third = Request(map, 3, 7, next.RequestId);
        service.SubmitMovement(third);
        Assert.AreEqual(0d, service.GetSnapshot().Blocks.Single(b => b.BlockId == "3").Continuation!.CommandedSpeedMetersPerSecond);

        clock.Now += TimeSpan.FromMilliseconds(100);
        service.ApplyFeedback(Feedback(map, clock.Now, "2", null));
        var released = service.GetSnapshot().Blocks.Single(b => b.BlockId == "2");
        Assert.AreEqual(300d, released.AuthorizedAuthorityMeters);
        Assert.AreEqual(8d, released.CommandedSpeedMetersPerSecond, "Clearing the obstruction releases the speed hold on the same request.");
        Assert.AreEqual(8d, service.GetSnapshot().Blocks.Single(b => b.BlockId == "3").Continuation!.CommandedSpeedMetersPerSecond);
    }

    [TestMethod]
    public void ShortBlocks_BufferAlsoCoversConservativeBrakingDistance()
    {
        var map = Map(20, Enumerable.Repeat(50d, 10).ToArray());
        var service = new TrackControllerService(map);
        service.SetHardwareMode(false);
        service.ApplyFeedback(Feedback(map, DateTimeOffset.UtcNow, "1", "10"));
        service.SetSimulation(false, 1);
        var request = Request(map, 1, 9);
        service.SubmitMovement(request);
        service.SubmitMovement(Request(map, 2, 9, request.RequestId));
        Assert.AreEqual(20d, service.GetSnapshot().Blocks.Single(b => b.BlockId == "1").CommandedSpeedMetersPerSecond);
        var next = service.GetSnapshot().Blocks.Single(b => b.BlockId == "2").Continuation!;
        Assert.AreEqual(400d, next.AuthorizedAuthorityMeters);
        Assert.AreEqual(0d, next.CommandedSpeedMetersPerSecond);
        double stop = 20 * TrackControllerService.BufferResponseSeconds + 20 * 20 / (2 * TrackControllerService.BufferBrakeDeceleration);
        Assert.IsLessThan(next.AuthorizedAuthorityMeters, stop + TrackControllerService.BufferClearanceMeters);
    }

    [TestMethod]
    public void ClearRouteAndExpiredFeedback_DoNotCreatePermission()
    {
        var map = Map(8, 100, 100, 100, 100);
        var clock = new Clock();
        var service = new TrackControllerService(map, clock);
        service.LoadPlc("wayside.plc", PiRuntimeTests.ProgramSource);
        service.ApplyFeedback(Feedback(map, clock.Now, "1", null));
        service.SetSimulation(false, 1);
        service.SubmitMovement(Request(map, 1, 3));
        var before = service.GetSnapshot().Authorizations.Single();
        Assert.AreEqual(8d, before.CommandedSpeedMetersPerSecond);
        Assert.IsFalse(before.ObstructionSpeedHold);
        clock.Now += TimeSpan.FromSeconds(6);
        Assert.AreEqual(0d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);
    }

    [TestMethod]
    public async Task Pi_TransportsZeroSpeedHoldWithoutWithdrawingAuthority()
    {
        var map = Map(8, 100, 50, 50, 100);
        await using var server = new PiRuntimeServer(0);
        server.Start();
        await using var remote = new PiWaysideRuntime("127.0.0.1", server.Port, map, "wayside.plc", PiRuntimeTests.ProgramSource);
        await PiRuntimeTests.Send(remote, Feedback(map, DateTimeOffset.UtcNow, "2", "4"));
        await PiRuntimeTests.Send(remote, MessageSerializer.CreateEnvelope("SetSimulation", new { paused = false, speedMultiplier = 1 }));
        await PiRuntimeTests.Send(remote, Request(map, 2, 3));
        var result = (await remote.PollAsync()).Authorizations.Single();
        Assert.AreEqual("Restricted", result.MovementStatus);
        Assert.IsTrue(result.ObstructionSpeedHold);
        Assert.AreEqual(0d, result.CommandedSpeedMetersPerSecond);
        Assert.AreEqual(100d, result.AuthorizedAuthorityMeters);
    }
}
