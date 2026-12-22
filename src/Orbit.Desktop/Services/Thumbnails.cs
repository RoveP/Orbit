using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Media.Imaging;
using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>
/// File icons and thumbnails. Pictures are decoded directly everywhere. On macOS the rest comes from the system:
/// Quick Look thumbnails (qlmanage -t: PDFs, videos, documents, photos with their rotation) and, when there is none,
/// the Finder icon (NSWorkspace iconForFile). On Windows other files show Orbit's generic icons for now.
/// </summary>
public static class Thumbnails
{
    private static readonly string[] Decodable = [".png", ".gif", ".bmp", ".webp", ".ico", ".jpg", ".jpeg"];
    private static readonly HashSet<string> QuickLookTypes =
    [
        ".jpg", ".jpeg", ".heic", ".heif", ".tif", ".tiff", ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".raf", ".psd", ".svg",
        ".pdf", ".ai", ".eps", ".mov", ".mp4", ".m4v", ".avi", ".mkv", ".webm", ".3gp",
        ".key", ".pages", ".numbers", ".docx", ".doc", ".xlsx", ".xls", ".pptx", ".ppt", ".usdz",
    ];
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> Icons = new();
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> Thumbs = new();
    private static readonly ConcurrentQueue<string> ThumbOrder = new();
    private static readonly SemaphoreSlim Gate = new(4);
    private const int MaxThumbs = 800;

    /// <summary>True when the OS gives us real file icons (macOS).</summary>
    public static bool HasSystemIcons => OperatingSystem.IsMacOS();

    public static string CacheFolder => Path.Combine(Path.GetTempPath(), "Orbit-thumbs");

    /// <summary>The Finder icon of a file or folder, <paramref name="px"/> pixels square. Null where there are none (Windows for now).</summary>
    /// <remarks><paramref name="exists"/>: false for items inside archives, which get the icon of their type.</remarks>
    public static Task<Bitmap?> IconAsync(FileEntry e, int px, bool exists = true)
    {
        if (!HasSystemIcons) return Task.FromResult<Bitmap?>(null);
        if (!exists)
        {
            var type = e.IsDirectory ? "" : Path.GetExtension(e.Name).ToLowerInvariant();
            return Icons.GetOrAdd($"t:{type}{(e.IsDirectory ? "/" : "")}:{px}", _ => Task.Run(() => MacIcons.TypeIconPng(e.IsDirectory, type, px) is { } png ? Decode(png) : null));
        }
        return Icons.GetOrAdd(IconKey(e) + ":" + px, _ => Task.Run(() => MacIcons.IconPng(e.FullPath, px) is { } png ? Decode(png) : null));
    }

    /// <summary>A preview of the file's content where there is one, otherwise its icon. <paramref name="px"/> is the longest side.</summary>
    public static Task<Bitmap?> ThumbnailAsync(FileEntry e, int px)
    {
        if (e.IsDirectory) return IconAsync(e, px);
        var key = $"{e.FullPath}|{e.Modified.Ticks}|{e.Size}|{px}";
        if (Thumbs.TryGetValue(key, out var hit)) return hit;
        var task = Thumbs.GetOrAdd(key, _ => Task.Run(async () =>
        {
            Bitmap? bmp;
            await Gate.WaitAsync();
            try { bmp = Make(e, px, key); }
            finally { Gate.Release(); }
            return bmp ?? await IconAsync(e, px);
        }));
        ThumbOrder.Enqueue(key);
        while (ThumbOrder.Count > MaxThumbs && ThumbOrder.TryDequeue(out var old)) Thumbs.TryRemove(old, out _);
        return task;
    }

    /// <summary>
    /// A big preview for the preview pane, up to <paramref name="px"/> pixels wide: the picture itself, or Quick Look's thumbnail.
    /// Null when there's neither. Not kept in memory, unlike the small ones.
    /// </summary>
    public static Task<Bitmap?> LargeAsync(string path, int px, CancellationToken ct) => Task.Run(() =>
    {
        try
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (Decodable.Contains(ext) && !(OperatingSystem.IsMacOS() && ext is ".jpg" or ".jpeg")) // Quick Look turns photos the right way up
            {
                using var s = File.OpenRead(path);
                var full = new Bitmap(s);
                if (full.PixelSize.Width <= px * 2) return full;
                using (full) return full.CreateScaledBitmap(new Avalonia.PixelSize(px, Math.Max(1, (int)((long)full.PixelSize.Height * px / full.PixelSize.Width))));
            }
            if (!OperatingSystem.IsMacOS()) return null;
            var info = new FileInfo(path);
            var cached = Path.Combine(CacheFolder, Hash($"{path}|{info.LastWriteTimeUtc.Ticks}|{info.Length}|{px}|large") + ".png");
            if (File.Exists(cached)) return Decode(File.ReadAllBytes(cached));
            if (QuickLook(path, px) is not { } png) return null;
            try { Directory.CreateDirectory(CacheFolder); File.WriteAllBytes(cached, png); } catch { }
            return Decode(png);
        }
        catch { return null; }
    }, ct);

    private static Bitmap? Make(FileEntry e, int px, string key)
    {
        var ext = Path.GetExtension(e.Name).ToLowerInvariant();
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                // Plain bitmaps decode fastest ourselves. Photos, PDFs, videos and office documents go through Quick Look
                // (which also applies a photo's rotation). Everything else gets its Finder icon: Quick Look's text
                // previews are full-bleed squares (dark in Dark Mode) that look worse than the icon.
                if (ext is ".png" or ".gif" or ".bmp" or ".webp" or ".ico") return DecodeFile(e.FullPath, px);
                if (!QuickLookTypes.Contains(ext)) return null;
                var cached = Path.Combine(CacheFolder, Hash(key) + ".png");
                if (File.Exists(cached)) return Decode(File.ReadAllBytes(cached));
                if (QuickLook(e.FullPath, px) is { } png)
                {
                    try { Directory.CreateDirectory(CacheFolder); File.WriteAllBytes(cached, png); } catch { }
                    return Decode(png);
                }
                return null;
            }
            return Decodable.Contains(ext) ? DecodeFile(e.FullPath, px) : null;
        }
        catch { return null; }
    }

    private static Bitmap? DecodeFile(string path, int px)
    {
        try
        {
            using var s = File.OpenRead(path);
            return Bitmap.DecodeToWidth(s, px, BitmapInterpolationMode.MediumQuality);
        }
        catch { return null; }
    }

    private static Bitmap? Decode(byte[] png)
    {
        try { return new Bitmap(new MemoryStream(png)); }
        catch { return null; }
    }

    /// <summary>A folder without an icon of its own: drawn by Orbit, as a yellow folder (see Views.FolderPicture).</summary>
    public static bool IsPlainFolder(FileEntry e) => e.IsDirectory && (!HasSystemIcons || IconKey(e) == "dir");

    /// <summary>One icon per extension, except bundles and folders with their own (apps, Desktop, Downloads …).</summary>
    private static string IconKey(FileEntry e)
    {
        if (e.IsDirectory) return Bundles.Contains(Path.GetExtension(e.Name)) || IsSpecialFolder(e.FullPath) ? "p:" + e.FullPath : "dir";
        var ext = Path.GetExtension(e.Name).ToLowerInvariant();
        return ext is "" or ".app" or ".icns" or ".alias" ? "p:" + e.FullPath : "x:" + ext;
    }

    /// <summary>Folders that macOS shows as one thing, with an icon of its own. (A dot alone says nothing: "my.project".)</summary>
    private static readonly HashSet<string> Bundles = new(StringComparer.OrdinalIgnoreCase)
    {
        ".app", ".bundle", ".framework", ".plugin", ".kext", ".prefpane", ".component", ".saver", ".qlgenerator", ".pkg", ".mpkg", ".rtfd", ".pages",
        ".numbers", ".key", ".photoslibrary", ".photolibrary", ".musiclibrary", ".tvlibrary", ".imovielibrary", ".fcpbundle", ".band", ".logicx",
        ".xcodeproj", ".xcworkspace", ".xcarchive", ".playground", ".workflow", ".action", ".scptd", ".sparsebundle", ".dsym", ".download", ".icon",
    };

    private static readonly HashSet<string> SpecialFolders = new(new[]
    {
        Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments,
        Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos,
    }.Select(Environment.GetFolderPath).Where(p => p.Length > 0)
     .Concat(["/Applications", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
              Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library"),
              Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Public")]), FileIdentity.PathComparer);

    private static bool IsSpecialFolder(string path) => SpecialFolders.Contains(path) || path.StartsWith("/Volumes/") && path.Count(c => c == '/') == 2;

    private static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)));

    /// <summary>macOS: qlmanage -t writes "&lt;name&gt;.png" into an output folder. A fresh folder per call keeps same-named files apart.</summary>
    private static byte[]? QuickLook(string path, int px)
    {
        var dir = Path.Combine(CacheFolder, "ql-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var psi = new ProcessStartInfo("/usr/bin/qlmanage")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (var a in new[] { "-t", "-s", px.ToString(), "-o", dir, path }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return null;
            p.StandardOutput.ReadToEndAsync();
            p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return null; }
            var file = Directory.EnumerateFiles(dir, "*.png").FirstOrDefault();
            return file == null ? null : File.ReadAllBytes(file);
        }
        catch { return null; }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    /// <summary>macOS: the Finder icon via AppKit, as PNG bytes. Calls are serialized: AppKit image code is not reliably thread-safe.</summary>
    private static class MacIcons
    {
        private static readonly object Lock = new();
        private static bool _loaded;

        [StructLayout(LayoutKind.Sequential)]
        private struct NSSize { public double W, H; }

        public static byte[]? IconPng(string path, int px) => Png(px, () =>
        {
            var ws = Msg(Cls("NSWorkspace"), Sel("sharedWorkspace"));
            return Msg(ws, Sel("iconForFile:"), MsgStr(Cls("NSString"), Sel("stringWithUTF8String:"), path));
        });

        /// <summary>The icon of a kind of file (by extension) or of a plain folder.</summary>
        public static byte[]? TypeIconPng(bool folder, string ext, int px) => Png(px, () =>
        {
            NativeLibrary.Load("/System/Library/Frameworks/UniformTypeIdentifiers.framework/UniformTypeIdentifiers");
            nint Str(string s) => MsgStr(Cls("NSString"), Sel("stringWithUTF8String:"), s);
            var type = folder || ext.Length < 2 ? 0 : Msg(Cls("UTType"), Sel("typeWithFilenameExtension:"), Str(ext[1..]));
            if (type == 0) type = Msg(Cls("UTType"), Sel("typeWithIdentifier:"), Str(folder ? "public.folder" : "public.data"));
            return type == 0 ? 0 : Msg(Msg(Cls("NSWorkspace"), Sel("sharedWorkspace")), Sel("iconForContentType:"), type);
        });

        private static byte[]? Png(int px, Func<nint> image)
        {
            if (!OperatingSystem.IsMacOS()) return null;
            lock (Lock)
            {
                if (!_loaded) { NativeLibrary.Load("/System/Library/Frameworks/AppKit.framework/AppKit"); _loaded = true; }
                var pool = objc_autoreleasePoolPush();
                try
                {
                    var img = image();
                    if (img == 0) return null;
                    MsgSize(img, Sel("setSize:"), new NSSize { W = px, H = px });
                    var cg = Msg(img, Sel("CGImageForProposedRect:context:hints:"), 0, 0, 0);
                    if (cg == 0) return null;
                    var rep = Msg(Msg(Cls("NSBitmapImageRep"), Sel("alloc")), Sel("initWithCGImage:"), cg);
                    if (rep == 0) return null;
                    try
                    {
                        var props = Msg(Cls("NSDictionary"), Sel("dictionary"));
                        var data = Msg(rep, Sel("representationUsingType:properties:"), 4 /* NSBitmapImageFileTypePNG */, props);
                        if (data == 0) return null;
                        var len = (int)Msg(data, Sel("length"));
                        var bytes = Msg(data, Sel("bytes"));
                        var buf = new byte[len];
                        Marshal.Copy(bytes, buf, 0, len);
                        return buf;
                    }
                    finally { Msg(rep, Sel("release")); }
                }
                catch { return null; }
                finally { objc_autoreleasePoolPop(pool); }
            }
        }

        private const string ObjC = "/usr/lib/libobjc.dylib";
        private static nint Cls(string n) => objc_getClass(n);
        private static nint Sel(string n) => sel_registerName(n);

        [DllImport(ObjC)] private static extern nint objc_getClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(ObjC)] private static extern nint sel_registerName([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [DllImport(ObjC)] private static extern nint objc_autoreleasePoolPush();
        [DllImport(ObjC)] private static extern void objc_autoreleasePoolPop(nint pool);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Msg(nint r, nint s);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Msg(nint r, nint s, nint a);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Msg(nint r, nint s, nint a, nint b);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint Msg(nint r, nint s, nint a, nint b, nint c);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint MsgStr(nint r, nint s, [MarshalAs(UnmanagedType.LPUTF8Str)] string a);
        [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void MsgSize(nint r, nint s, NSSize size);
    }
}
