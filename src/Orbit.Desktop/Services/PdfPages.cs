using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Orbit.Desktop.Services;

/// <summary>Draws PDF pages with the system's own PDF engine (macOS: Core Graphics, what Preview uses). Not available elsewhere yet.</summary>
public sealed class PdfPages : IDisposable
{
    private readonly object _lock = new();
    private nint _doc;

    public static bool IsSupported => OperatingSystem.IsMacOS();
    public int Count { get; }

    private PdfPages(nint doc)
    {
        _doc = doc;
        Count = (int)CGPDFDocumentGetNumberOfPages(doc);
    }

    /// <summary>Null when it isn't a readable PDF, or is protected with a password.</summary>
    public static PdfPages? Open(string path)
    {
        if (!IsSupported) return null;
        var bytes = Encoding.UTF8.GetBytes(path);
        var url = CFURLCreateFromFileSystemRepresentation(0, bytes, bytes.Length, 0);
        if (url == 0) return null;
        var doc = CGPDFDocumentCreateWithURL(url);
        CFRelease(url);
        if (doc == 0) return null;
        if (CGPDFDocumentIsUnlocked(doc) != 0) return new PdfPages(doc);
        CFRelease(doc);
        return null;
    }

    /// <summary>Page <paramref name="number"/> (from 1), <paramref name="width"/> pixels wide.</summary>
    public WriteableBitmap? Render(int number, int width)
    {
        lock (_lock)
        {
            if (_doc == 0) return null;
            var page = CGPDFDocumentGetPage(_doc, (nuint)number); // owned by the document
            if (page == 0) return null;
            const int cropBox = 1;
            var box = CGPDFPageGetBoxRect(page, cropBox);
            var (w, h) = CGPDFPageGetRotationAngle(page) % 180 == 0 ? (box.W, box.H) : (box.H, box.W);
            if (w <= 0 || h <= 0) return null;
            var scale = width / w;
            var height = (int)Math.Clamp(Math.Round(h * scale), 1, 8000);
            var bmp = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using var fb = bmp.Lock();
            var space = CGColorSpaceCreateDeviceRGB();
            const uint bgraPremultiplied = 2 | 2 << 12; // kCGImageAlphaPremultipliedFirst | kCGBitmapByteOrder32Little
            var ctx = CGBitmapContextCreate(fb.Address, (nuint)width, (nuint)height, 8, (nuint)fb.RowBytes, space, bgraPremultiplied);
            CFRelease(space);
            if (ctx == 0) return null;
            try
            {
                CGContextSetRGBFillColor(ctx, 1, 1, 1, 1);
                CGContextFillRect(ctx, new CGRect { W = width, H = height });
                CGContextScaleCTM(ctx, scale, scale);
                CGContextConcatCTM(ctx, CGPDFPageGetDrawingTransform(page, cropBox, new CGRect { W = w, H = h }, 0, 1));
                CGContextDrawPDFPage(ctx, page);
            }
            finally { CFRelease(ctx); }
            return bmp;
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_doc != 0) CFRelease(_doc);
            _doc = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct CGRect { public double X, Y, W, H; }
    [StructLayout(LayoutKind.Sequential)] private struct CGAffineTransform { public double A, B, C, D, Tx, Ty; }

    private const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [DllImport(CF)] private static extern nint CFURLCreateFromFileSystemRepresentation(nint allocator, byte[] path, nint length, byte isDirectory);
    [DllImport(CF)] private static extern void CFRelease(nint o);
    [DllImport(CG)] private static extern nint CGPDFDocumentCreateWithURL(nint url);
    [DllImport(CG)] private static extern byte CGPDFDocumentIsUnlocked(nint doc);
    [DllImport(CG)] private static extern nuint CGPDFDocumentGetNumberOfPages(nint doc);
    [DllImport(CG)] private static extern nint CGPDFDocumentGetPage(nint doc, nuint number);
    [DllImport(CG)] private static extern CGRect CGPDFPageGetBoxRect(nint page, int box);
    [DllImport(CG)] private static extern int CGPDFPageGetRotationAngle(nint page);
    [DllImport(CG)] private static extern CGAffineTransform CGPDFPageGetDrawingTransform(nint page, int box, CGRect rect, int rotate, byte preserveAspect);
    [DllImport(CG)] private static extern nint CGColorSpaceCreateDeviceRGB();
    [DllImport(CG)] private static extern nint CGBitmapContextCreate(nint data, nuint w, nuint h, nuint bits, nuint rowBytes, nint space, uint info);
    [DllImport(CG)] private static extern void CGContextSetRGBFillColor(nint c, double r, double g, double b, double a);
    [DllImport(CG)] private static extern void CGContextFillRect(nint c, CGRect r);
    [DllImport(CG)] private static extern void CGContextScaleCTM(nint c, double x, double y);
    [DllImport(CG)] private static extern void CGContextConcatCTM(nint c, CGAffineTransform t);
    [DllImport(CG)] private static extern void CGContextDrawPDFPage(nint c, nint page);
}
