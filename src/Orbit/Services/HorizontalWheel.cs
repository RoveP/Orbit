using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Orbit.Services;

/// <summary>
/// Horizontal scrolling for WPF, which ignores it: the mouse's tilt wheel / second wheel (WM_MOUSEHWHEEL) and Shift+wheel
/// scroll whatever scrollable area is under the pointer sideways.
/// </summary>
public static class HorizontalWheel
{
    private const int WM_MOUSEHWHEEL = 0x020E;

    public static void Attach(Window window)
    {
        window.SourceInitialized += (_, _) =>
            HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
            {
                if (msg == WM_MOUSEHWHEEL)
                {
                    var delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                    handled = Scroll(Mouse.DirectlyOver as DependencyObject, delta);
                }
                return IntPtr.Zero;
            });
        window.PreviewMouseWheel += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Shift) return;
            // Wheel down (negative) goes right, like in browsers.
            if (Scroll(e.OriginalSource as DependencyObject, -e.Delta)) e.Handled = true;
        };
    }

    /// <summary>Scrolls the nearest ScrollViewer above <paramref name="start"/> that can scroll sideways. Positive = right.</summary>
    public static bool Scroll(DependencyObject? start, int delta)
    {
        for (var d = start; d != null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is ScrollViewer sv && sv.ScrollableWidth > 0)
            {
                sv.ScrollToHorizontalOffset(sv.HorizontalOffset + delta * 0.6);
                return true;
            }
        }
        return false;
    }
}
