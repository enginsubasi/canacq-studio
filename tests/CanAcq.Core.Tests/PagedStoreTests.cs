using CanAcq.Core.Storage;

namespace CanAcq.Core.Tests;

public sealed class PagedStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void Reads_back_more_items_than_the_cache_holds()
    {
        using var store = PagedStore<int>.Create(_path);
        const int total = 500_000;
        var next = 0;
        foreach (var size in Enumerable.Repeat(new[] { 1, 7, 4096, 5000, 896 }, 50).SelectMany(x => x))
        {
            store.Append(Enumerable.Range(next, size).ToArray());
            next += size;
        }
        Assert.True(next >= total);
        Assert.Equal(next, store.Count);
        var random = new Random(1);
        var buffer = new int[300];
        for (var i = 0; i < 2000; i++)
        {
            var start = random.Next(next - buffer.Length);
            Assert.Equal(buffer.Length, store.Read(start, buffer));
            Assert.Equal(start, buffer[0]);
            Assert.Equal(start + buffer.Length - 1, buffer[^1]);
        }
        Assert.Equal(5, store.Read(next - 5, buffer));
        Assert.Equal(0, store.Read(next, buffer));
        Assert.Throws<ArgumentOutOfRangeException>(() => store[next]);
    }

    [Fact]
    public void Recovers_items_from_a_leftover_file_with_a_torn_end()
    {
        using (var store = PagedStore<long>.Create(_path, deleteOnDispose: false))
            store.Append(Enumerable.Range(0, 10_000).Select(i => (long)i).ToArray());
        using (var file = File.Open(_path, FileMode.Append)) file.Write([1, 2, 3]);

        using var reopened = PagedStore<long>.Open(_path);
        Assert.Equal(10_000, reopened.Count);
        reopened.Append([10_000]);
        Assert.Equal(9_999, reopened[9_999]);
        Assert.Equal(10_000, reopened[10_000]);
    }

    [Fact]
    public void Flushed_items_survive_without_dispose()
    {
        var store = PagedStore<long>.Create(_path, deleteOnDispose: false);
        store.Append([1, 2, 3]);
        store.Flush();
        Assert.Equal(24, new FileInfo(_path).Length);
        store.Dispose();
    }

    [Fact]
    public void Deletes_its_file_when_asked()
    {
        PagedStore<int>.Create(_path).Dispose();
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public async Task Readers_see_only_complete_items_while_writing()
    {
        using var store = PagedStore<long>.Create(_path);
        var writer = Task.Run(() =>
        {
            for (long i = 0; i < 300_000; i += 10)
                store.Append([i, i + 1, i + 2, i + 3, i + 4, i + 5, i + 6, i + 7, i + 8, i + 9]);
        });
        var buffer = new long[100];
        while (!writer.IsCompleted)
        {
            var start = Math.Max(0, store.Count - 50);
            var count = store.Read(start, buffer);
            for (var i = 0; i < count; i++) Assert.Equal(start + i, buffer[i]);
        }
        await writer;
    }
}
