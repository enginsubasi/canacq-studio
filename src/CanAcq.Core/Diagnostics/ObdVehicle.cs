using System.Text;

namespace CanAcq.Core.Diagnostics;

/// <summary>Everything known about the connected vehicle.</summary>
public sealed record VehicleInformation(
    DiagnosticAddress Address, IReadOnlyList<uint> Ecus, IReadOnlySet<byte> SupportedPids, string Vin, ReadinessStatus? Readiness);

/// <summary>OBD-2 services on top of the diagnostic client. All methods block; call them from a background thread.</summary>
public sealed class ObdVehicle(DiagnosticClient client)
{
    public VehicleInformation? Information { get; private set; }

    /// <summary>Finds out how the vehicle talks and what it offers. Returns null if nothing answers.</summary>
    public VehicleInformation? Connect(CancellationToken cancel = default)
    {
        foreach (var address in new[] { DiagnosticAddress.Obd11, DiagnosticAddress.Obd29 })
        {
            var answers = Positive(address, [0x01, 0x00], cancel);
            if (answers.Count == 0) continue;
            var pids = new HashSet<byte>();
            AddSupported(answers, 0x00, pids);
            // Each answer also tells whether the next block of 32 exists.
            for (var block = 0x20; block <= 0xC0 && pids.Contains((byte)block); block += 0x20)
                AddSupported(Positive(address, [0x01, (byte)block], cancel), (byte)block, pids);
            Information = new VehicleInformation(address, [.. answers.Select(a => a.Source).Distinct().Order()], pids, ReadVin(address, cancel), ReadReadiness(address, cancel));
            return Information;
        }
        return null;
    }

    public (double Value, uint Source)? ReadPid(ObdPid pid, CancellationToken cancel = default)
    {
        var information = Connected();
        foreach (var answer in Positive(information.Address, [0x01, pid.Id], cancel, firstOnly: true))
            if (answer.Data.Length >= 2 + pid.Bytes && answer.Data[1] == pid.Id) return (pid.Convert(answer.Data[2..]), answer.Source);
        return null;
    }

    public IReadOnlyList<TroubleCode> ReadTroubleCodes(CancellationToken cancel = default)
    {
        var codes = new List<TroubleCode>();
        foreach (var (service, state) in new[] { ((byte)0x03, TroubleCodeState.Stored), ((byte)0x07, TroubleCodeState.Pending), ((byte)0x0A, TroubleCodeState.Permanent) })
            foreach (var answer in Positive(Connected().Address, [service], cancel))
                for (var i = 2; i + 1 < answer.Data.Length; i += 2)
                    if (answer.Data[i] != 0 || answer.Data[i + 1] != 0) codes.Add(new TroubleCode(TroubleCode.Decode(answer.Data[i], answer.Data[i + 1]), state, answer.Source));
        return codes;
    }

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

    private static void AddSupported(List<DiagnosticResponse> answers, byte block, HashSet<byte> pids)
    {
        foreach (var answer in answers.Where(a => a.Data.Length >= 6 && a.Data[1] == block))
            for (var bit = 0; bit < 32; bit++)
                if ((answer.Data[2 + bit / 8] >> 7 - bit % 8 & 1) != 0) pids.Add((byte)(block + bit + 1));
    }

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
