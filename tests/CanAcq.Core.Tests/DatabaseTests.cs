using CanAcq.Core.Databases;

namespace CanAcq.Core.Tests;

public class DatabaseTests
{
    public const string Sample = """
        VERSION "1.0"

        NS_ :

        BS_:

        BU_: ECU1 ECU2

        BO_ 256 Motor_Status: 8 ECU1
         SG_ Torque : 0|16@1- (0.1,0) [-3276.8|3276.7] "Nm" ECU2
         SG_ Speed : 23|16@0+ (1,0) [0|65535] "rpm" ECU2
         SG_ State : 32|3@1+ (1,0) [0|7] "" ECU2
         SG_ Temperature : 40|8@1+ (1,-40) [-40|215] "C" ECU2

        BO_ 257 Mux_Message: 8 ECU1
         SG_ Selector M : 0|8@1+ (1,0) [0|255] "" ECU2
         SG_ ValueA m0 : 8|16@1+ (1,0) [0|65535] "" ECU2
         SG_ ValueB m1 : 8|16@1+ (0.5,0) [0|32767] "" ECU2

        BO_ 2566844672 Ext_Message: 8 ECU2
         SG_ Ratio : 0|32@1- (1,0) [0|0] "" ECU1

        CM_ SG_ 256 Torque "Measured shaft torque";
        BA_DEF_ BO_ "GenMsgCycleTime" INT 0 65535;
        BA_DEF_DEF_ "GenMsgCycleTime" 0;
        BA_ "GenMsgCycleTime" BO_ 256 10;
        VAL_ 256 State 0 "Off" 1 "Ready" 2 "Fault" ;
        SIG_VALTYPE_ 2566844672 Ratio : 1;
        """;

    private static readonly CanDatabase Database = CanDatabase.Parse(Sample);
    private static readonly DatabaseSet Set = new([Database]);

    private static Dictionary<string, SignalValue> Decode(uint id, byte[] data, FrameFlags flags = FrameFlags.None)
    {
        var frame = CanFrame.Create(id, data, flags);
        return Set.Find(frame)!.Decode(frame).ToDictionary(v => v.Signal.Name);
    }

    [Fact]
    public void Decodes_intel_motorola_signed_offset_and_names()
    {
        var values = Decode(256, [0x18, 0xFC, 0x12, 0x34, 0x01, 90, 0, 0]);
        Assert.Equal(-100.0, values["Torque"].Physical, 9);
        Assert.Equal(0x1234, values["Speed"].Physical);
        Assert.Equal("Ready", values["State"].Text);
        Assert.Equal(50, values["Temperature"].Physical);
        Assert.Equal("-100.0", values["Torque"].Text);
    }

    [Fact]
    public void Reads_metadata()
    {
        var message = Set.Find(256u)!;
        Assert.Equal(10, message.CycleMs);
        Assert.Equal("ECU1", message.Transmitter);
        Assert.Equal("Measured shaft torque", message.Signals[0].Comment);
        Assert.Empty(Database.Warnings);
    }

    [Theory]
    [InlineData(0, "ValueA", 0x0201)]
    [InlineData(1, "ValueB", 256.5)]
    public void Shows_only_the_selected_multiplexed_signal(byte selector, string name, double expected)
    {
        var values = Decode(257, [selector, 1, 2]);
        Assert.Equal(2, values.Count);
        Assert.Equal(expected, values[name].Physical);
    }

    [Fact]
    public void Unknown_multiplexor_value_shows_only_the_selector() =>
        Assert.Equal("Selector", Assert.Single(Decode(257, [9, 1, 2])).Key);

    [Fact]
    public void Extended_ids_and_float_signals_work()
    {
        var values = Decode(2566844672 & 0x1FFFFFFF, BitConverter.GetBytes(1.5f), FrameFlags.Extended);
        Assert.Equal(1.5, values["Ratio"].Physical);
        Assert.Null(Set.Find(CanFrame.Create(0x100, [], FrameFlags.Extended)));
    }

    [Fact]
    public void Short_and_remote_frames_hide_missing_signals()
    {
        Assert.Equal(["Torque"], Decode(256, [1, 0, 0]).Keys);
        Assert.Empty(Set.Find(256u)!.Decode(CanFrame.CreateRemote(256, 8)));
    }

    [Fact]
    public void Every_signal_survives_a_write_and_read()
    {
        var random = new Random(2);
        foreach (var motorola in new[] { false, true })
        foreach (var kind in new[] { SignalKind.Unsigned, SignalKind.Signed })
        for (var i = 0; i < 3000; i++)
        {
            var signal = new SignalDefinition
            {
                Name = "S", StartBit = random.Next(64), Length = random.Next(1, 65), Motorola = motorola, Kind = kind,
            };
            if (!signal.IsValid) continue;
            var before = (ulong)random.NextInt64() * 3;
            var raw = signal.ExtractRaw((ulong)random.NextInt64() * 5);
            var after = signal.InsertRaw(before, raw);
            Assert.Equal(raw, signal.ExtractRaw(after));
            Assert.Equal(before, signal.InsertRaw(after, signal.ExtractRaw(before)));
            if (signal.Length <= 50) Assert.Equal(raw, signal.ToRaw(signal.ToPhysical(raw)));
        }
    }

    [Fact]
    public void Writing_clamps_to_the_signal_range()
    {
        var torque = Set.Find(256u)!.Signals[0];
        Assert.Equal(0x7FFFul, torque.ToRaw(1e9));
        Assert.Equal(0x8000ul, torque.ToRaw(-1e9));
        Assert.Equal(0ul, Set.Find(256u)!.Signals[2].ToRaw(-5));
        Assert.Equal(7ul, Set.Find(256u)!.Signals[2].ToRaw(500));
    }

    [Fact]
    public void Rejects_files_without_messages() =>
        Assert.Throws<InvalidDataException>(() => CanDatabase.Parse("not a database"));

    [Fact]
    public void First_database_wins_and_conflicts_are_reported()
    {
        var other = CanDatabase.Parse(Sample.Replace("Motor_Status", "Other_Status"));
        var set = new DatabaseSet([Database, other]);
        Assert.Equal("Motor_Status", set.Find(256u)!.Name);
        Assert.Equal(3, set.Conflicts.Count);
    }
}
