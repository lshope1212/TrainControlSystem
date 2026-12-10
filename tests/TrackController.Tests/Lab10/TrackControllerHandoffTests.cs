using TrackController.Core.Services;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrackController.Tests.Lab10;

/// <summary>The wayside prepares and transfers authority; the CTC supplies the successor request.</summary>
[TestClass]
[TestCategory("Lab10")]
public sealed class TrackControllerHandoffTests
{
    private static MovementSuggestionMessage Successor(MovementSuggestionMessage previous) => new()
    {
        RequestId = Guid.NewGuid().ToString("N"),
        PredecessorRequestId = previous.RequestId,
        TrainId = previous.TrainId,
        TargetBlockId = "6",
        EntryBlockId = "5",
        PathBlockIds = ["7", "8"],
        SuggestedSpeedMetersPerSecond = previous.SuggestedSpeedMetersPerSecond,
        SuggestedAuthorityMeters = previous.SuggestedAuthorityMeters - 100,
    };

    [TestMethod]
    public void PreparedSuccessor_PreservesEndpointWithoutCreatingASecondGrant()
    {
        var fixture = new TrackControllerTestFixture();
        var previous = fixture.Request();
        fixture.Submit(previous);
        var next = Successor(previous);

        Assert.AreEqual(MovementSubmission.Staged, fixture.Controller.SubmitMovement(next));

        Assert.HasCount(1, fixture.Controller.GetSnapshot().Authorizations);
        Assert.AreEqual(350d, fixture.Movement.AuthorizedAuthorityMeters);
        Assert.IsNull(fixture.Block("6").Request);
        Assert.AreEqual(0d, fixture.Block("6").AuthorizedAuthorityMeters);
        var continuation = fixture.Block("6").Continuation;
        Assert.IsNotNull(continuation);
        Assert.AreEqual(next.RequestId, continuation.SuccessorRequestId);
        Assert.AreEqual("5", continuation.EntryBlockId);
        Assert.AreEqual(250d, continuation.AuthorizedAuthorityMeters);
    }

    [TestMethod]
    public void EnteringNextBlock_PromotesSuccessorAndRetiresPredecessor()
    {
        var fixture = new TrackControllerTestFixture();
        var previous = fixture.Request();
        fixture.Submit(previous);
        var next = Successor(previous);
        Assert.AreEqual(MovementSubmission.Staged, fixture.Controller.SubmitMovement(next));

        fixture.Report(rows =>
        {
            rows["5"].Occupancy = OccupancyState.Clear;
            rows["6"].Occupancy = OccupancyState.Occupied;
        });

        Assert.HasCount(1, fixture.Controller.GetSnapshot().Authorizations);
        Assert.IsNull(fixture.Block("5").Request);
        Assert.AreEqual(next.RequestId, fixture.Block("6").Request!.RequestId);
        Assert.AreEqual(250d, fixture.Block("6").AuthorizedAuthorityMeters);
        Assert.ThrowsExactly<RetiredMovementRequestException>(() => fixture.Controller.SubmitMovement(previous));
    }

    [TestMethod]
    public void Successor_CannotExtendTheGrantedEndpoint()
    {
        var fixture = new TrackControllerTestFixture();
        var previous = fixture.Request();
        fixture.Submit(previous);
        var next = Successor(previous);
        next.SuggestedAuthorityMeters = 300; // Only 250 m remains from block 6's entry.

        Assert.Throws<ArgumentException>(() => fixture.Controller.SubmitMovement(next));

        Assert.AreEqual(350d, fixture.Movement.AuthorizedAuthorityMeters);
        Assert.HasCount(1, fixture.Controller.GetSnapshot().Authorizations);
        Assert.IsNull(fixture.Block("6").Continuation);
    }
}
