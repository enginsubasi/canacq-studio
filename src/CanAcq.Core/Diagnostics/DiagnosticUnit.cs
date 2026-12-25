using System.Globalization;
using System.Text;

namespace CanAcq.Core.Diagnostics;

/// <summary>A control unit that may exist in a vehicle.</summary>
/// <param name="Number">Workshop address, for example 03, or empty.</param>
public sealed record DiagnosticUnit(string Number, string Name, DiagnosticAddress Address)
{
    public override string ToString() => Number.Length > 0 ? $"{Number} {Name}" : Name;
}

/// <summary>
/// Known addresses of Volkswagen Group units with 11-bit identifiers. The identifiers agree in two independent
/// community sources; see docs/device/diagnostics.md. The names are the usual convention, not a guarantee.
/// </summary>
public static class DiagnosticUnits
{
    public const uint AirbagRequest = 0x715;

    public static IReadOnlyList<DiagnosticUnit> Known { get; } =
    [
        Unit("01", "Engine", 0x7E0), Unit("02", "Transmission", 0x7E1), Unit("03", "Brakes", 0x713), Unit("08", "Climate control", 0x746),
        Unit("09", "Central electrics", 0x70E), Unit("10", "Parking assistance", 0x70A), Unit("13", "Adaptive cruise control", 0x757),
        Unit("15", "Airbag", AirbagRequest), Unit("16", "Steering column", 0x70C), Unit("17", "Instrument cluster", 0x714), Unit("19", "Gateway", 0x710),
        Unit("22", "All-wheel drive", 0x70F), Unit("36", "Driver seat", 0x74C), Unit("3C", "Lane change assistance", 0x74E),
        Unit("42", "Driver door", 0x74A), Unit("44", "Power steering", 0x712), Unit("46", "Comfort system", 0x70D), Unit("47", "Sound system", 0x76F),
        Unit("52", "Passenger door", 0x74B), Unit("53", "Parking brake", 0x752), Unit("55", "Headlight control", 0x754),
        Unit("5F", "Infotainment", 0x773), Unit("69", "Trailer", 0x747), Unit("6C", "Rear camera", 0x769), Unit("6D", "Trunk lid", 0x723),
        Unit("75", "Emergency call", 0x767), Unit("A5", "Front sensors", 0x74F), Unit("B7", "Keyless access", 0x732),
    ];

    /// <summary>Every address a search tries: 0x700 to 0x774 and the eight OBD-2 addresses.</summary>
    public static IReadOnlyList<DiagnosticUnit> Candidates { get; } =
        [.. Enumerable.Range(0x7E0, 8).Concat(Enumerable.Range(0x700, 0x75)).Select(id => Find((uint)id))];

    public static DiagnosticUnit Find(uint request) =>
        Known.FirstOrDefault(u => u.Address.Request == request) ?? new DiagnosticUnit("", $"Unit {request:X3}", DiagnosticAddress.FromRequest(request));

    private static DiagnosticUnit Unit(string number, string name, uint request) => new(number, name, DiagnosticAddress.FromRequest(request));
}

public sealed record UnitIdentity(string SystemName, string PartNumber, string Software, string Hardware, string Serial)
{
    public static UnitIdentity Empty { get; } = new("", "", "", "", "");
}

/// <summary>A trouble code read with UDS service 0x19.</summary>
/// <param name="Raw">The three bytes of the code.</param>
/// <param name="IsSae">Whether the ECU says that the code follows SAE J2012. Volkswagen Group units use their own numbers.</param>
public sealed record UnitTroubleCode(uint Raw, byte Status, bool IsSae)
{
    public string Code => IsSae ? $"{TroubleCode.Decode((byte)(Raw >> 16), (byte)(Raw >> 8))}-{Raw & 0xFF:X2}" : Raw.ToString(CultureInfo.InvariantCulture);
    public string Hex => Raw.ToString("X6", CultureInfo.InvariantCulture);
    public bool IsActive => (Status & 0x01) != 0;
    public bool IsConfirmed => (Status & 0x08) != 0;
    public bool LampOn => (Status & 0x80) != 0;

    public string State => string.Join(", ", new[]
    {
        IsActive ? "failing now" : "", IsConfirmed ? "stored" : (Status & 0x04) != 0 ? "pending" : "",
        (Status & 0x2D) == 0x20 ? "failed since clearing" : "", LampOn ? "warning lamp" : "",
    }.Where(s => s.Length > 0));

    public string Description
    {
        get
        {
            if (!IsSae) return "Manufacturer number";
            var failure = FailureType((byte)Raw);
            return TroubleCodeTexts.Describe(Code[..5]) + (failure.Length > 0 ? ": " + failure : "");
        }
    }

    /// <summary>The kind of failure in the third byte according to SAE J2012-DA.</summary>
    public static string FailureType(byte value) => value switch
    {
        0x01 => "general electrical failure", 0x02 => "general signal failure", 0x04 => "internal failure", 0x07 => "mechanical failure", 0x08 => "bus or message failure",
        0x09 => "component failure", 0x11 => "short to ground", 0x12 => "short to battery", 0x13 => "open circuit", 0x14 => "short to ground or open circuit",
        0x15 => "short to battery or open circuit", 0x16 => "voltage too low", 0x17 => "voltage too high", 0x18 => "current too low", 0x19 => "current too high",
        0x1A => "resistance too low", 0x1B => "resistance too high", 0x1C => "voltage out of range", 0x1D => "current out of range", 0x1F => "intermittent",
        0x23 => "signal stuck low", 0x24 => "signal stuck high", 0x29 => "invalid signal", 0x31 => "no signal", 0x41 => "checksum failure", 0x42 => "memory failure",
        0x44 => "data memory failure", 0x45 => "program memory failure", 0x46 => "calibration memory failure", 0x47 => "watchdog failure", 0x49 => "internal electronic failure",
        0x4B => "too hot", 0x51 => "not programmed", 0x54 => "calibration missing", 0x55 => "not configured", 0x62 => "signals do not match", 0x64 => "implausible signal",
        0x71 => "actuator stuck", 0x72 => "stuck open", 0x73 => "stuck closed", 0x81 => "invalid data received", 0x82 => "wrong message counter", 0x83 => "wrong message checksum",
        0x85 => "signal above range", 0x86 => "invalid signal received", 0x87 => "message missing", 0x88 => "bus off", 0x92 => "wrong operation", 0x96 => "internal component failure",
        _ => "",
    };
}

/// <summary>UDS services for one control unit. All methods block. Nothing here writes, except <see cref="Clear"/>.</summary>
public sealed class UdsUnit(DiagnosticClient client, DiagnosticUnit unit)
{
    /// <summary>Failing now, pending, stored, or failed since the last clearing. The other bits only say what was not tested yet.</summary>
    private const byte Relevant = 0x2D;

    public DiagnosticUnit Unit { get; } = unit;

    /// <summary>
    /// Asks all known addresses and reports those that answer. This sends only "tester present", which has no effect.
    /// </summary>
    public static List<DiagnosticUnit> Search(DiagnosticClient client, IReadOnlyList<DiagnosticUnit> candidates, Action<double>? progress = null, CancellationToken cancel = default)
    {
        var found = new List<DiagnosticUnit>();
        var normal = client.Timeout;
        try
        {
            client.Timeout = TimeSpan.FromMilliseconds(100);
            for (var i = 0; i < candidates.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var unit = candidates[i];
                // Named units get a second chance, because the adapter may have missed the answer.
                if (client.Request(unit.Address, [0x3E, 0x00], cancel: cancel, repeatIfSilent: unit.Number.Length > 0).Count > 0) found.Add(unit);
                progress?.Invoke((i + 1.0) / candidates.Count);
            }
        }
        finally { client.Timeout = normal; }
        return found;
    }

    public UnitIdentity ReadIdentity(CancellationToken cancel = default) =>
        new(Text(0xF197, cancel), Text(0xF187, cancel), Text(0xF189, cancel), Text(0xF191, cancel), Text(0xF18C, cancel));

    /// <summary>Reads the trouble codes.</summary>
    /// <exception cref="IOException">The unit did not answer or refused. This must not look like "no codes".</exception>
    public IReadOnlyList<UnitTroubleCode> ReadTroubleCodes(CancellationToken cancel = default)
    {
        // Volkswagen Group units use their own numbers whatever format they report.
        var isSae = Unit.Address.Response == 0 && !IsGroupUnit(cancel)
            && client.Request(Unit.Address, [0x19, 0x01, Relevant], cancel: cancel).FirstOrDefault() is { IsNegative: false, Data: { Length: >= 4 } count } && count[3] is 0x00 or 0x04;
        var data = Demand([0x19, 0x02, Relevant], "read the codes", cancel);
        var codes = new List<UnitTroubleCode>();
        for (var i = 3; i + 3 < data.Length; i += 4)
        {
            var code = new UnitTroubleCode((uint)(data[i] << 16 | data[i + 1] << 8 | data[i + 2]), data[i + 3], isSae);
            if (code.Raw != 0 && (code.Status & Relevant) != 0) codes.Add(code);
        }
        return codes;
    }

    /// <summary>Raw environment data the unit stored with a code. Its meaning depends on the manufacturer. Empty if there is none.</summary>
    public (byte[] Snapshot, byte[] Extended) ReadDetails(UnitTroubleCode code, CancellationToken cancel = default)
    {
        return (Read(0x04), Read(0x06));

        byte[] Read(byte function) =>
            client.Request(Unit.Address, [0x19, function, (byte)(code.Raw >> 16), (byte)(code.Raw >> 8), (byte)code.Raw, 0xFF], cancel: cancel)
                .FirstOrDefault() is { IsNegative: false, Data: { Length: > 6 } data } ? data[6..] : [];
    }

    /// <summary>Erases all trouble codes of this unit. This cannot be undone.</summary>
    public void Clear(CancellationToken cancel = default)
    {
        byte[] request = [0x14, 0xFF, 0xFF, 0xFF];
        var answer = client.Request(Unit.Address, request, cancel: cancel).FirstOrDefault();
        // Some units clear only in the extended session. The airbag unit is never moved out of its normal one.
        if (answer is { ErrorCode: 0x7E or 0x7F } && Unit.Address.Request != DiagnosticUnits.AirbagRequest)
        {
            Demand([0x10, 0x03], "open an extended session", cancel);
            try { answer = client.Request(Unit.Address, request, cancel: cancel).FirstOrDefault(); }
            finally { client.Request(Unit.Address, [0x10, 0x01], cancel: CancellationToken.None); }
        }
        if (answer == null) throw new IOException($"{Unit} did not confirm. Read its codes again to see whether they were cleared.");
        if (answer.IsNegative) throw new IOException($"{Unit} refused to clear: {ObdVehicle.DescribeError(answer.ErrorCode)}.");
    }

    /// <summary>Engine and transmission use standard addresses in every car, so only their names tell the manufacturer.</summary>
    private bool IsGroupUnit(CancellationToken cancel) =>
        client.Request(Unit.Address, [0x22, 0xF1, 0x9E], cancel: cancel).FirstOrDefault() is { IsNegative: false };

    private string Text(ushort identifier, CancellationToken cancel)
    {
        var answer = client.Request(Unit.Address, [0x22, (byte)(identifier >> 8), (byte)identifier], cancel: cancel).FirstOrDefault();
        if (answer is not { IsNegative: false, Data.Length: > 3 }) return "";
        return new string([.. Encoding.ASCII.GetString(answer.Data[3..]).Where(c => c is >= ' ' and < (char)127)]).Trim();
    }

    private byte[] Demand(byte[] request, string purpose, CancellationToken cancel)
    {
        var answer = client.Request(Unit.Address, request, cancel: cancel).FirstOrDefault() ?? throw new IOException($"{Unit} did not answer the request to {purpose}.");
        return answer.IsNegative ? throw new IOException($"{Unit} refused to {purpose}: {ObdVehicle.DescribeError(answer.ErrorCode)}.") : answer.Data;
    }
}
