using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.Views;

/// <summary>Draws a <see cref="TagIcon"/> in a brush, scaled to fit the control.</summary>
public sealed class TagGlyph : Control
{
    public static readonly StyledProperty<TagIcon?> IconProperty = AvaloniaProperty.Register<TagGlyph, TagIcon?>(nameof(Icon));
    public static readonly StyledProperty<IBrush?> BrushProperty = AvaloniaProperty.Register<TagGlyph, IBrush?>(nameof(Brush));

    static TagGlyph() => AffectsRender<TagGlyph>(IconProperty, BrushProperty);

    public TagIcon? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public IBrush? Brush { get => GetValue(BrushProperty); set => SetValue(BrushProperty, value); }

    public override void Render(DrawingContext context)
    {
        if (Icon is not { } icon || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var brush = Brush ?? Brushes.Gray;
        var vb = icon.ViewBox;
        var scale = Math.Min(Bounds.Width / vb.Width, Bounds.Height / vb.Height);
        var dx = (Bounds.Width - vb.Width * scale) / 2 - vb.X * scale;
        var dy = (Bounds.Height - vb.Height * scale) / 2 - vb.Y * scale;
        using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(dx, dy)))
            foreach (var s in icon.Shapes)
            {
                if (s.Filled) context.DrawGeometry(brush, null, s.Geometry);
                else context.DrawGeometry(null, new Pen(brush, s.StrokeWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), s.Geometry);
            }
    }
}
