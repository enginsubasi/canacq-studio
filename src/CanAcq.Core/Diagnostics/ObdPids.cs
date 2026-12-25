namespace CanAcq.Core.Diagnostics;

/// <summary>A live value defined by the OBD-2 standard.</summary>
public sealed record ObdPid(byte Id, string Name, string Unit, int Bytes, double Low, double High, int Decimals, Func<byte[], double> Convert)
{
    /// <summary>Texts for values that are codes.</summary>
    public IReadOnlyDictionary<int, string>? Names { get; init; }

    public string Format(double value) => Names != null && Names.TryGetValue((int)value, out var name)
        ? name : value.ToString("F" + Decimals, System.Globalization.CultureInfo.InvariantCulture);
}

public static class ObdPids
{
    private static double Word(byte[] d, int at = 0) => d[at] * 256 + d[at + 1];
    private static double Percent(byte[] d) => d[0] * 100 / 255.0;
    private static double Trim(byte[] d) => d[0] * 100 / 128.0 - 100;
    private static double Signed(byte[] d) => (short)(d[0] << 8 | d[1]);

    /// <summary>The oxygen sensors in the order of their numbers, for vehicles that count two banks of four.</summary>
    private static string Sensor(int index) => $"bank {index / 4 + 1} sensor {index % 4 + 1}";

    private static IEnumerable<ObdPid> OxygenSensors()
    {
        for (var i = 0; i < 8; i++)
        {
            yield return new((byte)(0x14 + i), $"Oxygen sensor voltage, {Sensor(i)}", "V", 2, 0, 1.275, 3, d => d[0] / 200.0);
            yield return new((byte)(0x24 + i), $"Lambda, {Sensor(i)}", "", 4, 0, 2, 3, d => Word(d) / 32768);
            yield return new((byte)(0x34 + i), $"Lambda (current), {Sensor(i)}", "", 4, 0, 2, 3, d => Word(d) / 32768);
        }
        string[] catalysts = ["bank 1 sensor 1", "bank 2 sensor 1", "bank 1 sensor 2", "bank 2 sensor 2"];
        for (var i = 0; i < 4; i++)
            yield return new((byte)(0x3C + i), $"Catalyst temperature, {catalysts[i]}", "\u00B0C", 2, -40, 1200, 0, d => Word(d) / 10 - 40);
    }

    /// <summary>Standard numeric values that need no vehicle-specific knowledge.</summary>
    public static IReadOnlyList<ObdPid> All { get; } = [.. new ObdPid[]
    {
        new(0x03, "Fuel system", "", 2, 0, 16, 0, d => d[0])
        {
            Names = new Dictionary<int, string> { [0] = "off", [1] = "open loop, cold", [2] = "closed loop", [4] = "open loop, load", [8] = "open loop, fault", [16] = "closed loop, fault" },
        },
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
        new(0x1C, "OBD standard", "", 1, 0, 250, 0, d => d[0])
        {
            Names = new Dictionary<int, string> { [1] = "OBD II", [2] = "OBD", [3] = "OBD and OBD II", [5] = "none", [6] = "EOBD", [7] = "EOBD and OBD II", [8] = "EOBD and OBD", [9] = "EOBD, OBD, OBD II" },
        },
        new(0x21, "Distance with malfunction lamp on", "km", 2, 0, 65535, 0, d => Word(d)),
        new(0x23, "Fuel rail pressure", "kPa", 2, 0, 655350, 0, d => Word(d) * 10),
        new(0x2C, "Commanded EGR", "%", 1, 0, 100, 0, Percent),
        new(0x2D, "EGR error", "%", 1, -100, 99, 1, Trim),
        new(0x2E, "Commanded evaporative purge", "%", 1, 0, 100, 0, Percent),
        new(0x2F, "Fuel level", "%", 1, 0, 100, 0, Percent),
        new(0x30, "Warm-ups since codes cleared", "", 1, 0, 255, 0, d => d[0]),
        new(0x31, "Distance since codes cleared", "km", 2, 0, 65535, 0, d => Word(d)),
        new(0x32, "Evaporative system pressure", "Pa", 2, -8192, 8192, 1, d => Signed(d) / 4),
        new(0x33, "Barometric pressure", "kPa", 1, 0, 255, 0, d => d[0]),
        new(0x42, "Control module voltage", "V", 2, 0, 65.5, 2, d => Word(d) / 1000),
        new(0x43, "Absolute load", "%", 2, 0, 25700, 0, d => Word(d) * 100 / 255),
        new(0x44, "Commanded air-fuel ratio", "", 2, 0, 2, 3, d => Word(d) / 32768),
        new(0x45, "Relative throttle position", "%", 1, 0, 100, 0, Percent),
        new(0x46, "Ambient air temperature", "\u00B0C", 1, -40, 215, 0, d => d[0] - 40),
        new(0x47, "Absolute throttle position B", "%", 1, 0, 100, 0, Percent),
        new(0x48, "Absolute throttle position C", "%", 1, 0, 100, 0, Percent),
        new(0x49, "Accelerator pedal position D", "%", 1, 0, 100, 0, Percent),
        new(0x4A, "Accelerator pedal position E", "%", 1, 0, 100, 0, Percent),
        new(0x4B, "Accelerator pedal position F", "%", 1, 0, 100, 0, Percent),
        new(0x4C, "Commanded throttle", "%", 1, 0, 100, 0, Percent),
        new(0x4D, "Time with malfunction lamp on", "min", 2, 0, 65535, 0, d => Word(d)),
        new(0x4E, "Time since codes cleared", "min", 2, 0, 65535, 0, d => Word(d)),
        new(0x51, "Fuel type", "", 1, 0, 23, 0, d => d[0])
        {
            Names = new Dictionary<int, string> { [1] = "Gasoline", [2] = "Methanol", [3] = "Ethanol", [4] = "Diesel", [5] = "LPG", [6] = "CNG", [7] = "Propane", [8] = "Electric", [17] = "Hybrid gasoline", [19] = "Hybrid diesel" },
        },
        new(0x52, "Ethanol content", "%", 1, 0, 100, 0, Percent),
        new(0x59, "Fuel rail pressure, absolute", "kPa", 2, 0, 655350, 0, d => Word(d) * 10),
        new(0x5A, "Relative accelerator position", "%", 1, 0, 100, 0, Percent),
        new(0x5B, "Hybrid battery remaining life", "%", 1, 0, 100, 0, Percent),
        new(0x5C, "Engine oil temperature", "\u00B0C", 1, -40, 210, 0, d => d[0] - 40),
        new(0x5D, "Injection timing", "\u00B0", 2, -210, 302, 2, d => Word(d) / 128 - 210),
        new(0x5E, "Fuel rate", "L/h", 2, 0, 3277, 2, d => Word(d) / 20),
        new(0x61, "Demanded engine torque", "%", 1, -125, 130, 0, d => d[0] - 125),
        new(0x62, "Actual engine torque", "%", 1, -125, 130, 0, d => d[0] - 125),
        new(0x63, "Reference engine torque", "Nm", 2, 0, 65535, 0, d => Word(d)),
        new(0xA6, "Odometer", "km", 4, 0, 429496729.5, 1, d => (Word(d) * 65536 + Word(d, 2)) / 10),
    }.Concat(OxygenSensors()).OrderBy(p => p.Id)];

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
        ["P0010"] = "Intake camshaft adjustment circuit, bank 1", ["P0011"] = "Intake camshaft too far advanced, bank 1", ["P0016"] = "Crankshaft and camshaft do not match, bank 1",
        ["P0068"] = "Manifold pressure and throttle position do not match", ["P0087"] = "Fuel rail pressure too low", ["P0088"] = "Fuel rail pressure too high",
        ["P0121"] = "Throttle position out of range", ["P0122"] = "Throttle position signal low", ["P0123"] = "Throttle position signal high",
        ["P0234"] = "Turbocharger boost too high", ["P0236"] = "Boost pressure sensor out of range", ["P0243"] = "Wastegate valve circuit", ["P0299"] = "Turbocharger boost too low",
        ["P0341"] = "Camshaft position sensor out of range", ["P0411"] = "Secondary air flow incorrect", ["P0441"] = "Evaporative system, wrong purge flow",
        ["P0506"] = "Idle speed too low", ["P0507"] = "Idle speed too high", ["P0606"] = "Control module processor",
        ["P0638"] = "Throttle actuator out of range", ["P2015"] = "Intake manifold flap position out of range", ["P2187"] = "Mixture too lean at idle, bank 1",
        ["P2188"] = "Mixture too rich at idle, bank 1", ["P2263"] = "Turbocharger performance", ["P2279"] = "Intake air leak", ["P2181"] = "Cooling system performance",
        ["U0001"] = "High speed CAN bus", ["U0073"] = "Control module bus off", ["U0131"] = "No communication with the power steering", ["U0140"] = "No communication with the body controller",
        ["U0146"] = "No communication with the gateway", ["U0151"] = "No communication with the airbag controller", ["U0155"] = "No communication with the instrument cluster",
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
        if (code.Length == 5 && (code[1] == '1' || code[1] == '3' && !(code[0] == 'P' && code[2] >= '4'))) return "Manufacturer-specific";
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
