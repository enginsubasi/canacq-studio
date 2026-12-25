using System.IO.Ports;

namespace CanAcq.Core.Device;

/// <summary>Serial access through System.IO.Ports, for systems other than Windows.</summary>
internal sealed class SystemSerialChannel : ISerialChannel
{
    private readonly SerialPort _port;
    private long _overruns;

    public SystemSerialChannel(string portName, int baudRate)
    {
        _port = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
        {
            ReadBufferSize = SerialLink.ReceiveBuffer,
            WriteBufferSize = SerialLink.TransmitBuffer,
            ReadTimeout = SerialLink.ReadTimeoutMs,
            WriteTimeout = SerialLink.WriteTimeoutMs,
        };
        _port.ErrorReceived += (_, e) =>
        {
            if (e.EventType is SerialError.RXOver or SerialError.Overrun) Interlocked.Increment(ref _overruns);
        };
    }

    public long Overruns => Interlocked.Read(ref _overruns);

    public int BytesWaiting
    {
        get
        {
            try { return _port.IsOpen ? _port.BytesToRead : 0; }
            catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException) { return 0; }
        }
    }

    public void Open()
    {
        // System.IO.Ports reports a missing device as denied access, which would look like a port in use.
        if (!File.Exists(_port.PortName)) throw new FileNotFoundException($"{_port.PortName} does not exist.");
        _port.Open();
        _port.DiscardInBuffer();
    }

    public int Read(byte[] buffer)
    {
        try { return _port.Read(buffer, 0, buffer.Length); }
        catch (TimeoutException) { return 0; }
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        try { _port.Write(bytes.ToArray(), 0, bytes.Length); }
        catch (TimeoutException e) { throw new IOException(SerialLink.WriteFailed, e); }
    }

    public void Dispose()
    {
        // Closing a port whose device was unplugged can throw; there is nothing left to release then.
        try { _port.Dispose(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
