using System.Runtime.InteropServices;

namespace CanAcq.Core.Device;

/// <summary>
/// Keeps capturing and periodic sending precise while the window is minimized or covered.
/// Windows 11 otherwise slows such processes down and ignores their timer resolution.
/// </summary>
public static partial class ProcessTiming
{
    private const int PowerThrottling = 4;
    private const uint ExecutionSpeed = 1, IgnoreTimerResolution = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version, ControlMask, StateMask;
    }

    /// <summary>Returns false if the system does not support this. Older systems do not need it.</summary>
    public static bool KeepPrecise()
    {
        if (!OperatingSystem.IsWindows()) return false;
        var state = new PowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed | IgnoreTimerResolution };
        if (SetProcessInformation(GetCurrentProcess(), PowerThrottling, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>())) return true;
        // Windows 10 knows only the first of the two settings.
        state.ControlMask = ExecutionSpeed;
        return SetProcessInformation(GetCurrentProcess(), PowerThrottling, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>());
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(nint process, int informationClass, ref PowerThrottlingState information, uint size);
}
