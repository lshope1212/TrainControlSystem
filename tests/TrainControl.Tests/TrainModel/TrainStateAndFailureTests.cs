using TrainControl.Contracts.Messages;
using TrainModel.Core.Exceptions;
using TrainModel.Core.Models;
using TrainModel.Core.Services;

namespace TrainControl.Tests.TrainModel;

/// <summary>
/// Emergency-brake state, Murphy failure reporting, doors, dispatch-origin and the position
/// snapshot (Test Plan §7.4 TRM-08, TRM-09, TRM-10 support), plus invalid-state rejection
/// (TRM-11). Failures are reported into the published <see cref="TrainState"/>.
/// </summary>
[TestClass]
public class TrainStateAndFailureTests
{
    private const double Dt = 0.1;
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(Dt);

    private static TrainSimulationService NewPlant(Train? train = null) =>
        new(train ?? new Train { Id = "T01" });

    private static void Tick(TrainSimulationService plant, TrainInputs inputs, int steps = 1)
    {
        for (int i = 0; i < steps; i++)
        {
            plant.ApplyInputs(inputs);
            plant.Step(Step);
        }
    }

    // ---- Emergency brake state ----

    [TestMethod]
    public void Passenger_Request_Raises_Pending_Only()
    {
        var plant = NewPlant();
        Tick(plant, new TrainInputs { PassengerEmergencyBrakeRequest = true });

        Assert.IsTrue(plant.Train.PassengerEmergencyBrakePending,
            "A passenger request should raise the PENDING flag.");
    }

    [TestMethod]
    public void Controller_Clear_Releases_The_Emergency_Brake()
    {
        var plant = NewPlant();
        Tick(plant, new TrainInputs { PassengerEmergencyBrakeRequest = true });
        Assert.IsTrue(plant.Train.PassengerEmergencyBrakePending);

        plant.ClearEmergencyBrakeFromController();

        Assert.IsFalse(plant.Train.PassengerEmergencyBrakePending);
        Assert.IsFalse(plant.Train.EmergencyBrakeEngaged);
    }

    [TestMethod]
    public void Controller_Emergency_Command_Clears_Pending_Request()
    {
        var plant = NewPlant();
        Tick(plant, new TrainInputs { PassengerEmergencyBrakeRequest = true });
        Assert.IsTrue(plant.Train.PassengerEmergencyBrakePending);

        Tick(plant, new TrainInputs { EmergencyBrakeApplied = true });

        Assert.IsFalse(plant.Train.PassengerEmergencyBrakePending);
    }

    // ---- TRM-08: failures reported to the state ----

    [TestMethod]
    public void Engine_Failure_Is_Reported_In_State()
    {
        var plant = NewPlant();
        Tick(plant, new TrainInputs { EngineFailure = true });

        Assert.IsTrue(plant.Train.EngineFailed);
        Assert.IsTrue(plant.CurrentState.EngineFailed);
    }

    [TestMethod]
    public void Brake_Failure_Is_Reported_In_State()
    {
        var plant = NewPlant();
        Tick(plant, new TrainInputs { BrakeFailure = true });

        Assert.IsTrue(plant.Train.BrakeFailed);
        Assert.IsTrue(plant.CurrentState.BrakeFailed);
    }

    [TestMethod]
    public void SignalPickup_Failure_Reports_Track_Signal_Lost()
    {
        var plant = NewPlant();
        Tick(plant, new TrainInputs { SignalPickupFailure = true, TrackSignal = SignalAvailability.Acquired });

        Assert.IsTrue(plant.CurrentState.SignalPickupFailed);
        Assert.AreEqual(SignalAvailability.Lost, plant.CurrentState.TrackSignal);
    }

    // ---- TRM-09: doors ----

    [TestMethod]
    public void Doors_Do_Not_Open_While_Moving()
    {
        var plant = NewPlant();
        Tick(plant, new TrainInputs { PowerCommandWatts = 120_000.0, LeftDoorCommandOpen = true }, steps: 100);

        Assert.IsTrue(plant.Train.VelocityMetersPerSecond > 0.1, "Precondition: moving.");
        Assert.IsFalse(plant.Train.LeftDoorOpen, "Doors must not open while moving.");
    }

    [TestMethod]
    public void Doors_Open_When_Stopped_And_Commanded()
    {
        var plant = NewPlant();
        Tick(plant, new TrainInputs { PowerCommandWatts = 120_000.0 }, steps: 100);
        Tick(plant, new TrainInputs { EmergencyBrakeApplied = true }, steps: 300);  // stop
        Assert.AreEqual(0.0, plant.Train.VelocityMetersPerSecond, 0.01);

        Tick(plant, new TrainInputs { LeftDoorCommandOpen = true }, steps: 2);
        Assert.IsTrue(plant.Train.LeftDoorOpen, "Doors should open when stopped and commanded open.");
    }

    [TestMethod]
    public void Cabin_Temperature_Drifts_Toward_Setpoint()
    {
        var plant = NewPlant();
        double start = plant.Train.CabinTemperatureCelsius;   // 21.0
        Tick(plant, new TrainInputs { CabinSetpointCelsius = 25.0 }, steps: 200);

        Assert.IsTrue(plant.Train.CabinTemperatureCelsius > start, "Should warm toward a higher setpoint.");
        Assert.IsTrue(plant.Train.CabinTemperatureCelsius <= 25.0 + 1e-6, "Should not overshoot the setpoint.");
    }

    // ---- TRM-10 support: position snapshot ----

    [TestMethod]
    public void State_Reports_Cumulative_Position_In_Meters()
    {
        var plant = NewPlant();
        Tick(plant, new TrainInputs { PowerCommandWatts = 120_000.0 }, steps: 50);

        Assert.AreEqual(plant.Train.PositionMeters, plant.CurrentState.PositionMeters, 1e-6);
        Assert.IsTrue(plant.CurrentState.PositionMeters > 0.0);
    }

    [TestMethod]
    public void PlaceAtDispatchOrigin_Zeros_Kinematics()
    {
        var plant = NewPlant();
        Tick(plant, new TrainInputs { PowerCommandWatts = 120_000.0 }, steps: 100);
        Assert.IsTrue(plant.Train.PositionMeters > 0.0);

        plant.PlaceAtDispatchOrigin();

        Assert.AreEqual(0.0, plant.Train.PositionMeters, 1e-6);
        Assert.AreEqual(0.0, plant.Train.VelocityMetersPerSecond, 1e-6);
    }

    // ---- TRM-11: invalid state rejected ----

    [TestMethod]
    public void Valid_State_Does_Not_Throw()
    {
        var plant = NewPlant();
        plant.ValidateState();   // fresh, at rest
    }

    [TestMethod]
    public void Negative_Mass_Throws_InvalidTrainStateException()
    {
        // Make the empty mass negative enough that TOTAL mass is negative too. Crew/passengers
        // add mass (CrewCount * PassengerMassKg ≈ 385 kg), so a small negative empty mass would
        // still net positive — use a large negative value to force a genuinely negative total.
        var train = new Train { Id = "T01" };
        train.Specs.EmptyMassKg = -100_000.0;
        var plant = NewPlant(train);

        Assert.IsTrue(train.TotalMassKg < 0.0, "Precondition: total mass is actually negative.");
        Assert.ThrowsExactly<InvalidTrainStateException>(() => plant.ValidateState());
    }

    [TestMethod]
    public void NonFinite_Velocity_Throws_InvalidTrainStateException()
    {
        var train = new Train { Id = "T01" };
        var plant = NewPlant(train);
        train.VelocityMetersPerSecond = double.NaN;

        Assert.ThrowsExactly<InvalidTrainStateException>(() => plant.ValidateState());
    }

    [TestMethod]
    public void Negative_Velocity_Is_Valid_RollingBackward()
    {
        // The plant models rolling backward as a signed-negative velocity — a valid state.
        var train = new Train { Id = "T01" };
        var plant = NewPlant(train);
        train.VelocityMetersPerSecond = -2.0;

        plant.ValidateState();   // must not throw
    }

    [TestMethod]
    public void Unknown_Train_Id_Returns_Null_From_Fleet()
    {
        var fleet = new TrainFleetService();
        Assert.IsNull(fleet.GetTrain("DOES-NOT-EXIST"));
    }
}
