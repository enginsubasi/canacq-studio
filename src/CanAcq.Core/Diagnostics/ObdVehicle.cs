using System.Text;

namespace CanAcq.Core.Diagnostics;

/// <summary>Everything known about the connected vehicle.</summary>
public sealed record VehicleInformation(
    DiagnosticAddress Address, IReadOnlyList<uint> Ecus, IReadOnlySet<byte> SupportedPids, string Vin, ReadinessStatus? Readiness)
{
    /// <summary>What each ECU offers, by the identifier it answers with.</summary>
    public required IReadOnlyDictionary<uint, IReadOnlySet<byte>> PidsByEcu { get; init; }
}

/// <summary>Trouble codes, and the ECUs that did not answer the question. A missing answer is not a clean result.</summary>
public sealed record TroubleCodeReading(IReadOnlyList<TroubleCode> Codes, IReadOnlyList<uint> Unanswered);

/// <summary>The operating conditions an ECU stored when a fault occurred.</summary>
public sealed record FreezeFrame(uint Source, string Code, IReadOnlyList<(ObdPid Pid, double Value)> Values);

/// <summary>Software identification of an ECU.</summary>
public sealed record EcuCalibration(uint Source, string Name, IReadOnlyList<string> Identifications, IReadOnlyList<string> VerificationNumbers);

/// <summary>OBD-2 services on top of the diagnostic client. All methods block; call them from a background thread.</summary>
public sealed class ObdVehicle(DiagnosticClient client)
{
    public const int MaximumPidsPerRequest = 6;

    public VehicleInformation? Information { get; private set; }

    /// <summary>Finds out how the vehicle talks and what it offers. Returns null if nothing answers.</summary>
    public VehicleInformation? Connect(CancellationToken cancel = default)
    {
        // Asked twice, because the adapter may miss an answer and a missing ECU would go unnoticed.
        for (var round = 0; round < 2; round++)
            foreach (var address in new[] { DiagnosticAddress.Obd11, DiagnosticAddress.Obd29 })
            {
                var answers = Positive(address, [0x01, 0x00], cancel);
                if (answers.Count == 0) continue;
                answers.AddRange(Positive(address, [0x01, 0x00], cancel));
                var ecus = answers.Select(a => a.Source).Distinct().Order().ToList();
                var pids = ecus.ToDictionary(e => e, e => (IReadOnlySet<byte>)ReadSupported(e, address.Extended, 0x01, cancel));
                Information = new VehicleInformation(address, ecus, pids.Values.SelectMany(p => p).ToHashSet(), ReadVin(address, cancel), ReadReadiness(address, cancel)) { PidsByEcu = pids };
                return Information;
            }
        return null;
    }

    public (double Value, uint Source)? ReadPid(ObdPid pid, CancellationToken cancel = default)
    {
        foreach (var (ecu, supported) in Connected().PidsByEcu.OrderBy(p => p.Key))
            if (supported.Contains(pid.Id) && ReadPids(ecu, [pid.Id], cancel).TryGetValue(pid.Id, out var data)) return (pid.Convert(data), ecu);
        return null;
    }

    /// <summary>
    /// Reads up to six values with one request, which is much faster than asking for each.
    /// Values the ECU did not deliver are missing in the result.
    /// </summary>
    public IReadOnlyDictionary<byte, byte[]> ReadPids(uint ecu, IReadOnlyList<byte> pids, CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pids.Count, MaximumPidsPerRequest);
        var result = new Dictionary<byte, byte[]>();
        if (client.Request(Physical(ecu), [0x01, .. pids], cancel: cancel).FirstOrDefault() is not { IsNegative: false } answer) return result;
        for (var at = 1; at < answer.Data.Length;)
        {
            // The answer has no lengths, so an unknown value would make the rest unreadable.
            if (!pids.Contains(answer.Data[at]) || ObdPids.Find(answer.Data[at]) is not { } pid || at + 1 + pid.Bytes > answer.Data.Length) break;
            result[pid.Id] = answer.Data[(at + 1)..(at + 1 + pid.Bytes)];
            at += 1 + pid.Bytes;
        }
        return result;
    }

    public TroubleCodeReading ReadTroubleCodes(CancellationToken cancel = default)
    {
        var information = Connected();
        var codes = new List<TroubleCode>();
        var unanswered = new SortedSet<uint>();
        foreach (var (service, state) in new[] { ((byte)0x03, TroubleCodeState.Stored), ((byte)0x07, TroubleCodeState.Pending), ((byte)0x0A, TroubleCodeState.Permanent) })
        {
            var answers = client.Request(information.Address, [service], cancel: cancel).ToList();
            foreach (var ecu in information.Ecus.Where(e => answers.All(a => a.Source != e)))
            {
                var again = client.Request(Physical(ecu), [service], cancel: cancel);
                answers.AddRange(again);
                // Older vehicles do not know permanent codes.
                if (again.Count == 0 && service != 0x0A) unanswered.Add(ecu);
            }
            foreach (var answer in answers.Where(a => !a.IsNegative))
                for (var i = 2; i + 1 < answer.Data.Length; i += 2)
                    if (answer.Data[i] != 0 || answer.Data[i + 1] != 0) codes.Add(new TroubleCode(TroubleCode.Decode(answer.Data[i], answer.Data[i + 1]), state, answer.Source));
        }
        return new TroubleCodeReading(codes, [.. unanswered]);
    }

    /// <summary>The conditions stored with the fault that turned on the malfunction lamp, for each ECU that has them.</summary>
    public IReadOnlyList<FreezeFrame> ReadFreezeFrames(CancellationToken cancel = default)
    {
        var frames = new List<FreezeFrame>();
        foreach (var ecu in Connected().Ecus)
        {
            if (Ask(ecu, [0x02, 0x02, 0x00], cancel) is not { Length: >= 5 } cause || cause[3] == 0 && cause[4] == 0) continue;
            var values = new List<(ObdPid, double)>();
            var supported = ReadSupported(ecu, Connected().Address.Extended, 0x02, cancel);
            foreach (var group in ObdPids.All.Where(p => p.Id > 2 && supported.Contains(p.Id)).GroupBy(p => p.Id))
                if (Ask(ecu, [0x02, group.Key, 0x00], cancel) is { } data)
                    foreach (var pid in group.Where(p => data.Length >= 3 + p.Bytes)) values.Add((pid, pid.Convert(data[3..])));
            frames.Add(new FreezeFrame(ecu, TroubleCode.Decode(cause[3], cause[4]), values));
        }
        return frames;
    }

    /// <summary>Software identification and its checksums, which show whether the software was changed.</summary>
    public IReadOnlyList<EcuCalibration> ReadCalibrations(CancellationToken cancel = default)
    {
        var result = new List<EcuCalibration>();
        foreach (var ecu in Connected().Ecus)
        {
            var supported = ReadSupported(ecu, Connected().Address.Extended, 0x09, cancel);
            var identifications = supported.Contains(0x04) ? Blocks(Ask(ecu, [0x09, 0x04], cancel), 16).Select(Printable).ToList() : [];
            var numbers = supported.Contains(0x06) ? Blocks(Ask(ecu, [0x09, 0x06], cancel), 4).Select(System.Convert.ToHexString).ToList() : [];
            var name = supported.Contains(0x0A) ? Blocks(Ask(ecu, [0x09, 0x0A], cancel), 20).Select(Printable).FirstOrDefault() ?? "" : "";
            if (identifications.Count + numbers.Count + name.Length > 0) result.Add(new EcuCalibration(ecu, name, identifications, numbers));
        }
        return result;

        static IEnumerable<byte[]> Blocks(byte[]? data, int size) => data == null ? [] : data.Skip(3).Chunk(size).Where(b => b.Length == size);
    }

    /// <summary>Results of the ECU's own tests with their limits, including misfire counts.</summary>
    public IReadOnlyList<MonitorTest> ReadMonitorTests(CancellationToken cancel = default)
    {
        var tests = new List<MonitorTest>();
        foreach (var ecu in Connected().Ecus)
            foreach (var monitor in ReadSupported(ecu, Connected().Address.Extended, 0x06, cancel).Where(m => m % 0x20 != 0).Order())
                if (Ask(ecu, [0x06, monitor], cancel) is { } data)
                    for (var at = 1; at + 9 <= data.Length; at += 9) tests.Add(MonitorTest.Decode(ecu, data.AsSpan(at, 9)));
        return tests;
    }

    /// <summary>Engine speed and vehicle speed, as far as the vehicle reports them. Clearing codes needs both to be zero.</summary>
    public (double? EngineSpeed, double? VehicleSpeed) ReadMotion(CancellationToken cancel = default) =>
        (ReadPid(ObdPids.Find(0x0C)!, cancel)?.Value, ReadPid(ObdPids.Find(0x0D)!, cancel)?.Value);

    /// <summary>
    /// Erases stored codes, freeze frames, and readiness results in all ECUs. This cannot be undone.
    /// Returns the ECUs that confirmed.
    /// </summary>
    public IReadOnlyList<uint> ClearTroubleCodes(CancellationToken cancel = default) =>
        [.. Positive(Connected().Address, [0x04], cancel).Select(a => a.Source)];

    public ReadinessStatus? RefreshReadiness(CancellationToken cancel = default)
    {
        var readiness = ReadReadiness(Connected().Address, cancel);
        Information = Information! with { Readiness = readiness };
        return readiness;
    }

    /// <summary>Reads a manufacturer-specific value with UDS service 0x22, which changes nothing in the ECU.</summary>
    public DiagnosticResponse? ReadIdentifier(DiagnosticAddress ecu, ushort identifier, CancellationToken cancel = default) =>
        client.Request(ecu, [0x22, (byte)(identifier >> 8), (byte)identifier], firstOnly: true, cancel).FirstOrDefault();

    /// <summary>Explains the reason in a negative answer.</summary>
    public static string DescribeError(byte code) => code switch
    {
        0x10 => "General reject", 0x11 => "Service not supported", 0x12 => "Function not supported", 0x13 => "Wrong length or format",
        0x21 => "Busy, repeat the request", 0x22 => "Conditions not correct, for example ignition or engine state", 0x24 => "Wrong sequence",
        0x31 => "Not available in this ECU", 0x33 => "Access denied without security access", 0x72 => "Programming failed",
        0x7E => "Not supported in this session", 0x7F => "Service not supported in this session", _ => $"Error 0x{code:X2}",
    };

    private VehicleInformation Connected() => Information ?? throw new InvalidOperationException("Connect to the vehicle first.");

    private List<DiagnosticResponse> Positive(DiagnosticAddress address, byte[] request, CancellationToken cancel, bool firstOnly = false) =>
        [.. client.Request(address, request, firstOnly, cancel).Where(a => !a.IsNegative)];

    private DiagnosticAddress Physical(uint ecu) => DiagnosticAddress.FromResponse(ecu, Connected().Address.Extended);

    /// <summary>The whole positive answer of one ECU, or null.</summary>
    private byte[]? Ask(uint ecu, byte[] request, CancellationToken cancel) =>
        client.Request(Physical(ecu), request, cancel: cancel).FirstOrDefault() is { IsNegative: false } answer ? answer.Data : null;

    /// <summary>The numbers an ECU supports for a service. Each answer covers 32 and tells whether more follow.</summary>
    private HashSet<byte> ReadSupported(uint ecu, bool extended, byte service, CancellationToken cancel)
    {
        var supported = new HashSet<byte>();
        for (var block = 0; block <= 0xE0; block += 0x20)
        {
            byte[] request = service == 0x02 ? [service, (byte)block, 0x00] : [service, (byte)block];
            var answer = client.Request(DiagnosticAddress.FromResponse(ecu, extended), request, cancel: cancel).FirstOrDefault();
            var start = service == 0x02 ? 3 : 2;
            if (answer is not { IsNegative: false } || answer.Data.Length < start + 4) break;
            for (var bit = 0; bit < 32; bit++)
                if ((answer.Data[start + bit / 8] >> 7 - bit % 8 & 1) != 0 && block + bit + 1 <= 0xFF) supported.Add((byte)(block + bit + 1));
            if (block == 0xE0 || !supported.Contains((byte)(block + 0x20))) break;
        }
        return supported;
    }

    private static string Printable(byte[] data) => new string([.. Encoding.ASCII.GetString(data).Where(c => c is >= ' ' and < (char)127)]).Trim();

    private string ReadVin(DiagnosticAddress address, CancellationToken cancel)
    {
        var answer = Positive(address, [0x09, 0x02], cancel).FirstOrDefault(a => a.Data.Length > 3);
        if (answer == null) return "";
        var text = Encoding.ASCII.GetString(answer.Data[3..]);
        return new string([.. text.Where(char.IsAsciiLetterOrDigit)]);
    }

    private ReadinessStatus? ReadReadiness(DiagnosticAddress address, CancellationToken cancel) =>
        Positive(address, [0x01, 0x01], cancel).FirstOrDefault(a => a.Data.Length >= 6) is { } answer ? ReadinessStatus.Decode(answer.Data.AsSpan(2)) : null;
}
