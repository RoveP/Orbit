using Avalonia;
using Orbit.Desktop.Services.Platform;

namespace Orbit.Desktop;

internal static class Program
{
    /// <summary>The arguments Orbit was started with (folders to open, <c>--background</c>).</summary>
    internal static string[] StartArgs { get; private set; } = [];

    /// <summary>Asks the running Orbit to close its windows and exit (the installer uses it before updating).</summary>
    internal const string QuitArgument = "--quit";

    /// <summary>
    /// Starts Orbit. Folders given open in windows; <c>--background</c> starts with no window (at sign-in);
    /// <c>--quit</c> closes a running Orbit. If Orbit is already running, it gets the arguments instead and this exits.
    /// <c>--screenshot &lt;file.png&gt; [location] [--dark] [--size WxH]</c> renders the window off screen instead and
    /// saves it (location: a folder path, or tags:… / orbit:&lt;id&gt; as Orbit stores views).
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--screenshot", var file, .. var rest]) return Screenshot.Run(file, rest);
        if (args is [RelinkArgument]) return Relink();
        if (SingleInstance.TryHandOff(args)) return 0; // the running Orbit opens them
        if (args.Contains(QuitArgument)) return 0;      // nothing running to quit
        StartArgs = args;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        return 0;
    }

    /// <summary>The installer runs this after copying a new Orbit in: settings that name Orbit's program follow it.</summary>
    internal const string RelinkArgument = "--relink";

    /// <summary>
    /// Points "open folders in Orbit" and "start at sign-in" at this copy, if they were on (for an earlier install, or
    /// the old Windows-only Orbit). Exit code 0 when folders open in Orbit, 1 when they don't.
    /// </summary>
    private static int Relink()
    {
        try
        {
            if (StartAtLogin.Get()) StartAtLogin.Set(true);
            if (!DefaultExplorer.IsDefault) return 1;
            DefaultExplorer.Set();
            return 0;
        }
        catch { return 1; }
    }

    // Also used by Avalonia's designer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // Windows: draw into the window's own surface, as WPF did, so the caption buttons DWM draws over the
            // see-through tab row show (a DirectComposition surface covers them).
            .With(new Win32PlatformOptions { CompositionMode = [Win32CompositionMode.RedirectionSurface] })
            .WithInterFont()
            .LogToTrace();
}
