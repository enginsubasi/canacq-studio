using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using CanAcq.Core.Storage;

namespace CanAcq.Core.Recording;

/// <summary>
/// Vector binary log. Vector does not publish the layout here; it follows what the community documented.
/// Objects are packed into compressed containers and may cross container borders.
/// </summary>
internal static class Blf
{
    public const int FileHeaderBytes = 144;
    public const int ObjectHeaderBytes = 32;
    public const uint CanMessage = 1;
    public const uint CanError = 2;
    public const uint LogContainer = 10;
    public const uint CanErrorExtended = 73;
    public const uint CanMessage2 = 86;

    /// <summary>CAN FD messages, which this application does not handle.</summary>
    public static bool IsFdMessage(uint type) => type is 100 or 101;
}

public sealed class BlfWriter : IRecordingWriter
{
    private const int ContainerBytes = 128 * 1024;
    private readonly FileStream _stream;
    private readonly DateTime _startedAt;
    private readonly byte[] _container = new byte[ContainerBytes];
    private int _used;
    private long _unpackedBytes = Blf.FileHeaderBytes;
    private uint _objects;
    private long _lastTimeNs;
    private bool _disposed;

    public BlfWriter(string path, DateTime startedAt)
    {
        _startedAt = startedAt;
        _stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 1 << 16);
        WriteHeader();
    }

    public void Write(ReadOnlySpan<CanFrame> frames)
    {
        Span<byte> item = stackalloc byte[Blf.ObjectHeaderBytes + 32];
        foreach (ref readonly var frame in frames)
        {
            item.Clear();
            var size = Blf.ObjectHeaderBytes + (frame.IsError ? 32 : 16);
            "LOBJ"u8.CopyTo(item);
            BinaryPrimitives.WriteUInt16LittleEndian(item[4..], Blf.ObjectHeaderBytes);
            BinaryPrimitives.WriteUInt16LittleEndian(item[6..], 1);
            BinaryPrimitives.WriteInt32LittleEndian(item[8..], size);
            BinaryPrimitives.WriteUInt32LittleEndian(item[12..], frame.IsError ? Blf.CanErrorExtended : Blf.CanMessage);
            BinaryPrimitives.WriteUInt32LittleEndian(item[16..], 2); // Times are in nanoseconds.
            BinaryPrimitives.WriteInt64LittleEndian(item[24..], frame.TimeNs);
            var body = item[Blf.ObjectHeaderBytes..];
            BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)(frame.Channel + 1));
            if (!frame.IsError)
            {
                body[2] = (byte)((frame.IsTransmitted ? 1 : 0) | (frame.IsRemote ? 0x80 : 0));
                body[3] = frame.Length;
                BinaryPrimitives.WriteUInt32LittleEndian(body[4..], frame.Id | (frame.IsExtended ? 0x80000000u : 0));
                if (!frame.IsRemote) BinaryPrimitives.WriteUInt64LittleEndian(body[8..], frame.Data);
            }
            Add(item[..size]);
            _objects++;
            _lastTimeNs = frame.TimeNs;
        }
    }

    public void Flush() => _stream.Flush();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        using (_stream)
        {
            WriteContainer();
            WriteHeader();
        }
    }

    private void Add(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty)
        {
            var count = Math.Min(bytes.Length, ContainerBytes - _used);
            bytes[..count].CopyTo(_container.AsSpan(_used));
            _used += count;
            bytes = bytes[count..];
            if (_used == ContainerBytes) WriteContainer();
        }
    }

    private void WriteContainer()
    {
        if (_used == 0) return;
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true)) zlib.Write(_container, 0, _used);
        var size = 32 + (int)packed.Length;
        var head = new byte[32];
        "LOBJ"u8.CopyTo(head);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(4), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(6), 1);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(8), size);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(12), Blf.LogContainer);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(16), 2);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(24), _used);
        _stream.Write(head);
        packed.WriteTo(_stream);
        // The padding rule of the format is the remainder itself, not what is missing to the next multiple.
        _stream.Write(new byte[size % 4]);
        _unpackedBytes += 32 + _used;
        _used = 0;
    }

    private void WriteHeader()
    {
        var head = new byte[Blf.FileHeaderBytes];
        "LOGG"u8.CopyTo(head);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(4), Blf.FileHeaderBytes);
        byte[] versions = [5, 0, 0, 0, 2, 6, 8, 1];
        versions.CopyTo(head, 8);
        BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(16), Math.Max(_stream.Length, Blf.FileHeaderBytes));
        BinaryPrimitives.WriteInt64LittleEndian(head.AsSpan(24), _unpackedBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(32), _objects);
        WriteTime(head.AsSpan(40), _startedAt);
        WriteTime(head.AsSpan(56), _startedAt.AddTicks(_lastTimeNs / 100));
        _stream.Position = 0;
        _stream.Write(head);
        _stream.Position = _stream.Length;
    }

    private static void WriteTime(Span<byte> target, DateTime time)
    {
        int[] fields = [time.Year, time.Month, (int)time.DayOfWeek, time.Day, time.Hour, time.Minute, time.Second, time.Millisecond];
        for (var i = 0; i < fields.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(target[(2 * i)..], (ushort)fields[i]);
    }
}

public static class BlfReader
{
    private const int LargestObject = 256 << 20;

    public static RecordingInfo Read(string path, PagedStore<CanFrame> output, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        var head = new byte[Blf.FileHeaderBytes];
        if (stream.ReadAtLeast(head, 72, throwOnEndOfStream: false) < 72 || !head.AsSpan(0, 4).SequenceEqual("LOGG"u8))
            throw new InvalidDataException("This is not a BLF recording.");
        stream.Position = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4));

        var parser = new ObjectParser(output);
        var item = new byte[16];
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            var start = stream.Position;
            if (stream.ReadAtLeast(item, 16, throwOnEndOfStream: false) < 16 || !item.AsSpan(0, 4).SequenceEqual("LOBJ"u8)) break;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(item.AsSpan(8));
            if (size is < 16 or > LargestObject) throw new InvalidDataException("The recording is damaged.");
            // A recording that was cut off is read up to its last complete container.
            if (start + size > stream.Length) break;
            var content = new byte[size];
            stream.Position = start;
            stream.ReadExactly(content);
            stream.Position = start + size + size % 4;
            parser.Feed(BinaryPrimitives.ReadUInt32LittleEndian(item.AsSpan(12)) == Blf.LogContainer ? Unpack(content) : content);
            progress?.Report(Math.Min(1, (double)stream.Position / stream.Length));
        }
        return new RecordingInfo(ReadTime(head.AsSpan(40)), parser.Frames, parser.Skipped);
    }

    private static byte[] Unpack(byte[] container)
    {
        if (container.Length < 32) throw new InvalidDataException("The recording contains a damaged container.");
        var method = BinaryPrimitives.ReadUInt16LittleEndian(container.AsSpan(16));
        var size = BinaryPrimitives.ReadUInt32LittleEndian(container.AsSpan(24));
        if (method == 0) return container[32..];
        if (method != 2 || size > LargestObject) throw new InvalidDataException("The recording uses an unknown compression.");
        var data = new byte[size];
        using var zlib = new ZLibStream(new MemoryStream(container, 32, container.Length - 32), CompressionMode.Decompress);
        zlib.ReadExactly(data);
        return data;
    }

    private static DateTime? ReadTime(ReadOnlySpan<byte> data)
    {
        var f = new int[8];
        for (var i = 0; i < 8; i++) f[i] = BinaryPrimitives.ReadUInt16LittleEndian(data[(2 * i)..]);
        try { return new DateTime(f[0], f[1], f[3], f[4], f[5], f[6], f[7]); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    /// <summary>Splits the unpacked bytes into objects. An object may continue in the next container.</summary>
    private sealed class ObjectParser(PagedStore<CanFrame> output)
    {
        private readonly List<CanFrame> _batch = [];
        private byte[] _rest = [];
        private long _lastTimeNs;

        public long Frames { get; private set; }
        public long Skipped { get; private set; }

        public void Feed(byte[] bytes)
        {
            byte[] data = _rest.Length == 0 ? bytes : [.. _rest, .. bytes];
            var position = 0;
            while (position + 16 <= data.Length)
            {
                // Padding between objects varies, so look for the next signature.
                if (!data.AsSpan(position, 4).SequenceEqual("LOBJ"u8))
                {
                    var next = data.AsSpan(position).IndexOf("LOBJ"u8);
                    if (next < 0) { position = Math.Max(position, data.Length - 3); break; }
                    position += next;
                    continue;
                }
                var size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(position + 8));
                if (size < 16) throw new InvalidDataException("The recording contains a damaged object.");
                if (position + size > data.Length) break;
                Parse(data.AsSpan(position, size));
                position += size;
            }
            _rest = data[position..];
            output.Append(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_batch));
            _batch.Clear();
        }

        private void Parse(ReadOnlySpan<byte> item)
        {
            var type = BinaryPrimitives.ReadUInt32LittleEndian(item[12..]);
            if (Blf.IsFdMessage(type)) { Skipped++; return; }
            if (type is not (Blf.CanMessage or Blf.CanMessage2 or Blf.CanError or Blf.CanErrorExtended)) return;
            var headerBytes = BinaryPrimitives.ReadUInt16LittleEndian(item[4..]);
            var isError = type is Blf.CanError or Blf.CanErrorExtended;
            if (headerBytes < Blf.ObjectHeaderBytes || item.Length < headerBytes + (isError ? 2 : 16)) { Skipped++; return; }

            var unit = BinaryPrimitives.ReadUInt32LittleEndian(item[16..]) == 1 ? 10_000 : 1;
            _lastTimeNs = Math.Max(_lastTimeNs, BinaryPrimitives.ReadInt64LittleEndian(item[24..]) * unit);
            var body = item[headerBytes..];
            var channel = (byte)Math.Clamp(BinaryPrimitives.ReadUInt16LittleEndian(body) - 1, 0, 255);
            if (isError)
            {
                Add(new CanFrame { Flags = FrameFlags.Error, TimeNs = _lastTimeNs, Channel = channel });
                return;
            }
            var id = BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
            var flags = ((id & 0x80000000) != 0 ? FrameFlags.Extended : 0)
                | ((body[2] & 0x80) != 0 ? FrameFlags.Remote : 0) | ((body[2] & 1) != 0 ? FrameFlags.Transmitted : 0);
            var length = Math.Min((int)body[3], 8);
            id &= CanFrame.MaxExtendedId;
            if ((flags & FrameFlags.Extended) == 0 && id > CanFrame.MaxStandardId) { Skipped++; return; }
            var frame = (flags & FrameFlags.Remote) != 0 ? CanFrame.CreateRemote(id, length, flags) : CanFrame.Create(id, body.Slice(8, length), flags);
            Add(frame with { TimeNs = _lastTimeNs, Channel = channel });
        }

        private void Add(CanFrame frame)
        {
            _batch.Add(frame);
            Frames++;
        }
    }
}
