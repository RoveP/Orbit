using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Orbit.Views;

/// <summary>
/// Two-tone 16×16 outline icon: most lines in the text color, a few in the accent color.
/// Kind names: newfolder, cut, copy, paste, rename, delete, tag, sort, details, icons, preview.
/// </summary>
public sealed class DuoIcon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(DuoIcon),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(DuoIcon),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(nameof(Accent), typeof(Brush), typeof(DuoIcon),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x9B, 0x6B, 0xE0)), FrameworkPropertyMetadataOptions.AffectsRender));

    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }

    /// <summary>(lines in the text color, lines in the accent color). Outlines only, no fills.</summary>
    private static readonly Dictionary<string, (string Line, string Accent)> Shapes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["newfolder"] = ("M1.5,4 A1,1 0 0 1 2.5,3 H6 L7.5,4.5 H13.5 A1,1 0 0 1 14.5,5.5 V12.5 A1,1 0 0 1 13.5,13.5 H2.5 A1,1 0 0 1 1.5,12.5 Z",
                         "M8,7 V11.5 M5.75,9.25 H10.25"),
        ["cut"] = ("M5.6,10.4 L11,1.8 M10.4,10.4 L5,1.8",
                   "M2.5,12 A2,2 0 1 0 6.5,12 A2,2 0 1 0 2.5,12 Z M9.5,12 A2,2 0 1 0 13.5,12 A2,2 0 1 0 9.5,12 Z"),
        ["copy"] = ("M5.5,3 A1.5,1.5 0 0 1 7,1.5 H12 A1.5,1.5 0 0 1 13.5,3 V10 A1.5,1.5 0 0 1 12,11.5 H10.5",
                    "M2.5,6 A1.5,1.5 0 0 1 4,4.5 H9 A1.5,1.5 0 0 1 10.5,6 V13 A1.5,1.5 0 0 1 9,14.5 H4 A1.5,1.5 0 0 1 2.5,13 Z"),
        ["paste"] = ("M5.5,2.5 H4 A1.5,1.5 0 0 0 2.5,4 V13 A1.5,1.5 0 0 0 4,14.5 H12 A1.5,1.5 0 0 0 13.5,13 V4 A1.5,1.5 0 0 0 12,2.5 H10.5 M5.5,8 H10.5 M5.5,10.75 H9",
                     "M6,1 H10 A0.5,0.5 0 0 1 10.5,1.5 V3.5 A0.5,0.5 0 0 1 10,4 H6 A0.5,0.5 0 0 1 5.5,3.5 V1.5 A0.5,0.5 0 0 1 6,1 Z"),
        ["rename"] = ("M2.5,13.5 L3.2,10.6 L10.8,3 A1.1,1.1 0 0 1 12.4,3 L13,3.6 A1.1,1.1 0 0 1 13,5.2 L5.4,12.8 Z M9.4,4.4 L11.6,6.6",
                      "M8,14.5 H14"),
        ["delete"] = ("M3.8,4.5 L4.7,13.3 A1.3,1.3 0 0 0 6,14.5 H10 A1.3,1.3 0 0 0 11.3,13.3 L12.2,4.5 M2.2,4.5 H13.8 M6,4.5 V2.8 A1,1 0 0 1 7,1.8 H9 A1,1 0 0 1 10,2.8 V4.5",
                      "M6.8,7 V11.8 M9.2,7 V11.8"),
        ["tag"] = ("M1.8,2.8 A1,1 0 0 1 2.8,1.8 H7.2 A1,1 0 0 1 7.9,2.1 L14,8.2 A1,1 0 0 1 14,9.6 L9.6,14 A1,1 0 0 1 8.2,14 L2.1,7.9 A1,1 0 0 1 1.8,7.2 Z",
                   "M3.9,5 A1.1,1.1 0 1 0 6.1,5 A1.1,1.1 0 1 0 3.9,5 Z"),
        ["sort"] = ("M4.5,13.5 V2.5 M2,5 L4.5,2.5 L7,5", "M11.5,2.5 V13.5 M9,11 L11.5,13.5 L14,11"),
        ["details"] = ("M7,3.5 H14.5 M7,8 H14.5 M7,12.5 H14.5",
                       "M1.5,2.5 H4.5 V4.5 H1.5 Z M1.5,7 H4.5 V9 H1.5 Z M1.5,11.5 H4.5 V13.5 H1.5 Z"),
        ["icons"] = ("M9,3 A1,1 0 0 1 10,2 H13 A1,1 0 0 1 14,3 V6 A1,1 0 0 1 13,7 H10 A1,1 0 0 1 9,6 Z M2,10 A1,1 0 0 1 3,9 H6 A1,1 0 0 1 7,10 V13 A1,1 0 0 1 6,14 H3 A1,1 0 0 1 2,13 Z",
                     "M2,3 A1,1 0 0 1 3,2 H6 A1,1 0 0 1 7,3 V6 A1,1 0 0 1 6,7 H3 A1,1 0 0 1 2,6 Z M9,10 A1,1 0 0 1 10,9 H13 A1,1 0 0 1 14,10 V13 A1,1 0 0 1 13,14 H10 A1,1 0 0 1 9,13 Z"),
        ["preview"] = ("M1.5,4 A1.5,1.5 0 0 1 3,2.5 H13 A1.5,1.5 0 0 1 14.5,4 V12 A1.5,1.5 0 0 1 13,13.5 H3 A1.5,1.5 0 0 1 1.5,12 Z M9,2.5 V13.5",
                       "M10.75,5.5 H12.75 M10.75,8 H12.75"),
    };

    private static readonly Dictionary<string, (Geometry? Line, Geometry? Accent)> Parsed = new(StringComparer.OrdinalIgnoreCase);

    public DuoIcon()
    {
        Width = 16;
        Height = 16;
        SnapsToDevicePixels = true;
    }

    private static (Geometry? Line, Geometry? Accent) Get(string kind)
    {
        if (Parsed.TryGetValue(kind, out var g)) return g;
        if (!Shapes.TryGetValue(kind, out var s)) return default;
        Geometry? P(string d) { if (d.Length == 0) return null; var x = Geometry.Parse(d); x.Freeze(); return x; }
        return Parsed[kind] = (P(s.Line), P(s.Accent));
    }

    protected override void OnRender(DrawingContext dc)
    {
        var (line, accent) = Get(Kind);
        var scale = Math.Min(ActualWidth, ActualHeight) / 16;
        dc.PushTransform(new ScaleTransform(scale, scale));
        if (line != null) dc.DrawGeometry(null, Pen(Foreground), line);
        if (accent != null) dc.DrawGeometry(null, Pen(Accent), accent);
        dc.Pop();
    }

    private static Pen Pen(Brush b) => new(b, 1.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
}
