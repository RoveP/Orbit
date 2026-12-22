using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Orbit.Desktop.Views;

/// <summary>
/// A one-color outline icon, drawn on a 16×16 grid and scaled to <see cref="Size"/>: stands in for the WPF app's Segoe Fluent
/// Icons glyphs (that font is Windows only), at the same size. The line keeps its thickness at every size. Takes the text color.
/// </summary>
public sealed class Symbol : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<Symbol, Geometry?>(nameof(Data));
    /// <summary>The name of an icon in Styles.axaml, instead of <see cref="Data"/>.</summary>
    public static readonly StyledProperty<string?> KeyProperty = AvaloniaProperty.Register<Symbol, string?>(nameof(Key));
    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<Symbol, double>(nameof(Size), 14);
    public static readonly StyledProperty<double> ThicknessProperty = AvaloniaProperty.Register<Symbol, double>(nameof(Thickness), 1.1);
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<Symbol>();

    static Symbol()
    {
        AffectsRender<Symbol>(DataProperty, KeyProperty, ThicknessProperty, ForegroundProperty);
        AffectsMeasure<Symbol>(SizeProperty);
        VerticalAlignmentProperty.OverrideDefaultValue<Symbol>(Avalonia.Layout.VerticalAlignment.Center);
        HorizontalAlignmentProperty.OverrideDefaultValue<Symbol>(Avalonia.Layout.HorizontalAlignment.Center);
    }

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public string? Key { get => GetValue(KeyProperty); set => SetValue(KeyProperty, value); }
    public double Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public double Thickness { get => GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    public override void Render(DrawingContext dc)
    {
        dc.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // the whole box takes clicks and tooltips
        var g = Data ?? (Key != null && Application.Current!.Styles.TryGetResource(Key, null, out var r) ? r as Geometry : null);
        if (g == null) return;
        var scale = Size / 16;
        var pen = new Pen(Foreground, Thickness / scale, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (dc.PushTransform(new Matrix(scale, 0, 0, scale, (Bounds.Width - Size) / 2, (Bounds.Height - Size) / 2)))
            dc.DrawGeometry(null, pen, g);
    }
}

/// <summary>
/// A plain folder as main shows it (Explorer's yellow one). Folders with an icon of their own (Downloads, apps, a custom icon)
/// show that instead, see <see cref="ViewModels.ItemViewModel"/>.
/// </summary>
public sealed class FolderPicture : Control
{
    private static readonly Geometry Back = Geometry.Parse("M1,4.2 A1.2,1.2 0 0 1 2.2,3 H7.4 A1.6,1.6 0 0 1 8.5,3.45 L10,4.9 H17.8 A1.2,1.2 0 0 1 19,6.1 V15.8 A1.2,1.2 0 0 1 17.8,17 H2.2 A1.2,1.2 0 0 1 1,15.8 Z");
    private static readonly Geometry Front = Geometry.Parse("M1,7.1 H7.6 A1.6,1.6 0 0 0 8.7,6.65 L9.3,6.1 A1,1 0 0 1 10,5.8 H18 A1,1 0 0 1 19,6.8 V15.8 A1.2,1.2 0 0 1 17.8,17 H2.2 A1.2,1.2 0 0 1 1,15.8 Z");
    private static readonly IBrush BackFill = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#FBB917"));
    private static readonly IBrush Edge = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#40905000"));
    private static readonly IBrush FrontFill = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#FFE69A"), 0), new GradientStop(Color.Parse("#FFC73A"), 1) },
    }.ToImmutable();

    public override void Render(DrawingContext dc)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;
        var scale = size / 20;
        using (dc.PushTransform(new Matrix(scale, 0, 0, scale, (Bounds.Width - size) / 2, (Bounds.Height - size) / 2)))
        {
            dc.DrawGeometry(BackFill, null, Back);
            dc.DrawGeometry(FrontFill, null, Front);
            using (dc.PushGeometryClip(Front)) dc.FillRectangle(Edge, new Rect(1, 16.3, 18, 0.7));
        }
    }
}
