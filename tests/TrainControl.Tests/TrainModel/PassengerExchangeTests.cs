using TrainModel.Core.Models;
using TrainModel.Core.Services;

namespace TrainControl.Tests.TrainModel;

/// <summary>
/// Passenger exchange (Test Plan §7.4 TRM-09): boarding bounded by capacity (with "left behind"
/// overflow), alighting bounded by onboard count, correct bookkeeping within 0..capacity, and a
/// unique exchange id per exchange. The Track Model decides boarding (platform demand); the Train
/// Model decides alighting (onboard load).
/// </summary>
[TestClass]
public class PassengerExchangeTests
{
    private static TrainSimulationService NewPlant() => new(new Train { Id = "T01" });

    [TestMethod]
    public void Boarding_From_Empty_Increases_Count()
    {
        var plant = NewPlant();
        var (boarded, alighted) = plant.ExchangePassengers(waitingToBoard: 10, alighting: 0);

        Assert.AreEqual(10, boarded);
        Assert.AreEqual(0, alighted);
        Assert.AreEqual(10, plant.Train.Passengers.PassengerCount);
    }

    [TestMethod]
    public void Alighting_Decreases_Count()
    {
        var plant = NewPlant();
        plant.ExchangePassengers(50, 0);
        var (boarded, alighted) = plant.ExchangePassengers(waitingToBoard: 0, alighting: 20);

        Assert.AreEqual(0, boarded);
        Assert.AreEqual(20, alighted);
        Assert.AreEqual(30, plant.Train.Passengers.PassengerCount);
    }

    [TestMethod]
    public void Alighting_Is_Bounded_By_Onboard_Count()
    {
        var plant = NewPlant();
        plant.ExchangePassengers(5, 0);                       // only 5 aboard
        var (_, alighted) = plant.ExchangePassengers(0, 100); // ask 100 to leave

        Assert.AreEqual(5, alighted);
        Assert.AreEqual(0, plant.Train.Passengers.PassengerCount);
    }

    [TestMethod]
    public void Boarding_Is_Bounded_By_Capacity_And_Records_LeftBehind()
    {
        var plant = NewPlant();
        int capacity = plant.Train.Passengers.Capacity;       // 222
        var (boarded, _) = plant.ExchangePassengers(capacity + 30, 0);

        Assert.AreEqual(capacity, boarded);
        Assert.AreEqual(capacity, plant.Train.Passengers.PassengerCount);
        Assert.AreEqual(30, plant.Train.Passengers.LastLeftBehind);
        Assert.IsTrue(plant.Train.Passengers.WasAtCapacity);
    }

    [TestMethod]
    public void Alighting_Frees_Space_Before_Boarding()
    {
        var plant = NewPlant();
        int capacity = plant.Train.Passengers.Capacity;
        plant.ExchangePassengers(capacity, 0);                // fill
        var (boarded, alighted) = plant.ExchangePassengers(40, 40);

        Assert.AreEqual(40, alighted);
        Assert.AreEqual(40, boarded);
        Assert.AreEqual(capacity, plant.Train.Passengers.PassengerCount);
        Assert.AreEqual(0, plant.Train.Passengers.LastLeftBehind);
    }

    [TestMethod]
    public void Count_Stays_Within_Zero_And_Capacity()
    {
        var plant = NewPlant();
        int capacity = plant.Train.Passengers.Capacity;

        plant.ExchangePassengers(capacity + 500, 0);          // overfill attempt
        Assert.IsTrue(plant.Train.Passengers.PassengerCount <= capacity);

        plant.ExchangePassengers(0, 999);                     // over-alight attempt
        Assert.IsTrue(plant.Train.Passengers.PassengerCount >= 0);
        Assert.AreEqual(0, plant.Train.Passengers.PassengerCount);
    }

    [TestMethod]
    public void Negative_Inputs_Are_Treated_As_Zero()
    {
        var plant = NewPlant();
        plant.ExchangePassengers(10, 0);
        var (boarded, alighted) = plant.ExchangePassengers(-5, -3);

        Assert.AreEqual(0, boarded);
        Assert.AreEqual(0, alighted);
        Assert.AreEqual(10, plant.Train.Passengers.PassengerCount);
    }

    [TestMethod]
    public void Each_Exchange_Gets_A_Unique_ExchangeId()
    {
        var plant = NewPlant();
        plant.ExchangePassengers(5, 0);
        var id1 = plant.Train.Passengers.LastExchangeId;
        plant.ExchangePassengers(5, 0);
        var id2 = plant.Train.Passengers.LastExchangeId;

        Assert.AreNotEqual(Guid.Empty, id1);
        Assert.AreNotEqual(Guid.Empty, id2);
        Assert.AreNotEqual(id1, id2);
    }

    [TestMethod]
    public void Exchange_Updates_State_Snapshot()
    {
        var plant = NewPlant();
        plant.ExchangePassengers(12, 0);
        Assert.AreEqual(12, plant.CurrentState.LastBoarded);
    }
}
