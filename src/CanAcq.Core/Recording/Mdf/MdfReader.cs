using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using CanAcq.Core.Storage;

namespace CanAcq.Core.Recording.Mdf;

/// <summary>
/// Reads classic CAN frames from MDF 4 files in the ASAM bus logging layout, including compressed files,
/// files with mixed records, and data bytes of variable length.
/// </summary>
public static class MdfReader
{
    private enum Kind { Data, Remote, Error, VariableData, Other }

    /// <summary>Where a value sits in a record.</summary>
    private sealed record Field(int Byte, int Bit, int Bits, int DataType)
    {
        public ulong Read(ReadOnlySpan<byte> record)
        {
            var bytes = (Bit + Bits + 7) / 8;
            if (bytes > 8 || Byte + bytes > record.Length) return 0;
            ulong value = 0;
            // Odd integer types are big-endian.
            for (var i = 0; i < bytes; i++) value |= (ulong)record[DataType is 1 or 3 ? Byte + bytes - 1 - i : Byte + i] << (8 * i);
            value >>= Bit;
            return Bits >= 64 ? value : value & ((1UL << Bits) - 1);
        }
    }

    private sealed class ChannelGroup
    {
        public required Kind Kind;
        public required long Position;
        public required ulong RecordId;
        public required int RecordBytes;
        public required long Records;
        public Field? Time, BusChannel, Id, Ide, Dlc, DataLength, Direction, Bytes;
        public double TimeOffset, TimeFactor = 1;
        public bool TimeIsFloat;

        /// <summary>Data bytes stored elsewhere: a signal data block, or a group of variable records.</summary>
        public MdfDataStream? SignalData;
        public long VariableGroup;
    }

    public static RecordingInfo Read(string path, PagedStore<CanFrame> output, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        var identification = new byte[64];
        if (stream.ReadAtLeast(identification, 64, throwOnEndOfStream: false) < 64) throw NotMdf();
        var id = Encoding.ASCII.GetString(identification, 0, 8);
        if (id is not ("MDF     " or "UnFinMF ")) throw NotMdf();
        var version = BinaryPrimitives.ReadUInt16LittleEndian(identification.AsSpan(28));
        if (version is < 400 or >= 500) throw new InvalidDataException($"MDF version {version / 100}.{version % 100:D2} is not supported, only version 4.");
        if (id == "UnFinMF " && Encoding.ASCII.GetString(identification, 16, 6) == "CANAcq")
            throw new InvalidDataException("The recording was interrupted before it was completed. Recover the measurement instead.");

        var file = new MdfFile(stream);
        var header = file.Read(64, "##HD");
        var sources = new List<IEnumerator<CanFrame>>();
        long skipped = 0, total = 0;
        for (var at = header.Link(0); at != 0;)
        {
            var group = file.Read(at, "##DG");
            var groups = ReadGroups(file, group.Link(1), ref skipped);
            if (groups.Any(g => g.Kind is Kind.Data or Kind.Remote or Kind.Error))
            {
                total += groups.Where(g => g.Kind != Kind.Other && g.Kind != Kind.VariableData).Sum(g => g.Records);
                sources.Add(ReadFrames(new MdfDataStream(file, file.FindData(group.Link(2))), group.Byte(0), groups).GetEnumerator());
            }
            at = group.Link(0);
        }
        if (sources.Count == 0) throw new InvalidDataException("The file contains no CAN frames in the ASAM bus logging layout.");

        var frames = Merge(sources, output, total, progress, cancel);
        progress?.Report(1);
        return new RecordingInfo(StartTime(header), frames, skipped);
    }

    private static InvalidDataException NotMdf() => new("This is not an MDF 4 recording.");

    private static DateTime? StartTime(MdfBlock header)
    {
        var ns = header.I64(0);
        if (ns <= 0) return null;
        var time = DateTime.UnixEpoch.AddTicks(ns / 100);
        // Bit 0 marks a time that is already local.
        return (header.Byte(12) & 1) != 0 ? DateTime.SpecifyKind(time, DateTimeKind.Unspecified) : DateTime.SpecifyKind(time.ToLocalTime(), DateTimeKind.Unspecified);
    }

    private static List<ChannelGroup> ReadGroups(MdfFile file, long at, ref long skipped)
    {
        var groups = new List<ChannelGroup>();
        while (at != 0)
        {
            var block = file.Read(at, "##CG");
            var flags = block.U16(16);
            var group = new ChannelGroup
            {
                Position = at, RecordId = (ulong)block.I64(0), Records = block.I64(8),
                RecordBytes = (int)(block.U32(24) + block.U32(28)), Kind = (flags & 1) != 0 ? Kind.VariableData : Kind.Other,
            };
            if (group.Kind != Kind.VariableData) ReadChannels(file, block.Link(1), group, "", ref skipped);
            groups.Add(group);
            at = block.Link(0);
        }
        return groups;
    }

    private static void ReadChannels(MdfFile file, long at, ChannelGroup group, string parent, ref long skipped)
    {
        while (at != 0)
        {
            var block = file.Read(at, "##CN");
            var name = file.ReadText(block.Link(2));
            var field = new Field((int)block.U32(4), block.Byte(3), (int)block.U32(8), block.Byte(2));
            if (block.Byte(0) is 2 or 3 && block.Byte(1) == 1)
            {
                group.Time = field;
                group.TimeIsFloat = field.DataType is 4 or 5;
                ReadTimeConversion(file, block.Link(4), group);
            }
            else if (parent.Length == 0)
            {
                var kind = name switch
                {
                    "CAN_DataFrame" => Kind.Data, "CAN_RemoteFrame" => Kind.Remote, "CAN_ErrorFrame" => Kind.Error, _ => Kind.Other,
                };
                if (kind != Kind.Other)
                {
                    group.Kind = kind;
                    if (block.Link(1) != 0) ReadChannels(file, block.Link(1), group, name, ref skipped);
                }
            }
            else
            {
                switch (name[(name.LastIndexOf('.') + 1)..])
                {
                    case "BusChannel": group.BusChannel = field; break;
                    case "ID": group.Id = field; break;
                    case "IDE": group.Ide = field; break;
                    case "DLC": group.Dlc = field; break;
                    case "DataLength": group.DataLength = field; break;
                    case "Dir": group.Direction = field; break;
                    case "DataBytes":
                        group.Bytes = field;
                        if (block.Byte(0) == 1) ReadVariableLink(file, block.Link(5), group);
                        break;
                }
            }
            at = block.Link(0);
        }
        if (parent.Length == 0 && group.Kind is Kind.Data or Kind.Remote && (group.Id == null || group.Time == null))
        {
            skipped += group.Records;
            group.Kind = Kind.Other;
        }
    }

    private static void ReadVariableLink(MdfFile file, long link, ChannelGroup group)
    {
        if (link == 0) return;
        try
        {
            file.Read(link, "##CG");
            group.VariableGroup = link;
        }
        catch (InvalidDataException) { group.SignalData = new MdfDataStream(file, file.FindData(link)); }
    }

    private static void ReadTimeConversion(MdfFile file, long link, ChannelGroup group)
    {
        if (link == 0) return;
        var conversion = file.Read(link, "##CC");
        switch (conversion.Byte(0))
        {
            case 0: break;
            case 1:
                group.TimeOffset = conversion.F64(24);
                group.TimeFactor = conversion.F64(32);
                break;
            default: throw new InvalidDataException("The time channel uses an unsupported conversion.");
        }
    }

    private static IEnumerable<CanFrame> ReadFrames(MdfDataStream data, int recordIdBytes, List<ChannelGroup> groups)
    {
        var byId = groups.ToDictionary(g => g.RecordId);
        var buffer = new byte[Math.Max(8, groups.Max(g => g.RecordBytes))];
        var number = new byte[8];
        var waiting = new Queue<(CanFrame Frame, int Length, (long Group, long Offset) Source)>();
        var arrived = new Dictionary<(long Group, long Offset), byte[]>();
        var written = groups.Where(g => g.Kind == Kind.VariableData).ToDictionary(g => g.Position, _ => 0L);

        while (true)
        {
            var group = groups[0];
            if (recordIdBytes > 0)
            {
                Array.Clear(number);
                if (!data.TryRead(number.AsSpan(0, recordIdBytes))) break;
                if (!byId.TryGetValue(BinaryPrimitives.ReadUInt64LittleEndian(number), out group!))
                    throw new InvalidDataException("The file contains a record of an unknown group.");
            }
            if (group.Kind == Kind.VariableData)
            {
                if (!data.TryRead(number.AsSpan(0, 4))) break;
                var size = BinaryPrimitives.ReadInt32LittleEndian(number);
                if (size is < 0 or > 1 << 20) throw new InvalidDataException("A record has an invalid length.");
                var bytes = new byte[size];
                if (!data.TryRead(bytes)) break;
                arrived[(group.Position, written[group.Position])] = bytes;
                written[group.Position] += 4 + size;
            }
            else
            {
                if (group.RecordBytes == 0 || !data.TryRead(buffer.AsSpan(0, group.RecordBytes))) break;
                if (group.Kind == Kind.Other) continue;
                var (frame, length) = Decode(group, buffer.AsSpan(0, group.RecordBytes));
                if (group.VariableGroup != 0 && group.Kind == Kind.Data)
                    waiting.Enqueue((frame, length, (group.VariableGroup, (long)group.Bytes!.Read(buffer))));
                else if (waiting.Count > 0) waiting.Enqueue((frame, length, default));
                else yield return frame;
            }

            // Data bytes may be stored just before or just after the frame they belong to.
            while (waiting.TryPeek(out var first))
            {
                if (first.Source.Group == 0) yield return first.Frame;
                else if (arrived.Remove(first.Source, out var bytes)) yield return WithData(first.Frame, bytes.AsSpan(0, Math.Min(first.Length, bytes.Length)));
                else break;
                waiting.Dequeue();
            }
        }
    }

    private static (CanFrame Frame, int Length) Decode(ChannelGroup group, ReadOnlySpan<byte> record)
    {
        var channel = (byte)Math.Clamp((long)(group.BusChannel?.Read(record) ?? 1) - 1, 0, 255);
        var time = ReadTime(group, record);
        if (group.Kind == Kind.Error) return (new CanFrame { Flags = FrameFlags.Error, TimeNs = time, Channel = channel }, 0);

        var id = (uint)group.Id!.Read(record);
        var flags = FrameFlags.None;
        // Some tools keep the extended flag in the top bit of a 32-bit ID.
        if (group.Ide?.Read(record) == 1 || (id & 0x80000000) != 0 || (id & CanFrame.MaxExtendedId) > CanFrame.MaxStandardId) flags |= FrameFlags.Extended;
        if (group.Kind == Kind.Remote) flags |= FrameFlags.Remote;
        if (group.Direction?.Read(record) == 1) flags |= FrameFlags.Transmitted;
        var length = (int)Math.Min(8, (group.Kind == Kind.Data ? group.DataLength ?? group.Dlc : group.Dlc)?.Read(record) ?? 8);
        var frame = new CanFrame { Id = id & CanFrame.MaxExtendedId, Flags = flags, TimeNs = time, Channel = channel, Length = (byte)length };
        if (group.Kind == Kind.Remote || group.Bytes is not { } bytes) return (frame, length);

        if (group.SignalData is { } signalData)
        {
            Span<byte> head = stackalloc byte[4];
            signalData.Position = (long)bytes.Read(record);
            if (!signalData.TryRead(head)) return (frame, length);
            Span<byte> data = stackalloc byte[Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(head), 0, length)];
            return (signalData.TryRead(data) ? WithData(frame, data) : frame, length);
        }
        if (group.VariableGroup != 0) return (frame, length);
        var available = Math.Clamp(Math.Min(bytes.Bits / 8, record.Length - bytes.Byte), 0, length);
        return (WithData(frame, record.Slice(bytes.Byte, available)), length);
    }

    private static CanFrame WithData(CanFrame frame, ReadOnlySpan<byte> data)
    {
        Span<byte> padded = stackalloc byte[8];
        padded.Clear();
        data.CopyTo(padded);
        return frame with { Data = BinaryPrimitives.ReadUInt64LittleEndian(padded) };
    }

    private static long ReadTime(ChannelGroup group, ReadOnlySpan<byte> record)
    {
        var raw = group.Time!.Read(record);
        double value = !group.TimeIsFloat ? raw
            : group.Time.Bits == 32 ? BitConverter.UInt32BitsToSingle((uint)raw) : BitConverter.UInt64BitsToDouble(raw);
        var seconds = group.TimeOffset + group.TimeFactor * value;
        return seconds is >= 0 and < 9e9 ? (long)Math.Round(seconds * 1e9) : 0;
    }

    private static long Merge(List<IEnumerator<CanFrame>> sources, PagedStore<CanFrame> output, long total, IProgress<double>? progress, CancellationToken cancel)
    {
        sources.RemoveAll(s => !s.MoveNext());
        var batch = new List<CanFrame>(4096);
        long frames = 0, last = 0;
        while (sources.Count > 0)
        {
            var next = sources[0];
            foreach (var source in sources)
                if (source.Current.TimeNs < next.Current.TimeNs) next = source;
            last = Math.Max(last, next.Current.TimeNs);
            batch.Add(next.Current with { TimeNs = last });
            frames++;
            if (!next.MoveNext()) sources.Remove(next);
            if (batch.Count < 4096) continue;
            output.Append(CollectionsMarshal.AsSpan(batch));
            batch.Clear();
            cancel.ThrowIfCancellationRequested();
            if (total > 0) progress?.Report((double)frames / total);
        }
        output.Append(CollectionsMarshal.AsSpan(batch));
        return frames;
    }
}
