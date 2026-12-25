using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;
using CanAcq.Core.Device;

namespace CanAcq.Core.Tests;

public sealed class IntegrityTests : IDisposable
{
    private const long Ms = 1_000_000;
    private static readonly IntegritySettings Settings = new() { Counter = "AliveCounter", Checksum = "Checksum", Method = ChecksumMethod.Xor, Start = 0x55 };
    private static readonly DatabaseSet Databases = Database("[0|15]");
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static DatabaseSet Database(string range) => new([CanDatabase.Parse($"""
        VERSION ""
        BS_:
        BU_: A B
        BO_ 256 First: 8 A
         SG_ Value : 0|16@1+ (1,0) [0|0] "" B
         SG_ AliveCounter : 56|4@1+ (1,0) {range} "" B
         SG_ Checksum : 60|4@1+ (1,0) [0|15] "" B
        BO_ 512 Second: 8 A
         SG_ AliveCounter : 56|4@1+ (1,0) {range} "" B
        BO_ 768 Third: 8 A
         SG_ Value : 0|16@1+ (1,0) [0|0] "" B
        """)]);

    /// <summary>A frame as the sender builds it: counter in the low half of byte 7, checksum in the high half.</summary>
    private static CanFrame Frame(long number, double cycleMs = 10, uint id = 0x100, int values = 16)
    {
        var bytes = new byte[8];
        BitConverter.TryWriteBytes(bytes, (ushort)(number * 7));
        bytes[7] = (byte)(number % values);
        byte sum = 0x55;
        foreach (var value in bytes) sum ^= value;
        bytes[7] |= (byte)((sum & 0x0F) << 4);
        return CanFrame.Create(id, bytes, timeNs: (long)(number * cycleMs * Ms));
    }

    private IntegritySnapshot Check(IEnumerable<CanFrame> frames, IntegritySettings? settings = null, DatabaseSet? databases = null)
    {
        using var monitor = new IntegrityMonitor(_temp.Store([.. frames]), databases ?? Databases, settings ?? Settings);
        monitor.Start();
        monitor.Complete();
        Assert.Null(monitor.Failure);
        return monitor.Snapshot();
    }

    [Fact]
    public void Undisturbed_messages_have_no_problems()
    {
        var result = Check(Enumerable.Range(0, 1000).Select(i => Frame(i)));
        Assert.Equal((1000, 0, 0, 0, 0), (result.Checked, result.Missing, result.Repeated, result.ChecksumErrors, result.EventCount));
        Assert.True(result.HasCounters && result.HasChecksums);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(40)]
    public void Counts_missing_frames_even_when_the_counter_wrapped(int gap)
    {
        var result = Check(Enumerable.Range(0, 300).Where(i => i < 100 || i >= 100 + gap).Select(i => Frame(i)));
        Assert.Equal(gap, result.Missing);
        Assert.Equal(new IntegrityEvent((100 + gap) * 10 * Ms, 0x100, IntegrityProblem.Missing, gap), Assert.Single(result.Events));
    }

    [Fact]
    public void Random_losses_are_counted_exactly_despite_uneven_arrival()
    {
        var random = new Random(5);
        var kept = Enumerable.Range(0, 20_000).Where(i => i < 20 || i == 19_999 || random.NextDouble() > 0.03).ToList();
        var result = Check(kept.Select(i => Frame(i) with { TimeNs = i * 10 * Ms + random.Next(0, 6) * Ms }));
        Assert.Equal(20_000 - kept.Count, result.Missing);
        Assert.Equal(0, result.Repeated);
    }

    [Fact]
    public void A_wrong_checksum_is_an_error_but_not_a_missing_frame()
    {
        var result = Check(Enumerable.Range(0, 100).Select(i => i is 40 or 41 ? Frame(i) with { Data = Frame(i).Data ^ 1 } : Frame(i)));
        Assert.Equal((2, 0), (result.ChecksumErrors, result.Missing));
        Assert.Equal([400 * Ms, 410 * Ms], result.Events.Select(e => e.TimeNs));
    }

    [Fact]
    public void Repeats_pauses_and_restarts_are_told_apart_from_losses()
    {
        var frames = Enumerable.Range(0, 100).Select(i => Frame(i)).ToList();
        frames.Insert(50, frames[49] with { TimeNs = 495 * Ms });
        // The sender restarts after three seconds with its counter at zero.
        frames.AddRange(Enumerable.Range(0, 50).Select(i => Frame(i) with { TimeNs = 4000 * Ms + i * 10 * Ms }));
        var result = Check(frames);
        Assert.Equal((0, 1, 1), (result.Missing, result.Repeated, result.Interruptions));
        Assert.Equal(3010, result.Events.Single(e => e.Problem == IntegrityProblem.Interrupted).Amount);
    }

    [Fact]
    public void Messages_sent_slower_than_planned_are_not_mistaken_for_losses() =>
        Assert.Equal(0, Check(Enumerable.Range(0, 100).Select(i => Frame(i, cycleMs: 700))).EventCount);

    [Fact]
    public void A_lower_maximum_in_the_database_shortens_the_counter()
    {
        var frames = Enumerable.Range(0, 200).Select(i => Frame(i, values: 15)).ToArray();
        Assert.Equal(0, Check(frames, databases: Database("[0|14]")).EventCount);
        Assert.True(Check(frames).Missing > 0);
    }

    [Fact]
    public void Own_frames_and_other_messages_are_ignored()
    {
        var frames = Enumerable.Range(0, 20).SelectMany(i => new[]
        {
            Frame(i), Frame(3) with { TimeNs = i * 10 * Ms, Flags = FrameFlags.Transmitted }, Frame(3, id: 0x300) with { TimeNs = i * 10 * Ms },
            CanFrame.Create(0x100, [1], timeNs: i * 10 * Ms),
        });
        var result = Check(frames);
        Assert.Equal(0, result.EventCount);
        Assert.Equal(0x100u, Assert.Single(result.Messages).Key);
    }

    [Fact]
    public void Keeps_a_limited_number_of_events_but_counts_all()
    {
        var result = Check(Enumerable.Range(0, 12_000).Select(i => Frame(i * 2, cycleMs: 5)));
        Assert.Equal(11_999, result.EventCount);
        Assert.Equal(11_999, result.Missing);
        Assert.Equal(IntegrityMonitor.MaxEvents, result.Events.Count);
    }

    [Theory]
    [InlineData("AliveCounter", true)]
    [InlineData("MsgCnt", true)]
    [InlineData("Message_Counter", true)]
    [InlineData("RollingCount", true)]
    [InlineData("OdometerCounterValue", false)]
    [InlineData("Encounter", false)]
    public void Finds_the_counter_by_its_name(string name, bool found)
    {
        var text = string.Join("\n", Enumerable.Range(1, 2).Select(i => $"BO_ {i} M{i}: 8 A\n SG_ {name} : 0|4@1+ (1,0) [0|15] \"\" B\n"));
        var databases = new DatabaseSet([CanDatabase.Parse("VERSION \"\"\nBS_:\nBU_: A B\n" + text)]);
        Assert.Equal(found ? name : "", IntegritySettings.FindCounter(databases));
    }

    /// <summary>Check values of the CRC catalogue for the text 123456789, split because a frame holds eight bytes.</summary>
    [Theory]
    [InlineData(ChecksumMethod.Crc8J1850, 0xFF, 0x4B)]
    [InlineData(ChecksumMethod.Crc8Autosar, 0xFF, 0xDF)]
    [InlineData(ChecksumMethod.Crc8Ccitt, 0x00, 0xF4)]
    public void Known_checksums_are_calculated(ChecksumMethod method, byte start, byte expected)
    {
        // The state after the first byte is the start value for the other eight.
        var one = new SignalDefinition { Name = "C", StartBit = 8, Length = 8 };
        var final = method == ChecksumMethod.Crc8Ccitt ? 0x00 : 0xFF;
        var state = (byte)(Checksums.Calculate(CanFrame.Create(1, [(byte)'1', 0]), one, method, start) ^ (ulong)final);
        // The checksum itself lies beyond the data here, so all eight bytes count.
        var outside = new SignalDefinition { Name = "C", StartBit = 0, Length = 8 };
        var first = (byte)(Checksums.Calculate(CanFrame.Create(1, [0xAA, .. "2345678"u8]), outside, method, state) ^ (ulong)final);
        Assert.Equal(expected, Checksums.Calculate(CanFrame.Create(1, [0xAA, (byte)'9']), outside, method, first));
    }

    [Fact]
    public void Demo_traffic_follows_the_sample_database()
    {
        var databases = new DatabaseSet([CanDatabase.Load(DatasetTests.SamplePath)]);
        var frames = Enumerable.Range(0, 20_000).Select(i => DemoTraffic.Generate(i, i / DemoTraffic.TypicalRate) with { TimeNs = (long)(i / DemoTraffic.TypicalRate * 1e9) });
        var settings = new IntegritySettings { Counter = IntegritySettings.FindCounter(databases), Checksum = "Checksum", Method = ChecksumMethod.Xor };
        var result = Check(frames, settings, databases);
        Assert.Equal(0, result.EventCount);
        Assert.Equal(7, result.Messages.Count);
    }

    [Fact]
    public void The_report_names_losses_and_escapes_text()
    {
        var databases = new DatabaseSet([CanDatabase.Load(DatasetTests.SamplePath)]);
        var settings = new IntegritySettings { Counter = "AliveCounter", Checksum = "Checksum", Method = ChecksumMethod.Xor };
        using var data = Dataset.Create(_temp.File("sessions"), "Test <drive>", 500_000, new DateTime(2026, 12, 25, 14, 0, 0));
        // A tenth of a second is missing in the middle.
        data.Frames.Append([.. Enumerable.Range(0, 30_000).Where(i => i is < 13_500 or > 13_800)
            .Select(i => DemoTraffic.Generate(i, i / 2700.0) with { TimeNs = (long)(i / 2700.0 * 1e9) })]);
        data.CheckIntegrity(databases, settings);
        Assert.True(data.Statistics.WaitUntilCaughtUp(TimeSpan.FromSeconds(10)) && data.Integrity!.WaitUntilCaughtUp(TimeSpan.FromSeconds(10)));
        var result = data.Integrity!.Snapshot();
        var html = new MeasurementReport
        {
            Name = data.Name, StartedAt = data.StartedAt, DurationNs = 11_111_000_000, BitsPerSecond = 500_000, Statistics = data.Statistics.Snapshot(0),
            LoadHistory = data.Statistics.LoadHistory, Databases = databases, Integrity = result, Settings = settings, Health = new LinkHealth(0, 0, 3, 0),
            LinkProblems = [new LinkProblem(5_012_000_000, LinkProblemKind.Overrun, 2), new LinkProblem(5_013_000_000, LinkProblemKind.DamagedPacket, 3)],
        }.ToHtml();
        if (Environment.GetEnvironmentVariable("CANACQ_SAMPLES") is { Length: > 0 } folder) File.WriteAllText(Path.Combine(folder, "report.html"), html);

        var lost = Enumerable.Range(13_500, 301).Count(i => databases.Find(DemoTraffic.Generate(i, 0)) != null);
        Assert.Equal(lost, result.Missing);
        Assert.Contains($"{result.Missing} of ", html);
        Assert.Contains("Test &lt;drive&gt;", html);
        Assert.DoesNotContain("<drive>", html);
        Assert.Contains("Bench_Request (7A0)", html);
        Assert.Contains("Motor_Status", html);
        Assert.Contains("<polyline", html);
        Assert.Contains("<td>5.012</td><td>2</td><td></td>", html);
        Assert.Contains("<td>5.013</td><td></td><td>3</td>", html);
        Assert.DoesNotContain("NaN", html);
        Assert.Equal(html.Split("<table").Length, html.Split("</table>").Length);
    }
}
