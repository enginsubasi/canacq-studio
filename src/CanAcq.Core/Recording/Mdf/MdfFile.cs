using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace CanAcq.Core.Recording.Mdf;

/// <summary>One MDF block: its links and its data section.</summary>
internal sealed record MdfBlock(string Id, long Position, long[] Links, byte[] Data)
{
    public long Link(int index) => index < Links.Length ? Links[index] : 0;
    public byte Byte(int offset) => Data[offset];
    public ushort U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(offset));
    public uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(Data.AsSpan(offset));
    public long I64(int offset) => BinaryPrimitives.ReadInt64LittleEndian(Data.AsSpan(offset));
    public double F64(int offset) => BinaryPrimitives.ReadDoubleLittleEndian(Data.AsSpan(offset));
}

/// <summary>Reads blocks and the data they describe. Checks every length, because files may be damaged.</summary>
internal sealed class MdfFile(FileStream stream)
{
    private const int LargestDescription = 64 << 20;

    public long Length => stream.Length;
    public long Position => stream.Position;

    public MdfBlock Read(long position, string expected)
    {
        var (id, length, links) = ReadHeader(position);
        if (id != expected) throw new InvalidDataException($"Expected a {expected} block at {position} but found '{id}'.");
        var dataLength = length - 24 - 8 * links.Length;
        if (dataLength is < 0 or > LargestDescription) throw new InvalidDataException($"The {id} block at {position} has an invalid length.");
        var data = new byte[dataLength];
        stream.ReadExactly(data);
        return new MdfBlock(id, position, links, data);
    }

    public string ReadText(long position)
    {
        if (position == 0) return "";
        var (id, length, _) = ReadHeader(position);
        if (id is not ("##TX" or "##MD") || length - 24 > LargestDescription) return "";
        var bytes = new byte[length - 24];
        stream.ReadExactly(bytes);
        var end = Array.IndexOf(bytes, (byte)0);
        return Encoding.UTF8.GetString(bytes, 0, end < 0 ? bytes.Length : end);
    }

    /// <summary>Lists the data blocks reached from a data link, following lists and compression headers.</summary>
    public List<DataPart> FindData(long position)
    {
        var parts = new List<DataPart>();
        long offset = 0;
        var visited = new HashSet<long>();
        Collect(position);
        return parts;

        void Collect(long at)
        {
            while (at != 0)
            {
                if (!visited.Add(at)) throw new InvalidDataException("The data lists of the file form a loop.");
                var (id, length, links) = ReadHeader(at);
                switch (id)
                {
                    case "##DT" or "##SD" or "##RD":
                        Add(at + 24, length - 24, length - 24, -1, 0);
                        return;
                    case "##DZ":
                        var head = new byte[24];
                        stream.ReadExactly(head);
                        var original = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(8));
                        var packed = BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(16));
                        Add(at + 48, packed, original, head[2], BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4)));
                        return;
                    case "##HL":
                        at = links.Length > 0 ? links[0] : 0;
                        break;
                    case "##DL":
                        foreach (var link in links.Skip(1)) Collect(link);
                        at = links.Length > 0 ? links[0] : 0;
                        break;
                    default:
                        throw new InvalidDataException($"The data block type '{id}' is not supported.");
                }
            }
        }

        void Add(long at, long stored, long size, int compression, int parameter)
        {
            if (stored < 0 || size is < 0 or > int.MaxValue / 2 || at + stored > stream.Length && compression >= 0)
                throw new InvalidDataException("A data block has an invalid length.");
            // An interrupted recording may end inside its last block.
            if (compression < 0) stored = size = Math.Min(size, stream.Length - at);
            if (size > 0) parts.Add(new DataPart(at, (int)stored, (int)size, offset, compression, parameter));
            offset += size;
        }
    }

    public byte[] Load(DataPart part)
    {
        stream.Position = part.Position;
        var stored = new byte[part.StoredBytes];
        stream.ReadExactly(stored);
        if (part.Compression < 0) return stored;
        var data = new byte[part.Size];
        using (var zlib = new ZLibStream(new MemoryStream(stored), CompressionMode.Decompress)) zlib.ReadExactly(data);
        return part.Compression == 1 && part.Parameter > 1 ? Transpose(data, part.Parameter) : data;
    }

    /// <summary>Undoes the reordering that groups equal byte positions of all records before compression.</summary>
    private static byte[] Transpose(byte[] data, int columns)
    {
        var rows = data.Length / columns;
        var result = new byte[data.Length];
        var from = 0;
        for (var column = 0; column < columns; column++)
            for (var row = 0; row < rows; row++) result[row * columns + column] = data[from++];
        data.AsSpan(from).CopyTo(result.AsSpan(from));
        return result;
    }

    private (string Id, long Length, long[] Links) ReadHeader(long position)
    {
        if (position < 64 || position + 24 > stream.Length) throw new InvalidDataException($"The file refers to a block at {position}, outside its content.");
        stream.Position = position;
        Span<byte> head = stackalloc byte[24];
        stream.ReadExactly(head);
        var id = Encoding.ASCII.GetString(head[..4]);
        var length = BinaryPrimitives.ReadInt64LittleEndian(head[8..]);
        var count = BinaryPrimitives.ReadInt64LittleEndian(head[16..]);
        if (length < 24 || count < 0 || count > (length - 24) / 8) throw new InvalidDataException($"The block at {position} is damaged.");
        var links = new long[count];
        var bytes = new byte[count * 8];
        stream.ReadExactly(bytes);
        for (var i = 0; i < count; i++) links[i] = BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(i * 8));
        return (id, length, links);
    }
}

/// <param name="Offset">Where the part starts within the whole uncompressed data.</param>
/// <param name="Compression">-1 for none, 0 for deflate, 1 for transposed deflate.</param>
internal readonly record struct DataPart(long Position, int StoredBytes, int Size, long Offset, int Compression, int Parameter);

/// <summary>Presents the data parts of one group as a continuous stream. Keeps only the current part in memory.</summary>
internal sealed class MdfDataStream(MdfFile file, List<DataPart> parts)
{
    private byte[] _current = [];
    private int _index = -1;

    public long Position { get; set; }

    public long Length => parts.Count == 0 ? 0 : parts[^1].Offset + parts[^1].Size;

    public bool TryRead(Span<byte> destination)
    {
        if (Position < 0 || Position + destination.Length > Length) return false;
        while (!destination.IsEmpty)
        {
            Select(Position);
            var offset = (int)(Position - parts[_index].Offset);
            var count = Math.Min(destination.Length, _current.Length - offset);
            _current.AsSpan(offset, count).CopyTo(destination);
            destination = destination[count..];
            Position += count;
        }
        return true;
    }

    private void Select(long position)
    {
        if (_index >= 0 && position >= parts[_index].Offset && position < parts[_index].Offset + parts[_index].Size) return;
        int low = 0, high = parts.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (parts[middle].Offset <= position) low = middle;
            else high = middle - 1;
        }
        _current = file.Load(parts[low]);
        _index = low;
    }
}
