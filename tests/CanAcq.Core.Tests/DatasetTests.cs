using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;
using CanAcq.Core.Device;
using CanAcq.Core.Storage;

namespace CanAcq.Core.Tests;

public sealed class DatasetTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private string Folder => _temp.File("sessions");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Removes_all_its_files()
    {
        using (var dataset = Dataset.Create(Folder, "Test", 500_000, null))
        {
            FrameFilter.TryParse("100", DatabaseSet.Empty, out var filter, out _);
            dataset.SetFilter(filter);
            dataset.SetFilter(filter);
            Assert.Empty(Dataset.FindInterrupted(Folder));
        }
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public void Recovers_an_interrupted_session()
    {
        // A store that is not deleted stands in for a crashed process.
        Directory.CreateDirectory(Folder);
        var path = Path.Combine(Folder, "x.frames");
        using (var store = PagedStore<CanFrame>.Create(path, deleteOnDispose: false))
            store.Append([CanFrame.Create(1, [1]), CanFrame.Create(2, [2])]);
        Assert.Equal([path], Dataset.FindInterrupted(Folder));
        using (var dataset = Dataset.Recover(path))
        {
            Assert.Equal(2, dataset.Frames.Count);
            Assert.Equal("Recovered measurement", dataset.Name);
        }
        Assert.Empty(Directory.GetFiles(Folder));
    }

    [Fact]
    public void Sample_database_describes_the_demo_traffic()
    {
        var databases = new DatabaseSet([CanDatabase.Load(SamplePath)]);
        Assert.Empty(databases.Databases[0].Warnings);
        var values = Enumerable.Range(0, 27_000).Select(i => DemoTraffic.Generate(i, i / DemoTraffic.TypicalRate))
            .SelectMany(f => databases.Find(f)?.Decode(f) ?? []).ToLookup(v => v.Signal.Name, v => v.Physical);
        foreach (var signal in databases.Messages.Where(m => m.Name != "Bench_Request").SelectMany(m => m.Signals))
            Assert.All(values[signal.Name], v => Assert.InRange(v, signal.Minimum - 1, signal.Maximum + 1));
        Assert.InRange(values["VehicleSpeed"].Max(), 60, 95);
        Assert.InRange(values["PackVoltage"].Min(), 360, 396);
    }

    internal static string SamplePath
    {
        get
        {
            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            while (folder != null && !Directory.Exists(Path.Combine(folder.FullName, "samples"))) folder = folder.Parent;
            return Path.Combine(folder!.FullName, "samples", "EV_sample.dbc");
        }
    }
}
