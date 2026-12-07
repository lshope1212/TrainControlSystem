using CTC.Core.Dispatching;
using CTC.Core.Models;
using CTC.Core.Services;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrainControl.Tests.CTC;

/// <summary>
/// CTC's side of recovering from a temporary obstruction: a movement whose authority end was calculated while a
/// block ahead was unsafe is extended once the route is safe again (no dispatcher re-plan), and a granted request is
/// extended without first cancelling it, so recovery never puts a false zero in front of a moving train. The Track
/// Controller is played by hand.
/// </summary>
[TestClass]
public class CtcFailureRecoveryTests
{
    private static readonly TimeSpan Noon = new TimeSpan(12, 0, 0);

    private static async Task<(CTCService Service, FakeMessageSender Sender, ManualClock Clock)> PlacedTrainAsync(Action<CTCService>? beforeRelease = null)
    {
        var sender = new FakeMessageSender();
        var clock = new ManualClock();
        var service = new CTCService(sender, clock);
        service.ApplyTrackLayout(BlueLine.CreateLayout());
        BlueLine.ReportAllClear(service);
        beforeRelease?.Invoke(service);
        string[] route = BlueLine.BranchB;
        service.QueueSchedule([BlueLine.Train("001", Noon, secondsPerBlock: 4, route: route, timedBlocks: [route[0], route[^1]])]);
        await service.SetSystemTimeAsync(Noon);
        await BlueLine.PlaceTrainAsync(service, route[0]);
        return (service, sender, clock);
    }

    private static DispatchedTrainState Train(CTCService service) => service.State.DispatchedTrains.Single();

    private static List<MovementSuggestionMessage> Sent(FakeMessageSender sender) => sender.SentMessages.OfType<MovementSuggestionMessage>().ToList();

    private static void Grant(CTCService service, MovementRequestState request)
    {
        service.ApplyRequestAcknowledgement(new RequestAcknowledgementMessage
        {
            RequestId = request.RequestId,
            RequestType = nameof(MovementSuggestionMessage),
            Outcome = RequestAcknowledgementOutcome.AcceptedForEvaluation,
            BlockId = request.Plan.TargetBlockId,
            TrainId = "001",
        });
        service.ApplyBlockStatus(new BlockStatusMessage
        {
            BlockId = request.Plan.TargetBlockId,
            Occupancy = OccupancyState.Occupied,
            Movement = new MovementAuthorizationReport
            {
                RequestId = request.RequestId,
                TrainId = "001",
                State = MovementAuthorizationState.Approved,
                AuthorizedSpeedMetersPerSecond = request.Plan.SpeedMetersPerSecond,
                AuthorizedAuthorityMeters = request.Plan.AuthorityMeters,
            },
        });
    }

    [TestMethod]
    public async Task ObstructionAtRelease_CutsTheMovementShort_AndItsClearingExtendsTheMovementWithoutARePlan()
    {
        var (service, sender, _) = await PlacedTrainAsync(beforeRelease: s => BlueLine.Report(s, "A4", OccupancyState.Occupied));
        var train = Train(service);
        Assert.AreEqual(2, train.MovementEndRouteIndex, "The first movement may reach only A3, before the obstruction.");
        CollectionAssert.AreEqual(new[] { "A2", "A3" }, train.MovementRequest!.Plan.PathBlockIds.ToArray());
        var stopsBefore = train.Stops.Select(stop => (stop.BlockId, stop.ArrivalTime)).ToArray();
        int dispatchesBefore = sender.SentMessages.OfType<TrainDispatchRequestMessage>().Count();

        // Nothing changes while the obstruction stays.
        await service.SynchronizeMovementRequestsAsync();
        Assert.AreEqual(2, train.MovementEndRouteIndex);

        BlueLine.Report(service, "A4", OccupancyState.Clear);
        await service.SynchronizeMovementRequestsAsync();

        Assert.AreEqual(BlueLine.BranchB.Length - 1, train.MovementEndRouteIndex, "The movement may now run to the destination.");
        var request = train.MovementRequest!;
        Assert.AreEqual("A1", request.Plan.TargetBlockId);
        CollectionAssert.Contains(request.Plan.PathBlockIds.ToArray(), "A4", "CTC requests authority beyond the cleared obstruction.");
        CollectionAssert.AreEqual(stopsBefore, train.Stops.Select(stop => (stop.BlockId, stop.ArrivalTime)).ToArray(), "Destination, stops and scheduled times are unchanged.");
        Assert.AreEqual(dispatchesBefore, sender.SentMessages.OfType<TrainDispatchRequestMessage>().Count(), "No redispatch.");
        Assert.IsTrue(Sent(sender).Last().IsActive);
    }

    [TestMethod]
    public async Task UnsafeBlockAhead_StillStopsTheReassessment_WhetherOccupiedUnknownOrClosed()
    {
        var (service, _, _) = await PlacedTrainAsync(beforeRelease: s => BlueLine.Report(s, "A3", OccupancyState.Occupied));
        var train = Train(service);
        Assert.AreEqual(1, train.MovementEndRouteIndex);

        BlueLine.Report(service, "A3", OccupancyState.Unknown);
        await service.SynchronizeMovementRequestsAsync();
        Assert.AreEqual(1, train.MovementEndRouteIndex, "Unknown occupancy is as unsafe as occupied.");

        await service.CloseBlockAsync("A3");
        BlueLine.Report(service, "A3", OccupancyState.Clear);
        await service.SynchronizeMovementRequestsAsync();
        Assert.AreEqual(1, train.MovementEndRouteIndex, "A block CTC asked to close is never extended into.");
        Assert.IsFalse(train.MovementRequest!.Plan.PathBlockIds.Contains("A3"));
    }

    [TestMethod]
    public async Task GrantedRequest_ExtendedAfterABlockAheadClears_IsReplacedWithoutACancellation()
    {
        var (service, sender, _) = await PlacedTrainAsync();
        var train = Train(service);
        Grant(service, train.MovementRequest!);
        await service.SynchronizeMovementRequestsAsync();

        // A fault appears in A4: the plan shrinks (an ordinary re-plan: cancel, then a shorter request) and is granted.
        BlueLine.Report(service, "A4", OccupancyState.Occupied);
        await service.SynchronizeMovementRequestsAsync();
        var shortened = train.MovementRequest!;
        CollectionAssert.AreEqual(new[] { "A2", "A3" }, shortened.Plan.PathBlockIds.ToArray());
        Grant(service, shortened);
        await service.SynchronizeMovementRequestsAsync();
        var successor = train.StagedMovementRequest;
        Assert.IsNotNull(successor, "The shortened grant gets its prepared successor.");
        int sentBeforeRepair = Sent(sender).Count;

        // Repaired: the extension goes out under a new ID while the shortened grant stays in force.
        BlueLine.Report(service, "A4", OccupancyState.Clear);
        await service.SynchronizeMovementRequestsAsync();

        var extended = train.MovementRequest!;
        var sent = Sent(sender).Skip(sentBeforeRepair).ToList();
        Assert.AreNotEqual(shortened.RequestId, extended.RequestId, "A longer route is a new request.");
        Assert.AreEqual("A1", extended.Plan.TargetBlockId);
        Assert.IsGreaterThan(shortened.Plan.AuthorityMeters, extended.Plan.AuthorityMeters);
        Assert.IsFalse(sent.Any(message => !message.IsActive && message.RequestId == shortened.RequestId), "The granted request is never cancelled before its extension.");
        Assert.IsTrue(sent.Any(message => !message.IsActive && message.RequestId == successor.RequestId), "The successor prepared for the old end point is withdrawn.");
        int withdrawn = sent.FindIndex(message => message.RequestId == successor.RequestId);
        int issued = sent.FindIndex(message => message.IsActive && message.RequestId == extended.RequestId);
        Assert.IsLessThan(issued, withdrawn, "The old successor is withdrawn before the extension is sent.");
        Assert.IsTrue(train.UncancelledRequests.All(request => request.RequestId != shortened.RequestId), "The replaced request is not queued for a cancellation the Track Controller would refuse.");
    }

    [TestMethod]
    public async Task UngrantedRequest_IsStillReplacedTheOrdinaryWay()
    {
        var (service, sender, _) = await PlacedTrainAsync(beforeRelease: s => BlueLine.Report(s, "A4", OccupancyState.Occupied));
        var first = Train(service).MovementRequest!;

        BlueLine.Report(service, "A4", OccupancyState.Clear);
        await service.SynchronizeMovementRequestsAsync();

        Assert.IsTrue(Sent(sender).Any(message => !message.IsActive && message.RequestId == first.RequestId),
            "A request the Track Controller never granted is cancelled before its replacement, as before.");
    }

    [TestMethod]
    public async Task RejectedExtension_IsNotResentOnEveryPass()
    {
        var (service, sender, clock) = await PlacedTrainAsync(beforeRelease: s => BlueLine.Report(s, "A4", OccupancyState.Occupied));
        BlueLine.Report(service, "A4", OccupancyState.Clear);
        await service.SynchronizeMovementRequestsAsync();
        var extended = Train(service).MovementRequest!;
        service.ApplyRequestAcknowledgement(new RequestAcknowledgementMessage
        {
            RequestId = extended.RequestId,
            RequestType = nameof(MovementSuggestionMessage),
            Outcome = RequestAcknowledgementOutcome.Rejected,
            Detail = "No permitted connection.",
            BlockId = "A1",
            TrainId = "001",
        });
        int sent = Sent(sender).Count;

        for (int i = 0; i < 5; i++)
        {
            clock.Advance(MovementRequestCoordinator.DefaultRenewalInterval);
            await service.SynchronizeMovementRequestsAsync();
        }

        Assert.AreEqual(sent, Sent(sender).Count, "A request that cannot become valid is not resent.");
    }

    [TestMethod]
    public async Task GrantedRequest_ReplannedAtANewSpeedOverTheSameRoute_IsReplacedWithoutACancellation()
    {
        var (service, sender, _) = await PlacedTrainAsync();
        var train = Train(service);
        var granted = train.MovementRequest!;
        Grant(service, granted);
        await service.SynchronizeMovementRequestsAsync();
        int sentBefore = Sent(sender).Count;

        // A later arrival time: same route and end point, lower speed (as a departure from a stop re-plans the speed).
        await service.UpdateDispatchedTrainPlanAsync("001", BlueLine.BranchB[^1], Noon + TimeSpan.FromMinutes(5));

        var replacement = train.MovementRequest!;
        var sent = Sent(sender).Skip(sentBefore).ToList();
        Assert.AreNotEqual(granted.RequestId, replacement.RequestId);
        CollectionAssert.AreEqual(granted.Plan.PathBlockIds.ToArray(), replacement.Plan.PathBlockIds.ToArray());
        Assert.AreNotEqual(granted.Plan.SpeedMetersPerSecond, replacement.Plan.SpeedMetersPerSecond);
        Assert.IsFalse(sent.Any(message => !message.IsActive && message.RequestId == granted.RequestId), "The moving train's grant is not cancelled before its replacement.");
        Assert.IsTrue(sent.Any(message => message.IsActive && message.RequestId == replacement.RequestId));
    }

    [TestMethod]
    public async Task GrantedRequest_Shortened_IsStillCancelledFirst()
    {
        var (service, sender, _) = await PlacedTrainAsync();
        var granted = Train(service).MovementRequest!;
        Grant(service, granted);
        await service.SynchronizeMovementRequestsAsync();
        int sentBefore = Sent(sender).Count;

        BlueLine.Report(service, "A3", OccupancyState.Occupied);
        await service.SynchronizeMovementRequestsAsync();

        var sent = Sent(sender).Skip(sentBefore).ToList();
        int cancelled = sent.FindIndex(message => !message.IsActive && message.RequestId == granted.RequestId);
        int issued = sent.FindIndex(message => message.IsActive && message.RequestId == Train(service).MovementRequest!.RequestId);
        Assert.IsGreaterThanOrEqualTo(0, cancelled, "A shorter route never leaves the longer grant in force.");
        Assert.IsLessThan(issued, cancelled);
    }

    [TestMethod]
    public async Task ObstructionClearingAsTheTrainEntersItsNextBlock_AdoptsTheHandoffFirst_AndNeverCancelsIt()
    {
        var (service, sender, _) = await PlacedTrainAsync(beforeRelease: s => BlueLine.Report(s, "A4", OccupancyState.Occupied));
        var train = Train(service);
        var active = train.MovementRequest!;
        Grant(service, active);
        await service.SynchronizeMovementRequestsAsync();
        var successor = train.StagedMovementRequest!;
        service.ApplyRequestAcknowledgement(new RequestAcknowledgementMessage
        {
            RequestId = successor.RequestId,
            RequestType = nameof(MovementSuggestionMessage),
            Outcome = RequestAcknowledgementOutcome.PreparedAsSuccessor,
            BlockId = "A2",
            TrainId = "001",
        });
        int sentBefore = Sent(sender).Count;

        // One wayside evaluation: the train entered A2 (its successor took over there), it left A1, and A4 cleared.
        service.ApplyBlockStatus(new BlockStatusMessage
        {
            BlockId = "A2",
            Occupancy = OccupancyState.Occupied,
            Movement = new MovementAuthorizationReport
            {
                RequestId = successor.RequestId,
                TrainId = "001",
                State = MovementAuthorizationState.Approved,
                AuthorizedSpeedMetersPerSecond = successor.Plan.SpeedMetersPerSecond,
                AuthorizedAuthorityMeters = successor.Plan.AuthorityMeters,
                SupersededRequestId = active.RequestId,
            },
        });
        BlueLine.Report(service, "A1", OccupancyState.Clear);
        BlueLine.Report(service, "A4", OccupancyState.Clear);
        await service.SynchronizeMovementRequestsAsync();

        Assert.AreEqual("A2", train.CurrentBlockId);
        Assert.AreEqual(successor.RequestId, train.MovementRequest!.RequestId, "The successor that took over is adopted.");
        Assert.IsFalse(Sent(sender).Skip(sentBefore).Any(message => !message.IsActive && message.RequestId == successor.RequestId),
            "The successor now holding the train's authority is never cancelled.");

        // The next pass extends it beyond the cleared obstruction, in place.
        await service.SynchronizeMovementRequestsAsync();
        Assert.AreEqual(BlueLine.BranchB.Length - 1, train.MovementEndRouteIndex);
        Assert.IsFalse(Sent(sender).Skip(sentBefore).Any(message => !message.IsActive && message.RequestId == successor.RequestId));
        CollectionAssert.Contains(train.MovementRequest!.Plan.PathBlockIds.ToArray(), "A4");
    }
}
