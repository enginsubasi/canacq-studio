namespace CanAcq.Core.Device;

/// <summary>A byte connection to an adapter. Reads come from one thread; writes may come from another.</summary>
public interface IByteLink : IDisposable
{
    string Name { get; }

    /// <summary>Time one byte takes on the wire, used to correct timestamps.</summary>
    double NsPerByte { get; }

    /// <summary>Receive overruns reported by the operating system or driver.</summary>
    long Overruns { get; }

    /// <summary>How full the receive buffer is, from 0 to 1.</summary>
    double BufferLevel { get; }

    /// <summary>How long the device must be left alone after a configuration command.</summary>
    TimeSpan SettleTime { get; }

    void Open();

    /// <summary>Waits briefly for data. Returns 0 if none arrived. Throws if the link is gone.</summary>
    int Read(byte[] buffer);

    void Write(ReadOnlySpan<byte> bytes);
}
