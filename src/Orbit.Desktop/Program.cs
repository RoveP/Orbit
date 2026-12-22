using Avalonia;

namespace Orbit.Desktop;

internal static class Program
{
    /// <summary>
    /// Starts Orbit. <c>--screenshot &lt;file.png&gt; [location] [--dark] [--size WxH]</c> renders the window off screen
    /// instead and saves it (location: a folder path, or tags:… / orbit:&lt;id&gt; as Orbit stores views).
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--screenshot", var file, .. var rest]) return Screenshot.Run(file, rest);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    // Also used by Avalonia's designer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
