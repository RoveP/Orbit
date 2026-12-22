using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Orbit.Desktop.Services.Shell;

/// <summary>
/// Windows' thumbnails and icons through IShellItemImageFactory, as Explorer gets them. Call on an STA thread
/// (<see cref="Thumbnails"/> runs these on its own).
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsShellImages
{
    public enum Kind { Thumbnail, CachedThumbnail, Icon }

    // SIIGBF_BIGGERSIZEOK: a bigger image is fine, we scale. THUMBNAILONLY: no icon instead. ICONONLY: never a thumbnail.
    // INCACHEONLY: only what's in the thumbnail cache, so an online-only file isn't downloaded to make one.
    private const int BiggerSizeOk = 0x1, IconOnly = 0x4, ThumbnailOnly = 0x8, InCacheOnly = 0x10;

    public static Bitmap? Get(string path, int size, Kind kind)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory) != 0 || factory == null) return null;
        try
        {
            var flags = BiggerSizeOk | kind switch
            {
                Kind.Icon => IconOnly,
                Kind.CachedThumbnail => ThumbnailOnly | InCacheOnly,
                _ => ThumbnailOnly,
            };
            if (factory.GetImage(new SIZE { cx = size, cy = size }, flags, out var hbm) != 0 || hbm == IntPtr.Zero) return null;
            try { return FromHBitmap(hbm, size); }
            finally { DeleteObject(hbm); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    /// <summary>
    /// Copies the bitmap's BGRA pixels into an Avalonia bitmap, alpha included. GetDIBits with a negative height always
    /// returns rows top-down, whatever order the shell stored them in. Scaled down to <paramref name="max"/> when the
    /// shell gave a bigger one.
    /// </summary>
    private static Bitmap? FromHBitmap(IntPtr hbm, int max)
    {
        var bm = new BITMAP();
        if (GetObjectBitmap(hbm, Marshal.SizeOf<BITMAP>(), ref bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight == 0) return null;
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

        // Photos often come with an all-zero alpha channel: opaque. Icons come with straight (not premultiplied) alpha,
        // which shows as a colour brighter than its alpha; premultiply those so edges don't get a light fringe.
        var anyAlpha = false;
        var straight = false;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var a = pixels[i + 3];
            if (a != 0) anyAlpha = true;
            if (pixels[i] > a || pixels[i + 1] > a || pixels[i + 2] > a) straight = true;
            if (anyAlpha && straight) break;
        }
        if (!anyAlpha)
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        else if (straight)
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var a = pixels[i + 3];
                if (a == 255) continue;
                pixels[i] = (byte)((pixels[i] * a + 127) / 255);
                pixels[i + 1] = (byte)((pixels[i + 1] * a + 127) / 255);
                pixels[i + 2] = (byte)((pixels[i + 2] * a + 127) / 255);
            }

        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        Bitmap bmp;
        try
        {
            bmp = new WriteableBitmap(PixelFormat.Bgra8888, anyAlpha ? AlphaFormat.Premul : AlphaFormat.Opaque, handle.AddrOfPinnedObject(),
                new PixelSize(w, h), new Vector(96, 96), stride);
        }
        finally { handle.Free(); }
        return Thumbnails.FitWithin(bmp, max);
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
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFOHEADER bmi, uint usage);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
}
