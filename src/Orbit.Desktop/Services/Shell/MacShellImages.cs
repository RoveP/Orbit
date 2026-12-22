using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Media.Imaging;

namespace Orbit.Desktop.Services.Shell;

/// <summary>
/// macOS thumbnails and icons: Quick Look's thumbnails through the qlmanage tool (it writes a PNG; no Objective-C needed),
/// and Finder's icons through NSWorkspace, rendered to PNG with NSBitmapImageRep.
/// </summary>
[SupportedOSPlatform("macos")]
internal static class MacShellImages
{
    private const string QlManage = "/usr/bin/qlmanage";

    /// <summary>Quick Look's thumbnail at most <paramref name="size"/> px, or null. Kills qlmanage when cancelled or stuck.</summary>
    public static Bitmap? QuickLookThumbnail(string path, int size, CancellationToken ct)
    {
        if (!File.Exists(QlManage)) return null;
        var dir = Path.Combine(Path.GetTempPath(), "orbit-ql-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var psi = new ProcessStartInfo(QlManage)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var a in new[] { "-t", "-s", size.ToString(System.Globalization.CultureInfo.InvariantCulture), "-o", dir, path }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return null;
            // Drain its chatter so it can't block on a full pipe.
            _ = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
            _ = p.StandardError.ReadToEndAsync(CancellationToken.None);
            using (ct.Register(() => { try { p.Kill(); } catch { /* already gone */ } }))
                if (!p.WaitForExit(TimeSpan.FromSeconds(15)))
                {
                    try { p.Kill(); } catch { /* already gone */ }
                    return null;
                }
            ct.ThrowIfCancellationRequested();
            // It writes "<file name>.png"; look for any PNG in case it names it differently.
            var png = Directory.EnumerateFiles(dir, "*.png").FirstOrDefault();
            if (png == null) return null;
            using var fs = File.OpenRead(png);
            return Thumbnails.FitWithin(new Bitmap(fs), size);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* temp: the system cleans it up */ }
        }
    }

    /// <summary>Finder's icon for a file or folder (what NSWorkspace iconForFile: gives) at <paramref name="size"/> px, or null.</summary>
    public static Bitmap? Icon(string path, int size)
    {
        if (!EnsureAppKit()) return null;
        var pool = objc_autoreleasePoolPush();
        var nsPath = IntPtr.Zero;
        try
        {
            var workspace = Send(Class("NSWorkspace"), Sel("sharedWorkspace"));
            nsPath = SendString(Class("NSString"), Sel("stringWithUTF8String:"), path);
            if (workspace == IntPtr.Zero || nsPath == IntPtr.Zero) return null;
            var image = Send(workspace, Sel("iconForFile:"), nsPath); // autoreleased
            if (image == IntPtr.Zero) return null;
            SendSize(image, Sel("setSize:"), new CGSize(size, size));
            // Picks the image's best representation for that size; owned by the image.
            var cg = Send(image, Sel("CGImageForProposedRect:context:hints:"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (cg == IntPtr.Zero) return null;
            var rep = Send(Send(Class("NSBitmapImageRep"), Sel("alloc")), Sel("initWithCGImage:"), cg); // owned: released below
            if (rep == IntPtr.Zero) return null;
            try
            {
                var props = Send(Class("NSDictionary"), Sel("dictionary"));
                var data = Send(rep, Sel("representationUsingType:properties:"), NSBitmapImageFileTypePNG, props); // autoreleased
                if (data == IntPtr.Zero) return null;
                var bytes = Send(data, Sel("bytes"));
                var length = (long)SendNUInt(data, Sel("length"));
                if (bytes == IntPtr.Zero || length <= 0 || length > int.MaxValue) return null;
                var png = new byte[length];
                Marshal.Copy(bytes, png, 0, png.Length);
                return new Bitmap(new MemoryStream(png));
            }
            finally { Send(rep, Sel("release")); }
        }
        catch { return null; }
        finally { objc_autoreleasePoolPop(pool); }
    }

    private const nuint NSBitmapImageFileTypePNG = 4;

    private static bool? _appKit;

    /// <summary>NSWorkspace and NSImage live in AppKit; Avalonia loads it, but tests and tools may not have.</summary>
    private static bool EnsureAppKit() =>
        _appKit ??= NativeLibrary.TryLoad("/System/Library/Frameworks/AppKit.framework/AppKit", out _);

    // ---------- Objective-C runtime ----------
    // objc_msgSend must be called with the exact types of the method it ends up in, so there is one typed import per
    // shape used above (never the variadic form). All arguments here are pointers, NSUInteger or a CGSize of two doubles.

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CGSize(double Width, double Height);

    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    private static IntPtr Class(string name) => objc_getClass(name);
    private static IntPtr Sel(string name) => sel_registerName(name);

    [DllImport(ObjC)] private static extern IntPtr objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport(ObjC)] private static extern IntPtr objc_autoreleasePoolPush();
    [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(IntPtr pool);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr a, IntPtr b, IntPtr c);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector, nuint a, IntPtr b);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr SendString(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string a);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendSize(IntPtr receiver, IntPtr selector, CGSize size);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nuint SendNUInt(IntPtr receiver, IntPtr selector);
}
