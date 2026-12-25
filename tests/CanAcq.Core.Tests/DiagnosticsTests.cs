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

    private DiagnosticClient Connect(params SimulatedEcu[] ecus)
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
        var vehicle = new ObdVehicle(Connect(new SimulatedEcu()));
        vehicle.Connect();
        Assert.Equal([("P0301", TroubleCodeState.Stored), ("P0420", TroubleCodeState.Stored), ("P0171", TroubleCodeState.Pending)],
            vehicle.ReadTroubleCodes().Select(c => (c.Code, c.State)));
        Assert.Equal([0x7E8u], vehicle.ClearTroubleCodes());
        Assert.Empty(vehicle.ReadTroubleCodes());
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
        Assert.Equal(2, client.Timeouts);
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
