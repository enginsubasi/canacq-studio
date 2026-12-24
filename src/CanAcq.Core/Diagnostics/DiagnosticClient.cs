using System.Collections.Concurrent;
using System.Diagnostics;
using CanAcq.Core.Device;
using CanAcq.Core.Storage;

namespace CanAcq.Core.Diagnostics;

/// <summary>Where to send requests. Functional addresses reach all ECUs, physical ones a single ECU.</summary>
public readonly record struct DiagnosticAddress(uint Request, bool Extended)
{
    /// <summary>All emission-related ECUs with 11-bit identifiers.</summary>
    public static DiagnosticAddress Obd11 { get; } = new(0x7DF, false);

    /// <summary>All emission-related ECUs with 29-bit identifiers.</summary>
    public static DiagnosticAddress Obd29 { get; } = new(0x18DB33F1, true);

    public bool IsFunctional => this == Obd11 || this == Obd29;

    /// <summary>Whether a frame is an answer to this address.</summary>
    public bool Accepts(in CanFrame frame)
    {
        if (frame.IsExtended != Extended || frame.IsRemote || frame.IsError) return false;
        if (this == Obd11) return frame.Id is >= 0x7E8 and <= 0x7EF;
        if (this == Obd29) return (frame.Id & 0x1FFFFF00) == 0x18DAF100;
        return frame.Id == ResponseId;
    }

    /// <summary>The address of the ECU that answered with an ID, for requests to it alone.</summary>
    public static DiagnosticAddress FromResponse(uint id, bool extended) =>
        extended ? new(0x18DA00F1 | (id & 0xFF) << 8, true) : new(id - 8, false);

    private uint ResponseId => Extended ? 0x18DAF100 | Request >> 8 & 0xFF : Request + 8;
}

/// <param name="Source">CAN ID of the ECU that answered.</param>
public sealed record DiagnosticResponse(uint Source, byte[] Data)
{
    public bool IsNegative => Data.Length >= 3 && Data[0] == 0x7F;
    public byte ErrorCode => IsNegative ? Data[2] : (byte)0;
}

/// <summary>Sends diagnostic requests over ISO-TP and collects the answers. One request runs at a time.</summary>
public sealed class DiagnosticClient(Measurement measurement) : FrameFollower(measurement.Frames, measurement.Frames.Count)
{
    private static readonly TimeSpan FlowControlTimeout = TimeSpan.FromMilliseconds(1000);
    private static readonly TimeSpan PendingTimeout = TimeSpan.FromMilliseconds(5000);
    private readonly BlockingCollection<CanFrame> _received = [];
    private readonly object _requestGate = new();
    private DiagnosticAddress? _listening;

    /// <summary>Time to wait for an answer. ECUs must answer within 50 ms; the serial link adds some.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMilliseconds(200);

    public long Requests { get; private set; }
    public long Timeouts { get; private set; }
    public double LastResponseMs { get; private set; }

    /// <summary>Reports whole messages in both directions, for a log. Raised on the requesting thread.</summary>
    public event Action<bool, uint, byte[]>? Transferred;

    protected override bool ReactsImmediately => true;

    protected override void Process(ReadOnlySpan<CanFrame> frames)
    {
        DiagnosticAddress? listening;
        lock (_received) listening = _listening;
        if (listening is not { } address) return;
        foreach (ref readonly var frame in frames)
            if (!frame.IsTransmitted && address.Accepts(frame)) _received.Add(frame);
    }

    /// <summary>
    /// Sends a request and returns all answers. For a single ECU it returns with the first answer,
    /// for a functional address after the timeout.
    /// </summary>
    /// <exception cref="InvalidOperationException">Transmitting is off.</exception>
    public IReadOnlyList<DiagnosticResponse> Request(DiagnosticAddress address, byte[] payload, bool firstOnly = false, CancellationToken cancel = default)
    {
        if (payload.Length is 0 or > IsoTp.MaximumLength) throw new ArgumentException("A request has 1 to 4095 bytes.");
        lock (_requestGate)
        {
            while (_received.TryTake(out _)) { }
            lock (_received) _listening = address;
            try { return Exchange(address, payload, firstOnly || !address.IsFunctional, cancel); }
            finally { lock (_received) _listening = null; }
        }
    }

    private List<DiagnosticResponse> Exchange(DiagnosticAddress address, byte[] payload, bool firstOnly, CancellationToken cancel)
    {
        Requests++;
        Transferred?.Invoke(true, address.Request, payload);
        if (payload.Length <= 7) Send(address, IsoTp.SingleFrame(payload));
        else SendLong(address, payload, cancel);

        var clock = Stopwatch.StartNew();
        var deadline = Timeout;
        var receivers = new Dictionary<uint, IsoTpReceiver>();
        var answers = new List<DiagnosticResponse>();
        while (true)
        {
            var remaining = deadline - clock.Elapsed;
            if (remaining <= TimeSpan.Zero || !_received.TryTake(out var frame, (int)Math.Ceiling(remaining.TotalMilliseconds), cancel)) break;
            if (!receivers.TryGetValue(frame.Id, out var receiver)) receivers[frame.Id] = receiver = new IsoTpReceiver();
            var data = new byte[8];
            switch (receiver.Feed(data.AsSpan(0, frame.CopyData(data))))
            {
                case IsoTpEvent.NeedsFlowControl:
                    Send(DiagnosticAddress.FromResponse(frame.Id, frame.IsExtended), IsoTp.FlowControl());
                    deadline = clock.Elapsed + FlowControlTimeout;
                    break;
                case IsoTpEvent.None when receiver.IsReceiving:
                    deadline = clock.Elapsed + FlowControlTimeout;
                    break;
                case IsoTpEvent.Complete:
                    var answer = new DiagnosticResponse(frame.Id, receiver.Message);
                    if (!Answers(answer, payload[0])) break;
                    Transferred?.Invoke(false, frame.Id, answer.Data);
                    if (answers.Count == 0) LastResponseMs = clock.Elapsed.TotalMilliseconds;
                    // The ECU needs more time and will answer later.
                    if (answer.ErrorCode == 0x78)
                    {
                        deadline = clock.Elapsed + PendingTimeout;
                        break;
                    }
                    answers.Add(answer);
                    if (firstOnly) return answers;
                    if (!receivers.Values.Any(r => r.IsReceiving)) deadline = Max(Timeout, clock.Elapsed + TimeSpan.FromMilliseconds(20));
                    break;
            }
        }
        if (answers.Count == 0) Timeouts++;
        return answers;

        static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;
    }

    private static bool Answers(DiagnosticResponse response, byte service) => response.Data.Length > 0
        && (response.Data[0] == service + 0x40 || response.IsNegative && response.Data[1] == service);

    private void SendLong(DiagnosticAddress address, byte[] payload, CancellationToken cancel)
    {
        if (address.IsFunctional) throw new ArgumentException("Long requests need the address of one ECU.");
        Send(address, IsoTp.FirstFrame(payload));
        var index = 0;
        var total = IsoTp.ConsecutiveFrames(payload.Length);
        while (index < total)
        {
            var (blockSize, separation) = WaitForFlowControl(cancel);
            for (var sent = 0; index < total && (blockSize == 0 || sent < blockSize); sent++, index++)
            {
                if (separation > TimeSpan.Zero) Thread.Sleep(separation);
                Send(address, IsoTp.ConsecutiveFrame(payload, index));
            }
        }
    }

    private (int BlockSize, TimeSpan Separation) WaitForFlowControl(CancellationToken cancel)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < FlowControlTimeout)
        {
            if (!_received.TryTake(out var frame, (int)Math.Max(1, (FlowControlTimeout - clock.Elapsed).TotalMilliseconds), cancel)) break;
            if (frame.Length < 3 || frame[0] >> 4 != 3) continue;
            switch (frame[0] & 0x0F)
            {
                case 0: return (frame[1], IsoTp.SeparationTime(frame[2]));
                case 1: clock.Restart(); break; // The ECU asks to wait.
                default: throw new IOException("The ECU refused the request because it is too long.");
            }
        }
        throw new IOException("The ECU did not accept the long request.");
    }

    private void Send(DiagnosticAddress address, byte[] data) =>
        measurement.Send(CanFrame.Create(address.Request, data, address.Extended ? FrameFlags.Extended : FrameFlags.None));
}
