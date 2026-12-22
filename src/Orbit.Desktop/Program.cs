using Avalonia;

namespace Orbit.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(new MacOSPlatformOptions { DisableDefaultApplicationMenuItems = false })
            // The system's own font (San Francisco) on macOS; without this Avalonia takes Helvetica.
            .With(new Avalonia.Media.FontManagerOptions { DefaultFamilyName = OperatingSystem.IsMacOS() ? ".AppleSystemUIFont" : null })
            .LogToTrace();
}
