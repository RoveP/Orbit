using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;

namespace Orbit.Desktop.Services.Platform;

/// <summary>
/// Windows: the window has no title bar of its own and Windows (DWM) still draws minimize, maximize and close (with snap
/// layouts) over the top right, the way the first Orbit did it (WPF's WindowChrome). The app's own content fills the whole
/// window; <see cref="IsCaption"/> says which points of it drag the window like a title bar.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class Win32Chrome
{
    private readonly Window _window;
    private nint _hwnd;

    /// <summary>Given a point in the window (DIPs): Caption, SystemMenu, or Client.</summary>
    public Func<Point, HitArea>? IsCaption { get; set; }

    /// <summary>Width DWM's buttons take at the top right, in DIPs, and when it changes.</summary>
    public double CaptionButtonsWidth { get; private set; } = 138;

    public event Action? Changed;

    public enum HitArea { Client, Caption, SystemMenu }

    public Win32Chrome(Window window)
    {
        _window = window;
        Win32Properties.AddWndProcHookCallback(window, WndProc);
        window.Opened += (_, _) => Attach();
        window.ActualThemeVariantChanged += (_, _) => ApplyDarkMode();
    }

    private void Attach()
    {
        _hwnd = _window.TryGetPlatformHandle()?.Handle ?? 0;
        if (_hwnd == 0) return;
        // DWM draws the frame's buttons only while it renders the non-client area.
        var policy = DWMNCRP_ENABLED;
        DwmSetWindowAttribute(_hwnd, DWMWA_NCRENDERING_POLICY, ref policy, sizeof(int));
        var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(_hwnd, ref margins);
        ApplyDarkMode();
        // Mica behind the see-through window, drawn by DWM (with the buttons over it)
        var backdrop = DWMSBT_MAINWINDOW;
        DwmSetWindowAttribute(_hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
        // Recalculate the frame now that WM_NCCALCSIZE gives the whole window to the content.
        SetWindowPos(_hwnd, 0, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
        UpdateButtons();
    }

    private void ApplyDarkMode()
    {
        if (_hwnd == 0) return;
        var dark = _window.ActualThemeVariant == ThemeVariant.Dark ? 1 : 0;
        DwmSetWindowAttribute(_hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
    }

    private void UpdateButtons()
    {
        if (_hwnd == 0) return;
        if (DwmGetWindowAttribute(_hwnd, DWMWA_CAPTION_BUTTON_BOUNDS, out var r, Marshal.SizeOf<RECT>()) == 0 && r.Right > r.Left)
        {
            var w = (r.Right - r.Left) / _window.RenderScaling;
            if (Math.Abs(w - CaptionButtonsWidth) > 0.5) { CaptionButtonsWidth = w; Changed?.Invoke(); }
        }
    }

    /// <summary>How far a maximized window reaches past the screen's edge, in DIPs.</summary>
    public double MaximizedOverhang
    {
        get
        {
            var px = GetSystemMetrics(SM_CXSIZEFRAME) + GetSystemMetrics(SM_CXPADDEDBORDER);
            return px > 0 ? px / _window.RenderScaling : 7;
        }
    }

    private nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam, ref bool handled)
    {
        // DWM's buttons: hover, press, snap layouts.
        if (DwmDefWindowProc(hwnd, msg, wParam, lParam, out var dwm))
        {
            handled = true;
            return dwm;
        }
        switch (msg)
        {
            case WM_NCCALCSIZE when wParam != 0:
                // No frame: the content gets the whole window.
                handled = true;
                return 0;
            case WM_NCHITTEST:
                handled = true;
                return HitTest(hwnd, lParam);
            case WM_SIZE or WM_DPICHANGED or WM_WINDOWPOSCHANGED:
                _window.Dispatcher?.Post(UpdateButtons);
                break;
        }
        return 0;
    }

    private nint HitTest(nint hwnd, nint lParam)
    {
        var p = new POINT { X = (short)(lParam & 0xFFFF), Y = (short)((lParam >> 16) & 0xFFFF) };
        ScreenToClient(hwnd, ref p);
        GetClientRect(hwnd, out var rc);
        var scale = _window.RenderScaling;
        var border = (int)Math.Round(6 * scale);
        if (_window.WindowState == WindowState.Normal && _window.CanResize)
        {
            bool left = p.X < border, right = p.X >= rc.Right - border, top = p.Y < border, bottom = p.Y >= rc.Bottom - border;
            if (top && left) return HTTOPLEFT;
            if (top && right) return HTTOPRIGHT;
            if (bottom && left) return HTBOTTOMLEFT;
            if (bottom && right) return HTBOTTOMRIGHT;
            if (top) return HTTOP;
            if (bottom) return HTBOTTOM;
            if (left) return HTLEFT;
            if (right) return HTRIGHT;
        }
        return IsCaption?.Invoke(new Point(p.X / scale, p.Y / scale)) switch
        {
            HitArea.Caption => HTCAPTION,
            HitArea.SystemMenu => HTSYSMENU,
            _ => HTCLIENT,
        };
    }

    private const uint WM_SIZE = 0x0005, WM_NCCALCSIZE = 0x0083, WM_NCHITTEST = 0x0084, WM_WINDOWPOSCHANGED = 0x0047, WM_DPICHANGED = 0x02E0;
    private const int HTCLIENT = 1, HTCAPTION = 2, HTSYSMENU = 3, HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14,
        HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20, DWMWA_CAPTION_BUTTON_BOUNDS = 5, DWMWA_NCRENDERING_POLICY = 2, DWMNCRP_ENABLED = 2,
        DWMWA_SYSTEMBACKDROP_TYPE = 38, DWMSBT_MAINWINDOW = 2;

    /// <summary>Windows 11 and later: DWM draws Mica and the buttons behind a see-through window.</summary>
    public static bool IsSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621);
    private const int SM_CXSIZEFRAME = 32, SM_CXPADDEDBORDER = 92;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_FRAMECHANGED = 0x20;

    [StructLayout(LayoutKind.Sequential)] private struct MARGINS { public int Left, Right, Top, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref MARGINS margins);
    [DllImport("dwmapi.dll")] private static extern bool DwmDefWindowProc(nint hwnd, uint msg, nint wParam, nint lParam, out nint result);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attr, out RECT value, int size);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint hwnd, ref POINT p);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd, out RECT r);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}
