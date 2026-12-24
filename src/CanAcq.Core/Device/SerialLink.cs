using System.IO.Ports;

namespace CanAcq.Core.Device;

public sealed class SerialLink : IByteLink
{
    public const int DefaultBaudRate = 2_000_000;
    private const int ReceiveBuffer = 1 << 20;

    private readonly SerialPort _port;
    private long _overruns;

    public SerialLink(string portName, int baudRate = DefaultBaudRate)
    {
        _port = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
        {
            ReadBufferSize = ReceiveBuffer,
            WriteBufferSize = 1 << 14,
            ReadTimeout = 50,
            WriteTimeout = 500,
        };
        _port.ErrorReceived += (_, e) =>
        {
            if (e.EventType is SerialError.RXOver or SerialError.Overrun) Interlocked.Increment(ref _overruns);
        };
    }

    /// <summary>Baud rates the adapter can store, in the order of its power-on flash code.</summary>
    public static IReadOnlyList<int> SupportedBaudRates { get; } = [2_000_000, 1_228_800, 115_200, 38_400, 19_200, 9_600];

    public string Name => _port.PortName;

    /// <summary>
    /// The adapter needs about 60 ms. Frames sent earlier can stop it from transmitting until the next
    /// configuration, without any error; see docs/device/protocol.md.
    /// </summary>
    public TimeSpan SettleTime => TimeSpan.FromMilliseconds(250);

    public double NsPerByte => 10e9 / _port.BaudRate;
    public long Overruns => Interlocked.Read(ref _overruns);

    public double BufferLevel
    {
        get
        {
            try { return _port.IsOpen ? (double)_port.BytesToRead / ReceiveBuffer : 0; }
            catch (Exception e) when (e is IOException or InvalidOperationException or UnauthorizedAccessException) { return 0; }
        }
    }

    public static string[] GetPortNames() =>
        [.. SerialPort.GetPortNames().Distinct().OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal)];

    public void Open()
    {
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
        catch (TimeoutException e) { throw new IOException("The adapter does not accept data.", e); }
    }

    public void Dispose()
    {
        // Closing a port whose device was unplugged can throw; there is nothing left to release then.
        try { _port.Dispose(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
