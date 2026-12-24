using System.Reflection;
using System.Runtime.Loader;
using CanAcq.Core.Databases;
using CanAcq.Core.Device;
using CanAcq.Core.Storage;
using CanAcq.Core.Transmit;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace CanAcq.Core.Automation;

public sealed record ScriptProblem(int Line, int Column, string Message, bool IsError)
{
    public override string ToString() => $"Line {Line}, column {Column}: {Message}";
}

/// <summary>Compiles user scripts. Compiling runs nothing.</summary>
public static class ScriptCompiler
{
    private const string Usings =
        "global using System; global using System.Collections.Generic; global using System.Linq; global using CanAcq.Core; global using CanAcq.Core.Automation; global using CanAcq.Core.Databases;";

    public const string Template = """
        // Sends a request every 100 ms and reports high torque.
        public class MyScript : MeasurementScript
        {
            public override void OnStart()
            {
                SetTimer("request", 100);
            }

            public override void OnTimer(string name)
            {
                SendMessage("Bench_Request", ("RequestCode", 1));
            }

            public override void OnFrame(CanFrame frame, MessageDefinition? message)
            {
                if (message?.Name == "Motor_Status" && Signal("Motor_Status", "MotorTorque") > 200)
                    Log($"{Time:F3} s: torque is high");
            }
        }
        """;

    public static (Func<MeasurementScript>? Create, IReadOnlyList<ScriptProblem> Problems) Compile(string source)
    {
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        var tree = CSharpSyntaxTree.ParseText(SourceText.From(source), options, "script.cs");
        var platform = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(p => Path.GetFileName(p) is var n && (n.StartsWith("System.", StringComparison.Ordinal) || n is "netstandard.dll" or "mscorlib.dll"));
        var compilation = CSharpCompilation.Create("CanAcqScript",
            [tree, CSharpSyntaxTree.ParseText(Usings, options)],
            platform.Append(typeof(MeasurementScript).Assembly.Location).Distinct().Select(p => MetadataReference.CreateFromFile(p)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable));

        using var image = new MemoryStream();
        var result = compilation.Emit(image);
        var problems = result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning && d.Location.SourceTree == tree || d.Severity == DiagnosticSeverity.Error)
            .Select(d => { var at = d.Location.GetLineSpan().StartLinePosition; return new ScriptProblem(at.Line + 1, at.Character + 1, d.GetMessage(), d.Severity == DiagnosticSeverity.Error); }).ToList();
        if (!result.Success) return (null, problems);

        image.Position = 0;
        var assembly = new ScriptContext().LoadFromStream(image);
        var types = assembly.GetTypes().Where(t => !t.IsAbstract && t.IsSubclassOf(typeof(MeasurementScript)) && t.GetConstructor(Type.EmptyTypes) != null).ToList();
        if (types.Count != 1)
        {
            problems.Add(new ScriptProblem(1, 1, "The script must contain exactly one public class derived from MeasurementScript.", true));
            return (null, problems);
        }
        return (() => (MeasurementScript)Activator.CreateInstance(types[0])!, problems);
    }

    private sealed class ScriptContext() : AssemblyLoadContext("Script", isCollectible: true)
    {
        // Shared types must come from the application, not from a second copy.
        protected override Assembly? Load(AssemblyName name) => null;
    }
}

/// <summary>Runs a script against a measurement on its own thread.</summary>
public sealed class ScriptRunner : FrameFollower, IScriptHost
{
    private readonly Measurement _measurement;
    private readonly Func<MeasurementScript> _create;
    private readonly Action<string> _log;
    private readonly Pacer _pacer = new();
    private MeasurementScript? _script;
    private long _sent;

    public ScriptRunner(Measurement measurement, DatabaseSet databases, Func<MeasurementScript> create, Action<string> log)
        : base(measurement.Frames, measurement.Frames.Count)
    {
        (_measurement, Databases, _create, _log) = (measurement, databases, create, log);
    }

    public DatabaseSet Databases { get; }
    public long Sent => Interlocked.Read(ref _sent);

    /// <summary>Frames not sent because transmitting was off.</summary>
    public long Blocked { get; private set; }

    protected override bool ReactsImmediately => true;

    void IScriptHost.Send(CanFrame frame)
    {
        if (!_measurement.TransmitEnabled)
        {
            if (Blocked++ == 0) _log("Frames are not sent while Transmit is off.");
            return;
        }
        _pacer.WaitForSlot(0);
        _measurement.Send(frame);
        Interlocked.Increment(ref _sent);
    }

    void IScriptHost.Log(string text) => _log(text);

    protected override void Process(ReadOnlySpan<CanFrame> frames)
    {
        var script = Script();
        foreach (ref readonly var frame in frames)
        {
            script.Advance(frame.Seconds);
            if (!frame.IsTransmitted && !frame.IsError) script.Receive(frame);
        }
    }

    protected override void OnIdle() => Script().Advance(_measurement.ElapsedNs / 1e9);

    protected override void OnStopped()
    {
        try { if (Failure == null) _script?.OnStop(); }
        catch (Exception e) { _log($"OnStop failed: {e.Message}"); }
        _pacer.Dispose();
    }

    private MeasurementScript Script()
    {
        if (_script != null) return _script;
        var script = _create();
        script.Attach(this);
        script.Advance(_measurement.ElapsedNs / 1e9);
        script.OnStart();
        return _script = script;
    }
}
