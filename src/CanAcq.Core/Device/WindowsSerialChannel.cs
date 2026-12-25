using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace CanAcq.Core.Device;

/// <summary>
/// Serial access through the Windows API. System.IO.Ports handles every driver event on a second thread,
/// which costs more processor time than the reading itself when the adapter delivers thousands of small blocks per second.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed unsafe partial class WindowsSerialChannel(string portName, int baudRate) : ISerialChannel
{
    private const uint GenericReadWrite = 0xC0000000, OpenExisting = 3, FileFlagOverlapped = 0x40000000;
    private const uint PurgeAll = 0x0F; // abort and clear, both directions
    private const uint Binary = 1; // the only flag set: no parity check, no flow control, DTR and RTS off
    private const uint ReceiveOverflow = 0x1, HardwareOverrun = 0x2;
    private const int FileNotFound = 2, PathNotFound = 3, AccessDenied = 5, IoPending = 997;

    /// <summary>How often the driver is asked for lost bytes while reading.</summary>
    private static readonly long StatusInterval = Stopwatch.Frequency / 50;

    private readonly Lock _readGate = new();
    private readonly Lock _writeGate = new();
    private readonly Lock _statusGate = new();
    private readonly ManualResetEvent _readDone = new(false);
    private readonly ManualResetEvent _writeDone = new(false);
    private SafeFileHandle? _handle;
    private long _nextStatus;
    private long _overruns;

    public long Overruns => Interlocked.Read(ref _overruns);

    public int BytesWaiting => TryGetStatus(out var waiting) ? waiting : 0;

    public void Open()
    {
        if (_handle != null) throw new InvalidOperationException("The port is already open.");
        // The prefix is needed for COM10 and above and works for all ports.
        var handle = CreateFile(@"\\.\" + portName, GenericReadWrite, 0, 0, OpenExisting, FileFlagOverlapped, 0);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw error switch
            {
                AccessDenied => new UnauthorizedAccessException($"Access to {portName} is denied."),
                FileNotFound or PathNotFound => new FileNotFoundException($"{portName} does not exist."),
                _ => Failure($"{portName} cannot be opened", error),
            };
        }
        try { Configure(handle); }
        catch
        {
            handle.Dispose();
            throw;
        }
        _handle = handle;
    }

    public int Read(byte[] buffer)
    {
        lock (_readGate)
        {
            var handle = OpenHandle();
            if (Stopwatch.GetTimestamp() >= _nextStatus)
            {
                // This also notices an unplugged adapter if its driver lets reads time out normally.
                if (!TryGetStatus(out _)) throw Failure($"{portName} is not available", Marshal.GetLastPInvokeError());
                _nextStatus = Stopwatch.GetTimestamp() + StatusInterval;
            }
            fixed (byte* data = buffer)
            {
                var operation = new NativeOverlapped { EventHandle = _readDone.SafeWaitHandle.DangerousGetHandle() };
                return Finish(handle, ReadFile(handle, data, (uint)buffer.Length, null, &operation), &operation, "read");
            }
        }
    }

    public void Write(ReadOnlySpan<byte> bytes)
    {
        lock (_writeGate)
        {
            var handle = OpenHandle();
            fixed (byte* data = bytes)
            {
                var operation = new NativeOverlapped { EventHandle = _writeDone.SafeWaitHandle.DangerousGetHandle() };
                var written = Finish(handle, WriteFile(handle, data, (uint)bytes.Length, null, &operation), &operation, "write");
                if (written < bytes.Length) throw new IOException(SerialLink.WriteFailed);
            }
        }
    }

    public void Dispose()
    {
        // Waits for a running read or write. Both are limited by their timeouts.
        lock (_readGate)
            lock (_writeGate)
            {
                _handle?.Dispose();
                _readDone.Dispose();
                _writeDone.Dispose();
            }
    }

    private SafeFileHandle OpenHandle()
    {
        ObjectDisposedException.ThrowIf(_handle is { IsClosed: true }, this);
        return _handle ?? throw new InvalidOperationException("The port is not open.");
    }

    private void Configure(SafeFileHandle handle)
    {
        var state = new DeviceControlBlock { Length = (uint)sizeof(DeviceControlBlock) };
        Check(GetCommState(handle, ref state));
        state.BaudRate = (uint)baudRate;
        state.Flags = Binary;
        state.ByteSize = 8;
        state.Parity = 0;
        state.StopBits = 0; // one stop bit
        Check(SetCommState(handle, ref state));
        Check(SetupComm(handle, SerialLink.ReceiveBuffer, SerialLink.TransmitBuffer));
        // This combination returns what is there at once, and otherwise waits for the first byte only.
        var timeouts = new Timeouts
        {
            ReadInterval = uint.MaxValue, ReadMultiplier = uint.MaxValue, ReadConstant = SerialLink.ReadTimeoutMs,
            WriteConstant = SerialLink.WriteTimeoutMs,
        };
        Check(SetCommTimeouts(handle, ref timeouts));
        Check(PurgeComm(handle, PurgeAll));

        void Check(bool succeeded)
        {
            if (!succeeded) throw Failure($"{portName} cannot be configured", Marshal.GetLastPInvokeError());
        }
    }

    /// <summary>Waits until the operation is complete, so its memory is free again when this returns or throws.</summary>
    private int Finish(SafeFileHandle handle, bool started, NativeOverlapped* operation, string action)
    {
        if (!started && Marshal.GetLastPInvokeError() is var error and not IoPending)
            throw Failure($"{portName} cannot {action}", error);
        if (!GetOverlappedResult(handle, operation, out var count, true))
            throw Failure($"{portName} cannot {action}", Marshal.GetLastPInvokeError());
        return (int)count;
    }

    /// <summary>Asking the driver also clears its error flags, so every caller must count them.</summary>
    private bool TryGetStatus(out int waiting)
    {
        waiting = 0;
        if (_handle is not { IsClosed: false } handle) return false;
        lock (_statusGate)
        {
            try
            {
                if (!ClearCommError(handle, out var errors, out var status)) return false;
                if ((errors & (ReceiveOverflow | HardwareOverrun)) != 0) Interlocked.Increment(ref _overruns);
                waiting = (int)status.InQueue;
                return true;
            }
            catch (ObjectDisposedException) { return false; } // closed by another thread just now
        }
    }

    private static IOException Failure(string what, int error) =>
        new($"{what}: {new Win32Exception(error).Message}", unchecked((int)0x80070000) | error);

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceControlBlock
    {
        public uint Length, BaudRate, Flags;
        public ushort Reserved, XonLimit, XoffLimit;
        public byte ByteSize, Parity, StopBits, XonChar, XoffChar, ErrorChar, EofChar, EventChar;
        public ushort Reserved1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timeouts
    {
        public uint ReadInterval, ReadMultiplier, ReadConstant, WriteMultiplier, WriteConstant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public uint Flags, InQueue, OutQueue;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadFile(SafeFileHandle handle, byte* data, uint length, uint* count, NativeOverlapped* operation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WriteFile(SafeFileHandle handle, byte* data, uint length, uint* count, NativeOverlapped* operation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetOverlappedResult(SafeFileHandle handle, NativeOverlapped* operation, out uint count, [MarshalAs(UnmanagedType.Bool)] bool wait);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCommState(SafeFileHandle handle, ref DeviceControlBlock state);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCommState(SafeFileHandle handle, ref DeviceControlBlock state);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetupComm(SafeFileHandle handle, uint receive, uint transmit);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCommTimeouts(SafeFileHandle handle, ref Timeouts timeouts);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PurgeComm(SafeFileHandle handle, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClearCommError(SafeFileHandle handle, out uint errors, out Status status);
}
