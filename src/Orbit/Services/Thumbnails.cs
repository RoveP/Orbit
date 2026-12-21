using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Orbit.Services;

/// <summary>
/// Windows' own thumbnails (photos, videos, PDFs, Office files…) and large icons for everything else,
/// via IShellItemImageFactory on background STA threads. Newest requests are served first so scrolling stays snappy.
/// </summary>
public static class Thumbnails
{
    private sealed record Request(string Path, int Size, bool IconOnly, TaskCompletionSource<BitmapSource?> Tcs, CancellationToken Ct);

    private static readonly LinkedList<Request> Pending = new();
    private static readonly SemaphoreSlim Signal = new(0);
    private static readonly Dictionary<string, BitmapSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> CacheOrder = new();
    private const int CacheLimit = 800;

    static Thumbnails()
    {
        for (var i = 0; i < 3; i++)
        {
            var t = new Thread(Worker) { IsBackground = true, Name = "Thumbnails " + i, Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
    }

    public static Task<BitmapSource?> GetAsync(string path, int size, bool iconOnly = false, CancellationToken ct = default)
    {
        var key = Key(path, size, iconOnly);
        lock (Cache)
            if (Cache.TryGetValue(key, out var hit)) return Task.FromResult(hit);
        var tcs = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (Pending) Pending.AddLast(new Request(path, size, iconOnly, tcs, ct));
        Signal.Release();
        return tcs.Task;
    }

    private static string Key(string path, int size, bool iconOnly)
    {
        long stamp = 0;
        try { stamp = File.GetLastWriteTimeUtc(path).Ticks; } catch { }
        return $"{path}|{size}|{iconOnly}|{stamp}";
    }

    private static void Worker()
    {
        while (true)
        {
            Signal.Wait();
            Request? r;
            lock (Pending)
            {
                r = Pending.Last?.Value;
                if (r != null) Pending.RemoveLast();
            }
            if (r == null) continue;
            if (r.Ct.IsCancellationRequested) { r.Tcs.TrySetResult(null); continue; }
            BitmapSource? bmp = null;
            try { bmp = Load(r.Path, r.Size, r.IconOnly); } catch { }
            var key = Key(r.Path, r.Size, r.IconOnly);
            lock (Cache)
            {
                if (!Cache.ContainsKey(key)) CacheOrder.AddLast(key);
                Cache[key] = bmp;
                while (CacheOrder.Count > CacheLimit) { Cache.Remove(CacheOrder.First!.Value); CacheOrder.RemoveFirst(); }
            }
            r.Tcs.TrySetResult(bmp);
        }
    }

    private static readonly HashSet<string> DecodableImages = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".gif", ".ico", ".webp", ".bmp", ".jpg", ".jpeg", ".jfif", ".tif", ".tiff" };

    /// <summary>True for OneDrive (and other cloud) files that are only in the cloud: reading them would download them.</summary>
    public static bool IsOnlineOnly(FileAttributes a) =>
        ((int)a & 0x400000) != 0 /* RECALL_ON_DATA_ACCESS */ || ((int)a & 0x40000) != 0 /* RECALL_ON_OPEN */ || (a & FileAttributes.Offline) != 0;

    private static readonly Dictionary<string, BitmapSource?> ShellIcons = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, List<Action>> ShellIconWaiters = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Windows' icon (32 px) for a path or shell location, remembered. Call on the UI thread. If it isn't loaded yet, returns null,
    /// loads it in the background and then calls <paramref name="loaded"/> on the UI thread.
    /// </summary>
    public static BitmapSource? CachedShellIcon(string parsingName, Action loaded)
    {
        if (ShellIcons.TryGetValue(parsingName, out var b)) return b;
        if (ShellIconWaiters.TryGetValue(parsingName, out var waiting)) { waiting.Add(loaded); return null; }
        ShellIconWaiters[parsingName] = [loaded];
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        GetAsync(parsingName, 32, iconOnly: true).ContinueWith(t => ui.BeginInvoke(() =>
        {
            ShellIcons[parsingName] = t.IsCompletedSuccessfully ? t.Result : null;
            if (ShellIconWaiters.Remove(parsingName, out var callbacks)) foreach (var c in callbacks) c();
        }));
        return null;
    }

    public static bool IsShellIconLoaded(string parsingName) => ShellIcons.ContainsKey(parsingName);

    /// <summary>Windows' icon for a path or shell location ("::{CLSID}"), loaded right away. Call on the UI thread.</summary>
    public static BitmapSource? ShellIcon(string parsingName, int size) => parsingName.Length == 0 ? null : Load(parsingName, size, iconOnly: true);

    private static BitmapSource? Load(string path, int size, bool iconOnly)
    {
        // Pictures on disk: decode them ourselves so transparency survives (Windows' cached thumbnails sometimes lose it).
        if (!iconOnly && DecodableImages.Contains(Path.GetExtension(path)))
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists && !IsOnlineOnly(info.Attributes) && info.Length < 200_000_000 && DecodeImage(path, size) is { } img) return img;
            }
            catch { /* fall back to the shell */ }
        }
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory) != 0 || factory == null) return null;
        try
        {
            // SIIGBF_BIGGERSIZEOK = 1, SIIGBF_ICONONLY = 4
            var flags = 0x1 | (iconOnly ? 0x4 : 0);
            if (factory.GetImage(new SIZE { cx = size, cy = size }, flags, out var hbm) != 0 || hbm == IntPtr.Zero) return null;
            try { return FromHBitmap(hbm); }
            finally { DeleteObject(hbm); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    private static BitmapSource? DecodeImage(string path, int size)
    {
        var bytes = File.ReadAllBytes(path);
        var frame = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        int w = frame.PixelWidth, h = frame.PixelHeight;
        var rotate = 0;
        try
        {
            if (frame.Metadata is BitmapMetadata md && md.ContainsQuery("System.Photo.Orientation") && md.GetQuery("System.Photo.Orientation") is ushort o)
                rotate = o switch { 3 => 180, 6 => 90, 8 => 270, _ => 0 };
        }
        catch { }
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.StreamSource = new MemoryStream(bytes);
        bi.CacheOption = BitmapCacheOption.OnLoad;
        if (Math.Max(w, h) > size) { if (w >= h) bi.DecodePixelWidth = size; else bi.DecodePixelHeight = size; }
        bi.EndInit();
        bi.Freeze();
        if (rotate == 0) return bi;
        var tb = new TransformedBitmap(bi, new RotateTransform(rotate));
        tb.Freeze();
        return tb;
    }

    /// <summary>
    /// Copies the bitmap with its alpha channel (Imaging.CreateBitmapSourceFromHBitmap drops it). GetDIBits with a negative
    /// height always returns rows top-down, whatever order the shell stored them in.
    /// </summary>
    private static BitmapSource? FromHBitmap(IntPtr hbm)
    {
        var bm = new BITMAP();
        if (GetObjectBitmap(hbm, Marshal.SizeOf<BITMAP>(), ref bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0) return null;
        int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
        var bmi = new BITMAPINFOHEADER { biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
        var stride = w * 4;
        var pixels = new byte[stride * h];
        var hdc = GetDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(hdc, hbm, 0, (uint)h, pixels, ref bmi, 0) == 0) return null;
        }
        finally { ReleaseDC(IntPtr.Zero, hdc); }

        // Photos often come with an all-zero alpha channel: opaque. Icons come with straight (not premultiplied) alpha.
        var anyAlpha = false;
        var straight = false;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var a = pixels[i + 3];
            if (a != 0) anyAlpha = true;
            if (pixels[i] > a || pixels[i + 1] > a || pixels[i + 2] > a) straight = true;
            if (anyAlpha && straight) break;
        }
        if (!anyAlpha) for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var format = !anyAlpha ? PixelFormats.Bgr32 : straight ? PixelFormats.Bgra32 : PixelFormats.Pbgra32;
        var bmp = BitmapSource.Create(w, h, 96, 96, format, null, pixels, stride);
        bmp.Freeze();
        return bmp;
    }

    // ---------- interop ----------

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP
    {
        public int bmType, bmWidth, bmHeight, bmWidthBytes;
        public ushort bmPlanes, bmBitsPixel;
        public IntPtr bmBits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? ppv);

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")] private static extern int GetObjectBitmap(IntPtr h, int size, ref BITMAP bm);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bmi, uint usage);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
}
