using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Orbit.Desktop.Services;

/// <summary>
/// Centers the traffic-light buttons on the tab row, which is taller than macOS' own title bar. macOS puts them back
/// when the window changes (size, title, full screen), so this looks again after every layout; mostly there's nothing to do.
/// </summary>
public static class MacTitleBar
{
    /// <param name="height">The buttons are centered in this much of the window's top.</param>
    public static void Attach(Window window, double height)
    {
        if (!OperatingSystem.IsMacOS()) return;
        void Place() { try { Center(window, height); } catch { /* they stay where macOS has them */ } }
        window.Opened += (_, _) => Place();
        window.Activated += (_, _) => Place();
        window.Deactivated += (_, _) => Place();
        window.LayoutUpdated += (_, _) => Place();
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty || e.Property == Window.TitleProperty || e.Property == Avalonia.Layout.Layoutable.MinWidthProperty)
                Avalonia.Threading.Dispatcher.UIThread.Post(Place, Avalonia.Threading.DispatcherPriority.Background);
        };
    }

    /// <summary>
    /// Has macOS read every window's and menu's colors as sRGB, as Windows does. Without this it takes them for the
    /// display's own, and on a wide-color display reds and greens come out more vivid than they should.
    /// </summary>
    public static void UseStandardColors()
    {
        if (!OperatingSystem.IsMacOS()) return;
        Control.LoadedEvent.AddClassHandler<TopLevel>((top, _) =>
        {
            try
            {
                if (top.TryGetPlatformHandle()?.Handle is { } ns && ns != 0)
                    Msg(ns, Sel("setColorSpace:"), Msg(Class("NSColorSpace"), Sel("sRGBColorSpace")));
            }
            catch { /* a little more vivid, then */ }
        });
    }

    private static void Center(Window window, double height)
    {
        if (window.WindowState == WindowState.FullScreen || window.TryGetPlatformHandle()?.Handle is not { } ns || ns == 0) return;
        var close = Msg(ns, Sel("standardWindowButton:"), 0);
        if (close == 0) return;
        // The buttons sit in the title bar view, in its container; the container is measured from the window's bottom.
        var bar = Msg(close, Sel("superview"));
        var container = bar == 0 ? 0 : Msg(bar, Sel("superview"));
        if (container == 0) return;
        var win = Rect(ns, "frame");
        var box = Rect(container, "frame");
        var wanted = new NSRect(box.X, win.H - height, box.W, height);
        if (box != wanted) MsgRect(container, Sel("setFrame:"), wanted);
        for (var kind = 0; kind < 3; kind++)
        {
            var button = Msg(ns, Sel("standardWindowButton:"), kind);
            if (button == 0) continue;
            var f = Rect(button, "frame");
            var y = Math.Round((height - f.H) / 2);
            if (f.Y != y) MsgPoint(button, Sel("setFrameOrigin:"), new NSPoint(f.X, y));
        }
    }

    [StructLayout(LayoutKind.Sequential)] private readonly record struct NSPoint(double X, double Y);
    [StructLayout(LayoutKind.Sequential)] private readonly record struct NSRect(double X, double Y, double W, double H);

    private static NSRect Rect(nint o, string selector)
    {
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64) return GetRect(o, Sel(selector));
        GetRectStret(out var r, o, Sel(selector)); // Intel returns large structs through a pointer
        return r;
    }

    private const string ObjC = "/usr/lib/libobjc.dylib";
    [DllImport(ObjC, EntryPoint = "objc_getClass")] private static extern nint Class([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC, EntryPoint = "sel_registerName")] private static extern nint Sel([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Msg(nint r, nint s);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Msg(nint r, nint s, nint a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern NSRect GetRect(nint r, nint s);
    [DllImport(ObjC, EntryPoint = "objc_msgSend_stret")] private static extern void GetRectStret(out NSRect result, nint r, nint s);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void MsgRect(nint r, nint s, NSRect a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void MsgPoint(nint r, nint s, NSPoint a);
}
