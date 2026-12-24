namespace CanAcq.Core.Diagnostics;

/// <summary>A live value defined by the OBD-2 standard.</summary>
public sealed record ObdPid(byte Id, string Name, string Unit, int Bytes, double Low, double High, int Decimals, Func<byte[], double> Convert)
{
    public string Format(double value) => value.ToString("F" + Decimals, System.Globalization.CultureInfo.InvariantCulture);
}

public static class ObdPids
{
    private static double Word(byte[] d, int at = 0) => d[at] * 256 + d[at + 1];
    private static double Percent(byte[] d) => d[0] * 100 / 255.0;
    private static double Trim(byte[] d) => d[0] * 100 / 128.0 - 100;

    /// <summary>Standard numeric values that need no vehicle-specific knowledge.</summary>
    public static IReadOnlyList<ObdPid> All { get; } =
    [
        new(0x04, "Calculated load", "%", 1, 0, 100, 0, Percent),
        new(0x05, "Coolant temperature", "\u00B0C", 1, -40, 215, 0, d => d[0] - 40),
        new(0x06, "Short term fuel trim, bank 1", "%", 1, -100, 99, 1, Trim),
        new(0x07, "Long term fuel trim, bank 1", "%", 1, -100, 99, 1, Trim),
        new(0x08, "Short term fuel trim, bank 2", "%", 1, -100, 99, 1, Trim),
        new(0x09, "Long term fuel trim, bank 2", "%", 1, -100, 99, 1, Trim),
        new(0x0A, "Fuel pressure", "kPa", 1, 0, 765, 0, d => d[0] * 3),
        new(0x0B, "Intake manifold pressure", "kPa", 1, 0, 255, 0, d => d[0]),
        new(0x0C, "Engine speed", "rpm", 2, 0, 16384, 0, d => Word(d) / 4),
        new(0x0D, "Vehicle speed", "km/h", 1, 0, 255, 0, d => d[0]),
        new(0x0E, "Timing advance", "\u00B0", 1, -64, 63.5, 1, d => d[0] / 2.0 - 64),
        new(0x0F, "Intake air temperature", "\u00B0C", 1, -40, 215, 0, d => d[0] - 40),
        new(0x10, "Mass air flow", "g/s", 2, 0, 655.35, 2, d => Word(d) / 100),
        new(0x11, "Throttle position", "%", 1, 0, 100, 0, Percent),
        new(0x1F, "Time since engine start", "s", 2, 0, 65535, 0, d => Word(d)),
        new(0x21, "Distance with malfunction lamp on", "km", 2, 0, 65535, 0, d => Word(d)),
        new(0x23, "Fuel rail pressure", "kPa", 2, 0, 655350, 0, d => Word(d) * 10),
        new(0x2C, "Commanded EGR", "%", 1, 0, 100, 0, Percent),
        new(0x2F, "Fuel level", "%", 1, 0, 100, 0, Percent),
        new(0x31, "Distance since codes cleared", "km", 2, 0, 65535, 0, d => Word(d)),
        new(0x33, "Barometric pressure", "kPa", 1, 0, 255, 0, d => d[0]),
        new(0x42, "Control module voltage", "V", 2, 0, 65.5, 2, d => Word(d) / 1000),
        new(0x43, "Absolute load", "%", 2, 0, 25700, 0, d => Word(d) * 100 / 255),
        new(0x44, "Commanded air-fuel ratio", "", 2, 0, 2, 3, d => Word(d) / 32768),
        new(0x45, "Relative throttle position", "%", 1, 0, 100, 0, Percent),
        new(0x46, "Ambient air temperature", "\u00B0C", 1, -40, 215, 0, d => d[0] - 40),
        new(0x49, "Accelerator pedal position D", "%", 1, 0, 100, 0, Percent),
        new(0x4A, "Accelerator pedal position E", "%", 1, 0, 100, 0, Percent),
        new(0x4C, "Commanded throttle", "%", 1, 0, 100, 0, Percent),
        new(0x52, "Ethanol content", "%", 1, 0, 100, 0, Percent),
        new(0x5B, "Hybrid battery remaining life", "%", 1, 0, 100, 0, Percent),
        new(0x5C, "Engine oil temperature", "\u00B0C", 1, -40, 210, 0, d => d[0] - 40),
        new(0x5E, "Fuel rate", "L/h", 2, 0, 3277, 2, d => Word(d) / 20),
        new(0x61, "Demanded engine torque", "%", 1, -125, 130, 0, d => d[0] - 125),
        new(0x62, "Actual engine torque", "%", 1, -125, 130, 0, d => d[0] - 125),
        new(0x63, "Reference engine torque", "Nm", 2, 0, 65535, 0, d => Word(d)),
        new(0xA6, "Odometer", "km", 4, 0, 429496729.5, 1, d => (Word(d) * 65536 + Word(d, 2)) / 10),
    ];

    public static ObdPid? Find(byte id) => All.FirstOrDefault(p => p.Id == id);
}

public enum TroubleCodeState
{
    Stored,
    Pending,
    Permanent,
}

public sealed record TroubleCode(string Code, TroubleCodeState State, uint Source)
{
    public string Description => TroubleCodeTexts.Describe(Code);

    /// <summary>Turns the two bytes of a code into the usual five characters.</summary>
    public static string Decode(byte high, byte low) => $"{"PCBU"[high >> 6]}{high >> 4 & 3}{high & 0x0F:X}{low:X2}";
}

/// <summary>Short descriptions of common generic codes. Others get the name of their area.</summary>
public static class TroubleCodeTexts
{
    private static readonly Dictionary<string, string> Known = new()
    {
        ["P0100"] = "Mass air flow circuit", ["P0101"] = "Mass air flow out of range", ["P0106"] = "Manifold pressure out of range",
        ["P0113"] = "Intake air temperature signal high", ["P0117"] = "Coolant temperature signal low", ["P0118"] = "Coolant temperature signal high",
        ["P0128"] = "Coolant stays below thermostat temperature", ["P0130"] = "Oxygen sensor circuit, bank 1 sensor 1",
        ["P0133"] = "Oxygen sensor slow, bank 1 sensor 1", ["P0135"] = "Oxygen sensor heater, bank 1 sensor 1", ["P0141"] = "Oxygen sensor heater, bank 1 sensor 2",
        ["P0171"] = "Mixture too lean, bank 1", ["P0172"] = "Mixture too rich, bank 1", ["P0174"] = "Mixture too lean, bank 2", ["P0175"] = "Mixture too rich, bank 2",
        ["P0201"] = "Injector circuit, cylinder 1", ["P0202"] = "Injector circuit, cylinder 2", ["P0203"] = "Injector circuit, cylinder 3", ["P0204"] = "Injector circuit, cylinder 4",
        ["P0300"] = "Misfire in several cylinders", ["P0301"] = "Misfire, cylinder 1", ["P0302"] = "Misfire, cylinder 2", ["P0303"] = "Misfire, cylinder 3",
        ["P0304"] = "Misfire, cylinder 4", ["P0305"] = "Misfire, cylinder 5", ["P0306"] = "Misfire, cylinder 6", ["P0325"] = "Knock sensor circuit",
        ["P0335"] = "Crankshaft position sensor circuit", ["P0340"] = "Camshaft position sensor circuit", ["P0401"] = "EGR flow too low", ["P0402"] = "EGR flow too high",
        ["P0420"] = "Catalyst efficiency too low, bank 1", ["P0430"] = "Catalyst efficiency too low, bank 2", ["P0440"] = "Evaporative emission system",
        ["P0442"] = "Evaporative system, small leak", ["P0455"] = "Evaporative system, large leak", ["P0456"] = "Evaporative system, very small leak",
        ["P0500"] = "Vehicle speed sensor", ["P0505"] = "Idle control", ["P0562"] = "System voltage low", ["P0563"] = "System voltage high",
        ["P0601"] = "Control module memory checksum", ["P0700"] = "Transmission control reports a fault", ["U0100"] = "No communication with the engine controller",
        ["U0101"] = "No communication with the transmission controller", ["U0121"] = "No communication with the ABS controller",
    };

    public static string Describe(string code)
    {
        if (Known.TryGetValue(code, out var text)) return text;
        if (code.Length == 5 && code[1] is '1' or '3') return "Manufacturer-specific";
        return code[0] switch { 'P' => "Powertrain", 'C' => "Chassis", 'B' => "Body", _ => "Network" };
    }
}

public sealed record ReadinessMonitor(string Name, bool Complete);

/// <summary>The status word of the emission system.</summary>
public sealed record ReadinessStatus(bool LampOn, int StoredCodes, bool Diesel, IReadOnlyList<ReadinessMonitor> Monitors)
{
    private static readonly string[] Common = ["Misfire", "Fuel system", "Components"];
    private static readonly string[] Spark =
        ["Catalyst", "Heated catalyst", "Evaporative system", "Secondary air", "Particulate filter", "Oxygen sensor", "Oxygen sensor heater", "EGR or valve timing"];
    private static readonly string[] Compression = ["NMHC catalyst", "NOx aftertreatment", "", "Boost pressure", "", "Exhaust gas sensor", "Particulate filter", "EGR or valve timing"];

    public static ReadinessStatus Decode(ReadOnlySpan<byte> data)
    {
        var monitors = new List<ReadinessMonitor>();
        for (var i = 0; i < 3; i++)
            if ((data[1] >> i & 1) != 0) monitors.Add(new ReadinessMonitor(Common[i], (data[1] >> i + 4 & 1) == 0));
        var diesel = (data[1] & 8) != 0;
        var names = diesel ? Compression : Spark;
        for (var i = 0; i < 8; i++)
            if ((data[2] >> i & 1) != 0 && names[i].Length > 0) monitors.Add(new ReadinessMonitor(names[i], (data[3] >> i & 1) == 0));
        return new ReadinessStatus((data[0] & 0x80) != 0, data[0] & 0x7F, diesel, monitors);
    }
}
