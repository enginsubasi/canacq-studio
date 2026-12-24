using CanAcq.Core.Storage;

namespace CanAcq.Core.Tests;

public sealed class TempFolder : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("canacq-").FullName;
    private readonly List<IDisposable> _owned = [];

    public string File(string name) => Path.Combine(_path, name);

    public PagedStore<CanFrame> Store(params CanFrame[] frames)
    {
        var store = PagedStore<CanFrame>.Create(File(Path.GetRandomFileName()));
        store.Append(frames);
        _owned.Add(store);
        return store;
    }

    public void Dispose()
    {
        foreach (var item in _owned) item.Dispose();
        Directory.Delete(_path, recursive: true);
    }
}
