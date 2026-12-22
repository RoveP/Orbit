using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.Views;

/// <summary>
/// A glyph of Windows' icon font (Segoe Fluent Icons), laid out like text in it, as the first Orbit drew its toolbar icons.
/// Where the font is missing (macOS), <see cref="Fallback"/> is drawn in the same box.
/// </summary>
public sealed class FontIcon : Control
{
    public static readonly StyledProperty<string?> GlyphProperty = AvaloniaProperty.Register<FontIcon, string?>(nameof(Glyph));
    public static readonly StyledProperty<double> FontSizeProperty = TextElement.FontSizeProperty.AddOwner<FontIcon>();
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<FontIcon>();
    public static readonly StyledProperty<TagIcon?> FallbackProperty = AvaloniaProperty.Register<FontIcon, TagIcon?>(nameof(Fallback));

    static FontIcon()
    {
        AffectsMeasure<FontIcon>(GlyphProperty, FontSizeProperty);
        AffectsRender<FontIcon>(ForegroundProperty, FallbackProperty);
    }

    public string? Glyph { get => GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public double FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public TagIcon? Fallback { get => GetValue(FallbackProperty); set => SetValue(FallbackProperty, value); }

    private static readonly Typeface? IconFace = FindFace();

    private static Typeface? FindFace()
    {
        foreach (var name in new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" })
            if (FontManager.Current.TryGetGlyphTypeface(new Typeface(name), out var g) && g.FamilyName == name) return new Typeface(name);
        return null;
    }

    /// <summary>True when the icon font is there (Windows 10 and 11).</summary>
    public static bool HasFont => IconFace != null;

    private FormattedText? Text() => IconFace is { } face && !string.IsNullOrEmpty(Glyph)
        ? new FormattedText(Glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, FontSize, Foreground ?? Brushes.White)
        : null;

    protected override Size MeasureOverride(Size availableSize) =>
        Text() is { } t ? new Size(t.WidthIncludingTrailingWhitespace, t.Height) : new Size(FontSize, FontSize);

    public override void Render(DrawingContext context)
    {
        if (Text() is { } t)
        {
            context.DrawText(t, new Point((Bounds.Width - t.WidthIncludingTrailingWhitespace) / 2, (Bounds.Height - t.Height) / 2));
            return;
        }
        if (Fallback is not { } icon) return;
        var size = Math.Min(Bounds.Width, Bounds.Height) * 0.86;
        TagGlyph.DrawFlat(context, icon, Foreground ?? Brushes.White, new Rect((Bounds.Width - size) / 2, (Bounds.Height - size) / 2, size, size));
    }
}
