using TrainControl.Contracts.Messages;
using TrainModel.Core.Models;
using TrainModel.Core.Services;

namespace TrainControl.Tests.TrainModel;

/// <summary>
/// The Train Model exchanges passengers automatically only at an explicit service stop: a station beacon for a
/// station the train passes through never arms the stop point, even when the train halts there.
/// </summary>
[TestClass]
public sealed class ServiceStopPassengerExchangeTests
{
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(0.1);

    private static BeaconMessage Beacon(double distance, bool serviceStop) =>
        new() { TrainId = "001", StationName = "Whited", DistanceToStopMeters = distance, IsServiceStop = serviceStop, DwellSeconds = 30 };

    /// <summary>The train reads the beacon 0.5 m before the stop point, then stands at the platform past it.</summary>
    private static TrainSimulationService StandingAtThePlatform(bool serviceStop)
    {
        var plant = new TrainSimulationService(new Train { Id = "001" });
        plant.ExchangePassengers(40, 0);
        var inputs = new TrainInputs { PassengerDemand = 10, Beacon = Beacon(0.5, serviceStop) };
        plant.ApplyInputs(inputs);
        plant.Step(Step);

        inputs.Beacon = Beacon(0.0, serviceStop); // read; no new forward distance
        plant.ApplyInputs(inputs);
        plant.Train.PositionMeters = 0.6;
        plant.Train.VelocityMetersPerSecond = 0.0;
        plant.Step(Step);
        return plant;
    }

    [TestMethod]
    public void ServiceStop_ExchangesOnceStoppedAtThePlatform()
    {
        var plant = StandingAtThePlatform(serviceStop: true);

        Assert.IsTrue(plant.Train.HasExchangedAtArmedStop);
        Assert.AreEqual("Whited", plant.CurrentState.LastExchangeStation);
        Assert.IsTrue(plant.CurrentState.BeaconServiceStop);
        Assert.AreEqual(30.0, plant.CurrentState.BeaconDwellSeconds);
    }

    [TestMethod]
    public void PassThroughStation_NeverExchanges_EvenWhenTheTrainHaltsThere()
    {
        var plant = StandingAtThePlatform(serviceStop: false);

        Assert.IsFalse(plant.StationExchangeOccurred);
        Assert.IsFalse(plant.Train.HasExchangedAtArmedStop);
        Assert.IsNull(plant.Train.StationStopTargetMeters, "No stop point is armed for a pass-through station.");
        Assert.AreEqual(40, plant.Train.Passengers.PassengerCount, "Nobody boards or alights.");
        Assert.IsFalse(plant.CurrentState.BeaconServiceStop);
    }

    [TestMethod]
    public void WithdrawnStop_DisarmsTheStopPoint()
    {
        var plant = new TrainSimulationService(new Train { Id = "001" });
        var inputs = new TrainInputs { Beacon = Beacon(500, serviceStop: true) };
        plant.ApplyInputs(inputs);
        plant.Step(Step);
        Assert.IsNotNull(plant.Train.StationStopTargetMeters);

        inputs.Beacon = Beacon(500, serviceStop: false);
        plant.ApplyInputs(inputs);
        plant.Step(Step);

        Assert.IsNull(plant.Train.StationStopTargetMeters);
    }
}
