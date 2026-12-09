using TrackController.Contracts.Messages;
using TrackController.Core.Models;
using TrackController.Core.Services;
using TrackController.Runtime;
using TrainControl.Common.Communication;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrackController.Tests.Lab10;

/// <summary>PC-to-Pi runtime communication over loopback. No physical Pi or GPIO is required.</summary>
[TestClass]
[TestCategory("Lab10")]
[DoNotParallelize]
public sealed class TrackControllerRuntimeTests
{
    private static async Task Send(IWaysideRuntime runtime, object message)
    {
        var response = await runtime.ReceiveAsync(MessageSerializer.Deserialize(MessageSerializer.Serialize(message)));
        var acknowledgement = response as WaysideAcknowledgementMessage;
        Assert.IsNotNull(acknowledgement);
        Assert.IsTrue(acknowledgement.IsAccepted);
    }

    private static async Task StartMovement(IWaysideRuntime runtime, WaysideConfigurationMessage configuration)
    {
        var blocks = configuration.Blocks.Select(block => new TrackModelBlockStateMessage
        {
            BlockId = block.BlockId,
            ObservedAtUtc = DateTimeOffset.UtcNow,
            Occupancy = block.BlockId == "5" ? OccupancyState.Occupied : OccupancyState.Clear,
            Signal = SignalState.Green,
            Switch = SwitchPosition.Normal,
            Crossing = CrossingState.Closed,
            IsReservedByCtc = false,
        }).ToList();
        await Send(runtime, MessageSerializer.CreateEnvelope("TrackModelBlockStates", new { blocks }));
        await Send(runtime, MessageSerializer.CreateEnvelope("SetSimulation", new { paused = false, speedMultiplier = 1 }));
        await Send(runtime, new MovementSuggestionMessage
        {
            RequestId = "request-1", TrainId = "T01", TargetBlockId = "5", PathBlockIds = ["6", "7", "8"],
            SuggestedSpeedMetersPerSecond = 12, SuggestedAuthorityMeters = 350,
        });
    }

    [TestMethod]
    public async Task NewConnection_StartsPausedInHardwareMode()
    {
        await using var server = new PiRuntimeServer(0);
        server.Start();
        await using var runtime = new PiWaysideRuntime("127.0.0.1", server.Port,
            WaysideConfiguration.CreateDemo(), "wayside.plc", TrackControllerTestFixture.PlcSource);

        var snapshot = await runtime.PollAsync();

        Assert.IsTrue(snapshot.IsHardwareMode);
        Assert.IsTrue(snapshot.IsPaused);
        Assert.IsEmpty(snapshot.Authorizations);
        Assert.IsTrue(snapshot.Blocks.All(block => !block.IsFresh));
    }

    [TestMethod]
    public async Task PiRuntime_RejectsSoftwareModeBypass()
    {
        await using var server = new PiRuntimeServer(0);
        server.Start();
        await using var runtime = new PiWaysideRuntime("127.0.0.1", server.Port,
            WaysideConfiguration.CreateDemo(), "wayside.plc", TrackControllerTestFixture.PlcSource);
        await runtime.PollAsync();

        var response = await runtime.ReceiveAsync(MessageSerializer.CreateEnvelope("SetControllerMode", new { hardwareMode = false }));

        Assert.IsInstanceOfType<WaysideAcknowledgementMessage>(response);
        Assert.IsFalse(((WaysideAcknowledgementMessage)response).IsAccepted);
        Assert.IsTrue((await runtime.PollAsync()).IsHardwareMode);
    }

    [TestMethod]
    public async Task LocalAndPiRuntime_ProduceTheSameGrant()
    {
        var configuration = WaysideConfiguration.CreateDemo();
        var controller = new TrackControllerService(configuration);
        controller.LoadPlc("wayside.plc", TrackControllerTestFixture.PlcSource);
        await using var local = new LocalWaysideRuntime(controller);
        await using var server = new PiRuntimeServer(0);
        server.Start();
        await using var remote = new PiWaysideRuntime("127.0.0.1", server.Port,
            configuration, "wayside.plc", TrackControllerTestFixture.PlcSource);

        await StartMovement(local, configuration);
        await StartMovement(remote, configuration);
        var expected = (await local.PollAsync()).Authorizations.Single();
        var actual = (await remote.PollAsync()).Authorizations.Single();

        Assert.AreEqual(350d, actual.AuthorizedAuthorityMeters);
        Assert.AreEqual(12d, actual.AuthorizedSpeedMetersPerSecond);
        Assert.AreEqual(expected.AuthorizedAuthorityMeters, actual.AuthorizedAuthorityMeters);
        Assert.AreEqual(expected.AuthorizedSpeedMetersPerSecond, actual.AuthorizedSpeedMetersPerSecond);
        Assert.AreEqual(expected.MovementStatus, actual.MovementStatus);
    }
}
