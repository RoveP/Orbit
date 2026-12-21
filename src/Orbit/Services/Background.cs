using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Orbit.Services;

/// <summary>
/// Orbit keeps running after its last window closes, like Windows Explorer, so the next window opens instantly.
/// A tray icon opens a window or quits; Orbit can also start (without a window) when the user signs in.
/// </summary>
public static class Background
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "Orbit";
    private static Forms.NotifyIcon? _tray;

    /// <summary>Starts with Windows (in the background) — a value in the user's Run key.</summary>
    public static bool StartsAtSignIn
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(RunValue) is string;
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) k.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --background");
            else k.DeleteValue(RunValue, false);
        }
    }

    /// <summary>The installer moved Orbit: keep the sign-in entry pointing at this copy.</summary>
    public static void FixStartPath()
    {
        try { if (StartsAtSignIn) StartsAtSignIn = true; } catch { }
    }

    public static void ShowTrayIcon()
    {
        if (_tray != null) return;
        Forms.Application.EnableVisualStyles();
        var icon = Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"))?.Stream;
        _tray = new Forms.NotifyIcon
        {
            Text = "Orbit",
            Icon = icon != null ? new System.Drawing.Icon(icon, Forms.SystemInformation.SmallIconSize) : System.Drawing.SystemIcons.Application,
            Visible = true,
        };
        _tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) OpenOrShow(); };
        _tray.MouseUp += (_, e) => { if (e.Button == Forms.MouseButtons.Right) ShowTrayMenu(); };
    }

    /// <summary>The tray menu, drawn by WPF so it matches the app.</summary>
    private static void ShowTrayMenu()
    {
        var m = new System.Windows.Controls.ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        System.Windows.Controls.MenuItem Add(string header, Action a)
        {
            var mi = new System.Windows.Controls.MenuItem { Header = header };
            mi.Click += (_, _) => a();
            m.Items.Add(mi);
            return mi;
        }
        Add("New window", () => App.OpenWindow(null, restoreSession: !AnyWindowOpen).Activate()).FontWeight = FontWeights.SemiBold;
        m.Items.Add(new System.Windows.Controls.Separator());
        var start = Add("Start Orbit when I sign in", () => { });
        start.IsCheckable = true;
        start.IsChecked = StartsAtSignIn;
        start.Click += (_, _) => { try { StartsAtSignIn = start.IsChecked; } catch (Exception ex) { MessageBox.Show(ex.Message, "Orbit"); } };
        Add("Quit Orbit", Quit);
        // The menu needs a foreground window of ours, or it won't close when clicking elsewhere.
        var anchor = new Window { WindowStyle = WindowStyle.None, ShowInTaskbar = false, Width = 0, Height = 0, AllowsTransparency = true, Opacity = 0 };
        anchor.Show();
        SetForegroundWindow(new System.Windows.Interop.WindowInteropHelper(anchor).Handle);
        m.Closed += (_, _) => anchor.Close();
        m.IsOpen = true;
    }

    private static bool AnyWindowOpen => Application.Current.Windows.OfType<MainWindow>().Any();

    /// <summary>Brings back the last window, or opens one with the last session's tabs.</summary>
    public static void OpenOrShow()
    {
        if (App.LastActiveWindow is { } w)
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
        }
        else App.OpenWindow(null, restoreSession: true).Activate();
    }

    /// <summary>Closes every window (saving the session) and ends Orbit.</summary>
    public static void Quit()
    {
        foreach (var w in Application.Current.Windows.OfType<MainWindow>().ToList()) w.Close();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        Application.Current.Shutdown();
    }

    /// <summary>The last window closed: give back memory while waiting, and say once where Orbit went.</summary>
    public static void OnLastWindowClosed()
    {
        Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (AnyWindowOpen) return;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, -1, -1);
            if (!App.Settings.BackgroundHintShown && _tray != null)
            {
                App.Settings.BackgroundHintShown = true;
                App.Settings.Save();
                _tray.ShowBalloonTip(6000, "Orbit is still running",
                    "So folders open instantly. Click the Orbit icon here to open a window, or right-click it to quit.", Forms.ToolTipIcon.None);
            }
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);
}
