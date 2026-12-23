using System.IO.Pipes;
using System.Windows;
using System.Windows.Threading;
using Orbit.Core;
using Orbit.Services;

namespace Orbit;

public partial class App : Application
{
    /// <summary>Testing a second, separate Orbit next to the real one: ORBIT_INSTANCE gives it its own names.</summary>
    private static readonly string InstanceSuffix = Environment.GetEnvironmentVariable("ORBIT_INSTANCE") is { Length: > 0 } x ? "." + x : "";
    private static readonly string PipeName = "Orbit.Open.v1" + InstanceSuffix;
    internal static readonly string MutexName = "Orbit.SingleInstance." + Environment.UserName + InstanceSuffix;
    private Mutex? _instanceMutex;

    public static TagStore Tags { get; private set; } = null!;
    public static EverythingClient? Everything { get; private set; }
    public static AppSettings Settings { get; private set; } = null!;

    /// <summary>Screenshot/self-test runs: never hand off to (or save over) the user's real instance and settings.</summary>
    public static bool IsTestRun =>
        Environment.GetEnvironmentVariable("ORBIT_SCREENSHOT") is { Length: > 0 } ||
        Environment.GetEnvironmentVariable("ORBIT_SELFTEST") is { Length: > 0 } ||
        Environment.GetEnvironmentVariable("ORBIT_STARTUPLOG") is { Length: > 0 };

    private static readonly List<string> StartupMarks = [];

    /// <summary>Startup timing (only with ORBIT_STARTUPLOG): milliseconds since the process started.</summary>
    public static void Mark(string what)
    {
        if (Environment.GetEnvironmentVariable("ORBIT_STARTUPLOG") is not { Length: > 0 } file) return;
        var ms = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds;
        StartupMarks.Add($"{ms,7:0} ms  {what}");
        if (what == "first folder listed") { File.WriteAllLines(file, StartupMarks); Current.Dispatcher.BeginInvoke(() => Current.Shutdown()); }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Contains("--relink-default-explorer"))
        {
            // install.ps1, after an update: keep "open folders in Orbit" working if the user had turned it on.
            var relinked = Services.DefaultExplorer.Relink();
            Shutdown(relinked ? 0 : 1);
            return;
        }
        if (e.Args.Contains("--make-default-explorer"))
        {
            // The installer, when "Open folders in Orbit" was ticked.
            try { Services.DefaultExplorer.MakeDefault(); Shutdown(0); } catch { Shutdown(1); }
            return;
        }
        if (e.Args.Contains("--restore-default-explorer"))
        {
            // The uninstaller: folders open in Windows Explorer again, if they were opening in this copy of Orbit.
            Shutdown(Services.DefaultExplorer.RestoreIfHere() ? 0 : 1);
            return;
        }
        if (e.Args.Contains("--quit"))
        {
            // install.ps1, before an update: ask the running Orbit (if any) to close its windows and exit.
            Send("Q|");
            Shutdown();
            return;
        }
        var background = e.Args.Contains("--background");
        var target = e.Args.FirstOrDefault(a => !a.StartsWith("--"));
        var newWindow = e.Args.Contains("--new-window");

        // Single instance: hand the folder to the running window as a new tab.
        _instanceMutex = new Mutex(true, MutexName, out var first);
        if (!first && !IsTestRun && (background || SendToRunningInstance(target ?? "", newWindow))) { Shutdown(); return; }

        // Stay running after the last window closes (like Explorer), so the next window opens instantly. Test runs end as before.
        ShutdownMode = IsTestRun ? ShutdownMode.OnLastWindowClose : ShutdownMode.OnExplicitShutdown;

        Mark("OnStartup");
        DispatcherUnhandledException += OnUnhandled;
        Settings = AppSettings.Load();
        Mark("settings loaded");
        Tags = new TagStore();
        Mark("tag database opened");
        // Always make the client: it finds Everything on each query, so it keeps working when Everything starts (or
        // restarts) after Orbit, e.g. when both start at sign-in. Searches start Everything themselves if needed.
        try { Everything = new EverythingClient(); } catch { Everything = null; }
        Mark("Everything connected");

        // Load the shared folder icon here on the UI thread, before any folder is listed in the background.
        Services.Shell.GetIcon(Environment.SystemDirectory, isDirectory: true);
        Mark("folder icon loaded");
        base.OnStartup(e);
        AppEvents.Start();
        if (first && !IsTestRun) ListenForOtherInstances();
        if (!IsTestRun)
            Dispatcher.BeginInvoke(() => { Background.ShowTrayIcon(); Background.FixStartPath(); }, DispatcherPriority.ApplicationIdle);
        // Folder rules: watch their folders, and catch up on what arrived while Orbit wasn't running.
        Dispatcher.BeginInvoke(Services.Rules.Start, DispatcherPriority.ApplicationIdle);
        Dispatcher.BeginInvoke(Services.Tidy.Soon, DispatcherPriority.ApplicationIdle); // files deleted while Orbit wasn't running
        if (background) return; // started at sign-in: wait quietly for the first folder
        var win = OpenWindow(target, restoreSession: target == null);
        Mark("window shown");
        win.ContentRendered += (_, _) => Mark("window drawn");
        if (Environment.GetEnvironmentVariable("ORBIT_SCREENSHOT") is { Length: > 0 } shot) TestHooks.Run(win, shot);
        if (Environment.GetEnvironmentVariable("ORBIT_SELFTEST") is { Length: > 0 } report) TestHooks.SelfTest(win, report);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Everything?.Dispose();
        Tags?.Dispose();
        base.OnExit(e);
    }

    /// <summary>Opens a new explorer window. All windows share the tag store and change notifications.</summary>
    public static MainWindow OpenWindow(string? path, bool restoreSession = false)
    {
        Mark("window: making sidebar");
        var win = new MainWindow(path, restoreSession);
        Mark("window: constructed");
        Current.MainWindow ??= win;
        win.Show();
        return win;
    }

    /// <summary>The window the user used most recently, for folders opened from outside the app.</summary>
    public static MainWindow? LastActiveWindow =>
        Current.Windows.OfType<MainWindow>().OrderByDescending(w => w.LastActivated).FirstOrDefault();

    internal static bool SendToRunningInstance(string path, bool newWindow) =>
        Send((newWindow ? "1" : "0") + "|" + (path.Length == 0 ? "" : Path.GetFullPath(path)));

    internal static bool Send(string line)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1500);
            using var w = new StreamWriter(client);
            w.WriteLine(line);
            return true;
        }
        catch { return false; }
    }

    private void ListenForOtherInstances()
    {
        var thread = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var server = new NamedPipeServerStream(PipeName, PipeDirection.In);
                    server.WaitForConnection();
                    using var r = new StreamReader(server);
                    var line = r.ReadLine() ?? "0|";
                    var newWin = line.StartsWith("1|");
                    var path = line.Length > 2 ? line[2..] : "";
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (line.StartsWith("Q|")) { Background.Quit(); return; }
                        var target = newWin ? null : LastActiveWindow;
                        // No window open (Orbit was waiting in the background): an empty request brings back the last session.
                        if (target == null) OpenWindow(path.Length == 0 ? null : path, restoreSession: path.Length == 0 && LastActiveWindow == null).Activate();
                        else target.OpenFromOutside(path);
                    });
                }
                catch { Thread.Sleep(500); }
            }
        }) { IsBackground = true, Name = "Instance pipe" };
        thread.Start();
    }

    /// <summary>Where unexpected errors are written, with their details (test runs never use the real data folder).</summary>
    public static string ErrorLogPath => Environment.GetEnvironmentVariable("ORBIT_ERRORLOG") is { Length: > 0 } f ? f
        : IsTestRun ? Path.Combine(Path.GetTempPath(), "Orbit-test-errors.log")
        : Path.Combine(Core.AppPaths.DataFolder, "errors.log");

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        try { File.AppendAllText(ErrorLogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {e.Exception}\n\n"); } catch { }
        // Test runs never stop on a dialog: the test scripts read the log instead.
        if (!IsTestRun) MessageBox.Show(e.Exception.Message, "Orbit", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
