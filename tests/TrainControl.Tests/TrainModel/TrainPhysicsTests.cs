using TrainModel.Core.Models;
using TrainModel.Core.Services;

namespace TrainControl.Tests.TrainModel;

/// <summary>
/// Train Model plant physics (Test Plan §7.4 TRM-02, TRM-03, TRM-04, TRM-05, TRM-08):
/// power → acceleration → speed → position, vehicle limits, service/emergency braking,
/// grade and mass effects, and the engine/brake failure effects on motion. Exercises the
/// real <see cref="PhysicsService"/> through <see cref="TrainSimulationService"/>.
/// </summary>
[TestClass]
public class TrainPhysicsTests
{
    private const double Dt = 0.1;
    private static readonly TimeSpan Step = TimeSpan.FromSeconds(Dt);

    private static TrainSimulationService NewPlant() => new(new Train { Id = "T01" });

    private static void Run(TrainSimulationService plant, TrainInputs inputs, double seconds)
    {
        int steps = (int)Math.Round(seconds / Dt);
        for (int i = 0; i < steps; i++)
        {
            plant.ApplyInputs(inputs);
            plant.Step(Step);
        }
    }

    // ---- TRM-02: Acceleration from power ----

    [TestMethod]
    public void Power_FromRest_Accelerates_The_Train()
    {
        var plant = NewPlant();
        Run(plant, new TrainInputs { PowerCommandWatts = 120_000.0 }, 5.0);

        Assert.IsTrue(plant.Train.VelocityMetersPerSecond > 0.0,
            "Applying power should increase speed from rest.");
        Assert.IsTrue(plant.Train.PositionMeters > 0.0,
            "A moving train should advance its position.");
    }

    [TestMethod]
    public void Acceleration_Does_Not_Exceed_The_Vehicle_Limit()
    {
        // Average acceleration over the first second must not exceed the service accel limit.
        var plant = NewPlant();
        double limit = plant.Train.Specs.MaxAccelMetersPerSecondSquared;   // 0.5 m/s²
        Run(plant, new TrainInputs { PowerCommandWatts = 120_000.0 }, 1.0);

        double avgAccel = plant.Train.VelocityMetersPerSecond / 1.0;       // Δv over 1 s
        Assert.IsTrue(avgAccel <= limit + 1e-6,
            $"Average acceleration {avgAccel:F3} must not exceed the vehicle limit {limit}.");
    }

    // ---- TRM-03: Vehicle limits ----

    [TestMethod]
    public void Speed_Is_Clamped_To_Vehicle_Maximum()
    {
        var plant = NewPlant();
        double vmax = plant.Train.Specs.MaxSpeedMetersPerSecond;           // 70 km/h ≈ 19.444 m/s
        Run(plant, new TrainInputs { PowerCommandWatts = 120_000.0 }, 600.0);

        Assert.IsTrue(plant.Train.VelocityMetersPerSecond <= vmax + 1e-6,
            $"Speed {plant.Train.VelocityMetersPerSecond} must not exceed vehicle max {vmax}.");
    }

    [TestMethod]
    public void Vehicle_Length_Comes_From_Specs()
    {
        var plant = NewPlant();
        Assert.AreEqual(32.2, plant.Train.Specs.LengthMeters, 1e-6);
    }

    // ---- TRM-04: Service and emergency brake ----

    [TestMethod]
    public void ServiceBrake_Stops_A_Moving_Train_Without_Reversing()
    {
        var plant = NewPlant();
        Run(plant, new TrainInputs { PowerCommandWatts = 120_000.0 }, 20.0);
        Assert.IsTrue(plant.Train.VelocityMetersPerSecond > 1.0, "Precondition: moving.");

        Run(plant, new TrainInputs { ServiceBrakeApplied = true }, 60.0);

        Assert.AreEqual(0.0, plant.Train.VelocityMetersPerSecond, 0.01);
        Assert.IsTrue(plant.Train.VelocityMetersPerSecond >= -0.01,
            "The train must not reverse past rest under braking.");
    }

    [TestMethod]
    public void EmergencyBrake_Stops_A_Moving_Train()
    {
        var plant = NewPlant();
        Run(plant, new TrainInputs { PowerCommandWatts = 120_000.0 }, 20.0);
        Assert.IsTrue(plant.Train.VelocityMetersPerSecond > 1.0);

        Run(plant, new TrainInputs { EmergencyBrakeApplied = true }, 30.0);

        Assert.AreEqual(0.0, plant.Train.VelocityMetersPerSecond, 0.01);
    }

    [TestMethod]
    public void EmergencyBrake_Ignores_Power()
    {
        var plant = NewPlant();
        Run(plant, new TrainInputs { PowerCommandWatts = 120_000.0 }, 20.0);
        Assert.IsTrue(plant.Train.VelocityMetersPerSecond > 1.0);

        // Full power AND emergency brake: the brake wins, the train stops.
        Run(plant, new TrainInputs { PowerCommandWatts = 120_000.0, EmergencyBrakeApplied = true }, 30.0);

        Assert.AreEqual(0.0, plant.Train.VelocityMetersPerSecond, 0.01);
    }

    [TestMethod]
    public void EmergencyBrake_Stops_Sooner_Than_ServiceBrake()
    {
        var emergency = NewPlant();
        var service = NewPlant();
        Run(emergency, new TrainInputs { PowerCommandWatts = 120_000.0 }, 30.0);
        Run(service, new TrainInputs { PowerCommandWatts = 120_000.0 }, 30.0);

        int eSteps = StepsToStop(emergency, new TrainInputs { EmergencyBrakeApplied = true });
        int sSteps = StepsToStop(service, new TrainInputs { ServiceBrakeApplied = true });

        Assert.IsTrue(eSteps < sSteps,
            $"Emergency stop ({eSteps} steps) should be faster than service stop ({sSteps} steps).");
    }

    private static int StepsToStop(TrainSimulationService plant, TrainInputs brake)
    {
        int n = 0;
        while (plant.Train.VelocityMetersPerSecond > 0.05 && n < 10_000)
        {
            plant.ApplyInputs(brake);
            plant.Step(Step);
            n++;
        }
        return n;
    }

    // ---- TRM-05: Grade and mass ----

    [TestMethod]
    public void Uphill_Grade_Accelerates_Slower_Than_Downhill()
    {
        var up = NewPlant();
        var down = NewPlant();
        Run(up, new TrainInputs { PowerCommandWatts = 120_000.0, GradePercent = +1.0 }, 10.0);
        Run(down, new TrainInputs { PowerCommandWatts = 120_000.0, GradePercent = -1.0 }, 10.0);

        Assert.IsTrue(up.Train.VelocityMetersPerSecond < down.Train.VelocityMetersPerSecond,
            $"Uphill speed {up.Train.VelocityMetersPerSecond:F3} should be below downhill {down.Train.VelocityMetersPerSecond:F3}.");
    }

    [TestMethod]
    public void Uphill_Grade_Accelerates_Slower_Than_Level()
    {
        var up = NewPlant();
        var level = NewPlant();
        Run(up, new TrainInputs { PowerCommandWatts = 120_000.0, GradePercent = +1.0 }, 10.0);
        Run(level, new TrainInputs { PowerCommandWatts = 120_000.0, GradePercent = 0.0 }, 10.0);

        Assert.IsTrue(up.Train.VelocityMetersPerSecond < level.Train.VelocityMetersPerSecond,
            "A train climbing a grade should accelerate more slowly than on level track.");
    }

    [TestMethod]
    public void Passenger_Load_Increases_Total_Mass()
    {
        var plant = NewPlant();
        double empty = plant.Train.TotalMassKg;
        plant.ExchangePassengers(100, 0);
        double loaded = plant.Train.TotalMassKg;

        Assert.IsTrue(loaded > empty, "Boarding passengers should increase total mass.");
        Assert.AreEqual(empty + 100 * TrainSpecs.PassengerMassKg, loaded, 1e-3);
    }

    [TestMethod]
    public void Heavier_Train_Does_Not_OutTravel_Lighter_Under_Same_Power()
    {
        var light = NewPlant();
        var heavy = NewPlant();
        heavy.ExchangePassengers(heavy.Train.Passengers.Capacity, 0);   // full load

        Assert.IsTrue(heavy.Train.TotalMassKg > light.Train.TotalMassKg);

        Run(light, new TrainInputs { PowerCommandWatts = 120_000.0 }, 8.0);
        Run(heavy, new TrainInputs { PowerCommandWatts = 120_000.0 }, 8.0);

        Assert.IsTrue(heavy.Train.PositionMeters <= light.Train.PositionMeters + 1e-6,
            $"Heavier train ({heavy.Train.PositionMeters:F2} m) should not out-travel the lighter one ({light.Train.PositionMeters:F2} m).");
    }

    // ---- TRM-08: failure effects on motion ----

    [TestMethod]
    public void Engine_Failure_Gives_No_Tractive_Force()
    {
        var plant = NewPlant();
        Run(plant, new TrainInputs { PowerCommandWatts = 120_000.0, EngineFailure = true }, 10.0);

        Assert.AreEqual(0.0, plant.Train.VelocityMetersPerSecond, 1e-4);
    }

    [TestMethod]
    public void Brake_Failure_Disables_ServiceBrake_Only()
    {
        var plant = NewPlant();
        Run(plant, new TrainInputs { PowerCommandWatts = 120_000.0 }, 20.0);
        Assert.IsTrue(plant.Train.VelocityMetersPerSecond > 1.0);

        // Failed service brake must NOT stop the train.
        Run(plant, new TrainInputs { ServiceBrakeApplied = true, BrakeFailure = true }, 30.0);
        Assert.IsTrue(plant.Train.VelocityMetersPerSecond > 0.05,
            "A failed service brake must not stop the train.");
    }

    [TestMethod]
    public void EmergencyBrake_Works_Even_When_ServiceBrake_Failed()
    {
        var plant = NewPlant();
        Run(plant, new TrainInputs { PowerCommandWatts = 120_000.0 }, 20.0);
        Assert.IsTrue(plant.Train.VelocityMetersPerSecond > 1.0);

        Run(plant, new TrainInputs { EmergencyBrakeApplied = true, BrakeFailure = true }, 30.0);
        Assert.AreEqual(0.0, plant.Train.VelocityMetersPerSecond, 0.01);
    }

    [TestMethod]
    public void Brake_Holds_Stationary_On_Grade_Without_Jitter()
    {
        var plant = NewPlant();
        Run(plant, new TrainInputs { EmergencyBrakeApplied = true, GradePercent = -4.0 }, 5.0);

        double maxAbsV = 0.0;
        for (int i = 0; i < 10; i++)
        {
            plant.ApplyInputs(new TrainInputs { EmergencyBrakeApplied = true, GradePercent = -4.0 });
            plant.Step(Step);
            maxAbsV = Math.Max(maxAbsV, Math.Abs(plant.Train.VelocityMetersPerSecond));
        }

        Assert.IsTrue(maxAbsV < 0.05,
            $"A braked, stopped train on a grade should not jitter; saw |v|={maxAbsV:F3} m/s.");
    }
}
