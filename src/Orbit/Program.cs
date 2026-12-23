namespace Orbit;

/// <summary>
/// Entry point. When Orbit is already running (it waits in the background), a folder opened from outside is handed to it
/// right here, before WPF and the app's styles are loaded, so this short-lived second process exits in a few milliseconds.
/// </summary>
public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (!App.IsTestRun && !args.Any(a => a.EndsWith("-default-explorer")) && Mutex.TryOpenExisting(App.MutexName, out var running))
        {
            running.Dispose();
            if (args.Contains("--quit")) { App.Send("Q|"); return; }
            if (args.Contains("--background")) return;
            var target = args.FirstOrDefault(a => !a.StartsWith("--")) ?? "";
            if (App.SendToRunningInstance(target, args.Contains("--new-window"))) return;
        }
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
