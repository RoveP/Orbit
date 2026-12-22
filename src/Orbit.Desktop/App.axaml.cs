using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;
using Location = Orbit.Desktop.ViewModels.Location;
using Orbit.Desktop.Views;

namespace Orbit.Desktop;

public partial class App : Application
{
    public static TagStore Tags { get; private set; } = null!;
    public static IPlatformShell Shell { get; } = PlatformShell.Create();
    public static DesktopSettings Settings { get; private set; } = new();

    /// <summary>Open windows, oldest first.</summary>
    public static List<MainWindow> Windows { get; } = [];

    private static bool _quitting;
    private PosixSignalRegistration? _sigterm;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Tags = new TagStore();
        Settings = DesktopSettings.Load();
        TagCatalog.StartPolling();
        ApplyAccent();
        if (PlatformSettings is { } ps) ps.ColorValuesChanged += (_, _) => ApplyAccent();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            RestoreSession();
            // Cmd+Q / Quit from the Dock (macOS) or the last window closing: save the session first.
            desktop.ShutdownRequested += (_, _) => { SaveSession(); _quitting = true; };
            desktop.Exit += (_, _) => Tags.Dispose();
            // `kill` (and a logout on some systems) sends SIGTERM: save, then quit normally.
            try
            {
                _sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, ctx =>
                {
                    ctx.Cancel = true;
                    Dispatcher.UIThread.Post(() => { SaveSession(); _quitting = true; desktop.Shutdown(); });
                });
            }
            catch (PlatformNotSupportedException) { }
        }
        base.OnFrameworkInitializationCompleted();
    }

    // ---------- windows ----------

    /// <summary>Opens the windows that were open at the last quit, or one window at the Home page (or at ORBIT_START).</summary>
    private static void RestoreSession()
    {
        var start = Environment.GetEnvironmentVariable("ORBIT_START") is { Length: > 0 } s && Directory.Exists(s) ? s : null;
        var sessions = start == null ? Settings.Windows : [];
        foreach (var ws in sessions)
        {
            var vm = new WindowViewModel(ws);
            OpenWindow(vm, ws);
        }
        if (Windows.Count == 0) OpenWindow(new WindowViewModel(start: start != null ? Location.ForFolder(start) : null));
    }

    public static MainWindow OpenWindow(WindowViewModel vm, WindowSession? bounds = null, PixelPoint? at = null)
    {
        var w = new MainWindow(vm);
        if (bounds != null)
        {
            w.Width = Math.Max(640, bounds.Width);
            w.Height = Math.Max(400, bounds.Height);
            if (bounds.X is { } x && bounds.Y is { } y && OnSomeScreen(w, new PixelPoint(x, y)))
            {
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Position = new PixelPoint(x, y);
            }
            if (bounds.Maximized) w.WindowState = WindowState.Maximized;
        }
        else if (at is { } p)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Position = p;
        }
        else if (Windows.LastOrDefault() is { } last)
        {
            // Cascade new windows a little, as Finder does.
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Position = last.Position + new PixelPoint(28, 28);
            w.Width = last.Width;
            w.Height = last.Height;
        }
        Windows.Add(w);
        w.Closing += (_, _) =>
        {
            // Closing the last window ends the app (and its session); closing one of several only forgets that window.
            if (!_quitting && Windows.Count == 1) SaveSession();
        };
        w.Closed += (_, _) => Windows.Remove(w);
        w.Show();
        return w;
    }

    private static bool OnSomeScreen(Window w, PixelPoint p) =>
        w.Screens.All.Count == 0 || w.Screens.All.Any(s => s.WorkingArea.Contains(p + new PixelPoint(40, 10)));

    /// <summary>Cmd+N: a new window at the Home page.</summary>
    public static MainWindow OpenNewWindow(MainWindow? from = null) => OpenWindow(new WindowViewModel());

    /// <summary>A tab dragged out of a window, or "Move to new window": a new window holding it, near where it was dropped.</summary>
    public static MainWindow OpenTornOffWindow(MainWindow from, TabViewModel tab, Point dropInWindow)
    {
        var screen = from.PointToScreen(dropInWindow);
        var inside = dropInWindow.X >= 0 && dropInWindow.Y >= 0 && dropInWindow.X <= from.ClientSize.Width && dropInWindow.Y <= from.ClientSize.Height;
        PixelPoint? at = inside ? null : screen - new PixelPoint(120, 20);
        var w = OpenWindow(new WindowViewModel(tab: tab), at: at);
        w.Width = from.Width;
        w.Height = from.Height;
        if (at == null)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Position = from.Position + new PixelPoint(28, 28);
        }
        return w;
    }

    /// <summary>Saves open windows (tabs, panes, size, position) and the per-folder views.</summary>
    public static void SaveSession()
    {
        if (_quitting) return;
        if (Windows.Count > 0) Settings.Windows = Windows.Select(w => w.ToSession()).ToList();
        Settings.Save();
    }

    /// <summary>
    /// Follows the OS accent color (System Settings → Appearance on macOS, Personalization → Colors on Windows).
    /// The Fluent theme already reads it; this also feeds our own "OrbitAccent" brushes.
    /// </summary>
    private void ApplyAccent()
    {
        var accent = PlatformSettings?.GetColorValues().AccentColor1 ?? Color.Parse("#3E63DD");
        if (accent.A == 0) accent = Color.Parse("#3E63DD");
        Resources["OrbitAccentColor"] = accent;
        Resources["OrbitAccentBrush"] = new SolidColorBrush(accent);
        Resources["OrbitAccentSoftBrush"] = new SolidColorBrush(accent, 0.22);
    }
}
