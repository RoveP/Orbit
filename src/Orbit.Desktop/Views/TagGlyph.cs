using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.Views;

/// <summary>
/// Draws a <see cref="TagIcon"/> in a color, scaled to fit the control. Solid colors are shaded like Windows' own color
/// icons, as the first Orbit drew them: lighter at the top, deeper at the bottom, and on bigger icons a darker edge just
/// inside each shape. ORBIT_FLAT_ICONS=1 turns the shading off, for comparing.
/// </summary>
public sealed class TagGlyph : Control
{
    public static readonly StyledProperty<TagIcon?> IconProperty = AvaloniaProperty.Register<TagGlyph, TagIcon?>(nameof(Icon));
    public static readonly StyledProperty<IBrush?> BrushProperty = AvaloniaProperty.Register<TagGlyph, IBrush?>(nameof(Brush));

    static TagGlyph() => AffectsRender<TagGlyph>(IconProperty, BrushProperty);

    public TagIcon? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public IBrush? Brush { get => GetValue(BrushProperty); set => SetValue(BrushProperty, value); }

    public static bool Shaded { get; set; } = Environment.GetEnvironmentVariable("ORBIT_FLAT_ICONS") != "1";

    public override void Render(DrawingContext context)
    {
        // The whole box takes clicks and tooltips.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Icon is not { } icon || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var size = Math.Min(Bounds.Width, Bounds.Height);
        var box = new Rect((Bounds.Width - size) / 2, (Bounds.Height - size) / 2, size, size);
        var brush = Brush ?? Brushes.Gray;
        if (Shaded && brush is ISolidColorBrush { Color: var c } && c.A > 0) DrawShaded(context, icon, c, box);
        else DrawFlat(context, icon, brush, box);
    }

    /// <summary>Draws an icon in one brush, fitted into a square box.</summary>
    public static void DrawFlat(DrawingContext context, TagIcon icon, IBrush brush, Rect box)
    {
        using (context.PushTransform(Fit(icon, box, out _)))
            foreach (var s in icon.Shapes)
            {
                if (s.Filled) context.DrawGeometry(brush, null, s.Geometry);
                else context.DrawGeometry(null, StrokePen(brush, s.StrokeWidth), s.Geometry);
            }
    }

    private static void DrawShaded(DrawingContext context, TagIcon icon, Color c, Rect box)
    {
        var vb = icon.ViewBox;
        using var _ = context.PushTransform(Fit(icon, box, out var scale));
        // One gradient across the whole icon, slightly diagonal.
        var shade = new ImmutableLinearGradientBrush(
            [new ImmutableGradientStop(0, Mix(c, Colors.White, 0.24)), new ImmutableGradientStop(1, Mix(c, Colors.Black, 0.14))],
            startPoint: new RelativePoint(vb.X, vb.Y, RelativeUnit.Absolute),
            endPoint: new RelativePoint(vb.X + vb.Width * 0.22, vb.Bottom, RelativeUnit.Absolute));
        var px = 1 / scale; // one device-independent pixel, in icon units
        var edge = new Pen(new ImmutableSolidColorBrush(Color.FromArgb(120, (byte)(c.R * 0.4), (byte)(c.G * 0.4), (byte)(c.B * 0.4))), 2 * px);
        var size = box.Width;
        foreach (var s in icon.Shapes)
        {
            if (!s.Filled)
            {
                context.DrawGeometry(null, StrokePen(shade, s.StrokeWidth), s.Geometry);
                continue;
            }
            context.DrawGeometry(shade, null, s.Geometry);
            // Small icons and thin shapes: an edge would swallow them.
            if (size < 20 || Thickness(s.Geometry) * scale < 4.5) continue;
            using (context.PushGeometryClip(s.Geometry))
                context.DrawGeometry(null, edge, s.Geometry);
        }
    }

    private static Matrix Fit(TagIcon icon, Rect box, out double scale)
    {
        var vb = icon.ViewBox;
        scale = box.Width / Math.Max(vb.Width, vb.Height);
        var dx = box.X + (box.Width - vb.Width * scale) / 2 - vb.X * scale;
        var dy = box.Y + (box.Height - vb.Height * scale) / 2 - vb.Y * scale;
        return Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(dx, dy);
    }

    private static Pen StrokePen(IBrush brush, double width) => new(brush, width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromArgb(a.A, (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static readonly ConditionalWeakTable<Geometry, object> Thicknesses = new();

    /// <summary>About how thick a shape is, in icon units: twice its area over its outline's length (both sampled).</summary>
    private static double Thickness(Geometry g) => (double)Thicknesses.GetValue(g, geo =>
    {
        var b = geo.Bounds;
        if (b.Width <= 0 || b.Height <= 0) return 0.0;
        const int n = 96;
        double sx = b.Width / n, sy = b.Height / n;
        var band = Math.Max(sx, sy) * 2;
        var pen = new Pen(Brushes.Black, band);
        int inside = 0, onEdge = 0;
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
            {
                var p = new Point(b.X + (i + 0.5) * sx, b.Y + (j + 0.5) * sy);
                if (geo.FillContains(p)) inside++;
                if (geo.StrokeContains(pen, p)) onEdge++;
            }
        var area = inside * sx * sy;
        var length = onEdge * sx * sy / band;
        return length > 0 ? 2 * area / length : 0.0;
    });
}
