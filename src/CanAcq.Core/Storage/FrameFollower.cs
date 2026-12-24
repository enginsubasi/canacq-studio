namespace CanAcq.Core.Storage;

/// <summary>Processes every frame of a store in order on a background thread and keeps up as the store grows.</summary>
public abstract class FrameFollower : IDisposable
{
    private readonly PagedStore<CanFrame> _frames;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stop = new();
    private volatile bool _completing;
    private long _position;

    protected FrameFollower(PagedStore<CanFrame> frames, long start = 0)
    {
        _frames = frames;
        _position = start;
        _thread = new Thread(Run) { IsBackground = true, Name = GetType().Name };
    }

    /// <summary>Frames processed so far.</summary>
    public long Position => Interlocked.Read(ref _position);

    public long Backlog => Math.Max(0, _frames.Count - Position);

    public Exception? Failure { get; private set; }

    public void Start() => _thread.Start();

    /// <summary>Waits until the frames stored at the time of the call are processed.</summary>
    public bool WaitUntilCaughtUp(TimeSpan timeout)
    {
        var target = _frames.Count;
        return SpinWait.SpinUntil(() => Position >= target || Failure != null, timeout) && Failure == null;
    }

    /// <summary>Processes everything already stored, then stops. Use this when no frame may be skipped.</summary>
    public void Complete()
    {
        _completing = true;
        if (_thread.IsAlive) _thread.Join();
    }

    public void Dispose()
    {
        _stop.Set();
        if (_thread.IsAlive) _thread.Join();
        OnStopped();
        GC.SuppressFinalize(this);
    }

    /// <summary>True for followers that answer frames. Others are woken less often, which saves work.</summary>
    protected virtual bool ReactsImmediately => false;

    protected abstract void Process(ReadOnlySpan<CanFrame> frames);

    /// <summary>Called when there is nothing new to process.</summary>
    protected virtual void OnIdle() { }

    protected virtual void OnStopped() { }

    private void Run()
    {
        var buffer = new CanFrame[4096];
        try
        {
            while (!_stop.IsSet)
            {
                var count = _frames.Read(_position, buffer);
                if (count == 0)
                {
                    if (_completing) return;
                    OnIdle();
                    if (ReactsImmediately) _frames.WaitForMore(_position, 5);
                    else _stop.Wait(15);
                    continue;
                }
                Process(buffer.AsSpan(0, count));
                Interlocked.Add(ref _position, count);
            }
        }
        catch (ObjectDisposedException) { }
        catch (Exception e)
        {
            Failure = e;
        }
    }
}
