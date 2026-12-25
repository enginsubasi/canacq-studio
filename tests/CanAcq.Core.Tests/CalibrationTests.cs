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

    private XcpMaster Connect()
    {
        var link = new SimulatedLink(i => DemoTraffic.Generate(i, i / 1000.0), 1000) { Respond = _slave.Receive, Poll = _slave.Poll };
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
