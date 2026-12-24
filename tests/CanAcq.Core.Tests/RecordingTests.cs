using System.Globalization;
using CanAcq.Core.Databases;
using CanAcq.Core.Projects;
using CanAcq.Core.Protocol;
using CanAcq.Core.Recording;
using CanAcq.Core.Storage;
using CanAcq.Core.Transmit;

namespace CanAcq.Core.Tests;

public sealed class RecordingTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    public static CanFrame[] Variety { get; } =
    [
        CanFrame.Create(0x123, [0x11, 0x22, 0xFF], timeNs: 1_000),
        CanFrame.Create(0x7FF, [], FrameFlags.Transmitted, 15_991_000),
        CanFrame.Create(0x1234567, [1, 2, 3, 4, 5, 6, 7, 8], FrameFlags.Extended, 1_000_000_000),
        CanFrame.CreateRemote(0x10, 4) with { TimeNs = 2_000_000_000, Channel = 1 },
        new CanFrame { Flags = FrameFlags.Error, TimeNs = 3_000_000_000 },
        CanFrame.Create(0x1, [0], timeNs: 123_456_789_012_000),
    ];

    private (CanFrame[] Frames, RecordingInfo Info) ReadAsc(string text)
    {
        var path = _temp.File(Path.GetRandomFileName());
        File.WriteAllText(path, text);
        var store = _temp.Store();
        var info = AscReader.Read(path, store);
        var frames = new CanFrame[store.Count];
        store.Read(0, frames);
        return (frames, info);
    }

    [Theory]
    [InlineData("tr-TR")]
    [InlineData("en-US")]
    public void Asc_round_trip_is_exact_in_any_region(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        var custom = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        if (culture == "tr-TR") custom.NumberFormat.NumberDecimalSeparator = ",";
        CultureInfo.CurrentCulture = custom;
        try
        {
            var path = _temp.File("a.asc");
            var started = new DateTime(2026, 12, 25, 14, 5, 6, 789);
            using (var recorder = new Recorder(_temp.Store(Variety), new AscWriter(path, started)))
            {
                recorder.Start();
                recorder.Complete();
            }
            var store = _temp.Store();
            var info = AscReader.Read(path, store);
            var frames = new CanFrame[store.Count];
            store.Read(0, frames);
            Assert.Equal(Variety, frames);
            Assert.Equal(new RecordingInfo(started, Variety.Length, 0), info);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Asc_from_other_tools_is_understood()
    {
        var (frames, info) = ReadAsc("""
            date Wed Apr 5 04:57:26 PM 2023
            base dec  timestamps relative
            no internal events logged
            // version 7.0.0
               0.500000 1  291             Rx   d 2 17 34  Length = 228000 BitCount = 118 ID = 291
               0.250000 2  19088743x       Tx   d 1 255
               0.100000 1  Statistic: D 0 R 0 XD 0 XR 0 E 0 O 0 B 0.00%
               0.100000 CANFD   1 Rx        123                                  1 0 8  8 00 00
               0.050000 1  5  Rx   r
            """);
        Assert.Equal(3, frames.Length);
        Assert.Equal((0x123u, 0x2211ul, 500_000_000L), (frames[0].Id, frames[0].Data, frames[0].TimeNs));
        Assert.Equal((0x1234567u, true, true, (byte)1, 750_000_000L),
            (frames[1].Id, frames[1].IsExtended, frames[1].IsTransmitted, frames[1].Channel, frames[1].TimeNs));
        Assert.True(frames[2].IsRemote);
        Assert.Equal(new DateTime(2023, 4, 5, 16, 57, 26), info.StartedAt);
        Assert.Equal(1, info.SkippedEntries);
    }

    [Fact]
    public void Asc_reader_survives_damage_and_rejects_other_files()
    {
        var (frames, info) = ReadAsc("base hex timestamps absolute\n 1.0 1 123 Rx d 8 11 22\n 2.0 1 123 Rx d 1 GG\n 3.0 1 123 Rx d 1 11\n 4.0 1 12");
        Assert.Single(frames);
        Assert.Equal(3, info.SkippedEntries);
        Assert.Throws<InvalidDataException>(() => ReadAsc("hello\nworld"));
    }

    [Fact]
    public void Csv_exports_frames_and_signals()
    {
        var databases = new DatabaseSet([CanDatabase.Parse(DatabaseTests.Sample)]);
        var store = _temp.Store(CanFrame.Create(0x100, [10, 0, 0, 5], timeNs: 1_500_000_000), CanFrame.Create(0x1, [0xAB], FrameFlags.Extended, 2_000_000_000));
        CsvExport.WriteFrames(_temp.File("f.csv"), store, databases);
        Assert.Equal(
            ["time_s,channel,direction,id_hex,format,type,length,data_hex,message",
             "1.500000,1,rx,100,standard,data,4,0A000005,Motor_Status", "2.000000,1,rx,1,extended,data,1,AB,"],
            File.ReadAllLines(_temp.File("f.csv")));

        var message = databases.Find(256u)!;
        CsvExport.WriteSignals(_temp.File("s.csv"), store, [(message, message.Signals[0]), (message, message.Signals[3])]);
        Assert.Equal(["time_s,Motor_Status.Torque [Nm],Motor_Status.Temperature [C]", "1.500000,1,"], File.ReadAllLines(_temp.File("s.csv")));
    }

    [Fact]
    public void Project_round_trip_keeps_settings_and_uses_relative_paths()
    {
        var path = _temp.File("bench.canacq");
        var project = new ProjectFile
        {
            Connection = new ConnectionSettings { Port = "COM3", Mode = CanMode.Normal, BitRate = CanBitRate.Kbps250 },
            Databases = [_temp.File("ev.dbc")],
            Transmit = [new TransmitEntry { Name = "Request", Id = "7A0", Data = "01 02", PeriodMs = 10, Active = true, Waveforms = new Dictionary<string, Waveform> { ["Torque"] = new() { Kind = WaveformKind.Sine, High = 5 } } }],
            Signals = [new WatchedSignal { Message = "Motor_Status", Signal = "Torque" }],
            TraceFilter = "100-2FF",
        };
        project.Save(path);
        project.Save(path);
        Assert.Contains("\"ev.dbc\"", File.ReadAllText(path));
        var loaded = ProjectFile.Load(path);
        Assert.Equal(project.Connection, loaded.Connection);
        Assert.Equal(project.Databases, loaded.Databases);
        Assert.Equal(new Waveform { Kind = WaveformKind.Sine, High = 5 }, loaded.Transmit[0].Waveforms["Torque"]);
        Assert.Equal(project.Transmit, loaded.Transmit.Select(t => t with { Waveforms = project.Transmit[0].Waveforms }));
        Assert.Equal(project.Signals, loaded.Signals);
        Assert.Equal(project.TraceFilter, loaded.TraceFilter);
    }

    [Theory]
    [InlineData("{ \"version\": 99 }", "newer")]
    [InlineData("{ broken", "damaged")]
    public void Project_problems_are_explained(string content, string expected)
    {
        File.WriteAllText(_temp.File("p.canacq"), content);
        var error = Assert.Throws<InvalidDataException>(() => ProjectFile.Load(_temp.File("p.canacq")));
        Assert.Contains(expected, error.Message);
    }
}
