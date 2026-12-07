using TrainControl.Contracts.Enums;
using TrainController.Abstractions.Configuration;
using TrainController.Abstractions.Outputs;
using TrainController.Core.Services;
using static TrainControl.Tests.TrainController.ControllerTestInputs;

namespace TrainControl.Tests.TrainController;

/// <summary>
/// The Software Train Controller stops at a station only when the beacon carries an explicit service-stop
/// instruction: a station it passes through is announced for information only, and a train halted there for a
/// safety reason (its authority) gets no arrival, dwell or doors. The instructed dwell (0 included) is applied
/// from the actual stop, and a withdrawn instruction ends the stop.
/// </summary>
[TestClass]
public sealed class ExplicitStationStopControllerTests
{
    private static SoftwareTrainController NewController() => new("TRAIN-001");

    [TestMethod]
    public void PassThroughStation_IsAnnouncedAsNotAStop_AndDoesNotLimitTheTarget()
    {
        var c = NewController();
        var output = Step(c, Input(Model(speed: 10.0, beacon: Beacon(30.0, "WHITED", PlatformSide.Both, serviceStop: false)), Automatic(), tick: 1));

        Assert.AreEqual("Approaching WHITED. This train does not stop here.", output.Commands.StationAnnouncement);
        Assert.IsFalse(output.Commands.StationAnnouncement.Contains("Doors will open"), "Never suggests that the train stops there.");
        Assert.IsFalse(output.Display.NextStationIsServiceStop);
        Assert.AreNotEqual(TargetSpeedConstraint.StationStop, output.Display.TargetLimitedBy);
        Assert.IsFalse(output.Display.StationBrakingActive);
        Assert.IsNull(output.Display.DistanceToStationBrakePointMeters);
    }

    [TestMethod]
    public void StopForSafetyAtAPassThroughStation_IsNotAServiceStop()
    {
        // Its authority ends at the platform: it stops there, but makes no passenger stop.
        var c = NewController();
        Step(c, Input(Model(speed: 0.5, authority: 1.0, beacon: Beacon(0.5, "WHITED", PlatformSide.Both, serviceStop: false)), Automatic(), tick: 1));
        for (int tick = 2; tick < 50; tick++)
        {
            var output = Step(c, Input(Model(speed: 0.0, authority: 1.0), Automatic(), tick: tick));
            Assert.IsFalse(output.Display.AtStation, $"tick {tick}");
            Assert.AreNotEqual(StationEvent.Arrived, output.Display.StationEvent);
            Assert.IsFalse(output.Commands.LeftDoorsOpenCommand || output.Commands.RightDoorsOpenCommand, "No doors at a station it was not told to stop at.");
            Assert.IsTrue(output.Commands.ServiceBrakeCommand, "Held by its (safety) authority, as always.");
        }
    }

    [TestMethod]
    public void ServiceStop_AnnouncesArrival_AndDwellsTheInstructedTime()
    {
        var c = NewController();
        var policy = ControllerPolicy.Default with { StationDwellTimeSeconds = 30.0 };
        var arrived = Step(c, Input(Model(speed: 0.0, beacon: Beacon(0.5, "WHITED", PlatformSide.Right, dwellSeconds: 1.0)), Automatic(), tick: 1, policy: policy));

        Assert.AreEqual(StationEvent.Arrived, arrived.Display.StationEvent);
        Assert.AreEqual("Arrived at WHITED.", arrived.Commands.StationAnnouncement);
        Assert.IsTrue(arrived.Commands.RightDoorsOpenCommand);

        int ticks = 1;
        TrainControllerOutput output = arrived;
        while (output.Commands.RightDoorsOpenCommand && ticks < 400)
        {
            output = Step(c, Input(Model(speed: 0.0, rightOpen: true), Automatic(), tick: ++ticks, policy: policy));
        }

        Assert.AreEqual(1.0, (ticks - 1) * Dt, 0.11, "The instructed 1 s dwell, not the 30 s policy default.");
    }

    [TestMethod]
    public void ZeroDwellServiceStop_StopsAndArrives_WithoutAnArtificialWait()
    {
        var c = NewController();
        var arrived = Step(c, Input(Model(speed: 0.0, beacon: Beacon(0.5, "WHITED", PlatformSide.Right, dwellSeconds: 0.0)), Automatic(), tick: 1));

        Assert.AreEqual(StationEvent.Arrived, arrived.Display.StationEvent, "Still an explicit stop: the arrival is recorded.");
        Assert.IsFalse(arrived.Commands.RightDoorsOpenCommand, "No dwell, so no door cycle.");

        var departing = Step(c, Input(Model(speed: 0.0), Automatic(), tick: 2));
        Assert.AreNotEqual(TargetSpeedConstraint.StationStop, departing.Display.TargetLimitedBy, "It may leave at once.");
    }

    [TestMethod]
    public void StopInstructionWithdrawnOnApproach_EndsTheStationBraking()
    {
        var c = NewController();
        var braking = Step(c, Input(Model(speed: 10.0, beacon: Beacon(20.0, "WHITED", PlatformSide.Both)), Automatic(), tick: 1));
        Assert.AreEqual(TargetSpeedConstraint.StationStop, braking.Display.TargetLimitedBy);

        // The dispatcher re-planned: the Track Model resends the same beacon read as a pass-through.
        var after = Step(c, Input(Model(speed: 10.0, beacon: Beacon(20.0, "WHITED", PlatformSide.Both, isNew: false, serviceStop: false)), Automatic(), tick: 2));

        Assert.AreNotEqual(TargetSpeedConstraint.StationStop, after.Display.TargetLimitedBy);
        Assert.IsFalse(after.Display.StationBrakingActive);
        Assert.IsFalse(after.Display.NextStationIsServiceStop);
    }

    [TestMethod]
    public void StopInstructionWithdrawnWhileDwelling_LetsTheTrainLeave()
    {
        var c = NewController();
        var dwelling = Step(c, Input(Model(speed: 0.0, beacon: Beacon(0.5, "WHITED", PlatformSide.Left, dwellSeconds: 45.0)), Automatic(), tick: 1));
        Assert.IsTrue(dwelling.Commands.LeftDoorsOpenCommand);

        var released = Step(c, Input(Model(speed: 0.0, leftOpen: true, beacon: Beacon(0.5, "WHITED", PlatformSide.Left, isNew: false, serviceStop: false)), Automatic(), tick: 2));

        Assert.IsFalse(released.Commands.LeftDoorsOpenCommand, "The withdrawn stop no longer holds the train.");
    }
}
