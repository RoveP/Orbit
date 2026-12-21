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
            foreach (var g in icon.Shapes) dc.DrawGeometry(fill, null, g);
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
