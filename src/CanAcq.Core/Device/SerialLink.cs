using System.IO.Ports;

namespace CanAcq.Core.Device;

public sealed class SerialLink : IByteLink
{
    public const int DefaultBaudRate = 2_000_000;
    internal const int ReceiveBuffer = 1 << 20;
    internal const int TransmitBuffer = 1 << 14;
    internal const int ReadTimeoutMs = 50;
    internal const int WriteTimeoutMs = 500;
    internal const string WriteFailed = "The adapter does not accept data.";

    private readonly ISerialChannel _channel;
    private readonly int _baudRate;

    public SerialLink(string portName, int baudRate = DefaultBaudRate)
    {
        ArgumentException.ThrowIfNullOrEmpty(portName);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(baudRate);
        Name = portName;
        _baudRate = baudRate;
        _channel = OperatingSystem.IsWindows()
            ? new WindowsSerialChannel(portName, baudRate)
            : new SystemSerialChannel(portName, baudRate);
    }

    /// <summary>Baud rates the adapter can store, in the order of its power-on flash code.</summary>
    public static IReadOnlyList<int> SupportedBaudRates { get; } = [2_000_000, 1_228_800, 115_200, 38_400, 19_200, 9_600];

    public string Name { get; }

    /// <summary>
    /// The adapter needs about 60 ms. Frames sent earlier can stop it from transmitting until the next
    /// configuration, without any error; see docs/device/protocol.md.
    /// </summary>
    public TimeSpan SettleTime => TimeSpan.FromMilliseconds(250);

    public double NsPerByte => 10e9 / _baudRate;
    public long Overruns => _channel.Overruns;
    public double BufferLevel => (double)_channel.BytesWaiting / ReceiveBuffer;

    public static string[] GetPortNames() =>
        [.. SerialPort.GetPortNames().Distinct().OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal)];

    public void Open() => _channel.Open();
    public int Read(byte[] buffer) => _channel.Read(buffer);
    public void Write(ReadOnlySpan<byte> bytes) => _channel.Write(bytes);
    public void Dispose() => _channel.Dispose();
}
