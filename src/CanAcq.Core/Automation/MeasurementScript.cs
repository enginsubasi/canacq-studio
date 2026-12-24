using CanAcq.Core.Databases;

namespace CanAcq.Core.Automation;

/// <summary>What a script can do. Implemented by the application.</summary>
public interface IScriptHost
{
    DatabaseSet Databases { get; }
    void Send(CanFrame frame);
    void Log(string text);
}

/// <summary>
/// Base class for user scripts. All methods run one after another on a thread of their own, so a script needs
/// no locks, but a method that never returns blocks the script.
/// </summary>
public abstract class MeasurementScript
{
    private readonly Dictionary<(string Message, string Signal), double> _signals = [];
    private readonly Dictionary<string, (double PeriodSeconds, double Due)> _timers = [];
    private IScriptHost? _host;

    /// <summary>Seconds since the start of the measurement.</summary>
    protected double Time { get; private set; }

    /// <summary>Called once when the script starts.</summary>
    public virtual void OnStart() { }

    /// <summary>Called for every received frame. <paramref name="message"/> is null for frames unknown to the databases.</summary>
    public virtual void OnFrame(CanFrame frame, MessageDefinition? message) { }

    /// <summary>Called when a timer started with <see cref="SetTimer"/> elapses.</summary>
    public virtual void OnTimer(string name) { }

    /// <summary>Called once when the script or the measurement stops.</summary>
    public virtual void OnStop() { }

    /// <summary>Calls <see cref="OnTimer"/> again and again. A period of 0 stops the timer.</summary>
    protected void SetTimer(string name, double periodMs)
    {
        if (periodMs <= 0) _timers.Remove(name);
        else _timers[name] = (periodMs / 1000, Time + periodMs / 1000);
    }

    /// <summary>The latest received value of a signal, or NaN if there is none yet.</summary>
    protected double Signal(string message, string signal) => _signals.GetValueOrDefault((message, signal), double.NaN);

    /// <summary>Sends raw bytes with a standard ID.</summary>
    protected void Send(uint id, params byte[] data) => Host.Send(CanFrame.Create(id, data));

    protected void Send(CanFrame frame) => Host.Send(frame);

    /// <summary>Sends a message with the given signal values. Other signals are zero.</summary>
    protected void SendMessage(string message, params (string Signal, double Value)[] values) => Host.Send(CreateFrame(message, values));

    protected CanFrame CreateFrame(string message, params (string Signal, double Value)[] values)
    {
        var definition = Host.Databases.Messages.FirstOrDefault(m => m.Name == message)
            ?? throw new ArgumentException($"The message '{message}' is not in the loaded databases.");
        var frame = definition.CreateFrame();
        foreach (var (name, value) in values)
        {
            var signal = definition.Signals.FirstOrDefault(s => s.Name == name)
                ?? throw new ArgumentException($"The message '{message}' has no signal '{name}'.");
            frame = frame with { Data = signal.InsertRaw(frame.Data, signal.ToRaw(value)) };
        }
        return frame;
    }

    protected void Log(object? text) => Host.Log(text?.ToString() ?? "");

    private IScriptHost Host => _host ?? throw new InvalidOperationException("Use the script's methods only from OnStart on, not in its constructor.");

    internal void Attach(IScriptHost host) => _host = host;

    internal void Advance(double seconds)
    {
        if (_timers.Count == 0)
        {
            Time = seconds;
            return;
        }
        foreach (var (name, timer) in _timers.Where(t => t.Value.Due <= seconds).OrderBy(t => t.Value.Due).ToList())
        {
            // The callback may have stopped or changed another timer.
            if (!_timers.TryGetValue(name, out var current) || current != timer) continue;
            Time = Math.Max(Time, seconds);
            var next = timer.Due + timer.PeriodSeconds;
            _timers[name] = timer with { Due = next < seconds ? seconds + timer.PeriodSeconds : next };
            OnTimer(name);
        }
        Time = seconds;
    }

    internal void Receive(in CanFrame frame)
    {
        var message = Host.Databases.Find(frame);
        if (message != null)
            foreach (var value in message.Decode(frame)) _signals[(message.Name, value.Signal.Name)] = value.Physical;
        OnFrame(frame, message);
    }
}
