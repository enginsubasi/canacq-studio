namespace CanAcq.Core.Device;

/// <summary>Generates the traffic described by samples/EV_sample.dbc.</summary>
public static class DemoTraffic
{
    // Twelve background IDs fill the gaps so that the load resembles a real vehicle bus.
    private static readonly uint[] Pattern =
        [0x101, 0x110, 0x120, 0x140, 0x150, 0x200, 0x210, 0x400, 0x401, 0x402, 0x403, 0x404, 0x405, 0x406, 0x407, 0x410, 0x411, 0x412, 0x413, 0x414, 0x415, 0x416, 0x417, 0x418, 0x419, 0x41A, 0x41B];

    /// <summary>A rate at which the messages with a 10 ms cycle in the sample database keep that cycle.</summary>
    public const double TypicalRate = 2700;

    public static SimulatedLink CreateLink(double framesPerSecond) =>
        new(n => Generate(n, n / framesPerSecond), framesPerSecond);

    public static CanFrame Generate(long number, double seconds)
    {
        var round = number / Pattern.Length;
        var id = Pattern[number % Pattern.Length];
        if (id == 0x200 && round % 2 != 0) id = 0x420;
        if (id == 0x210 && round % 10 != 0) id = 0x421;

        var phase = seconds % 40;
        var speed = phase switch
        {
            < 15 => 90 * Smooth(phase / 15),
            < 25 => 90 + 2 * Math.Sin(phase),
            < 35 => 90 * (1 - Smooth((phase - 25) / 10)),
            _ => 0,
        };
        var torque = phase switch
        {
            < 15 => 220 * Math.Sin(Math.PI * phase / 15),
            < 25 => 35 + 6 * Math.Sin(phase * 3),
            < 35 => -110 * Math.Sin(Math.PI * (phase - 25) / 10),
            _ => 0,
        };
        var rpm = speed * 92;
        var power = torque * rpm * 2 * Math.PI / 60;
        var voltage = 396 - power / 9000;
        var current = power / voltage;

        Span<byte> data = stackalloc byte[8];
        data.Clear();
        switch (id)
        {
            case 0x101: Little(data, 0, torque * 10); Little(data, 2, 13000); data[4] = 1; break;
            case 0x110: Little(data, 0, torque * 10 + round % 3); Little(data, 2, rpm); Little(data, 4, current * 10); break;
            case 0x120: Little(data, 0, voltage * 10); Little(data, 2, current * 10); data[4] = (byte)(160 - seconds / 60 % 100); break;
            case 0x140: Big(data, 0, speed * 100); Big(data, 2, speed * 100); break;
            case 0x150: Little(data, 0, 250 * Math.Sin(seconds * 0.7)); break;
            case 0x200: data[0] = 3; data[1] = 3; Little(data, 4, speed * 100); break;
            case 0x210: data[0] = (byte)(95 + 10 * Math.Sin(seconds / 30)); data[1] = (byte)(88 + 6 * Math.Sin(seconds / 20)); break;
            default: BitConverter.TryWriteBytes(data, (uint)round); data[4] = (byte)id; break;
        }
        // Alive counter in the low half of the last byte. Two messages are sent only in some rounds.
        data[7] = (byte)((id == 0x200 ? round / 2 : id == 0x210 ? round / 10 : round) & 0x0F);
        var checksum = 0;
        foreach (var value in data) checksum ^= value;
        data[7] |= (byte)((checksum & 0x0F) << 4);
        return CanFrame.Create(id, data);
    }

    private static double Smooth(double x) => x * x * (3 - 2 * x);

    private static void Little(Span<byte> data, int index, double value) => BitConverter.TryWriteBytes(data[index..], (short)value);

    private static void Big(Span<byte> data, int index, double value)
    {
        data[index] = (byte)((int)value >> 8);
        data[index + 1] = (byte)(int)value;
    }
}
