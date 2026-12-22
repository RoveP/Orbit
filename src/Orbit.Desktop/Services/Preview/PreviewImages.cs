using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using PDFtoImage;
using SkiaSharp;

namespace Orbit.Desktop.Services.Preview;

/// <summary>A decoded picture, and the size of the original (turned the way the camera held it).</summary>
public sealed record DecodedImage(Bitmap Bitmap, int Width, int Height);

/// <summary>
/// Decodes images and renders PDF pages with Skia (which Avalonia draws with anyway, and PDFtoImage renders into), off the
/// UI thread. Big images are decoded at about the size they're shown at, never in full.
/// </summary>
public static class PreviewImages
{
    /// <summary>
    /// Decodes at most <paramref name="maxSide"/> pixels on the long side and honours the camera's rotation. The first
    /// frame of an animated GIF. Null when Skia can't read it (TIFF and HEIC on most systems, a broken file).
    /// </summary>
    public static DecodedImage? Decode(string path, int maxSide)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var codec = SKCodec.Create(stream);
            if (codec == null) return null;
            int w = codec.Info.Width, h = codec.Info.Height;
            if (w <= 0 || h <= 0) return null;

            // JPEG decodes straight to 1/2, 1/4 or 1/8 of its size, which is much quicker than decoding it all and scaling.
            var scale = Math.Min(1f, maxSide / (float)Math.Max(w, h));
            var size = codec.GetScaledDimensions(scale);
            var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var decoded = new SKBitmap(info);
            var result = codec.GetPixels(info, decoded.GetPixels());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                decoded.Dispose();
                return null;
            }
            var fitted = Fit(decoded, maxSide);
            var oriented = Orient(fitted, codec.EncodedOrigin);
            if (codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom)
                (w, h) = (h, w);
            using (oriented) return new DecodedImage(ToBitmap(oriented), w, h);
        }
        catch { return null; }
    }

    /// <summary>Scales down to <paramref name="maxSide"/> when the codec couldn't; disposes what it replaces.</summary>
    private static SKBitmap Fit(SKBitmap bmp, int maxSide)
    {
        if (Math.Max(bmp.Width, bmp.Height) <= maxSide) return bmp;
        var k = maxSide / (double)Math.Max(bmp.Width, bmp.Height);
        var info = new SKImageInfo(Math.Max(1, (int)(bmp.Width * k)), Math.Max(1, (int)(bmp.Height * k)), SKColorType.Bgra8888, SKAlphaType.Premul);
        var scaled = bmp.Resize(info, new SKSamplingOptions(SKCubicResampler.Mitchell)) ?? bmp;
        if (scaled != bmp) bmp.Dispose();
        return scaled;
    }

    /// <summary>Turns a photo the way its EXIF orientation says; disposes what it replaces.</summary>
    private static SKBitmap Orient(SKBitmap src, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default) return src;
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int w = swap ? src.Height : src.Width, h = swap ? src.Width : src.Height;
        var dst = new SKBitmap(new SKImageInfo(w, h, src.ColorType, src.AlphaType));
        using (var c = new SKCanvas(dst))
        {
            switch (origin)
            {
                case SKEncodedOrigin.TopRight: c.Translate(w, 0); c.Scale(-1, 1); break;
                case SKEncodedOrigin.BottomRight: c.Translate(w, h); c.RotateDegrees(180); break;
                case SKEncodedOrigin.BottomLeft: c.Translate(0, h); c.Scale(1, -1); break;
                case SKEncodedOrigin.LeftTop: c.RotateDegrees(90); c.Scale(1, -1); break;
                case SKEncodedOrigin.RightTop: c.Translate(w, 0); c.RotateDegrees(90); break;
                case SKEncodedOrigin.RightBottom: c.Translate(w, h); c.RotateDegrees(-90); c.Scale(1, -1); break;
                case SKEncodedOrigin.LeftBottom: c.Translate(0, h); c.RotateDegrees(-90); break;
            }
            c.DrawBitmap(src, 0, 0, SKSamplingOptions.Default);
        }
        src.Dispose();
        return dst;
    }

    /// <summary>Copies Skia's pixels into an Avalonia bitmap (which may be made on any thread).</summary>
    public static Bitmap ToBitmap(SKBitmap bmp)
    {
        if (bmp.ColorType != SKColorType.Bgra8888 || bmp.AlphaType != SKAlphaType.Premul)
        {
            using var converted = new SKBitmap(new SKImageInfo(bmp.Width, bmp.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var c = new SKCanvas(converted)) c.DrawBitmap(bmp, 0, 0, SKSamplingOptions.Default);
            return ToBitmap(converted);
        }
        return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, bmp.GetPixels(), new PixelSize(bmp.Width, bmp.Height), new Vector(96, 96), bmp.RowBytes);
    }

    // ---------- PDF ----------

    // PDFium isn't thread-safe: one page at a time, whichever preview asks.
    private static readonly SemaphoreSlim PdfGate = new(1, 1);

    /// <summary>PDFtoImage ships PDFium for Windows (x64, x86, arm64), macOS (x64, arm64) and Linux.</summary>
    public static bool CanRenderPdf => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

    /// <summary>Each page's size in points; throws for a file that isn't a PDF or needs a password.</summary>
    public static async Task<IReadOnlyList<Size>> PdfPageSizes(byte[] pdf, CancellationToken ct)
    {
        await PdfGate.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) return PageSizes(pdf);
                throw new PlatformNotSupportedException();
            }, ct);
        }
        finally { PdfGate.Release(); }
    }

    /// <summary>One page, <paramref name="widthPx"/> pixels wide, on white.</summary>
    public static async Task<Bitmap> RenderPdfPage(byte[] pdf, int page, int widthPx, CancellationToken ct)
    {
        await PdfGate.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()) return RenderPage(pdf, page, widthPx);
                throw new PlatformNotSupportedException();
            }, ct);
        }
        finally { PdfGate.Release(); }
    }

    [SupportedOSPlatform("windows"), SupportedOSPlatform("macos"), SupportedOSPlatform("linux")]
    private static List<Size> PageSizes(byte[] pdf) => Conversion.GetPageSizes(pdf).Select(s => new Size(s.Width, s.Height)).ToList();

    [SupportedOSPlatform("windows"), SupportedOSPlatform("macos"), SupportedOSPlatform("linux")]
    private static Bitmap RenderPage(byte[] pdf, int page, int widthPx)
    {
        var options = new RenderOptions { Width = widthPx, WithAspectRatio = true, BackgroundColor = SKColors.White, WithAnnotations = true };
        using var bmp = Conversion.ToImage(pdf, page, options: options);
        return ToBitmap(bmp);
    }
}
