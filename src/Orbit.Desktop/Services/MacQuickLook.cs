using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Orbit.Desktop.Services;

/// <summary>
/// The system's Quick Look panel (QLPreviewPanel), the one Finder shows. It runs inside Orbit: `qlmanage -p` is Apple's
/// debugging tool, crashes on videos (macOS 27: "highlightedTimeRanges is not supported in your app") and can be left running.
/// Call on the UI thread only.
/// </summary>
[SupportedOSPlatform("macos")]
internal static unsafe partial class MacQuickLook
{
    private static nint _source;          // our data source object, 0 until first use
    private static bool _failed;
    private static nint[] _items = [];    // NSURLs shown, retained
    private static string[] _paths = [];

    /// <summary>Shows the files. With <paramref name="toggle"/>, closes the panel when it already shows just these. False when there is no panel.</summary>
    public static bool Show(IReadOnlyList<string> paths, bool toggle)
    {
        if (!Init()) return false;
        var pool = objc_autoreleasePoolPush();
        try
        {
            var panel = Msg(Cls("QLPreviewPanel"), Sel("sharedPreviewPanel"));
            if (panel == 0) return false;
            var visible = MsgBool(panel, Sel("isVisible"));
            if (visible && toggle && paths.SequenceEqual(_paths)) { Msg(panel, Sel("orderOut:"), 0); return true; }

            var old = _items;
            _paths = [.. paths];
            _items = [.. paths.Select(FileUrl).Where(u => u != 0)];
            if (visible)
            {
                Msg(panel, Sel("reloadData"));
                if (_items.Length > 0) Msg(panel, Sel("setCurrentPreviewItemIndex:"), 0);
            }
            // The panel finds its data source through the app object (see Init) as it opens.
            Msg(panel, Sel("makeKeyAndOrderFront:"), 0);
            foreach (var u in old) Msg(u, Sel("release"));
            return true;
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    private static nint FileUrl(string path)
    {
        var s = MsgStr(Cls("NSString"), Sel("stringWithUTF8String:"), path);
        return s == 0 ? 0 : Msg(Msg(Cls("NSURL"), Sel("fileURLWithPath:"), s), Sel("retain"));
    }

    /// <summary>
    /// The panel asks the active window's responder chain, which ends at the app object, who controls it. The app object answers
    /// for all of Orbit's windows, and hands over a small data source object.
    /// </summary>
    private static bool Init()
    {
        if (_source != 0) return true;
        if (_failed) return false;
        _failed = true;
        if (!NativeLibrary.TryLoad("/System/Library/Frameworks/Quartz.framework/Quartz", out _) || Cls("QLPreviewPanel") == 0) return false;

        var cls = objc_allocateClassPair(Cls("NSObject"), "OrbitQuickLookSource", 0);
        if (cls == 0) return false;
        class_addMethod(cls, Sel("numberOfPreviewItemsInPreviewPanel:"), (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, nint>)&Count, "q@:@");
        class_addMethod(cls, Sel("previewPanel:previewItemAtIndex:"), (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, nint, nint>)&ItemAt, "@@:@q");
        objc_registerClassPair(cls);

        var app = Msg(Msg(Cls("NSApplication"), Sel("sharedApplication")), Sel("class"));
        if (!class_addMethod(app, Sel("acceptsPreviewPanelControl:"), (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, byte>)&Accepts, "B@:@")
            || !class_addMethod(app, Sel("beginPreviewPanelControl:"), (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&Begin, "v@:@")
            || !class_addMethod(app, Sel("endPreviewPanelControl:"), (nint)(delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&End, "v@:@")) return false;

        _source = Msg(Msg(cls, Sel("alloc")), Sel("init"));
        _failed = _source == 0;
        return !_failed;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint Count(nint self, nint sel, nint panel) => _items.Length;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static nint ItemAt(nint self, nint sel, nint panel, nint index) => index >= 0 && index < _items.Length ? _items[index] : 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte Accepts(nint self, nint sel, nint panel) => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Begin(nint self, nint sel, nint panel) => Msg(panel, Sel("setDataSource:"), _source);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void End(nint self, nint sel, nint panel) => Msg(panel, Sel("setDataSource:"), 0);

    private const string ObjC = "/usr/lib/libobjc.dylib";
    private static nint Cls(string n) => objc_getClass(n);
    private static nint Sel(string n) => sel_registerName(n);

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] private static partial nint objc_getClass(string name);
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] private static partial nint sel_registerName(string name);
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] private static partial nint objc_allocateClassPair(nint super, string name, nint extra);
    [LibraryImport(ObjC)] private static partial void objc_registerClassPair(nint cls);
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool class_addMethod(nint cls, nint sel, nint imp, string types);
    [LibraryImport(ObjC)] private static partial nint objc_autoreleasePoolPush();
    [LibraryImport(ObjC)] private static partial void objc_autoreleasePoolPop(nint pool);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint Msg(nint r, nint s);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint Msg(nint r, nint s, nint a);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)] private static partial nint MsgStr(nint r, nint s, string a);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool MsgBool(nint r, nint s);
}
