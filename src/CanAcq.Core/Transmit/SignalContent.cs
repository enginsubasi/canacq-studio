using CanAcq.Core.Databases;

namespace CanAcq.Core.Transmit;

public enum WaveformKind
{
    Constant,
    Sine,
    Ramp,
    Triangle,
    Square,
    Random,

    /// <summary>Raw value that goes up by one with every transmission and starts over at the end of its range.</summary>
    Counter,
}

/// <summary>How the value of one signal changes over time.</summary>
public sealed record Waveform
{
    public WaveformKind Kind { get; init; }
    public double Low { get; init; }
    public double High { get; init; } = 1;
    public double PeriodSeconds { get; init; } = 1;

    public double ValueAt(double seconds)
    {
        var phase = PeriodSeconds > 0 ? seconds / PeriodSeconds % 1 : 0;
        var share = Kind switch
        {
            WaveformKind.Sine => 0.5 + 0.5 * Math.Sin(2 * Math.PI * phase),
            WaveformKind.Ramp => phase,
            WaveformKind.Triangle => phase < 0.5 ? 2 * phase : 2 - 2 * phase,
            WaveformKind.Square => phase < 0.5 ? 0 : 1,
            WaveformKind.Random => System.Random.Shared.NextDouble(),
            _ => 0,
        };
        return Low + (High - Low) * share;
    }
}

/// <summary>Builds the content of a message from the values of its signals. May be changed while it is being sent.</summary>
public sealed class SignalContent(MessageDefinition message)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Waveform> _waveforms = [];
    private CanFrame _base = message.CreateFrame();
    private ulong _count;

    public MessageDefinition Message { get; } = message;

    /// <summary>The frame without waveforms.</summary>
    public CanFrame Base
    {
        get { lock (_gate) return _base; }
        set { lock (_gate) _base = value; }
    }

    public bool HasWaveforms
    {
        get { lock (_gate) return _waveforms.Count > 0; }
    }

    public void SetValue(SignalDefinition signal, double physical)
    {
        if (!signal.IsValid) return;
        lock (_gate) _base = _base with { Data = signal.InsertRaw(_base.Data, signal.ToRaw(physical)) };
    }

    public double GetValue(SignalDefinition signal)
    {
        lock (_gate) return signal.ToPhysical(signal.ExtractRaw(_base.Data));
    }

    public Waveform? GetWaveform(SignalDefinition signal)
    {
        lock (_gate) return _waveforms.GetValueOrDefault(signal.Name);
    }

    public void SetWaveform(SignalDefinition signal, Waveform? waveform)
    {
        lock (_gate)
        {
            if (waveform is null or { Kind: WaveformKind.Constant }) _waveforms.Remove(signal.Name);
            else _waveforms[signal.Name] = waveform;
        }
    }

    public CanFrame Build(double seconds)
    {
        lock (_gate)
        {
            if (_waveforms.Count == 0 || _base.IsRemote) return _base;
            var data = _base.Data;
            foreach (var signal in Message.Signals)
            {
                if (!signal.IsValid || signal.RequiredBytes > _base.Length || !_waveforms.TryGetValue(signal.Name, out var waveform)) continue;
                data = signal.InsertRaw(data, waveform.Kind == WaveformKind.Counter ? _count : signal.ToRaw(waveform.ValueAt(seconds)));
            }
            _count++;
            return _base with { Data = data };
        }
    }
}
