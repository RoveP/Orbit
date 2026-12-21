using System.Runtime.InteropServices;
using System.Windows;

namespace Orbit.Services;

/// <summary>What Windows knows about the title bar Orbit draws itself (see MainWindow.UpdateTitleBar).</summary>
public static class NativeTitleBar
{
    /// <summary>Where DWM draws minimize/maximize/close, in device pixels relative to the window; null if it can't say.</summary>
    public static Rect? CaptionButtonBounds(IntPtr hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_CAPTION_BUTTON_BOUNDS, out var r, Marshal.SizeOf<RECT>()) != 0) return null;
        return new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    /// <summary>How far a maximized window reaches past the screen edge (resize frame + padding), in DIPs.</summary>
    public static double MaximizedOverhang(double dpiScale)
    {
        var px = GetSystemMetrics(SM_CXSIZEFRAME) + GetSystemMetrics(SM_CXPADDEDBORDER);
        return px > 0 ? px / dpiScale : 7;
    }

    private const int DWMWA_CAPTION_BUTTON_BOUNDS = 5;
    private const int SM_CXSIZEFRAME = 32, SM_CXPADDEDBORDER = 92;

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}
