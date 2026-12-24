using CanAcq.Core.Protocol;

namespace CanAcq.Core.Tests;

public class ProtocolTests
{
    private static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", ""));

    private static List<ParsedFrame> Parse(StreamParser parser, params byte[][] chunks)
    {
        var frames = new List<ParsedFrame>();
        foreach (var chunk in chunks) parser.Feed(chunk, frames);
        return frames;
    }

    public static TheoryData<string, uint, bool, string> DocumentedFrames => new()
    {
        { "AA C8 23 01 11 22 33 44 55 66 77 88 55", 0x123, false, "1122334455667788" },
        { "AA C2 03 01 11 22 55", 0x103, false, "1122" },
        { "AA E8 67 45 23 01 11 22 33 44 55 66 77 88 55", 0x1234567, true, "1122334455667788" },
        { "AA E2 21 30 03 01 11 22 55", 0x1033021, true, "1122" },
        { "AA 55 01 01 01 23 01 00 00 08 11 22 33 44 55 66 77 88 00 93", 0x123, false, "1122334455667788" },
        { "AA 55 01 02 01 78 56 34 12 08 01 02 03 04 05 06 07 08 00 44", 0x12345678, true, "0102030405060708" },
    };

    [Theory]
    [MemberData(nameof(DocumentedFrames))]
    public void Parses_documented_frames_at_every_split(string packet, uint id, bool extended, string data)
    {
        var bytes = Hex(packet);
        for (var split = 0; split <= bytes.Length; split++)
        {
            var frame = Assert.Single(Parse(new StreamParser(), bytes[..split], bytes[split..])).Frame;
            Assert.Equal(id, frame.Id);
            Assert.Equal(extended, frame.IsExtended);
            var actual = new byte[8];
            var count = frame.CopyData(actual);
            Assert.Equal(Hex(data), actual[..count]);
        }
    }

    [Theory]
    [MemberData(nameof(DocumentedFrames))]
    public void Encodes_documented_frames(string packet, uint id, bool extended, string data)
    {
        if (packet.StartsWith("AA 55")) return;
        var frame = CanFrame.Create(id, Hex(data), extended ? FrameFlags.Extended : FrameFlags.None);
        Assert.Equal(Hex(packet), FrameCodec.Encode(frame));
    }

    [Fact]
    public void Remote_frame_keeps_its_length_and_has_no_data()
    {
        var frame = Assert.Single(Parse(new StreamParser(), FrameCodec.Encode(CanFrame.CreateRemote(0x10, 4)))).Frame;
        Assert.True(frame.IsRemote);
        Assert.Equal(4, frame.Length);
        Assert.Equal(0, frame.CopyData(new byte[8]));
    }

    [Fact]
    public void Recovers_after_garbage_and_a_truncated_packet()
    {
        var good = Hex("AA C2 03 01 11 22 55");
        var parser = new StreamParser();
        var frames = Parse(parser, Hex("00 55 AA 13"), good, Hex("AA C8 23 01 11"), good, good, good);
        Assert.True(frames.Count >= 3);
        Assert.All(frames, f => Assert.Equal(0x103u, f.Frame.Id));
        Assert.True(parser.SkippedBytes > 0);
        Assert.Equal(1, parser.DamagedPackets);
    }

    [Fact]
    public void Header_and_end_bytes_inside_data_do_not_confuse_the_parser()
    {
        var frame = CanFrame.Create(0x55, Hex("AA55AAC055AA5555"));
        var packet = FrameCodec.Encode(frame);
        var parser = new StreamParser();
        var frames = Parse(parser, packet, packet);
        Assert.Equal([frame, frame], frames.Select(f => f.Frame));
        Assert.Equal(0, parser.SkippedBytes);
    }

    [Fact]
    public void Random_bytes_never_throw()
    {
        var random = new Random(1);
        var bytes = new byte[200_000];
        random.NextBytes(bytes);
        Parse(new StreamParser(), bytes);
    }

    [Fact]
    public void Reports_bytes_that_followed_each_frame()
    {
        var packet = Hex("AA C2 03 01 11 22 55");
        Assert.Equal([7, 0], Parse(new StreamParser(), [.. packet, .. packet]).Select(f => f.BytesAfter));
    }

    [Fact]
    public void Unknown_valid_packets_are_counted_and_reported()
    {
        var packet = new AdapterConfig().ToBytes();
        var parser = new StreamParser();
        byte[]? seen = null;
        parser.UnknownPacketReceived += p => seen = p;
        Assert.Empty(Parse(parser, packet));
        Assert.Equal(1, parser.UnknownPackets);
        Assert.Equal(packet, seen);
    }

    [Fact]
    public void Configuration_matches_the_documented_example()
    {
        var config = new AdapterConfig { BitRate = CanBitRate.Kbps500, ExtendedFrames = true, Mode = CanMode.Normal };
        Assert.Equal(Hex("AA 55 12 03 02 00 00 00 00 00 00 00 00 00 00 00 00 00 00 17"), config.ToBytes());
    }

    [Fact]
    public void Configuration_defaults_to_silent_with_the_tested_code()
    {
        Assert.Equal(2, new AdapterConfig().ToBytes()[13]);
        Assert.False(new AdapterConfig().CanDriveBus);
    }

    [Fact]
    public void Filter_and_mask_are_little_endian()
    {
        var bytes = new AdapterConfig { FilterId = 0x1234567, FilterMask = 0x1FFFFFFF }.ToBytes();
        Assert.Equal(Hex("67452301FFFFFF1F"), bytes[5..13]);
    }

    [Fact]
    public unsafe void Frame_layout_is_stable() => Assert.Equal(24, sizeof(CanFrame));
}
