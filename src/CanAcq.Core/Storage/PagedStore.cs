using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace CanAcq.Core.Storage;

/// <summary>
/// Append-only list kept in a file, so its size is limited by the disk and not by memory.
/// One writer and any number of readers may use it at the same time.
/// </summary>
public sealed class PagedStore<T> : IDisposable where T : unmanaged
{
    private const int PageItems = 4096;
    private const int CachedPages = 32;
    private static readonly int ItemSize = Unsafe.SizeOf<T>();

    private readonly SafeFileHandle _file;
    private readonly bool _deleteOnDispose;
    private readonly object _gate = new();
    private readonly Dictionary<long, LinkedListNode<(long Page, T[] Items)>> _cache = [];
    private readonly LinkedList<(long Page, T[] Items)> _recent = new();
    private T[] _tail = new T[PageItems];
    private int _tailCount;
    private int _tailFlushed;
    private long _fullPages;
    private bool _disposed;

    private PagedStore(string path, FileMode mode, bool deleteOnDispose)
    {
        Path = path;
        _deleteOnDispose = deleteOnDispose;
        _file = File.OpenHandle(path, mode, FileAccess.ReadWrite, FileShare.Read);
    }

    public string Path { get; }

    public long Count
    {
        get { lock (_gate) return _fullPages * PageItems + _tailCount; }
    }

    public static PagedStore<T> Create(string path, bool deleteOnDispose = true) =>
        new(path, FileMode.CreateNew, deleteOnDispose);

    /// <summary>Opens a file left by an earlier run. A partly written last item is ignored.</summary>
    public static PagedStore<T> Open(string path, bool deleteOnDispose = false)
    {
        var store = new PagedStore<T>(path, FileMode.Open, deleteOnDispose);
        var items = RandomAccess.GetLength(store._file) / ItemSize;
        store._fullPages = items / PageItems;
        store._tailCount = store._tailFlushed = (int)(items % PageItems);
        store.ReadFile(store._fullPages, store._tail.AsSpan(0, store._tailCount));
        return store;
    }

    public void Append(ReadOnlySpan<T> items)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            while (!items.IsEmpty)
            {
                var count = Math.Min(items.Length, PageItems - _tailCount);
                items[..count].CopyTo(_tail.AsSpan(_tailCount));
                _tailCount += count;
                items = items[count..];
                if (_tailCount < PageItems) continue;
                WriteTail();
                AddToCache(_fullPages, _tail);
                _fullPages++;
                _tail = new T[PageItems];
                _tailCount = _tailFlushed = 0;
            }
            Monitor.PulseAll(_gate);
        }
    }

    /// <summary>Waits until there are more items than a count, or for a time. Returns whether there are.</summary>
    public bool WaitForMore(long count, int milliseconds)
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (_fullPages * PageItems + _tailCount > count) return true;
            Monitor.Wait(_gate, milliseconds);
            return _fullPages * PageItems + _tailCount > count;
        }
    }

    /// <summary>Copies items starting at <paramref name="start"/> and returns how many were available.</summary>
    public int Read(long start, Span<T> destination)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var done = 0;
            while (done < destination.Length)
            {
                var page = (start + done) / PageItems;
                var offset = (int)((start + done) % PageItems);
                var isTail = page == _fullPages;
                if (page > _fullPages || (isTail && offset >= _tailCount)) break;
                var source = isTail ? _tail.AsSpan(offset, _tailCount - offset) : LoadPage(page).AsSpan(offset);
                var count = Math.Min(source.Length, destination.Length - done);
                source[..count].CopyTo(destination[done..]);
                done += count;
            }
            return done;
        }
    }

    public T this[long index]
    {
        get
        {
            T item = default;
            if (Read(index, new Span<T>(ref item)) == 0) throw new ArgumentOutOfRangeException(nameof(index));
            return item;
        }
    }

    /// <summary>Writes recent items to the file, limiting what a crash can lose.</summary>
    public void Flush()
    {
        lock (_gate)
        {
            if (!_disposed) WriteTail();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (!_deleteOnDispose) WriteTail();
            _disposed = true;
            _file.Dispose();
            _cache.Clear();
            _recent.Clear();
        }
        if (_deleteOnDispose) File.Delete(Path);
    }

    private void WriteTail()
    {
        if (_tailFlushed == _tailCount) return;
        var bytes = MemoryMarshal.AsBytes(_tail.AsSpan(_tailFlushed, _tailCount - _tailFlushed));
        RandomAccess.Write(_file, bytes, (_fullPages * PageItems + _tailFlushed) * ItemSize);
        _tailFlushed = _tailCount;
    }

    private T[] LoadPage(long page)
    {
        if (_cache.TryGetValue(page, out var node))
        {
            _recent.Remove(node);
            _recent.AddFirst(node);
            return node.Value.Items;
        }
        var items = new T[PageItems];
        ReadFile(page, items);
        AddToCache(page, items);
        return items;
    }

    private void AddToCache(long page, T[] items)
    {
        _cache[page] = _recent.AddFirst((page, items));
        if (_cache.Count <= CachedPages) return;
        _cache.Remove(_recent.Last!.Value.Page);
        _recent.RemoveLast();
    }

    private void ReadFile(long page, Span<T> destination)
    {
        var bytes = MemoryMarshal.AsBytes(destination);
        var position = page * PageItems * ItemSize;
        while (!bytes.IsEmpty)
        {
            var count = RandomAccess.Read(_file, bytes, position);
            if (count == 0) throw new EndOfStreamException($"'{Path}' is shorter than expected.");
            bytes = bytes[count..];
            position += count;
        }
    }
}
