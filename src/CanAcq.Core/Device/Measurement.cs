using System.Diagnostics;
using System.Runtime.InteropServices;
using CanAcq.Core.Protocol;
using CanAcq.Core.Storage;

namespace CanAcq.Core.Device;

public readonly record struct LinkHealth(double BufferLevel, long Overruns, long DamagedPackets, long SkippedBytes);

public enum LinkProblemKind
{
    /// <summary>The serial driver reported that bytes were lost.</summary>
    Overrun,

    /// <summary>A packet from the adapter was incomplete or corrupted.</summary>
    DamagedPacket,
}

/// <param name="Amount">How many were counted since the previous look.</param>
public readonly record struct LinkProblem(long TimeNs, LinkProblemKind Kind, long Amount);

/// <summary>
/// One running measurement. A dedicated thread moves frames from the link into <see cref="Frames"/>
/// and does nothing else, so slow consumers cannot delay reception. Consumers follow the store.
/// </summary>
public sealed class Measurement : IDisposable
{
    /// <summary>The adapter silently drops frames that arrive in groups; see docs/device/protocol.md.</summary>
    public static readonly TimeSpan MinimumSendGap = TimeSpan.FromMicroseconds(600);

    /// <summary>Shortest time from the end of one write to the start of the next. A usual write takes 0.2 ms, so it costs no speed.</summary>
    public static readonly TimeSpan MinimumPause = TimeSpan.FromMicroseconds(300);

    private static readonly long SendGapTicks = (long)(MinimumSendGap.TotalSeconds * Stopwatch.Frequency);
    private static readonly long PauseTicks = (long)(MinimumPause.TotalSeconds * Stopwatch.Frequency);

    private const int MaxProblems = 1_000;

    private readonly IByteLink _link;
    private readonly List<LinkProblem> _problems = [];
    private long _knownOverruns;
    private long _knownDamaged;
    private readonly StreamParser _parser = new();
    private readonly object _appendGate = new();
    private readonly object _writeGate = new();
    private readonly List<CanFrame> _batch = [];
    private readonly Thread _reader;
    private long _startTicks;
    private long _nextSendTicks;
    private long _lastTimeNs;
    private volatile bool _stopping;
    private volatile bool _transmitEnabled;
    private int _stopReported;

    public Measurement(IByteLink link, AdapterConfig config, PagedStore<CanFrame> frames)
    {
        _link = link;
        Config = config;
        Frames = frames;
        _reader = new Thread(ReadLoop) { IsBackground = true, Name = "CAN receive", Priority = ThreadPriority.AboveNormal };
    }

    public AdapterConfig Config { get; }
    public PagedStore<CanFrame> Frames { get; }
    public DateTime StartedAt { get; private set; }
    public bool IsRunning { get; private set; }

    /// <summary>Raised once when the measurement ends, on any thread. The argument is null after a normal stop.</summary>
    public event Action<Exception?>? Stopped;

    /// <summary>Off by default. It cannot be turned on in silent mode.</summary>
    public bool TransmitEnabled
    {
        get => _transmitEnabled;
        set
        {
            if (value && Config.Mode == CanMode.Silent)
                throw new InvalidOperationException("Silent mode cannot transmit.");
            _transmitEnabled = value && IsRunning;
        }
    }

    public long ElapsedNs => IsRunning ? NowNs() : Interlocked.Read(ref _lastTimeNs);

    public LinkHealth Health =>
        new(_link.BufferLevel, _link.Overruns, _parser.DamagedPackets, _parser.SkippedBytes);

    /// <summary>When the serial connection lost data, oldest first. Only the first 1,000 are kept.</summary>
    public IReadOnlyList<LinkProblem> LinkProblems
    {
        get { lock (_problems) return [.. _problems]; }
    }

    public void Start()
    {
        _link.Open();
        _link.Write(Config.ToBytes());
        StartedAt = DateTime.Now;
        _startTicks = Stopwatch.GetTimestamp();
        _nextSendTicks = _startTicks + (long)(_link.SettleTime.TotalSeconds * Stopwatch.Frequency);
        IsRunning = true;
        _reader.Start();
    }

    /// <summary>Hands a frame to the adapter and records it. The adapter does not confirm delivery.</summary>
    public void Send(CanFrame frame)
    {
        if (!TransmitEnabled) throw new InvalidOperationException("Transmitting is switched off.");
        Span<byte> bytes = stackalloc byte[FrameCodec.MaxEncodedLength];
        var length = FrameCodec.Encode(frame, bytes);
        lock (_writeGate)
        {
            // Several senders may be active. The gap must hold across all of them.
            for (long wait; (wait = _nextSendTicks - Stopwatch.GetTimestamp()) > 0;)
            {
                if (wait > Stopwatch.Frequency / 100) Thread.Sleep(5);
                else Thread.SpinWait(50);
            }
            var started = Stopwatch.GetTimestamp();
            _link.Write(bytes[..length]);
            var time = NowNs();
            // A busy computer can delay a write, and the next frame would then follow it too closely.
            _nextSendTicks = Math.Max(started + SendGapTicks, Stopwatch.GetTimestamp() + PauseTicks);
            Append([frame with { Flags = frame.Flags | FrameFlags.Transmitted, TimeNs = time }]);
        }
    }

    public void Stop()
    {
        _stopping = true;
        _transmitEnabled = false;
        if (_reader.IsAlive && Thread.CurrentThread != _reader) _reader.Join();
        End(null);
    }

    public void Dispose()
    {
        Stop();
        _link.Dispose();
    }

    private long NowNs() => (long)Stopwatch.GetElapsedTime(_startTicks).TotalNanoseconds;

    private void ReadLoop()
    {
        var buffer = new byte[1 << 16];
        var parsed = new List<ParsedFrame>();
        var nextFlush = 1_000_000_000L;
        // The adapter may still deliver frames of its previous configuration and then pauses for about 50 ms.
        // Keeping those frames would look like a loss on the bus.
        var settledNs = (long)_link.SettleTime.TotalNanoseconds;
        try
        {
            while (!_stopping)
            {
                var count = _link.Read(buffer);
                var now = NowNs();
                if (now < settledNs) continue;
                if (count > 0)
                {
                    parsed.Clear();
                    _parser.Feed(buffer.AsSpan(0, count), parsed);
                    _batch.Clear();
                    foreach (var (frame, bytesAfter) in parsed)
                        _batch.Add(frame with { TimeNs = now - (long)(bytesAfter * _link.NsPerByte) });
                    Append(CollectionsMarshal.AsSpan(_batch));
                }
                NoteProblems(now);
                if (now < nextFlush) continue;
                Frames.Flush();
                nextFlush = now + 1_000_000_000L;
            }
        }
        catch (Exception e)
        {
            // Any failure here must end the measurement visibly instead of taking the process down.
            End(e);
        }
    }

    private void NoteProblems(long now)
    {
        Note(LinkProblemKind.Overrun, _link.Overruns, ref _knownOverruns);
        Note(LinkProblemKind.DamagedPacket, _parser.DamagedPackets, ref _knownDamaged);

        void Note(LinkProblemKind kind, long total, ref long known)
        {
            if (total == known) return;
            lock (_problems)
                if (_problems.Count < MaxProblems) _problems.Add(new LinkProblem(now, kind, total - known));
            known = total;
        }
    }

    private void Append(Span<CanFrame> frames)
    {
        lock (_appendGate)
        {
            foreach (ref var frame in frames)
            {
                var time = Math.Max(frame.TimeNs, _lastTimeNs);
                _lastTimeNs = time;
                frame = frame with { TimeNs = time };
            }
            Frames.Append(frames);
        }
    }

    private void End(Exception? reason)
    {
        if (Interlocked.Exchange(ref _stopReported, 1) != 0) return;
        _stopping = true;
        _transmitEnabled = false;
        IsRunning = false;
        try { Frames.Flush(); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { reason ??= e; }
        Stopped?.Invoke(reason);
    }
}
