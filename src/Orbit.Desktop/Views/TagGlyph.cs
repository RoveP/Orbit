using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.Views;

/// <summary>An attribute's icon in a value's color: the vector icon from <see cref="TagIcons"/>, or the stored text if it isn't one.</summary>
public sealed class TagGlyph : Control
{
    public static readonly StyledProperty<string?> IconProperty = AvaloniaProperty.Register<TagGlyph, string?>(nameof(Icon), TagIcons.Default);
    public static readonly StyledProperty<IBrush?> FillProperty = AvaloniaProperty.Register<TagGlyph, IBrush?>(nameof(Fill), Brushes.Gray);

    static TagGlyph() => AffectsRender<TagGlyph>(IconProperty, FillProperty);

    public TagGlyph()
    {
        Width = Height = 14;
    }

    public string? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public IBrush? Fill { get => GetValue(FillProperty); set => SetValue(FillProperty, value); }

    /// <summary>The icon-wide gradient, as seen by one shape: gradient points are measured from the shape's own corner.</summary>
    private static LinearGradientBrush Shade(Color c, Rect icon, Rect shape) => new()
    {
        StartPoint = new RelativePoint(icon.X - shape.X, icon.Y - shape.Y, RelativeUnit.Absolute),
        EndPoint = new RelativePoint(icon.X + icon.Width * 0.22 - shape.X, icon.Bottom - shape.Y, RelativeUnit.Absolute),
        GradientStops = { new GradientStop(Mix(c, Colors.White, 0.24), 0), new GradientStop(Mix(c, Colors.Black, 0.14), 1) },
    };

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromArgb(a.A, (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Geometry, object> Thicknesses = new();

    /// <summary>
    /// About how thick a shape is, in icon units: twice its area over its outline's length. The area is counted on a grid,
    /// since a geometry here can't tell it.
    /// </summary>
    private static double Thickness(Geometry g) => (double)Thicknesses.GetValue(g, static geo =>
    {
        const int n = 48;
        var b = geo.Bounds;
        var inside = 0;
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
                if (geo.FillContains(new Point(b.X + (i + 0.5) * b.Width / n, b.Y + (j + 0.5) * b.Height / n))) inside++;
        return geo.ContourLength > 0 ? 2 * b.Width * b.Height * inside / (n * n) / geo.ContourLength : 0;
    });

    public override void Render(DrawingContext dc)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;
        var x = (Bounds.Width - size) / 2;
        var y = (Bounds.Height - size) / 2;
        dc.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // the whole box takes clicks and tooltips
        var fill = Fill ?? Brushes.Gray;
        if (TagIcons.Find(Icon) is { } icon)
        {
            var vb = icon.ViewBox;
            var scale = size / Math.Max(vb.Width, vb.Height);
            using (dc.PushTransform(new Matrix(scale, 0, 0, scale, x - vb.X * scale, y - vb.Y * scale)))
            {
                if (fill is not ISolidColorBrush { Color: var c })
                {
                    foreach (var g in icon.Shapes) dc.DrawGeometry(fill, null, g);
                    return;
                }
                // As the WPF app: lighter at the top, deeper at the bottom (one gradient across the whole icon, slightly
                // diagonal), and a darker edge just inside each shape, so nothing grows or changes shape.
                var edge = new Pen(new SolidColorBrush(Color.FromArgb(120, (byte)(c.R * 0.4), (byte)(c.G * 0.4), (byte)(c.B * 0.4))), 2 / scale);
                foreach (var g in icon.Shapes)
                {
                    dc.DrawGeometry(Shade(c, vb, g.Bounds), null, g);
                    if (size < 20 || Thickness(g) * scale < 4.5) continue; // small icons and thin line icons: an edge would swallow them
                    using (dc.PushGeometryClip(g)) dc.DrawGeometry(null, edge, g);
                }
            }
            return;
        }
        // Not an icon name: an emoji or symbol someone stored. Draw it as text, centered.
        var text = new FormattedText(Icon ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, size * 0.9, fill);
        dc.DrawText(text, new Point((Bounds.Width - text.Width) / 2, (Bounds.Height - text.Height) / 2));
    }
}
