using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Orbit.Services;

namespace Orbit.Views;

/// <summary>A tag's icon in the tag's color: the vector icon from <see cref="TagIcons"/>, or the stored text if it isn't one.</summary>
public sealed class TagGlyph : FrameworkElement
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(string), typeof(TagGlyph),
        new FrameworkPropertyMetadata(TagIcons.Default, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(TagGlyph),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public string? Icon { get => (string?)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    public TagGlyph()
    {
        Width = Height = 14;
        SnapsToDevicePixels = true;
    }

    /// <summary>Gradient and inner edge like Windows' icons (ORBIT_FLAT_ICONS=1 turns it off, for comparing).</summary>
    public static bool Shaded { get; set; } = Environment.GetEnvironmentVariable("ORBIT_FLAT_ICONS") != "1";

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Geometry, object> Thicknesses = new();

    /// <summary>About how thick a shape is, in icon units: twice its area over its outline's length.</summary>
    private static double Thickness(Geometry g) => (double)Thicknesses.GetValue(g, geo =>
    {
        double length = 0;
        foreach (var f in geo.GetFlattenedPathGeometry().Figures)
        {
            var prev = f.StartPoint;
            foreach (var s in f.Segments)
                if (s is PolyLineSegment pl) foreach (var p in pl.Points) { length += (p - prev).Length; prev = p; }
                else if (s is LineSegment l) { length += (l.Point - prev).Length; prev = l.Point; }
            if (f.IsClosed) length += (f.StartPoint - prev).Length;
        }
        return length > 0 ? 2 * geo.GetArea() / length : 0;
    });

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromArgb(a.A, (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(RenderSize.Width, RenderSize.Height);
        if (size <= 0) return;
        var x = (RenderSize.Width - size) / 2;
        var y = (RenderSize.Height - size) / 2;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // whole box takes clicks and tooltips
        var fill = Fill ?? Brushes.Gray;
        if (TagIcons.Find(Icon) is { } icon)
        {
            var vb = icon.ViewBox;
            var scale = size / Math.Max(vb.Width, vb.Height);
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, x - vb.X * scale, y - vb.Y * scale));
            if (Shaded && fill is SolidColorBrush { Color: var c })
            {
                // Like Windows' own colour icons: lighter at the top, deeper at the bottom (one gradient across the whole
                // icon, slightly diagonal), and a darker edge just inside each shape, so nothing grows or changes shape.
                var shade = new LinearGradientBrush(Mix(c, Colors.White, 0.24), Mix(c, Colors.Black, 0.14),
                    new Point(vb.X, vb.Y), new Point(vb.X + vb.Width * 0.22, vb.Bottom)) { MappingMode = BrushMappingMode.Absolute };
                shade.Freeze();
                var px = 1 / scale; // one device-independent pixel, in icon units
                var edge = new Pen(new SolidColorBrush(Color.FromArgb(120, (byte)(c.R * 0.4), (byte)(c.G * 0.4), (byte)(c.B * 0.4))), 2 * px);
                edge.Freeze();
                foreach (var g in icon.Shapes)
                {
                    dc.DrawGeometry(shade, null, g);
                    if (size < 20 || Thickness(g) * scale < 4.5) continue; // small icons and thin line icons: an edge would swallow them
                    dc.PushClip(g);
                    dc.DrawGeometry(null, edge, g);
                    dc.Pop();
                }
            }
            else foreach (var g in icon.Shapes) dc.DrawGeometry(fill, null, g);
            dc.Pop();
            return;
        }
        // Not an icon name: an emoji or symbol someone stored. Draw it as text, centered.
        var text = new FormattedText(Icon ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI Symbol, Segoe UI Emoji, Segoe Fluent Icons"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            size * 0.9, fill, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(text, new Point((RenderSize.Width - text.Width) / 2, (RenderSize.Height - text.Height) / 2));
    }
}
