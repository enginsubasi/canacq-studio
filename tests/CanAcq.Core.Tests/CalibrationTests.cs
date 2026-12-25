using CanAcq.Core.Calibration;
using CanAcq.Core.Device;
using CanAcq.Core.Protocol;

namespace CanAcq.Core.Tests;

[Collection(TimingCollection.Name), Trait("Category", "Timing")]
public sealed class CalibrationTests : IDisposable
{
    private static readonly A2lFile File = A2lReader.Load(Path.Combine(Path.GetDirectoryName(DatasetTests.SamplePath)!, "demo_ecu.a2l"));
    private readonly TempFolder _temp = new();
    private readonly SimulatedXcpSlave _slave = new();
    private readonly List<IDisposable> _open = [];

    public void Dispose()
    {
        Enumerable.Reverse(_open).ToList().ForEach(o => o.Dispose());
        _temp.Dispose();
    }

    private static A2lCharacteristic Characteristic(string name) => File.Characteristics.Single(c => c.Name == name);

    private XcpMaster Connect(SimulatedXcpSlave? other = null)
    {
        var slave = other ?? _slave;
        var link = new SimulatedLink(i => DemoTraffic.Generate(i, i / 1000.0), 1000) { Respond = slave.Receive, Poll = slave.Poll };
        var measurement = new Measurement(link, new AdapterConfig { Mode = CanMode.Normal }, _temp.Store());
        var master = new XcpMaster(measurement, File.Xcp!.MasterId, File.Xcp.SlaveId, File.Xcp.Extended);
        _open.AddRange([measurement, master]);
        measurement.Start();
        measurement.TransmitEnabled = true;
        master.Start();
        master.Connect();
        return master;
    }

    [Fact]
    public void Reads_the_sample_file()
    {
        Assert.Empty(File.Warnings);
        Assert.Equal(("DemoEcu", 5, 5), (File.Module, File.Measurements.Count, File.Characteristics.Count));
        Assert.Equal(new A2lXcpOnCan(0x600, 0x601, false, 500_000), File.Xcp);
        var map = Characteristic("MAP_TorqueLimit");
        Assert.Equal((A2lShape.Map, 7, 7, 98), (map.Shape, map.Columns, map.Rows, map.Bytes));
        Assert.Equal([20, 35, 50, 65, 80, 95, 110, 125], Characteristic("CUR_FanDuty").Axes[0].Fixed!);
    }

    [Theory]
    [InlineData("/begin PROJECT P \"\" /begin MODULE M \"\"")]
    [InlineData("/begin PROJECT P \"\" /end MODULE")]
    [InlineData("nothing")]
    [InlineData("/begin")]
    [InlineData("\"unterminated")]
    public void Damaged_files_are_refused(string text) => Assert.Throws<InvalidDataException>(() => A2lReader.Parse(text));

    [Fact]
    public void Problems_in_one_object_do_not_hide_the_others()
    {
        var file = A2lReader.Parse("""
            /begin PROJECT P "" /begin MODULE M "" // comment
              /begin MOD_COMMON "" BYTE_ORDER BIG_ENDIAN /end MOD_COMMON
              /begin COMPU_METHOD Odd "" FORM "%5.2" "x" /end COMPU_METHOD
              /begin COMPU_METHOD Inverse "" RAT_FUNC "%5.2" "x" COEFFS 0 0 100 0 1 0 /end COMPU_METHOD
              /begin MEASUREMENT Good "say ""hi"" and \"bye\"" UWORD NO_COMPU_METHOD 0 0 0 100 ECU_ADDRESS 4096 BIT_MASK 0xF0 /end MEASUREMENT
              /begin MEASUREMENT NoAddress "" UWORD NO_COMPU_METHOD 0 0 0 100 /end MEASUREMENT
              /begin MEASUREMENT BadType "" STRANGE NO_COMPU_METHOD 0 0 0 100 ECU_ADDRESS 1 /end MEASUREMENT
              /begin MEASUREMENT Raw "" UBYTE Odd 0 0 0 100 ECU_ADDRESS 1 /end MEASUREMENT
              /begin MEASUREMENT Inv "" UBYTE Inverse 0 0 0 100 ECU_ADDRESS 1 /end MEASUREMENT
            /end MODULE /end PROJECT
            """);
        Assert.Equal(["Good", "Inv", "Raw"], file.Measurements.Select(m => m.Name));
        Assert.Equal(3, file.Warnings.Count);
        var good = file.Measurements[0];
        Assert.Equal("say \"hi\" and \"bye\"", good.Comment);
        Assert.Equal(0xB, good.Decode([0x12, 0xB4]));
        Assert.Equal(5, file.Measurements[1].Decode([20]));
        Assert.False(file.Measurements[2].Conversion.IsSupported);
    }

    [Fact]
    public void Standard_axes_follow_the_record_layout()
    {
        var file = A2lReader.Parse("""
            /begin PROJECT P "" /begin MODULE M ""
              /begin RECORD_LAYOUT L NO_AXIS_PTS_X 1 UBYTE NO_AXIS_PTS_Y 2 UBYTE AXIS_PTS_X 3 UWORD INDEX_INCR DIRECT
                AXIS_PTS_Y 4 UBYTE INDEX_INCR DIRECT FNC_VALUES 5 SWORD COLUMN_DIR DIRECT /end RECORD_LAYOUT
              /begin CHARACTERISTIC C "" MAP 0x1000 L 0 NO_COMPU_METHOD 0 9
                /begin AXIS_DESCR STD_AXIS A NO_COMPU_METHOD 4 0 9 /end AXIS_DESCR
                /begin AXIS_DESCR STD_AXIS B NO_COMPU_METHOD 3 0 9 /end AXIS_DESCR
              /end CHARACTERISTIC
            /end MODULE /end PROJECT
            """);
        Assert.Empty(file.Warnings);
        var c = file.Characteristics[0];
        // Two counters, four words, three bytes, one byte of padding, then the values.
        Assert.Equal((0x1002u, 0x100Au, 0x100Eu), (c.Axes[0].Address, c.Axes[1].Address, c.Address));
        Assert.Equal(1 * 3 + 2, c.Index(row: 2, column: 1));
    }

    [Theory]
    [InlineData(A2lDataType.UByte, 300, 255)]
    [InlineData(A2lDataType.SByte, -300, -128)]
    [InlineData(A2lDataType.SWord, -1234, -1234)]
    [InlineData(A2lDataType.ULong, 4e9, 4e9)]
    [InlineData(A2lDataType.UInt64, 1e30, 18446744073709551615.0)]
    [InlineData(A2lDataType.Int64, -5, -5)]
    [InlineData(A2lDataType.Float32, 1.5, 1.5)]
    [InlineData(A2lDataType.Float64, -1.25, -1.25)]
    public void Data_types_round_trip_and_clamp(A2lDataType type, double value, double expected)
    {
        foreach (var big in new[] { false, true }) Assert.Equal(expected, type.Read(type.Write(value, big), big));
    }

    [Fact]
    public void Reads_values_curves_and_maps()
    {
        var access = new CharacteristicAccess(Connect());
        Assert.Equal([850.0], access.Read(Characteristic("PAR_IdleSpeed")).Values);
        Assert.Equal([450.0], access.Read(Characteristic("PAR_RampUp")).Values);
        Assert.Equal("On", Characteristic("SW_FanEnable").Conversion.Format(access.Read(Characteristic("SW_FanEnable")).Values[0]));
        var map = access.Read(Characteristic("MAP_TorqueLimit"));
        Assert.Equal([0, 1000, 2000, 3000, 4000, 5000, 6000], map.Axes[0]);
        Assert.Equal([10, 25, 40, 55, 70, 85, 100], map.Axes[1].Select(v => Math.Round(v, 9)));
        Assert.Equal(250, map.At(Characteristic("MAP_TorqueLimit"), 6, 0), 9);
        Assert.Equal(110, map.At(Characteristic("MAP_TorqueLimit"), 6, 6), 9);
    }

    [Fact]
    public void Writing_needs_permission_respects_limits_and_is_verified()
    {
        var master = Connect();
        var access = new CharacteristicAccess(master);
        var map = Characteristic("MAP_TorqueLimit");
        var values = access.Read(map).Values;
        values[map.Index(2, 3)] = 123.4;
        Assert.Throws<InvalidOperationException>(() => access.Write(map, values));
        master.WritingAllowed = true;
        var before = _slave.ReadParameters(0, 512);
        Assert.Equal(123.4, access.Write(map, values)[map.Index(2, 3)], 9);
        var after = _slave.ReadParameters(0, 512);
        Assert.Equal([0x20 + 2 * 17, 0x20 + 2 * 17 + 1], Enumerable.Range(0, 512).Where(i => before[i] != after[i]));
        Assert.Equal(123.4, access.Read(map).Values[map.Index(2, 3)], 9);
        values[0] = 301;
        Assert.Throws<ArgumentException>(() => access.Write(map, values));
        values[0] = double.NaN;
        Assert.Throws<ArgumentException>(() => access.Write(map, values));
    }

    [Fact]
    public void A_locked_ecu_is_explained()
    {
        _slave.IsLocked = true;
        var master = Connect();
        Assert.True(master.Slave!.IsCalibrationLocked);
        master.WritingAllowed = true;
        var error = Assert.Throws<XcpException>(() => new CharacteristicAccess(master).Write(Characteristic("PAR_RampUp"), [500]));
        Assert.Contains("seed and key", error.Message);
        Assert.Throws<XcpException>(() => master.Read(0x1234, 0, 4));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(20)]
    public void Seed_and_key_unlock_calibration(int seedLength)
    {
        var master = Connect(new SimulatedXcpSlave { IsLocked = true, SeedLength = seedLength });
        byte[] seen = [];
        master.Unlock(1, (resource, seed) => SimulatedXcpSlave.ComputeKey(resource, seen = seed));
        Assert.Equal(seedLength, seen.Length);
        Assert.False(master.Slave!.IsCalibrationLocked);
        master.WritingAllowed = true;
        Assert.Equal([500], new CharacteristicAccess(master).Write(Characteristic("PAR_RampUp"), [500]).Select(v => Math.Round(v, 6)));
        // An open resource needs no key.
        master.Unlock(1, (_, _) => throw new InvalidOperationException());
    }

    [Fact]
    public void A_wrong_key_is_explained()
    {
        _slave.IsLocked = true;
        var master = Connect();
        Assert.Contains("refused the key", Assert.Throws<XcpException>(() => master.Unlock(1, (_, seed) => seed)).Message);
        Assert.Null(master.Slave);
    }

    [Fact]
    public void Pages_are_switched_copied_and_stored()
    {
        var master = Connect();
        var access = new CharacteristicAccess(master);
        var idle = Characteristic("PAR_IdleSpeed");
        Assert.Equal(1, master.ReadSegmentCount());
        Assert.Throws<InvalidOperationException>(() => master.SelectPage(1));
        Assert.Throws<InvalidOperationException>(() => master.StoreCalibration());
        master.WritingAllowed = true;
        access.Write(idle, [900]);
        master.SelectPage(1);
        Assert.Equal((1, 850.0), (master.ReadPage(XcpPageUser.Xcp), access.Read(idle).Values[0]));
        Assert.Throws<XcpException>(() => access.Write(idle, [910]));
        master.SelectPage(0);
        Assert.Equal(900, access.Read(idle).Values[0]);
        master.StoreCalibration();
        Assert.Equal(_slave.ReadParameters(0, 512), _slave.Stored);
        master.CopyPage(0, 1, 0);
        Assert.Equal(850, access.Read(idle).Values[0]);
        Assert.Throws<XcpException>(() => master.SelectPage(5));
    }

    [Fact]
    public void Software_is_compared_with_the_description()
    {
        var master = Connect();
        Assert.True(master.MatchesSoftware(File));
        Assert.False(master.MatchesSoftware(File with { Identification = File.Identification! with { Text = "DEMO_ECU_V2.0" } }));
        Assert.Null(master.MatchesSoftware(File with { Identification = null }));
    }

    [Fact]
    public void Events_are_listed_and_set_the_rate()
    {
        var master = Connect();
        Assert.Equal([new XcpEvent(0, "Control", 10), new XcpEvent(1, "Slow", 100)], master.ReadEvents());
        var times = new List<long>();
        var counter = File.Measurements.Single(m => m.Name == "CycleCounter");
        master.StartDaq([new XcpDaqEntry(counter.Address, 0, 4, (time, _) => { lock (times) times.Add(time); })], 1);
        Thread.Sleep(1000);
        master.StopDaq();
        lock (times) Assert.InRange(times.Count, 8, 12);
    }

    [Fact]
    public void An_ecu_without_measurement_lists_is_asked_repeatedly()
    {
        var master = Connect(new SimulatedXcpSlave { HasDaq = false });
        Assert.Empty(master.ReadEvents());
        var values = new List<double>();
        var idle = Characteristic("PAR_IdleSpeed");
        master.StartPolling([new XcpDaqEntry(idle.Address, 0, 4, (_, b) => { lock (values) values.Add(idle.Type.Read(b.Span, false)); })], TimeSpan.FromMilliseconds(20), e => Assert.Fail(e.Message));
        Thread.Sleep(600);
        master.StopPolling();
        lock (values)
        {
            Assert.InRange(values.Count, 10, 35);
            Assert.All(values, v => Assert.Equal(850, v));
        }
    }

    [Fact]
    public void Lost_answers_do_not_disturb_reading_and_writing()
    {
        var slave = new SimulatedXcpSlave();
        var master = Connect(slave);
        master.Timeout = TimeSpan.FromMilliseconds(40);
        slave.Loses = n => n % 7 == 6;
        master.WritingAllowed = true;
        var access = new CharacteristicAccess(master);
        var map = Characteristic("MAP_TorqueLimit");
        double[] wanted = [.. access.Read(map).Values.Select(v => Math.Round(v / 2, 1))];
        access.Write(map, wanted);
        Assert.Equal(wanted, access.Read(map).Values.Select(v => Math.Round(v, 6)));
        Assert.True(master.Repeats > 0);
        slave.Loses = null;
    }

    [Fact]
    public void Files_that_are_no_key_library_are_refused()
    {
        System.IO.File.WriteAllText(_temp.File("key.dll"), "no library");
        Assert.Throws<IOException>(() => new SeedKeyLibrary(_temp.File("key.dll")));
        Assert.Throws<IOException>(() => new SeedKeyLibrary(_temp.File("missing.dll")));
    }

    [Fact]
    public void Measures_with_the_time_of_the_ecu()
    {
        var master = Connect();
        var samples = File.Measurements.ToDictionary(m => m.Name, _ => new List<(long Time, double Value)>());
        master.StartDaq([.. File.Measurements.Select(m => new XcpDaqEntry(m.Address, m.Extension, m.Type.Size(),
            (time, bytes) => { lock (samples) samples[m.Name].Add((time, m.Decode(bytes.Span))); }))], 0);
        Assert.True(master.HasEcuTimestamps);
        Thread.Sleep(1200);
        // Commands still work while values stream in.
        Assert.Equal([850.0], new CharacteristicAccess(master).Read(Characteristic("PAR_IdleSpeed")).Values);
        master.StopDaq();
        Thread.Sleep(50);
        lock (samples)
        {
            var counter = samples["CycleCounter"];
            Assert.InRange(counter.Count, 100, 140);
            Assert.All(counter.Zip(counter.Skip(1)), p => Assert.Equal(1, p.Second.Value - p.First.Value));
            // The simulated link delivers in bursts, but the times come from the ECU and are even.
            var steps = counter.Zip(counter.Skip(1), (a, b) => (b.Time - a.Time) / 1e6).Order().ToArray();
            Assert.Equal(10, steps[steps.Length / 2], 6);
            Assert.True(steps.Count(s => Math.Abs(s - 10) < 0.001) > steps.Length * 0.8);
            Assert.InRange(samples["MotorSpeed"][0].Value, 1000, 5000);
            Assert.Equal(samples["MotorTemp"].Count, counter.Count);
        }
        Assert.Equal(0, master.DaqGaps);
    }

    [Fact]
    public void Missing_ecu_ends_with_a_timeout()
    {
        var measurement = new Measurement(new SimulatedLink(_ => default, 0), new AdapterConfig { Mode = CanMode.Normal }, _temp.Store());
        var master = new XcpMaster(measurement, 1, 2, false) { Timeout = TimeSpan.FromMilliseconds(50) };
        _open.AddRange([measurement, master]);
        measurement.Start();
        measurement.TransmitEnabled = true;
        master.Start();
        Assert.Contains("did not answer", Assert.Throws<XcpException>(master.Connect).Message);
    }

    [Fact]
    public void Data_sets_round_trip_and_show_differences()
    {
        var a = new CalibrationSet { Module = "DemoEcu", Values = new() { ["X"] = [1, 2], ["Y"] = [3], ["Z"] = [4] } };
        a.Save(_temp.File("a.cancal"));
        var b = CalibrationSet.Load(_temp.File("a.cancal"));
        Assert.Empty(a.Differences(b));
        b.Values["X"][1] = 2.5;
        b.Values.Remove("Z");
        Assert.Equal(["X", "Z"], a.Differences(b));
        System.IO.File.WriteAllText(_temp.File("b"), "{");
        Assert.Throws<InvalidDataException>(() => CalibrationSet.Load(_temp.File("b")));
    }
}
