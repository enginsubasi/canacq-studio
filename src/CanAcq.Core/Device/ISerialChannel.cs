namespace CanAcq.Core.Device;

/// <summary>Access to a serial port through one operating system interface.</summary>
internal interface ISerialChannel : IDisposable
{
    /// <summary>Receive errors reported by the driver that mean bytes were lost.</summary>
    long Overruns { get; }

    /// <summary>Received bytes that wait to be read. Zero if the port is not available.</summary>
    int BytesWaiting { get; }

    void Open();

    /// <summary>Returns as soon as data is available, or 0 after a short wait. Throws if the port is gone.</summary>
    int Read(byte[] buffer);

    void Write(ReadOnlySpan<byte> bytes);
}
