namespace CanAcq.Core.Analysis;

/// <summary>Computes how many bit times a frame occupies on the bus, including stuff bits.</summary>
public static class FrameBits
{
    // CRC delimiter, acknowledge slot and delimiter, end of frame, and interframe space are never stuffed.
    private const int UnstuffedBits = 1 + 2 + 7 + 3;

    public static int Count(in CanFrame frame)
    {
        var counter = new Counter();
        var remote = frame.IsRemote ? 1u : 0u;
        counter.Add(0, 1);
        if (frame.IsExtended)
        {
            counter.Add(frame.Id >> 18, 11);
            counter.Add(0b11, 2);
            counter.Add(frame.Id & 0x3FFFF, 18);
            counter.Add(remote << 2, 3);
        }
        else
        {
            counter.Add(frame.Id, 11);
            counter.Add(remote << 2, 3);
        }
        counter.Add(frame.Length, 4);
        if (!frame.IsRemote)
            for (var i = 0; i < Math.Min((int)frame.Length, 8); i++) counter.Add(frame[i], 8);
        counter.Add(counter.Crc, 15);
        return counter.Bits + UnstuffedBits;
    }

    private struct Counter
    {
        private int _run;
        private uint _last;

        public int Bits { get; private set; }
        public uint Crc { get; private set; }

        public void Add(uint value, int width)
        {
            for (var i = width - 1; i >= 0; i--)
            {
                var bit = value >> i & 1;
                Crc = ((Crc >> 14 ^ bit) & 1) != 0 ? (Crc << 1 ^ 0x4599) & 0x7FFF : Crc << 1 & 0x7FFF;
                Bits++;
                _run = Bits > 1 && bit == _last ? _run + 1 : 1;
                _last = bit;
                if (_run != 5) continue;
                Bits++;
                _last = bit ^ 1;
                _run = 1;
            }
        }
    }
}
