using CanAcq.Core.Device;
using CanAcq.Core.Diagnostics;
using CanAcq.Core.Protocol;

namespace CanAcq.Core.Tests;

[Collection(TimingCollection.Name), Trait("Category", "Timing")]
public sealed class DiagnosticsTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly List<IDisposable> _open = [];

    public void Dispose()
    {
        Enumerable.Reverse(_open).ToList().ForEach(o => o.Dispose());
        _temp.Dispose();
    }

    private DiagnosticClient Connect(params SimulatedUnit[] ecus)
    {
        // Ordinary traffic runs along to show that it does not disturb.
        var link = new SimulatedLink(i => DemoTraffic.Generate(i, i / 2700.0), 2700) { Respond = f => ecus.SelectMany(e => e.Receive(f)) };
        var measurement = new Measurement(link, new AdapterConfig { Mode = CanMode.Normal }, _temp.Store());
        var client = new DiagnosticClient(measurement);
        _open.Add(measurement);
        measurement.Start();
        measurement.TransmitEnabled = true;
        client.Start();
        _open.Add(client);
        return client;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(200)]
    [InlineData(4095)]
    public void Transport_reassembles_any_length(int length)
    {
        var payload = Enumerable.Range(0, length).Select(i => (byte)(i * 7)).ToArray();
        var receiver = new IsoTpReceiver();
        if (length <= 7)
        {
            Assert.Equal(IsoTpEvent.Complete, receiver.Feed(IsoTp.SingleFrame(payload)));
            Assert.Equal(payload, receiver.Message);
            return;
        }
        Assert.Equal(IsoTpEvent.NeedsFlowControl, receiver.Feed(IsoTp.FirstFrame(payload)));
        var count = IsoTp.ConsecutiveFrames(length);
        for (var i = 0; i < count; i++)
            Assert.Equal(i == count - 1 ? IsoTpEvent.Complete : IsoTpEvent.None, receiver.Feed(IsoTp.ConsecutiveFrame(payload, i)));
        Assert.Equal(payload, receiver.Message);
    }

    [Fact]
    public void Transport_detects_a_lost_frame()
    {
        var receiver = new IsoTpReceiver();
        var payload = new byte[30];
        receiver.Feed(IsoTp.FirstFrame(payload));
        receiver.Feed(IsoTp.ConsecutiveFrame(payload, 0));
        Assert.Equal(IsoTpEvent.Broken, receiver.Feed(IsoTp.ConsecutiveFrame(payload, 2)));
        Assert.False(receiver.IsReceiving);
        Assert.Equal(IsoTpEvent.None, receiver.Feed([]));
        Assert.Equal(IsoTpEvent.None, receiver.Feed([0x07, 1]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Connects_and_reads_the_vehicle(bool extended)
    {
        var client = Connect(new SimulatedEcu(extended ? 0x18DAF110u : 0x7E8u, extended));
        var vehicle = new ObdVehicle(client);
        var information = vehicle.Connect();
        Assert.NotNull(information);
        Assert.Equal(extended, information.Address.Extended);
        Assert.Equal("SAMPLE00000000000", information.Vin);
        Assert.Superset(new HashSet<byte> { 0x0C, 0x0D, 0x2F, 0x5C }, information.SupportedPids.ToHashSet());
        Assert.DoesNotContain((byte)0x06, information.SupportedPids);
        Assert.True(information.Readiness!.LampOn);
        Assert.Contains(information.Readiness.Monitors, m => m is { Name: "Catalyst", Complete: false });
        Assert.InRange(vehicle.ReadPid(ObdPids.Find(0x0C)!)!.Value.Value, 1000, 2800);
        Assert.Equal(89, vehicle.ReadPid(ObdPids.Find(0x05)!)!.Value.Value);
        Assert.Null(vehicle.ReadPid(ObdPids.Find(0x06)!));
    }

    [Fact]
    public void Several_ecus_answer_one_request()
    {
        var client = Connect(new SimulatedEcu(0x7E8), new SimulatedEcu(0x7EA));
        var vehicle = new ObdVehicle(client);
        Assert.Equal([0x7E8u, 0x7EAu], vehicle.Connect()!.Ecus);
        // Both send long answers at the same time.
        Assert.Equal(2, client.Request(DiagnosticAddress.Obd11, [0x09, 0x02]).Count);
    }

    [Fact]
    public void Trouble_codes_are_read_and_cleared()
    {
        var vehicle = new ObdVehicle(Connect(new SimulatedEcu { EngineRunning = false }));
        vehicle.Connect();
        Assert.Equal((0.0, 0.0), vehicle.ReadMotion());
        Assert.Equal([("P0301", TroubleCodeState.Stored), ("P0420", TroubleCodeState.Stored), ("P0171", TroubleCodeState.Pending)],
            vehicle.ReadTroubleCodes().Codes.Select(c => (c.Code, c.State)));
        Assert.Equal([0x7E8u], vehicle.ClearTroubleCodes());
        Assert.Empty(vehicle.ReadTroubleCodes().Codes);
        Assert.False(vehicle.RefreshReadiness()!.LampOn);
    }

    [Fact]
    public void Pending_and_negative_answers_are_handled()
    {
        var client = Connect(new SimulatedEcu { AnswersPendingFirst = true });
        var vehicle = new ObdVehicle(client);
        var ecu = new DiagnosticAddress(0x7E0, false);
        Assert.Equal("SAMPLE00000000000"u8.ToArray(), vehicle.ReadIdentifier(ecu, 0xF190)!.Data[3..]);
        var refused = vehicle.ReadIdentifier(ecu, 0x1234)!;
        Assert.True(refused.IsNegative);
        Assert.Equal("Not available in this ECU", ObdVehicle.DescribeError(refused.ErrorCode));
    }

    [Fact]
    public void Long_requests_are_split()
    {
        var ecu = new SimulatedEcu();
        var client = Connect(ecu);
        var payload = Enumerable.Range(0, 40).Select(i => (byte)i).ToArray();
        payload[0] = 0x31;
        var answer = Assert.Single(client.Request(new DiagnosticAddress(0x7E0, false), payload));
        Assert.Equal(0x11, answer.ErrorCode);
        Assert.Equal(payload, ecu.LastRequest);
    }

    [Fact]
    public void Silence_ends_with_a_timeout()
    {
        var client = Connect();
        Assert.Null(new ObdVehicle(client).Connect());
        Assert.Equal(4, client.Timeouts);
    }

    [Fact]
    public void An_ecu_that_falls_silent_is_not_reported_as_free_of_codes()
    {
        var silent = false;
        var ecu = new SimulatedEcu { Loses = _ => silent };
        var vehicle = new ObdVehicle(Connect(ecu, new SimulatedEcu(0x7EA)));
        vehicle.Connect();
        silent = true;
        var reading = vehicle.ReadTroubleCodes();
        Assert.Equal([0x7E8u], reading.Unanswered);
        Assert.All(reading.Codes, c => Assert.Equal(0x7EAu, c.Source));
        Assert.Equal(3, reading.Codes.Count);
    }

    [Fact]
    public void Answers_with_lost_frames_are_read_again()
    {
        // Every fifth frame gets lost, first frames, consecutive frames, and short answers alike.
        var ecu = new SimulatedEcu { Loses = n => n % 5 == 4 };
        var client = Connect(ecu);
        var vehicle = new ObdVehicle(client);
        Assert.NotNull(vehicle.Connect());
        for (var i = 0; i < 10; i++)
            Assert.Equal("SAMPLE00000000000"u8.ToArray(), vehicle.ReadIdentifier(new DiagnosticAddress(0x7E0, false), 0xF190)?.Data[3..]);
        Assert.True(client.Repeats > 0);
    }

    [Fact]
    public void Clearing_is_never_sent_twice()
    {
        var answers = true;
        var ecu = new SimulatedEcu { EngineRunning = false, Loses = _ => !answers };
        var client = Connect(ecu);
        answers = false;
        Assert.Throws<IOException>(() => new UdsUnit(client, DiagnosticUnits.Find(0x7E0)).Clear());
        Assert.Equal(1, ecu.Services.Count(s => s == 0x14));
        Assert.Empty(client.Request(DiagnosticAddress.Obd11, [0x04]));
        Assert.Equal(1, ecu.Services.Count(s => s == 0x04));
    }

    [Fact]
    public void Several_values_are_read_with_one_request()
    {
        var client = Connect(new SimulatedEcu());
        var vehicle = new ObdVehicle(client);
        vehicle.Connect();
        var before = client.Requests;
        var values = vehicle.ReadPids(0x7E8, [0x04, 0x05, 0x06, 0x0C, 0x42]);
        Assert.Equal(before + 1, client.Requests);
        // The ECU leaves out 06, which it does not know.
        Assert.Equal(new byte[] { 0x04, 0x05, 0x0C, 0x42 }, values.Keys.Order());
        Assert.Equal(14.19, ObdPids.Find(0x42)!.Convert(values[0x42]), 2);
    }

    [Fact]
    public void Freeze_frame_calibration_and_test_results_are_read()
    {
        var vehicle = new ObdVehicle(Connect(new SimulatedEcu()));
        vehicle.Connect();
        var frame = Assert.Single(vehicle.ReadFreezeFrames());
        Assert.Equal("P0301", frame.Code);
        Assert.Equal([("Calculated load", 80), ("Coolant temperature", 90), ("Engine speed", 3200), ("Vehicle speed", 92)], frame.Values.Select(v => (v.Pid.Name, v.Value)));
        var calibration = Assert.Single(vehicle.ReadCalibrations());
        Assert.Equal(("ECM-EngineControl", "DEMO-ENGINE-0001", "1A2B3C4D"), (calibration.Name, calibration.Identifications[0], calibration.VerificationNumbers[0]));
        var tests = vehicle.ReadMonitorTests();
        Assert.Equal(6, tests.Count);
        Assert.False(tests.Single(t => t.MonitorName == "Catalyst, bank 1").Passed);
        Assert.Equal(31, tests.Single(t => t is { MonitorName: "Misfire, cylinder 1", TestName: "Misfires, last cycle" }).Value);
    }

    [Fact]
    public void Units_are_found_identified_read_and_cleared()
    {
        var units = SimulatedUdsUnit.Vehicle();
        var client = Connect([new SimulatedEcu { EngineRunning = false }, .. units]);
        var found = UdsUnit.Search(client, [.. DiagnosticUnits.Candidates.Where(c => c.Number.Length > 0 || c.Address.Request < 0x708)]);
        Assert.Equal([0x710u, 0x713u, 0x714u, 0x715u, 0x773u, 0x7E0u, 0x7E1u], found.Select(u => u.Address.Request).Order());
        // Searching must not do more than ask for presence.
        Assert.All(units, u => Assert.All(u.Services, s => Assert.Equal(0x3E, s)));

        var brakes = new UdsUnit(client, DiagnosticUnits.Find(0x713));
        Assert.Equal(("DemoBrakes", "DEMO713000A", "0042"), (brakes.ReadIdentity().SystemName, brakes.ReadIdentity().PartNumber, brakes.ReadIdentity().Software));
        var code = Assert.Single(brakes.ReadTroubleCodes());
        Assert.Equal(("49421", "00C10D", false), (code.Code, code.Hex, code.IsSae));
        Assert.Equal("failing now, stored", code.State);
        Assert.Equal([0x01, 0x03, 0x02, 0x28], brakes.ReadDetails(code).Extended);

        // One code was only never tested, which is no fault. This unit wants the extended session and must leave it again.
        var cluster = new UdsUnit(client, DiagnosticUnits.Find(0x714));
        Assert.Equal("369232", Assert.Single(cluster.ReadTroubleCodes()).Code);
        cluster.Clear();
        Assert.Empty(cluster.ReadTroubleCodes());
        Assert.False(Assert.Single(units, u => u.Services.Contains(0x10)).IsInExtendedSession);
        Assert.Single(brakes.ReadTroubleCodes());
    }

    [Fact]
    public void The_airbag_unit_is_never_moved_into_another_session()
    {
        var airbag = new SimulatedUdsUnit(0x715, "A", (0x000102, 0x08)) { ClearsOnlyInExtendedSession = true };
        var client = Connect(airbag);
        Assert.Contains("refused", Assert.Throws<IOException>(() => new UdsUnit(client, DiagnosticUnits.Find(0x715)).Clear()).Message);
        Assert.DoesNotContain((byte)0x10, airbag.Services);
    }

    [Fact]
    public void A_unit_that_does_not_answer_is_an_error_and_not_an_empty_list() =>
        Assert.Throws<IOException>(() => new UdsUnit(Connect(), DiagnosticUnits.Find(0x713)).ReadTroubleCodes());

    [Fact]
    public void Answer_identifiers_follow_the_unit()
    {
        Assert.Equal(0x77Du, DiagnosticAddress.FromRequest(0x713).ResponseId);
        Assert.Equal(0x7E8u, DiagnosticAddress.FromRequest(0x7E0).ResponseId);
        Assert.Equal(0x18DAF110u, DiagnosticAddress.FromRequest(0x18DA10F1).ResponseId);
        Assert.Equal(DiagnosticUnits.Known.Count, DiagnosticUnits.Known.Select(u => u.Address.Request).Distinct().Count());
        Assert.All(DiagnosticUnits.Known, u => Assert.Contains(u, DiagnosticUnits.Candidates));
    }

    [Theory]
    [InlineData(0x030117, 0x09, "P0301-17", "Misfire, cylinder 1: voltage too high")]
    [InlineData(0xC10087, 0x08, "U0100-87", "No communication with the engine controller: message missing")]
    public void Standard_codes_of_units_are_spelled_with_their_failure(int raw, byte status, string code, string text)
    {
        var decoded = new UnitTroubleCode((uint)raw, status, IsSae: true);
        Assert.Equal((code, text), (decoded.Code, decoded.Description));
    }

    [Theory]
    [InlineData("P1234", "Manufacturer-specific")]
    [InlineData("P0299", "Turbocharger boost too low")]
    [InlineData("P3400", "Powertrain")]
    [InlineData("U3000", "Manufacturer-specific")]
    [InlineData("P0ABC", "Powertrain")]
    public void Codes_are_described(string code, string text) => Assert.Equal(text, TroubleCodeTexts.Describe(code));

    [Fact]
    public void Value_tables_are_consistent()
    {
        Assert.Equal(ObdPids.All.Count, ObdPids.All.Select(p => p.Id).Distinct().Count());
        Assert.All(ObdPids.All, p =>
        {
            Assert.InRange(p.Convert(new byte[p.Bytes]), p.Low - 100, p.High + 1);
            Assert.InRange(p.Convert([.. Enumerable.Repeat((byte)0xFF, p.Bytes)]), p.Low - 1, Math.Max(p.High * 1.01, p.High + 7000));
        });
        Assert.Equal("Gasoline", ObdPids.Find(0x51)!.Format(1));
        Assert.Equal(1.0, ObdPids.Find(0x34)!.Convert([0x80, 0, 0x80, 0]));
    }

    [Theory]
    [InlineData(0x01, 0x33, "P0133")]
    [InlineData(0x44, 0x20, "C0420")]
    [InlineData(0x9A, 0xBC, "B1ABC")]
    [InlineData(0xC1, 0x00, "U0100")]
    public void Codes_are_spelled_correctly(byte high, byte low, string expected) => Assert.Equal(expected, TroubleCode.Decode(high, low));

    [Fact]
    public void Flow_control_times_follow_the_standard()
    {
        Assert.Equal(20, IsoTp.SeparationTime(20).TotalMilliseconds);
        Assert.Equal(0.3, IsoTp.SeparationTime(0xF3).TotalMilliseconds);
        Assert.Equal(127, IsoTp.SeparationTime(0x80).TotalMilliseconds);
    }
}
