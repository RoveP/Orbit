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
                foreach (var g in icon.Shapes) dc.DrawGeometry(fill, null, g);
            return;
        }
        // Not an icon name: an emoji or symbol someone stored. Draw it as text, centered.
        var text = new FormattedText(Icon ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, size * 0.9, fill);
        dc.DrawText(text, new Point((Bounds.Width - text.Width) / 2, (Bounds.Height - text.Height) / 2));
    }
}
