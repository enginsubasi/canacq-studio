using System.Diagnostics;
using CanAcq.Core.Protocol;

namespace CanAcq.Core.Device;

/// <summary>Imitates an adapter: produces generated traffic at a steady rate and echoes sent frames in loopback modes.</summary>
public sealed class SimulatedLink(Func<long, CanFrame> generate, double framesPerSecond, long? frameLimit = null) : IByteLink
{
    private readonly Stopwatch _clock = new();
    private readonly Queue<byte> _incoming = new();
    private readonly StreamParser _sentParser = new();
    private volatile Exception? _failure;
    private bool _loopback;
    private bool _open;

    public string Name => "Simulation";
    public double NsPerByte => 5000;
    public long Overruns => 0;
    public TimeSpan SettleTime { get; init; }
    public double BufferLevel => 0;
    public long Produced { get; private set; }

    /// <summary>Other nodes on the simulated bus: frames they send in answer to a frame of the application.</summary>
    public Func<CanFrame, IEnumerable<CanFrame>>? Respond { get; init; }

    /// <summary>Frames that other simulated nodes send by themselves.</summary>
    public Func<IEnumerable<CanFrame>>? Poll { get; init; }

    /// <summary>Everything the application wrote, for tests.</summary>
    public List<byte[]> Writes { get; } = [];

    /// <summary>Makes the next read fail as if the device were unplugged.</summary>
    public void Unplug() => _failure = new IOException("The device was disconnected.");

    public void Open()
    {
        _open = true;
        _clock.Restart();
    }

    public int Read(byte[] buffer)
    {
        if (_failure is { } failure) throw failure;
        if (!_open) throw new InvalidOperationException("The link is closed.");
        var count = 0;
        lock (_incoming)
        {
            foreach (var frame in Poll?.Invoke() ?? [])
                foreach (var value in FrameCodec.Encode(frame)) _incoming.Enqueue(value);
            while (count < buffer.Length && _incoming.TryDequeue(out var value)) buffer[count++] = value;
        }
        var due = (long)(_clock.Elapsed.TotalSeconds * framesPerSecond);
        if (frameLimit is { } limit) due = Math.Min(due, limit);
        while (Produced < due && count + FrameCodec.MaxEncodedLength <= buffer.Length)
            count += FrameCodec.Encode(generate(Produced++), buffer.AsSpan(count));
        if (count == 0) Thread.Sleep(1);
        return count;
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        if (_failure is { } failure) throw failure;
        var copy = bytes.ToArray();
        lock (_incoming)
        {
            Writes.Add(copy);
            if (copy.Length == 20 && copy[1] == 0x55)
            {
                _loopback = (CanMode)copy[13] is CanMode.Loopback or CanMode.LoopbackSilent;
                return;
            }
            var frames = new List<ParsedFrame>();
            _sentParser.Feed(copy, frames);
            if (_loopback)
                foreach (var value in copy) _incoming.Enqueue(value);
            else if (Respond != null)
                foreach (var answer in frames.SelectMany(f => Respond(f.Frame)))
                    foreach (var value in FrameCodec.Encode(answer)) _incoming.Enqueue(value);
        }
    }

    public void Dispose() => _open = false;
}
