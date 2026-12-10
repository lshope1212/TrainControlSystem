using System.Reflection;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using TrainControl.Common.Communication;
using TrackController.Runtime;
using TrackController.Core.Control;
using TrackController.Core.Models;
using TrackController.Core.Services;
using TrainControl.Contracts.Enums;
using TrainControl.Contracts.Messages;

namespace TrackController.Tests;

/// <summary>Checks the generated complementary program and injects faults into either compiled channel.</summary>
[TestClass]
public sealed class PlcDiversityTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static string Source => PiRuntimeTests.ProgramSource;

    private static Dictionary<string, bool[]> Inputs()
    {
        var inputs = VitalPlcProgram.BooleanInputs.ToDictionary(name => name, _ => new[] { false });
        foreach (string name in VitalPlcProgram.WordInputs)
        {
            inputs[name] = new bool[VitalPlcProgram.Width];
        }
        return inputs;
    }

    // Clone rather than mutate the cached program shared by other controllers and tests.
    private static VitalPlcProgram Inject(VitalPlcProgram program, bool complementary, Action<bool[]> fault)
    {
        var clone = (VitalPlcProgram)typeof(object).GetMethod("MemberwiseClone", PrivateInstance)!.Invoke(program, null)!;
        var field = typeof(VitalPlcProgram).GetField(complementary ? "_complementaryGates" : "_gates", PrivateInstance)!;
        var original = (Action<bool[]>)field.GetValue(program)!;
        field.SetValue(clone, (Action<bool[]>)(values => { original(values); fault(values); }));
        return clone;
    }

    private static IEnumerable<(string Name, int Bit, int Slot)> OutputSlots(VitalPlcProgram program)
    {
        var ports = (Array)typeof(VitalPlcProgram).GetField("_outputs", PrivateInstance)!.GetValue(program)!;
        foreach (object port in ports)
        {
            string name = (string)port.GetType().GetProperty("Name")!.GetValue(port)!;
            int[] slots = (int[])port.GetType().GetProperty("Slots")!.GetValue(port)!;
            for (int bit = 0; bit < slots.Length; bit++)
            {
                yield return (name, bit, slots[bit]);
            }
        }
    }

    [TestMethod]
    public void ComplementaryProgram_PreservesPrecedenceNegationConstantsAndTemporaryWires()
    {
        string source = Regex.Replace(Source, @"(?m)^allow_route = [^\r\n]*",
            "diversity_test = running or maintenance and not request_fresh\nallow_route = not (not diversity_test or (false and true))");
        var program = VitalPlcProgram.Compile(source);
        var inputs = Inputs();
        for (int bits = 0; bits < 8; bits++)
        {
            bool running = inputs["running"][0] = (bits & 1) != 0;
            bool maintenance = inputs["maintenance"][0] = (bits & 2) != 0;
            bool fresh = inputs["request_fresh"][0] = (bits & 4) != 0;
            Assert.AreEqual(running || maintenance && !fresh, program.Execute(inputs)["allow_route"][0]);
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EveryOutputBit_IsVotedBeforeAnyOutputsAreReturned(bool complementary)
    {
        var program = VitalPlcProgram.Compile(Source);
        var inputs = Inputs();
        foreach (var (name, bit, slot) in OutputSlots(program))
        {
            var faulty = Inject(program, complementary, values => values[slot] = !values[slot]);
            var error = Assert.ThrowsExactly<PlcDiversityException>(() => faulty.Execute(inputs));
            StringAssert.Contains(error.Message, $"{name}[{bit}]");
        }
        program.Execute(inputs); // Fault injection never corrupted the shared immutable program.
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ChannelException_RejectsAllOutputs(bool complementary)
    {
        var faulty = Inject(VitalPlcProgram.Compile(Source), complementary, _ => throw new InvalidOperationException("Injected channel failure"));
        var error = Assert.ThrowsExactly<PlcDiversityException>(() => faulty.Execute(Inputs()));
        Assert.IsInstanceOfType<InvalidOperationException>(error.InnerException);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EvaluationDisagreement_RevokesPriorGrantAndEquipment_AndRequiresReload(bool complementary)
    {
        var configuration = WaysideConfiguration.CreateDemo();
        var service = new TrackControllerService(configuration);
        service.LoadPlc("wayside.plc", Source);
        service.ApplyFeedback(PiRuntimeTests.Clear(configuration));
        service.SetSimulation(false);
        service.SubmitMovement(PiRuntimeTests.Movement());
        Assert.IsGreaterThan(0d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);

        var program = VitalPlcProgram.Compile(Source);
        int slot = OutputSlots(program).Single(output => output.Name == "authorized_authority" && output.Bit == 47).Slot;
        typeof(TrackControllerService).GetField("_plc", PrivateInstance)!.SetValue(service,
            Inject(program, complementary, values => values[slot] = !values[slot]));
        service.ApplyFeedback(PiRuntimeTests.Clear(configuration));

        var stopped = service.GetSnapshot();
        Assert.IsTrue(stopped.IsPaused);
        StringAssert.Contains(stopped.PlcStatus, "PLC diversity disagreement");
        Assert.IsTrue(stopped.Blocks.All(block => block.AuthorizedAuthorityMeters == 0 && block.AuthorizedSpeedMetersPerSecond == 0 && block.Continuation is null));
        Assert.IsTrue(stopped.Blocks.Where(block => block.HasSignal).All(block => block.CommandedSignal == SignalState.Red));
        Assert.IsTrue(stopped.Blocks.Where(block => block.HasCrossing).All(block => block.CommandedCrossing == CrossingState.Closed));
        Assert.ThrowsExactly<InvalidOperationException>(() => service.SetSimulation(false));
        service.LoadPlc("wayside.plc", Source);
        Assert.IsTrue(service.GetSnapshot().IsPaused, "A reloaded isolated controller still needs explicit resume.");
    }

    [TestMethod]
    public void DisagreementDuringMaintenanceCommand_ImmediatelyInvalidatesPublishedGrant()
    {
        var configuration = WaysideConfiguration.CreateDemo();
        var service = new TrackControllerService(configuration);
        service.LoadPlc("wayside.plc", Source);
        service.ApplyFeedback(PiRuntimeTests.Clear(configuration));
        service.SetSimulation(false);
        service.SubmitMovement(PiRuntimeTests.Movement());
        Assert.IsGreaterThan(0d, service.GetSnapshot().Authorizations.Single().AuthorizedAuthorityMeters);

        var program = VitalPlcProgram.Compile(Source);
        int slot = OutputSlots(program).Single(output => output.Name == "closure_closed").Slot;
        typeof(TrackControllerService).GetField("_plc", PrivateInstance)!.SetValue(service,
            Inject(program, true, values => values[slot] = !values[slot]));
        Assert.ThrowsExactly<PlcDiversityException>(() => service.RequestMaintenance(new MaintenanceRequestMessage
        {
            BlockId = "12", RequestedState = MaintenanceState.Closed
        }));
        Assert.IsTrue(service.GetSnapshot().Authorizations.All(block => block.AuthorizedAuthorityMeters == 0));
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task ConcurrentTerritoryLoads_ShareOneImmutablePairOfPrograms()
    {
        string source = Source + "\n# concurrent diversity compilation regression";
        var programs = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => Task.Run(() => VitalPlcProgram.Compile(source))));
        Assert.IsTrue(programs.All(program => ReferenceEquals(programs[0], program)));
    }

    [TestMethod]
    public async Task OldPiWithoutDiversity_IsRejectedBeforeSessionInitialization()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serve = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync();
            using var writer = new StreamWriter(socket.GetStream(), new UTF8Encoding(false));
            await writer.WriteLineAsync(MessageSerializer.Serialize(new PiHello(11, DateTimeOffset.UtcNow)));
            await writer.FlushAsync();
        });
        await using var runtime = new PiWaysideRuntime("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port,
            WaysideConfiguration.CreateDemo(), "wayside.plc", Source);
        var stopped = await runtime.PollAsync();
        await serve;
        Assert.IsTrue(stopped.IsPaused);
        StringAssert.Contains(stopped.PlcStatus, "version mismatch");
        Assert.IsTrue(stopped.Blocks.All(block => block.AuthorizedAuthorityMeters == 0));
    }
}
