using TrackController.Contracts.Messages;
using TrackController.Core.Models;
using TrackController.Core.Services;
using TrackController.Runtime;
using TrainControl.Common.Communication;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrackController.Tests;

[TestClass]
public sealed class AuthorityWindowTests
{
    private static WaysideConfigurationMessage Map() => new()
    {
        Blocks = Enumerable.Range(1, 30).Select(i => new WaysideBlockDefinition
        {
            BlockId = i.ToString(), LengthMeters = 100, SpeedLimitMetersPerSecond = 15,
            NextBlockIds = i < 30 ? [(i + 1).ToString()] : []
        }).ToList()
    };

    private static MovementSuggestionMessage Request(int from = 1, int through = 30) => new()
    {
        RequestId = Guid.NewGuid().ToString("N"), TrainId = "001", TargetBlockId = from.ToString(),
        EntryBlockId = from > 1 ? (from - 1).ToString() : null,
        PathBlockIds = Enumerable.Range(from + 1, through - from).Select(i => i.ToString()).ToList(),
        SuggestedAuthorityMeters = (through - from + 1) * 100, SuggestedSpeedMetersPerSecond = 10
    };

    private static TrackControllerService Start(WaysideConfigurationMessage map, bool plc)
    {
        var service = new TrackControllerService(map);
        if (plc) service.LoadPlc("wayside.plc", PiRuntimeTests.ProgramSource); else service.SetHardwareMode(false);
        service.ApplyFeedback(PiRuntimeTests.Clear(map, "1"));
        service.SetSimulation(false, 1);
        return service;
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DefaultWindow_LimitsDistanceAndReservations_WithoutArtificialSpeedRestriction(bool plc)
    {
        var map = Map();
        map.Blocks[0].LengthMeters = 300;
        map.Blocks[2].LengthMeters = 50;
        var service = Start(map, plc);
        var request = Request();
        service.SubmitMovement(request);
        var snapshot = service.GetSnapshot();
        var grant = snapshot.Authorizations.Single();
        Assert.AreEqual(750d, grant.AuthorizedAuthorityMeters);
        Assert.AreEqual(10d, grant.CommandedSpeedMetersPerSecond);
        Assert.AreEqual(3000d, grant.Request!.SuggestedAuthorityMeters, "The CTC request is preserved.");
        Assert.IsTrue(snapshot.Blocks.Take(6).All(b => b.IsReservedByCtc == true));
        Assert.IsTrue(snapshot.Blocks.Skip(6).All(b => b.IsReservedByCtc == false));

        service.SubmitMovement(request); // A renewal cannot advance the endpoint.
        Assert.AreEqual(750d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void DistantEquipment_RemainsAvailableForAnotherTrain(bool plc)
    {
        var map = Map();
        map.Blocks[11].NextBlockIds = ["7"];
        var junction = map.Blocks[7];
        junction.NextBlockIds = ["9", "20"];
        junction.StemBlockId = "7";
        junction.NormalNextBlockId = "9";
        junction.ReverseNextBlockId = "20";
        junction.SwitchProtectionBlockIds = ["7", "8", "9", "20"];
        junction.HasSignal = true;
        var crossing = map.Blocks[8];
        crossing.HasCrossing = true;
        crossing.CrossingProtectionBlockIds = ["8", "9", "10"];
        var service = Start(map, plc);
        var feedback = PiRuntimeTests.Clear(map, "1");
        feedback.Single(b => b.BlockId == "11").Occupancy = OccupancyState.Occupied;
        service.ApplyFeedback(feedback);
        service.SubmitMovement(Request(1, 10));
        var distant = service.GetSnapshot().Blocks.Single(b => b.BlockId == "8");
        Assert.AreEqual(SignalState.Red, distant.CommandedSignal);
        Assert.AreEqual("", distant.SwitchAlignment);
        Assert.IsFalse(distant.IsReservedByCtc);
        Assert.AreEqual(CrossingState.Open, service.GetSnapshot().Blocks.Single(b => b.BlockId == "9").CommandedCrossing);

        var second = Request(11, 12);
        second.TrainId = "002";
        second.EntryBlockId = null;
        second.PathBlockIds = ["12", "7", "8", "20", "21"];
        second.SuggestedAuthorityMeters = 600;
        service.SubmitMovement(second);
        Assert.AreEqual(SwitchPosition.Reverse, service.GetSnapshot().Blocks.Single(b => b.BlockId == "8").CommandedSwitch,
            "The distant first train must not lock the other train's switch.");
        feedback.Single(b => b.BlockId == "8").Switch = SwitchPosition.Reverse;
        feedback.ForEach(b => b.ObservedAtUtc = DateTimeOffset.UtcNow);
        service.ApplyFeedback(feedback);
        Assert.AreEqual(600d, service.GetSnapshot().Blocks.Single(b => b.BlockId == "11").AuthorizedAuthorityMeters);
        Assert.AreEqual(600d, service.GetSnapshot().Blocks.Single(b => b.BlockId == "1").AuthorizedAuthorityMeters);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Handoff_CarriesOldEndpoint_AndFreshRequestAdvancesWindow(bool plc)
    {
        var map = Map();
        var service = Start(map, plc);
        var active = Request();
        service.SubmitMovement(active);
        for (int block = 2; block <= 12; block++)
        {
            var successor = Request(block);
            successor.PredecessorRequestId = active.RequestId;
            service.SubmitMovement(successor);
            Assert.AreEqual(500d, service.GetSnapshot().Blocks.Single(b => b.BlockId == block.ToString()).Continuation!.AuthorizedAuthorityMeters);
            service.ApplyFeedback(PiRuntimeTests.Clear(map, block.ToString()));
            Assert.AreEqual(500d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);
            service.SubmitMovement(successor);
            Assert.AreEqual(500d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters, "Renewal keeps the carried endpoint.");
            active = Request(block);
            service.SubmitMovement(active);
            Assert.AreEqual(600d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);
            Assert.IsTrue(service.GetSnapshot().Blocks.Where(b => int.Parse(b.BlockId) >= block + 6).All(b => b.IsReservedByCtc == false));
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BoundedWindow_StillStopsForMaintenanceAndRetainsSpeedBuffer(bool plc)
    {
        var map = Map();
        var service = Start(map, plc);
        var feedback = PiRuntimeTests.Clear(map, "1");
        feedback.Single(b => b.BlockId == "5").IsClosed = true;
        service.ApplyFeedback(feedback);
        service.SubmitMovement(Request());
        Assert.AreEqual(400d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);
        feedback = PiRuntimeTests.Clear(map, "4");
        feedback.Single(b => b.BlockId == "5").IsClosed = true;
        service.ApplyFeedback(feedback);
        service.SubmitMovement(Request(4));
        var held = service.GetSnapshot().Authorizations.Single(b => b.BlockId == "4");
        Assert.AreEqual(100d, held.AuthorizedAuthorityMeters);
        Assert.AreEqual(0d, held.CommandedSpeedMetersPerSecond);
    }

    [TestMethod]
    public async Task Pi_EnforcesTheConfiguredWindow()
    {
        var map = Map();
        map.MaxAuthorityBlocksAhead = 3;
        await using var server = new PiRuntimeServer(0);
        server.Start();
        await using var remote = new PiWaysideRuntime("127.0.0.1", server.Port, map, "wayside.plc", PiRuntimeTests.ProgramSource);
        await PiRuntimeTests.Send(remote, PiRuntimeTests.Clear(map, "1"));
        await PiRuntimeTests.Send(remote, MessageSerializer.CreateEnvelope("SetSimulation", new { paused = false, speedMultiplier = 1 }));
        await PiRuntimeTests.Send(remote, Request());
        var snapshot = await remote.PollAsync();
        Assert.AreEqual(400d, snapshot.Authorizations.Single().AuthorizedAuthorityMeters);
        Assert.IsTrue(snapshot.Blocks.Skip(4).All(b => b.IsReservedByCtc == false));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SwitchBeyondWindow_CanBePreparedBeforeItsApproachIsGranted(bool plc)
    {
        var map = Map();
        var junction = map.Blocks[6];
        junction.NextBlockIds = ["8", "10"];
        junction.StemBlockId = "6";
        junction.NormalNextBlockId = "8";
        junction.ReverseNextBlockId = "10";
        junction.SwitchProtectionBlockIds = ["6", "7", "8", "10"];
        map.Blocks[3].HasSignal = true; // A carried grant must keep its own signals permissive.
        var service = Start(map, plc);
        var first = Request(1, 7);
        first.PathBlockIds.AddRange(["10", "11", "12"]);
        first.SuggestedAuthorityMeters = 1000;
        service.SubmitMovement(first);
        Assert.AreEqual(500d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters,
            "Stop the grant before an unprepared switch's protection zone; otherwise that grant locks its own future switch throw.");
        Assert.AreEqual("", service.GetSnapshot().Blocks.Single(b => b.BlockId == "7").SwitchAlignment,
            "The distant switch is not prepared until it enters the configured window.");
        var successor = Request(2, 7);
        successor.PathBlockIds.AddRange(["10", "11", "12"]);
        successor.SuggestedAuthorityMeters = 900;
        successor.PredecessorRequestId = first.RequestId;
        service.SubmitMovement(successor);
        var feedback = PiRuntimeTests.Clear(map, "2");
        service.ApplyFeedback(feedback);
        Assert.AreEqual(SwitchPosition.Reverse, service.GetSnapshot().Blocks.Single(b => b.BlockId == "7").CommandedSwitch,
            "The earlier grant must not lock the switch as it enters the window.");
        Assert.AreEqual(400d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);
        feedback.Single(b => b.BlockId == "7").Switch = SwitchPosition.Reverse;
        feedback.ForEach(b => b.ObservedAtUtc = DateTimeOffset.UtcNow);
        service.ApplyFeedback(feedback);
        successor.RequestId = Guid.NewGuid().ToString("N");
        successor.PredecessorRequestId = null;
        service.SubmitMovement(successor);
        Assert.AreEqual(600d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);
    }

    private static WaysideConfigurationMessage EdgeMap()
    {
        var map = Map();
        var junction = map.Blocks[5];
        junction.NextBlockIds = ["7", "10"];
        junction.StemBlockId = "5";
        junction.NormalNextBlockId = "7";
        junction.ReverseNextBlockId = "10";
        junction.SwitchProtectionBlockIds = ["5", "6", "7", "10"];
        map.Blocks[9].HasSignal = true;
        return map;
    }

    private static MovementSuggestionMessage EdgeRequest(int from = 1) => new()
    {
        RequestId = Guid.NewGuid().ToString("N"), TrainId = "001", TargetBlockId = from.ToString(),
        EntryBlockId = from > 1 ? (from - 1).ToString() : null,
        PathBlockIds = Enumerable.Range(from + 1, 6 - from).Select(i => i.ToString()).Concat(["10", "11", "12"]).ToList(),
        SuggestedAuthorityMeters = (10 - from) * 100, SuggestedSpeedMetersPerSecond = 10
    };

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SwitchAtWindowEnd_UsesRouteExit_WithoutExtendingGrant_AndHandsOffWithoutZero(bool plc)
    {
        var map = EdgeMap();
        var service = Start(map, plc);
        var first = EdgeRequest();
        service.SubmitMovement(first);
        var snapshot = service.GetSnapshot();
        Assert.AreEqual(SwitchPosition.Reverse, snapshot.Blocks.Single(b => b.BlockId == "6").CommandedSwitch);
        Assert.AreEqual(0d, snapshot.Authorizations.Single().AuthorizedAuthorityMeters, "Wait for physical alignment confirmation.");
        Assert.IsFalse(snapshot.Blocks.Single(b => b.BlockId == "10").IsReservedByCtc, "The exit is only topology context.");
        Assert.AreEqual(SignalState.Red, snapshot.Blocks.Single(b => b.BlockId == "10").CommandedSignal);

        var feedback = PiRuntimeTests.Clear(map, "1");
        feedback.Single(b => b.BlockId == "6").Switch = SwitchPosition.Reverse;
        feedback.Single(b => b.BlockId == "10").Signal = SignalState.Red;
        service.ApplyFeedback(feedback);
        Assert.AreEqual(600d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);

        var successor = EdgeRequest(2);
        successor.PredecessorRequestId = first.RequestId;
        service.SubmitMovement(successor);
        Assert.AreEqual(500d, service.GetSnapshot().Blocks.Single(b => b.BlockId == "2").Continuation!.AuthorizedAuthorityMeters);
        feedback.Single(b => b.BlockId == "1").Occupancy = OccupancyState.Clear;
        feedback.Single(b => b.BlockId == "2").Occupancy = OccupancyState.Occupied;
        feedback.ForEach(b => b.ObservedAtUtc = DateTimeOffset.UtcNow);
        service.ApplyFeedback(feedback);
        Assert.AreEqual(500d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters,
            "Moving the window must not cause a late switch throw and an unnecessary zero.");
        Assert.AreEqual(SignalState.Green, service.GetSnapshot().Blocks.Single(b => b.BlockId == "10").CommandedSignal);
        service.SubmitMovement(successor);
        Assert.AreEqual(500d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters,
            "The carried grant remains valid while the signal beyond its endpoint is still red.");
        feedback.Single(b => b.BlockId == "10").Signal = SignalState.Green;
        feedback.ForEach(b => b.ObservedAtUtc = DateTimeOffset.UtcNow);
        service.ApplyFeedback(feedback);
        service.SubmitMovement(EdgeRequest(2));
        Assert.AreEqual(600d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);
        Assert.AreEqual(SwitchPosition.Reverse, service.GetSnapshot().Blocks.Single(b => b.BlockId == "6").CommandedSwitch);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SwitchAtWindowEnd_StillHonorsProtectionZone_ThenRecovers(bool plc)
    {
        var map = EdgeMap();
        var service = Start(map, plc);
        var feedback = PiRuntimeTests.Clear(map, "1");
        feedback.Single(b => b.BlockId == "7").IsClosed = true; // Unused leg, outside the window.
        service.ApplyFeedback(feedback);
        service.SubmitMovement(EdgeRequest());
        Assert.AreEqual(SwitchPosition.Normal, service.GetSnapshot().Blocks.Single(b => b.BlockId == "6").CommandedSwitch);
        Assert.AreEqual(0d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);

        feedback.Single(b => b.BlockId == "7").IsClosed = false;
        feedback.ForEach(b => b.ObservedAtUtc = DateTimeOffset.UtcNow);
        service.ApplyFeedback(feedback);
        Assert.AreEqual(SwitchPosition.Reverse, service.GetSnapshot().Blocks.Single(b => b.BlockId == "6").CommandedSwitch);
        Assert.AreEqual(0d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);
        feedback.Single(b => b.BlockId == "6").Switch = SwitchPosition.Reverse;
        feedback.ForEach(b => b.ObservedAtUtc = DateTimeOffset.UtcNow);
        service.ApplyFeedback(feedback);
        Assert.AreEqual(600d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void AuthorityEndingInsideSwitch_StillUsesItsExitContext(bool plc)
    {
        var map = EdgeMap();
        var service = Start(map, plc);
        var request = EdgeRequest();
        request.SuggestedAuthorityMeters = 550;
        service.SubmitMovement(request);
        Assert.AreEqual(SwitchPosition.Reverse, service.GetSnapshot().Blocks.Single(b => b.BlockId == "6").CommandedSwitch);
        Assert.AreEqual(0d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);
        var feedback = PiRuntimeTests.Clear(map, "1");
        feedback.Single(b => b.BlockId == "6").Switch = SwitchPosition.Reverse;
        service.ApplyFeedback(feedback);
        Assert.AreEqual(550d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);
        Assert.IsFalse(service.GetSnapshot().Blocks.Single(b => b.BlockId == "10").IsReservedByCtc);
    }

    [TestMethod]
    public void UnsafePlc_CannotIgnoreMisalignmentAtWindowEnd()
    {
        var map = EdgeMap();
        var service = Start(map, true);
        var unsafeProgram = System.Text.RegularExpressions.Regex.Replace(PiRuntimeTests.ProgramSource,
            @"(?m)^direction_ok = [^\r\n]+", "direction_ok = true");
        unsafeProgram = System.Text.RegularExpressions.Regex.Replace(unsafeProgram,
            @"(?m)^switch_move = [^\r\n]+", "switch_move = false");
        service.LoadPlc("unsafe.plc", unsafeProgram);
        service.SetSimulation(false, 1);
        service.SubmitMovement(EdgeRequest());
        var result = service.GetSnapshot().Authorizations.Single();
        Assert.AreEqual(0d, result.AuthorizedAuthorityMeters);
        StringAssert.Contains(result.MovementReason, "Independent safety check");
    }

    [TestMethod]
    public async Task Pi_AlignsWindowEndSwitch_BeforeGranting_AndKeepsTheLimit()
    {
        var map = EdgeMap();
        await using var server = new PiRuntimeServer(0);
        server.Start();
        await using var remote = new PiWaysideRuntime("127.0.0.1", server.Port, map, "wayside.plc", PiRuntimeTests.ProgramSource);
        var feedback = PiRuntimeTests.Clear(map, "1");
        await PiRuntimeTests.Send(remote, feedback);
        await PiRuntimeTests.Send(remote, MessageSerializer.CreateEnvelope("SetSimulation", new { paused = false, speedMultiplier = 1 }));
        await PiRuntimeTests.Send(remote, EdgeRequest());
        var snapshot = await remote.PollAsync();
        Assert.AreEqual(SwitchPosition.Reverse, snapshot.Blocks.Single(b => b.BlockId == "6").CommandedSwitch);
        Assert.AreEqual(0d, snapshot.Authorizations.Single().AuthorizedAuthorityMeters);
        feedback.Single(b => b.BlockId == "6").Switch = SwitchPosition.Reverse;
        feedback.ForEach(b => b.ObservedAtUtc = DateTimeOffset.UtcNow);
        await PiRuntimeTests.Send(remote, feedback);
        snapshot = await remote.PollAsync();
        Assert.AreEqual(600d, snapshot.Authorizations.Single().AuthorizedAuthorityMeters);
        Assert.IsFalse(snapshot.Blocks.Single(b => b.BlockId == "10").IsReservedByCtc);
        Assert.AreEqual(SignalState.Red, snapshot.Blocks.Single(b => b.BlockId == "10").CommandedSignal);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(51)]
    public void InvalidWindow_IsRejected(int limit)
    {
        var map = Map();
        map.MaxAuthorityBlocksAhead = limit;
        Assert.Throws<ArgumentException>(() => WaysideConfiguration.ValidateAndCopy(map));
    }
}
