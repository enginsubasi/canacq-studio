using System.Runtime.InteropServices;

namespace CanAcq.Core.Calibration;

/// <summary>
/// A key library supplied by the ECU's manufacturer, with the function defined by ASAM for XCP.
/// Loading it runs its code with the rights of the user.
/// </summary>
public sealed unsafe class SeedKeyLibrary : IDisposable
{
    private const string Function = "XCP_ComputeKeyFromSeed";
    private readonly nint _library;
    private readonly delegate* unmanaged[Cdecl]<byte, byte, byte*, byte*, byte*, uint> _compute;

    /// <exception cref="IOException">The file is no usable key library.</exception>
    public SeedKeyLibrary(string path)
    {
        try { _library = NativeLibrary.Load(path); }
        catch (BadImageFormatException) { throw new IOException($"{Path.GetFileName(path)} was built for another processor type. This application needs a {(Environment.Is64BitProcess ? 64 : 32)}-bit library."); }
        catch (DllNotFoundException e) { throw new IOException($"{Path.GetFileName(path)} could not be loaded: {e.Message}", e); }
        if (!NativeLibrary.TryGetExport(_library, Function, out var address))
        {
            NativeLibrary.Free(_library);
            throw new IOException($"{Path.GetFileName(path)} has no function {Function}.");
        }
        _compute = (delegate* unmanaged[Cdecl]<byte, byte, byte*, byte*, byte*, uint>)address;
    }

    public byte[] ComputeKey(byte resource, byte[] seed)
    {
        var key = new byte[255];
        byte length = 255;
        uint result;
        fixed (byte* s = seed, k = key) result = _compute(resource, (byte)seed.Length, s, &length, k);
        return result == 0 ? key[..length] : throw new XcpException($"The key library reported error {result}.");
    }

    public void Dispose() => NativeLibrary.Free(_library);
}
