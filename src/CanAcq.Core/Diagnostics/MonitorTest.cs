using System.Buffers.Binary;
using System.Globalization;

namespace CanAcq.Core.Diagnostics;

/// <summary>One result of OBD-2 service 06 with its limits.</summary>
public sealed record MonitorTest(uint Source, byte Monitor, byte Test, double Value, double Low, double High, string Unit, int Decimals)
{
    public bool Passed => Value >= Low && Value <= High;

    public string MonitorName => Monitor switch
    {
        >= 0x01 and <= 0x10 => $"Oxygen sensor, bank {(Monitor - 1) / 4 + 1} sensor {(Monitor - 1) % 4 + 1}",
        >= 0x21 and <= 0x24 => $"Catalyst, bank {Monitor - 0x20}",
        >= 0x31 and <= 0x34 => $"EGR, bank {Monitor - 0x30}",
        >= 0x35 and <= 0x38 => $"Valve timing, bank {Monitor - 0x34}",
        >= 0x39 and <= 0x3D => "Evaporative system",
        >= 0x41 and <= 0x50 => $"Oxygen sensor heater, bank {(Monitor - 0x41) / 4 + 1} sensor {(Monitor - 0x41) % 4 + 1}",
        >= 0x61 and <= 0x64 => $"Heated catalyst, bank {Monitor - 0x60}",
        >= 0x71 and <= 0x74 => $"Secondary air {Monitor - 0x70}",
        >= 0x81 and <= 0x84 => $"Fuel system, bank {Monitor - 0x80}",
        >= 0x85 and <= 0x86 => $"Boost pressure, bank {Monitor - 0x84}",
        0xA1 => "Misfire, all cylinders",
        >= 0xA2 and <= 0xAD => $"Misfire, cylinder {Monitor - 0xA1}",
        >= 0xB2 and <= 0xB3 => $"Particulate filter, bank {Monitor - 0xB1}",
        _ => $"Monitor {Monitor:X2}",
    };

    public string TestName => (Monitor, Test) switch
    {
        ( >= 0xA1 and <= 0xAD, 0x0B) => "Misfires, average of ten cycles",
        ( >= 0xA1 and <= 0xAD, 0x0C) => "Misfires, last cycle",
        _ => $"Test {Test:X2}",
    };

    public string Format(double value) => (value.ToString("F" + Decimals, CultureInfo.InvariantCulture) + " " + Unit).TrimEnd();

    /// <param name="data">Monitor, test, scaling, value, lower and upper limit.</param>
    public static MonitorTest Decode(uint source, ReadOnlySpan<byte> data)
    {
        // Common scalings of the standard. Others are shown as plain numbers; the comparison with the limits stays valid.
        var (factor, offset, unit, decimals) = data[2] switch
        {
            0x02 => (0.1, 0.0, "", 1), 0x03 => (0.01, 0.0, "", 2), 0x04 => (0.001, 0.0, "", 3), 0x05 => (0.0000305, 0.0, "", 4), 0x06 => (0.000305, 0.0, "", 3),
            0x0A => (0.000122, 0.0, "V", 3), 0x0B => (0.001, 0.0, "V", 3), 0x0C => (0.01, 0.0, "V", 2),
            0x10 => (0.001, 0.0, "s", 3), 0x11 => (0.1, 0.0, "s", 1), 0x12 => (1.0, 0.0, "s", 0),
            0x14 => (1.0, 0.0, "ohm", 0), 0x16 => (0.1, -40.0, "\u00B0C", 1), 0x24 => (1.0, 0.0, "", 0),
            _ => (1.0, 0.0, data[2] == 0x01 ? "" : "raw", 0),
        };
        var signed = data[2] >= 0x80;
        return new MonitorTest(source, data[0], data[1], At(data, 3), At(data, 5), At(data, 7), unit, decimals);

        double At(ReadOnlySpan<byte> d, int at) =>
            (signed ? BinaryPrimitives.ReadInt16BigEndian(d[at..]) : BinaryPrimitives.ReadUInt16BigEndian(d[at..])) * factor + offset;
    }
}
