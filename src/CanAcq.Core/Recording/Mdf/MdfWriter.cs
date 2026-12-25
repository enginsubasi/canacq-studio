using System.Buffers.Binary;
using System.Security;
using System.Text;

namespace CanAcq.Core.Recording.Mdf;

/// <summary>
/// ASAM MDF 4.10 in the bus logging layout: one group each for data, remote, and error frames.
/// Frames are written in blocks as they arrive; descriptions and links follow at the end. Until then the
/// file is marked as not finalized.
/// </summary>
public sealed class MdfWriter : IRecordingWriter
{
    private const int BlockBytes = 1 << 20;
    private const int HeaderPosition = 64;
    private const int HeaderLength = 104;
    private const byte MaximumLengthChannel = 5;

    private sealed class Group(string name, int recordBytes)
    {
        public readonly string Name = name;
        public readonly int RecordBytes = recordBytes;
        public readonly byte[] Buffer = new byte[BlockBytes / recordBytes * recordBytes];
        public readonly List<(long Position, long Offset)> Blocks = [];
        public int Used;
        public long Bytes;
        public long Records => (Bytes + Used) / RecordBytes;
    }

    private readonly FileStream _stream;
    private readonly DateTime _startedAt;
    private readonly Group _data = new("CAN_DataFrame", 24);
    private readonly Group _remote = new("CAN_RemoteFrame", 16);
    private readonly Group _error = new("CAN_ErrorFrame", 9);
    private bool _disposed;

    public MdfWriter(string path, DateTime startedAt)
    {
        _startedAt = startedAt;
        _stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 1 << 16);
        WriteIdentification(finalized: false);
        _stream.Write(new byte[HeaderLength]);
    }

    public void Write(ReadOnlySpan<CanFrame> frames)
    {
        foreach (ref readonly var frame in frames)
        {
            var group = frame.IsError ? _error : frame.IsRemote ? _remote : _data;
            if (group.Used == group.Buffer.Length) WriteBlock(group);
            var record = group.Buffer.AsSpan(group.Used, group.RecordBytes);
            BinaryPrimitives.WriteDoubleLittleEndian(record, frame.TimeNs / 1e9);
            record[8] = (byte)(frame.Channel + 1);
            group.Used += group.RecordBytes;
            if (frame.IsError) continue;
            record[9] = (byte)(frame.Length | (frame.IsTransmitted ? 0x10 : 0) | (frame.IsExtended ? 0x20 : 0));
            record[10] = frame.IsRemote ? (byte)0 : frame.Length;
            record[11] = 0;
            BinaryPrimitives.WriteUInt32LittleEndian(record[12..], frame.Id);
            if (!frame.IsRemote) BinaryPrimitives.WriteUInt64LittleEndian(record[16..], frame.Data);
        }
    }

    /// <summary>Incomplete blocks stay in memory: writing them early would fragment the file.</summary>
    public void Flush() => _stream.Flush();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        using (_stream)
        {
            Group[] groups = [_data, _remote, _error];
            foreach (var group in groups) if (group.Used > 0) WriteBlock(group);
            WriteDescriptions(groups.Where(g => g.Records > 0 || g == _data).ToList());
            WriteIdentification(finalized: true);
        }
    }

    private void WriteBlock(Group group)
    {
        var position = WriteBlock("##DT", [], group.Buffer.AsSpan(0, group.Used));
        group.Blocks.Add((position, group.Bytes));
        group.Bytes += group.Used;
        group.Used = 0;
    }

    private void WriteDescriptions(List<Group> groups)
    {
        long next = 0;
        var source = WriteBlock("##SI", [WriteText("CAN"), WriteText("CANAcq Studio"), 0], [2, 2, 0, 0, 0, 0, 0, 0]);
        var seconds = WriteText("s");
        foreach (var group in Enumerable.Reverse(groups)) next = WriteGroup(group, source, seconds, next);

        var time = TimeFields();
        var version = typeof(MdfWriter).Assembly.GetName().Version?.ToString(3) ?? "";
        var comment = WriteMetadata(
            $"<FHcomment><TX>Recorded</TX><tool_id>CANAcq Studio</tool_id><tool_vendor>CANAcq Studio</tool_vendor><tool_version>{SecurityElement.Escape(version)}</tool_version></FHcomment>");
        var history = WriteBlock("##FH", [0, comment], [.. time, 0, 0, 0]);
        _stream.Position = HeaderPosition;
        WriteBlock("##HD", [next, history, 0, 0, 0, 0], [.. time, 0, 0, 0, .. new byte[16]]);
    }

    /// <summary>UTC start time with the local offset, as used by the header and the file history.</summary>
    private byte[] TimeFields()
    {
        var bytes = new byte[13];
        var utc = _startedAt.ToUniversalTime();
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, (ulong)(utc - DateTime.UnixEpoch).Ticks * 100);
        var zone = TimeZoneInfo.Local;
        var total = zone.GetUtcOffset(_startedAt);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(8), (short)zone.BaseUtcOffset.TotalMinutes);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(10), (short)(total - zone.BaseUtcOffset).TotalMinutes);
        bytes[12] = 2;
        return bytes;
    }

    private long WriteGroup(Group group, long source, long seconds, long nextGroup)
    {
        // Channels are chained, so the last one is written first.
        var members = group == _error ? [("BusChannel", 8, 0, 8, 0)] : new List<(string Name, int Byte, int Bit, int Bits, int Type)>
        {
            ("BusChannel", 8, 0, 8, 0), ("ID", 12, 0, 29, 0), ("IDE", 9, 5, 1, 0), ("DLC", 9, 0, 4, 0), ("DataLength", 10, 0, 8, 0), ("Dir", 9, 4, 1, 0),
        };
        long member = 0, dataLength = 0;
        foreach (var (name, offset, bit, bits, type) in Enumerable.Reverse(members))
        {
            member = WriteChannel($"{group.Name}.{name}", member, 0, 0, 0, 0, type, offset, bit, bits, busEvent: true);
            if (name == "DataLength") dataLength = member;
        }
        // Only the first DataLength bytes are valid, so the channel refers to that one, which must be written before it.
        if (group == _data) member = WriteChannel($"{group.Name}.DataBytes", member, 0, 0, MaximumLengthChannel, 0, 10, 16, 0, 64, busEvent: true, dataLength);

        var frame = WriteChannel(group.Name, 0, member, 0, 0, 0, 10, 8, 0, (group.RecordBytes - 8) * 8, busEvent: true);
        var time = WriteChannel("Timestamp", frame, 0, seconds, 2, 1, 4, 0, 0, 64, busEvent: false);

        var description = new byte[32];
        BinaryPrimitives.WriteInt64LittleEndian(description.AsSpan(8), group.Records);
        BinaryPrimitives.WriteUInt16LittleEndian(description.AsSpan(16), 0x6);
        BinaryPrimitives.WriteUInt16LittleEndian(description.AsSpan(18), '.');
        BinaryPrimitives.WriteInt32LittleEndian(description.AsSpan(24), group.RecordBytes);
        var channelGroup = WriteBlock("##CG", [0, time, WriteText("CAN"), source, 0, 0], description);

        long data = 0;
        if (group.Blocks.Count > 0)
        {
            var list = new byte[8 + 8 * group.Blocks.Count];
            BinaryPrimitives.WriteInt32LittleEndian(list.AsSpan(4), group.Blocks.Count);
            for (var i = 0; i < group.Blocks.Count; i++) BinaryPrimitives.WriteInt64LittleEndian(list.AsSpan(8 + 8 * i), group.Blocks[i].Offset);
            data = WriteBlock("##DL", [0, .. group.Blocks.Select(b => b.Position)], list);
        }
        return WriteBlock("##DG", [nextGroup, channelGroup, data, 0], new byte[8]);
    }

    private long WriteChannel(
        string name, long next, long composition, long unit, byte type, byte sync, int dataType, int byteOffset, int bitOffset, int bits, bool busEvent, long size = 0)
    {
        var data = new byte[72];
        data[0] = type;
        data[1] = sync;
        data[2] = (byte)dataType;
        data[3] = (byte)bitOffset;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), byteOffset);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), bits);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), busEvent ? 0x400u : 0);
        return WriteBlock("##CN", [next, composition, WriteText(name), 0, 0, size, unit, 0], data);
    }

    private long WriteText(string text) => WriteBlock("##TX", [], Encoding.UTF8.GetBytes(text + "\0"), pad: true);

    private long WriteMetadata(string xml) => WriteBlock("##MD", [], Encoding.UTF8.GetBytes(xml + "\0"), pad: true);

    /// <summary>Appends a block, or writes it at the current position if that is inside the file, and returns its position.</summary>
    private long WriteBlock(string id, ReadOnlySpan<long> links, ReadOnlySpan<byte> data, bool pad = false)
    {
        var position = _stream.Position;
        var length = 24 + 8 * links.Length + data.Length;
        var padding = -length & 7;
        Span<byte> number = stackalloc byte[8];
        _stream.Write(Encoding.ASCII.GetBytes(id));
        _stream.Write([0, 0, 0, 0]);
        BinaryPrimitives.WriteInt64LittleEndian(number, pad ? length + padding : length);
        _stream.Write(number);
        BinaryPrimitives.WriteInt64LittleEndian(number, links.Length);
        _stream.Write(number);
        foreach (var link in links)
        {
            BinaryPrimitives.WriteInt64LittleEndian(number, link);
            _stream.Write(number);
        }
        _stream.Write(data);
        // Blocks start at multiples of eight bytes.
        if (padding > 0) _stream.Write(new byte[padding]);
        return position;
    }

    private void WriteIdentification(bool finalized)
    {
        var bytes = new byte[64];
        Encoding.ASCII.GetBytes(finalized ? "MDF     " : "UnFinMF ", bytes);
        Encoding.ASCII.GetBytes("4.10    ", bytes.AsSpan(8));
        Encoding.ASCII.GetBytes("CANAcq  ", bytes.AsSpan(16));
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), 410);
        _stream.Position = 0;
        _stream.Write(bytes);
    }
}
