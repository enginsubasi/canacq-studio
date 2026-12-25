using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using CanAcq.Core.Device;
using CanAcq.Core.Recording;
using CanAcq.Core.Recording.Mdf;
using Xunit.Abstractions;

namespace CanAcq.Core.Tests;

public sealed class BinaryRecordingTests(ITestOutputHelper output) : IDisposable
{
    private static readonly DateTime Started = new(2026, 12, 25, 14, 5, 6, 789);
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Write(string name, params CanFrame[] frames)
    {
        var path = _temp.File(name);
        using var writer = RecordingFormat.ForFile(path).CreateWriter(path, Started);
        writer.Write(frames);
        return path;
    }

    private (CanFrame[] Frames, RecordingInfo Info) Read(string path)
    {
        var store = _temp.Store();
        var info = RecordingFormat.ForFile(path).Read(path, store, null, default);
        var frames = new CanFrame[store.Count];
        for (long at = 0; at < frames.Length;) at += store.Read(at, frames.AsSpan((int)at));
        return (frames, info);
    }

    [Theory]
    [InlineData("a.mf4")]
    [InlineData("a.blf")]
    public void Round_trip_is_exact(string name)
    {
        var (frames, info) = Read(Write(name, RecordingTests.Variety));
        Assert.Equal(RecordingTests.Variety, frames);
        Assert.Equal(new RecordingInfo(Started, frames.Length, 0), info);
    }

    [Theory]
    [InlineData("big.mf4")]
    [InlineData("big.blf")]
    [InlineData("big.asc")]
    public void Large_recordings_round_trip(string name)
    {
        var frames = Enumerable.Range(0, 300_000).Select(i => DemoTraffic.Generate(i, i / 2700.0) with { TimeNs = i * 370_000L }).ToArray();
        var clock = Stopwatch.StartNew();
        var path = Write(name, frames);
        var written = clock.Elapsed.TotalSeconds;
        var (read, _) = Read(path);
        output.WriteLine($"{name}: {new FileInfo(path).Length / 300_000.0:F1} bytes/frame, write {300_000 / written:N0}/s, read {300_000 / (clock.Elapsed.TotalSeconds - written):N0}/s");
        Assert.Equal(frames.Length, read.Length);
        Assert.True(frames.AsSpan().SequenceEqual(read));
    }

    /// <summary>Other tools reject short frames in a fixed field of eight bytes, so the field must name its length channel.</summary>
    [Fact]
    public void Mdf_data_bytes_refer_to_their_length()
    {
        var bytes = File.ReadAllBytes(Write("length.mf4", RecordingTests.Variety));
        var channels = new Dictionary<string, (long Position, byte Type, long Size)>();
        for (var at = 0; (at = bytes.AsSpan(at).IndexOf("##CN"u8) is var next and >= 0 ? at + next : -1) >= 0; at += 4)
        {
            var name = (int)BitConverter.ToInt64(bytes, at + 24 + 2 * 8) + 24;
            var end = Array.IndexOf(bytes, (byte)0, name);
            channels[Encoding.UTF8.GetString(bytes, name, end - name)] = (at, bytes[at + 24 + 8 * 8], BitConverter.ToInt64(bytes, at + 24 + 5 * 8));
        }
        Assert.Equal(5, channels["CAN_DataFrame.DataBytes"].Type);
        Assert.Equal(channels["CAN_DataFrame.DataLength"].Position, channels["CAN_DataFrame.DataBytes"].Size);
    }

    /// <summary>Writes sample files for checks with other tools when CANACQ_SAMPLES names a folder.</summary>
    [Fact]
    public void Writes_samples_for_other_tools()
    {
        if (Environment.GetEnvironmentVariable("CANACQ_SAMPLES") is not { Length: > 0 } folder) return;
        foreach (var format in RecordingFormat.All)
        {
            using var writer = format.CreateWriter(Path.Combine(folder, "variety" + format.Extension), Started);
            writer.Write(RecordingTests.Variety);
            writer.Write([.. Enumerable.Range(0, 50_000).Select(i => DemoTraffic.Generate(i, i / 2700.0) with { TimeNs = 123_456_800_000_000L + i * 370_000L })]);
        }
    }

    [Theory]
    [InlineData("empty.mf4")]
    [InlineData("empty.blf")]
    public void Empty_recordings_open(string name) => Assert.Empty(Read(Write(name)).Frames);

    [Theory]
    [InlineData(".mf4")]
    [InlineData(".blf")]
    [InlineData(".asc")]
    public void Damaged_files_never_crash_the_reader(string extension)
    {
        var good = File.ReadAllBytes(Write("good" + extension, [.. Enumerable.Range(0, 2000).Select(i => CanFrame.Create((uint)(i % 500), [1, 2, 3], timeNs: i * 1000L))]));
        var random = new Random(3);
        for (var i = 0; i < 150; i++)
        {
            var bad = good.ToArray();
            if (i % 3 == 0) bad = bad[..random.Next(bad.Length)];
            else for (var k = 0; k < 1 + i % 7; k++) bad[random.Next(i % 2 == 0 ? Math.Min(3000, bad.Length) : bad.Length)] = (byte)random.Next(256);
            var path = _temp.File($"bad{i}{extension}");
            File.WriteAllBytes(path, bad);
            try { Read(path); }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { }
        }
    }

    [Fact]
    public void Interrupted_mdf_is_explained()
    {
        var path = Write("x.mf4");
        var bytes = File.ReadAllBytes(path);
        Encoding.ASCII.GetBytes("UnFinMF ").CopyTo(bytes, 0);
        File.WriteAllBytes(path, bytes);
        Assert.Contains("interrupted", Assert.Throws<InvalidDataException>(() => Read(path)).Message);
    }

    [Fact]
    public void Unknown_extension_is_explained() =>
        Assert.Contains(".mf4", Assert.Throws<InvalidDataException>(() => RecordingFormat.ForFile("a.txt")).Message);

    /// <summary>Builds what other loggers write: mixed records, variable-length data, integer time, compression.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Reads_mixed_and_variable_length_layouts(bool compressed, bool signalData)
    {
        var file = new MdfBuilder();
        var records = new MemoryStream();
        var variable = new MemoryStream();
        CanFrame[] expected =
        [
            CanFrame.Create(0x123, [1, 2, 3], timeNs: 1_000_000),
            CanFrame.Create(0x1ABCDEF, [9, 8, 7, 6, 5, 4, 3, 2], FrameFlags.Extended, 2_000_000),
            CanFrame.Create(0x7, [], timeNs: 3_000_000),
        ];
        foreach (var frame in expected)
        {
            var offset = variable.Length;
            var data = new byte[frame.Length];
            frame.CopyData(data);
            byte[] entry = [.. BitConverter.GetBytes(data.Length), .. data];
            variable.Write(entry);
            if (!signalData) { records.WriteByte(2); records.Write(entry); }
            records.WriteByte(1);
            records.Write(BitConverter.GetBytes(frame.TimeNs / 1000));
            records.Write(BitConverter.GetBytes(frame.Id | (frame.IsExtended ? 0x80000000u : 0)));
            records.WriteByte(frame.Length);
            records.Write(BitConverter.GetBytes(offset));
        }

        var variableGroup = file.Add("##CG", [0, 0, 0, 0, 0, 0], [.. BitConverter.GetBytes(2L), .. BitConverter.GetBytes(3L), 1, 0, .. new byte[14]]);
        var signal = signalData ? file.Add("##SD", [], variable.ToArray()) : variableGroup;
        var bytes = file.Channel("CAN_DataFrame.DataBytes", 0, 0, 0, signal, 1, 0, 10, 13, 64);
        var length = file.Channel("CAN_DataFrame.DataLength", bytes, 0, 0, 0, 0, 0, 0, 12, 8);
        var id = file.Channel("CAN_DataFrame.ID", length, 0, 0, 0, 0, 0, 0, 8, 32);
        var parent = file.Channel("CAN_DataFrame", 0, id, 0, 0, 0, 0, 10, 8, 104);
        var conversion = file.Add("##CC", [0, 0, 0, 0], [1, 0, 0, 0, 0, 0, 2, 0, .. new byte[16], .. BitConverter.GetBytes(0.0), .. BitConverter.GetBytes(1e-6)]);
        var time = file.Channel("Timestamp", parent, 0, conversion, 0, 2, 1, 0, 0, 64);
        var group = file.Add("##CG", [variableGroup, time, 0, 0, 0, 0],
            [.. BitConverter.GetBytes(1L), .. BitConverter.GetBytes(3L), 6, 0, .. new byte[6], .. BitConverter.GetBytes(21), .. new byte[4]]);

        long dataBlock;
        if (compressed)
        {
            var plain = records.ToArray();
            using var packed = new MemoryStream();
            using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, true)) zlib.Write(plain);
            var zipped = file.Add("##DZ", [],
                [(byte)'D', (byte)'T', 0, 0, .. new byte[4], .. BitConverter.GetBytes((long)plain.Length), .. BitConverter.GetBytes(packed.Length), .. packed.ToArray()]);
            var list = file.Add("##DL", [0, zipped], [0, 0, 0, 0, 1, 0, 0, 0, .. new byte[8]]);
            dataBlock = file.Add("##HL", [list], new byte[8]);
        }
        else dataBlock = file.Add("##DT", [], records.ToArray());
        var dataGroup = file.Add("##DG", [0, group, dataBlock, 0], [1, .. new byte[7]]);
        var path = _temp.File("other.mf4");
        File.WriteAllBytes(path, file.Finish(dataGroup));

        Assert.Equal(expected, Read(path).Frames);
    }

    private sealed class MdfBuilder
    {
        private readonly MemoryStream _file = new();

        public MdfBuilder() => _file.Write(new byte[64 + 104]);

        public long Add(string id, long[] links, byte[] data)
        {
            while (_file.Length % 8 != 0) _file.WriteByte(0);
            _file.Position = _file.Length;
            var position = _file.Position;
            Put(id, links, data);
            return position;
        }

        public long Channel(string name, long next, long composition, long conversion, long data, byte type, byte sync, byte dataType, int offset, int bits)
        {
            var text = Add("##TX", [], Encoding.UTF8.GetBytes(name + "\0"));
            return Add("##CN", [next, composition, text, 0, conversion, data, 0, 0],
                [type, sync, dataType, 0, .. BitConverter.GetBytes(offset), .. BitConverter.GetBytes(bits), .. new byte[60]]);
        }

        public byte[] Finish(long dataGroup)
        {
            _file.Position = 0;
            _file.Write(Encoding.ASCII.GetBytes("MDF     4.10    other   "));
            _file.Position = 28;
            _file.Write(BitConverter.GetBytes((ushort)410));
            _file.Position = 64;
            Put("##HD", [dataGroup, 0, 0, 0, 0, 0], new byte[32]);
            return _file.ToArray();
        }

        private void Put(string id, long[] links, byte[] data)
        {
            _file.Write(Encoding.ASCII.GetBytes(id));
            _file.Write(new byte[4]);
            _file.Write(BitConverter.GetBytes(24L + 8 * links.Length + data.Length));
            _file.Write(BitConverter.GetBytes((long)links.Length));
            foreach (var link in links) _file.Write(BitConverter.GetBytes(link));
            _file.Write(data);
        }
    }
}
