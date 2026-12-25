using CanAcq.Core.Analysis;
using CanAcq.Core.Automation;
using CanAcq.Core.Databases;
using CanAcq.Core.Device;
using CanAcq.Core.Protocol;
using CanAcq.Core.Storage;
using CanAcq.Core.Transmit;

namespace CanAcq.Core.Tests;

[Collection(TimingCollection.Name), Trait("Category", "Timing")]
public sealed class AutomationTests : IDisposable
{
    private static readonly DatabaseSet Databases = new([CanDatabase.Parse(DatabaseTests.Sample)]);
    private readonly TempFolder _temp = new();
    private readonly PagedStore<CanFrame> _store;

    public AutomationTests() => _store = _temp.Store();

    public void Dispose() => _temp.Dispose();

    private Measurement Start(Func<long, CanFrame>? traffic = null, double rate = 0, long? limit = null, bool transmit = true)
    {
        var measurement = new Measurement(new SimulatedLink(traffic ?? (_ => default), rate, limit), new AdapterConfig { Mode = CanMode.LoopbackSilent }, _store);
        measurement.Start();
        measurement.TransmitEnabled = transmit;
        return measurement;
    }

    private CanFrame[] Sent()
    {
        var frames = new CanFrame[_store.Count];
        _store.Read(0, frames);
        return [.. frames.Where(f => f.IsTransmitted)];
    }

    private static void WaitFor(Func<bool> condition) => Assert.True(SpinWait.SpinUntil(condition, 5000), "Timed out.");

    [Theory]
    [InlineData(WaveformKind.Sine, 0.25, 10)]
    [InlineData(WaveformKind.Sine, 0.75, -10)]
    [InlineData(WaveformKind.Ramp, 0.5, 0)]
    [InlineData(WaveformKind.Triangle, 0.5, 10)]
    [InlineData(WaveformKind.Square, 0.4, -10)]
    [InlineData(WaveformKind.Square, 0.6, 10)]
    public void Waveforms_have_their_shape(WaveformKind kind, double time, double expected) =>
        Assert.Equal(expected, new Waveform { Kind = kind, Low = -10, High = 10, PeriodSeconds = 1 }.ValueAt(time), 9);

    [Fact]
    public void Content_combines_values_waveforms_and_counters()
    {
        var message = Databases.Find(256u)!;
        var content = new SignalContent(message);
        content.SetValue(message.Signals[0], 12.3);
        content.SetValue(message.Signals[1], 0x1234);
        content.SetWaveform(message.Signals[2], new Waveform { Kind = WaveformKind.Counter });
        var states = Enumerable.Range(0, 10).Select(i => message.Decode(content.Build(i)).ToDictionary(v => v.Signal.Name)).ToList();
        Assert.All(states, s => Assert.Equal((12.3, 0x1234), (Math.Round(s["Torque"].Physical, 9), s["Speed"].Physical)));
        Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7, 0, 1], states.Select(s => (int)s["State"].Raw));
        content.SetWaveform(message.Signals[2], null);
        Assert.False(content.HasWaveforms);
        Assert.Equal(content.Base, content.Build(5));
    }

    [Fact]
    public void Auto_reply_answers_with_delay_and_only_while_transmitting()
    {
        FrameFilter.TryParse("7A0", Databases, out var filter, out _);
        var rule = new ReplyRule(filter, CanFrame.Create(0x7A8, [1]), 20);
        using var measurement = Start(_ => CanFrame.Create(0x7A0, []), 10, 3);
        using var reply = new AutoReply(measurement, [rule]);
        reply.Start();
        WaitFor(() => rule.Sent == 3);
        var frames = new CanFrame[_store.Count];
        _store.Read(0, frames);
        var requests = frames.Where(f => f.Id == 0x7A0).Select(f => f.TimeNs / 1e6).ToArray();
        var replies = frames.Where(f => f is { Id: 0x7A8, IsTransmitted: true }).Select(f => f.TimeNs / 1e6).ToArray();
        Assert.All(requests.Zip(replies), p => Assert.InRange(p.Second - p.First, 19, 40));
    }

    [Fact]
    public void A_reply_that_would_trigger_itself_is_refused()
    {
        FrameFilter.TryParse("700-7FF", Databases, out var filter, out _);
        Assert.Throws<ArgumentException>(() => new ReplyRule(filter, CanFrame.Create(0x7A8, []), 0));
        Assert.Throws<ArgumentException>(() => new ReplyRule(FrameFilter.All, CanFrame.Create(0x7A8, []), 0));
    }

    private static Func<MeasurementScript> Compile(string source)
    {
        var (create, problems) = ScriptCompiler.Compile(source);
        Assert.True(create != null, string.Join("\n", problems));
        return create!;
    }

    private static (ScriptRunner Runner, List<string> Log) Run(Measurement measurement, Func<MeasurementScript> create)
    {
        var log = new List<string>();
        var runner = new ScriptRunner(measurement, Databases, create, t => { lock (log) log.Add(t); });
        runner.Start();
        return (runner, log);
    }

    [Fact]
    public void Script_reacts_to_frames_and_timers()
    {
        // Compiling takes longer than the traffic lasts, so it comes first.
        var script = Compile("""
            public class Test : MeasurementScript
            {
                int _ticks;
                public override void OnStart() { SetTimer("t", 50); Log("start"); }
                public override void OnTimer(string name)
                {
                    SendMessage("Motor_Status", ("Torque", 5), ("State", 2));
                    if (++_ticks == 5) { SetTimer("t", 0); Log("timer done"); }
                }
                public override void OnFrame(CanFrame frame, MessageDefinition? message)
                {
                    if (Signal("Motor_Status", "Torque") == 50) Log("torque 50 in " + message!.Name);
                }
                public override void OnStop() => Log("stop");
            }
            """);
        using var measurement = Start(i => CanFrame.Create(0x100, BitConverter.GetBytes((short)(i * 10))), 200, 100);
        var (runner, log) = Run(measurement, script);
        WaitFor(() => { lock (log) return log.Contains("timer done"); });
        Thread.Sleep(120);
        runner.Dispose();
        Assert.Null(runner.Failure);
        Assert.Equal(5, runner.Sent);
        Assert.Contains("torque 50 in Motor_Status", log);
        Assert.Equal(("start", "stop"), (log[0], log[^1]));
        var sent = Sent();
        Assert.Equal(5, sent.Length);
        Assert.Equal("Fault", Databases.Find(256u)!.Decode(sent[0]).Single(v => v.Signal.Name == "State").Text);
        Assert.InRange((sent[4].TimeNs - sent[0].TimeNs) / 1e6, 180, 240);
    }

    [Fact]
    public void Script_cannot_send_while_transmit_is_off()
    {
        using var measurement = Start(transmit: false);
        var (runner, log) = Run(measurement, Compile("public class T : MeasurementScript { public override void OnStart() { Send(0x10, 1); Send(0x10, 2); Log(\"done\"); } }"));
        WaitFor(() => { lock (log) return log.Contains("done"); });
        runner.Dispose();
        Assert.Equal(2, runner.Blocked);
        Assert.Empty(Sent());
    }

    [Fact]
    public void Script_errors_are_reported_and_do_not_end_the_measurement()
    {
        using var measurement = Start();
        var (runner, _) = Run(measurement, Compile("public class T : MeasurementScript { public override void OnStart() => SendMessage(\"Nothing\"); }"));
        WaitFor(() => runner.Failure != null);
        Assert.Contains("Nothing", runner.Failure!.Message);
        runner.Dispose();
        Assert.True(measurement.IsRunning);
    }

    [Theory]
    [InlineData("public class T : MeasurementScript { void X() { int a = \"\"; } }", 1)]
    [InlineData("public class T { }", 1)]
    [InlineData("", 1)]
    public void Compiler_problems_have_a_position(string source, int line)
    {
        var (create, problems) = ScriptCompiler.Compile(source);
        Assert.Null(create);
        Assert.Contains(problems, p => p.IsError && p.Line == line);
    }

    [Fact]
    public void Template_compiles()
    {
        var (create, problems) = ScriptCompiler.Compile(ScriptCompiler.Template);
        Assert.NotNull(create);
        Assert.Empty(problems);
    }
}
