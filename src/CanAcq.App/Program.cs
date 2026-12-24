using Avalonia;
using CanAcq.Core.Device;

namespace CanAcq.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        ProcessTiming.KeepPrecise();
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
