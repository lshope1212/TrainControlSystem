using TrackController.Core.Control;

namespace TrackController.Tests.Lab10;

/// <summary>PLC route scans, input validation, and numeric encoding.</summary>
[TestClass]
[TestCategory("Lab10")]
public sealed class TrackControllerPlcTests
{
    private static Dictionary<string, bool[]> RouteInputs()
    {
        var inputs = VitalPlcProgram.BooleanInputs.ToDictionary(name => name, _ => new[] { false });
        foreach (string name in VitalPlcProgram.WordInputs) inputs[name] = new bool[VitalPlcProgram.Width];
        foreach (string name in new[] { "running", "request_fresh", "origin_occupied", "scan_live", "feedback_fresh", "block_clear", "is_origin" })
            inputs[name] = [true];
        inputs["suggested_speed"] = VitalPlcProgram.Encode(12);
        inputs["speed_in"] = VitalPlcProgram.Encode(12);
        inputs["suggested_authority"] = VitalPlcProgram.Encode(150);
        inputs["remaining_in"] = VitalPlcProgram.Encode(150);
        inputs["block_length"] = VitalPlcProgram.Encode(100);
        inputs["track_limit"] = VitalPlcProgram.Encode(8);
        return inputs;
    }

    [TestMethod]
    public void RouteScans_AccumulateDistanceAndUseLowestSpeed()
    {
        var plc = VitalPlcProgram.Compile(TrackControllerTestFixture.PlcSource);
        var inputs = RouteInputs();

        var first = plc.Execute(inputs);
        Assert.AreEqual(8d, VitalPlcProgram.Decode(first["route_speed"]));
        Assert.AreEqual(100d, VitalPlcProgram.Decode(first["route_distance"]));
        Assert.AreEqual(50d, VitalPlcProgram.Decode(first["route_remaining"]));

        inputs["distance_in"] = first["route_distance"];
        inputs["remaining_in"] = first["route_remaining"];
        inputs["speed_in"] = first["route_speed"];
        inputs["track_limit"] = VitalPlcProgram.Encode(6);
        inputs["is_origin"] = [false];
        var second = plc.Execute(inputs);

        Assert.AreEqual(6d, VitalPlcProgram.Decode(second["route_speed"]));
        Assert.AreEqual(150d, VitalPlcProgram.Decode(second["route_distance"]));
        Assert.AreEqual(0d, VitalPlcProgram.Decode(second["route_remaining"]));
        Assert.IsFalse(second["route_continue"][0]);
    }

    [TestMethod]
    [DataRow("feedback_fresh", false)]
    [DataRow("block_unknown", true)]
    [DataRow("request_fresh", false)]
    [DataRow("maintenance", true)]
    public void UnsafeInput_StopsPlcRouteScan(string name, bool value)
    {
        var plc = VitalPlcProgram.Compile(TrackControllerTestFixture.PlcSource);
        var inputs = RouteInputs();
        Assert.IsTrue(plc.Execute(inputs)["route_continue"][0], "Precondition: safe inputs allow the scan to continue.");

        inputs[name] = [value];
        var output = plc.Execute(inputs);

        Assert.IsTrue(output["route_fault"][0]);
        Assert.IsFalse(output["route_continue"][0]);
        Assert.AreEqual(0d, VitalPlcProgram.Decode(output["route_distance"]));
    }

    [TestMethod]
    public void SignalClearance_CannotOverrideManualRed()
    {
        var plc = VitalPlcProgram.Compile(TrackControllerTestFixture.PlcSource);
        var inputs = RouteInputs();
        inputs["has_signal"] = [true];
        inputs["signal_proceed"] = [false];
        Assert.IsTrue(plc.Execute(inputs)["route_fault"][0], "Normal authorization needs reported proceed.");

        inputs["signal_clearance"] = [true];
        Assert.IsFalse(plc.Execute(inputs)["route_fault"][0], "The separate clearance scan may prepare the signal.");

        inputs["manual_red"] = [true];
        Assert.IsTrue(plc.Execute(inputs)["route_fault"][0], "Manual red still forbids clearance.");
    }

    [TestMethod]
    public void Execute_RejectsMissingOrWrongWidthInputs()
    {
        var plc = VitalPlcProgram.Compile(TrackControllerTestFixture.PlcSource);
        var missing = RouteInputs();
        missing.Remove("running");
        Assert.ThrowsExactly<ArgumentException>(() => plc.Execute(missing));

        var wrongWidth = RouteInputs();
        wrongWidth["suggested_speed"] = new bool[3];
        Assert.ThrowsExactly<ArgumentException>(() => plc.Execute(wrongWidth));
    }

    [TestMethod]
    [DataRow(0d)]
    [DataRow(0.3048)]
    [DataRow(11.176)]
    [DataRow(365.76)]
    public void Encode_NeverRoundsPermissionUp(double input)
    {
        double decoded = VitalPlcProgram.Decode(VitalPlcProgram.Encode(input));

        Assert.IsLessThanOrEqualTo(input, decoded, "Encoding must not increase a speed or authority limit.");
        Assert.IsLessThanOrEqualTo(0.0000011, input - decoded, "Error must stay within one micro-unit plus floating-point tolerance.");
    }

    [TestMethod]
    [DataRow(-1d)]
    [DataRow(double.NaN)]
    [DataRow(double.PositiveInfinity)]
    public void Encode_RejectsInvalidNumbers(double input)
    {
        Assert.ThrowsExactly<ArgumentException>(() => VitalPlcProgram.Encode(input));
    }

    [TestMethod]
    public void ConsecutiveScans_DoNotShareState()
    {
        var plc = VitalPlcProgram.Compile(TrackControllerTestFixture.PlcSource);
        var safe = RouteInputs();
        var expected = plc.Execute(safe);
        var unsafeInputs = RouteInputs();
        unsafeInputs["maintenance"] = [true];
        Assert.IsTrue(plc.Execute(unsafeInputs)["route_fault"][0]);

        var recovered = plc.Execute(safe);

        foreach (var (name, bits) in expected)
            CollectionAssert.AreEqual(bits, recovered[name], $"Output {name} must depend only on this scan's inputs.");
    }
}
