using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Orbit.Views;

/// <summary>
/// A see-through picture of what's being dragged (a tag row, or the file rows) that follows the mouse inside the window,
/// so you can see what you're moving. Use around DragDrop.DoDragDrop: <c>using (DragGhost.Start(row, source)) DoDragDrop(...)</c>.
/// It draws in the window's adorner layer and never takes the mouse, so drop targets work as before.
/// </summary>
public sealed class DragGhost : Adorner, IDisposable
{
    private readonly UIElement _root;
    private readonly UIElement _source;
    private readonly AdornerLayer _layer;
    private readonly FrameworkElement _visual;
    private readonly Point _grab; // where in the row the mouse took hold of it
    private Point _pos;
    private bool _visible;
    private const double GhostMaxWidth = 360;

    /// <summary>The picture that follows the mouse (for the self-test).</summary>
    internal FrameworkElement Card => _visual;

    private DragGhost(UIElement root, AdornerLayer layer, UIElement source, FrameworkElement visual, Point grab) : base(root)
    {
        _root = root; _layer = layer; _source = source; _visual = visual; _grab = grab;
        IsHitTestVisible = false;
        AddVisualChild(_visual);
        _layer.Add(this);
        DragDrop.AddGiveFeedbackHandler(_source, OnGiveFeedback);
        Follow();
    }

    /// <summary>
    /// Starts a ghost of <paramref name="row"/> (null: no ghost). <paramref name="count"/> above 1 adds a badge ("3").
    /// <paramref name="source"/> is the element passed to DoDragDrop.
    /// </summary>
    public static DragGhost? Start(FrameworkElement? row, UIElement source, int count = 1)
    {
        if (row == null || row.ActualWidth < 1 || row.ActualHeight < 1) return null;
        if (Window.GetWindow(row)?.Content is not UIElement root || AdornerLayer.GetAdornerLayer(root) is not { } layer) return null;
        try
        {
            // Long rows (all the columns of the details view) are cut to the start of the row, fading out at the cut.
            var w = Math.Min(row.ActualWidth, GhostMaxWidth);
            var h = row.ActualHeight;
            var cut = w < row.ActualWidth;
            var dpi = VisualTreeHelper.GetDpi(row);
            // Drawn from the whole window, shifted so the row sits at 0,0 and cut to the row by the bitmap's size. (Rendering
            // the row itself, or a brush of it, leaves it blank or offset by where it sits in its list.)
            var at = row.TransformToAncestor(root).Transform(new Point(0, 0));
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
                dc.DrawRectangle(new VisualBrush(root), null, new Rect(-at.X, -at.Y, root.RenderSize.Width, root.RenderSize.Height));
            var bmp = new RenderTargetBitmap((int)Math.Ceiling(w * dpi.DpiScaleX), (int)Math.Ceiling(h * dpi.DpiScaleY),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bmp.Render(dv);
            bmp.Freeze();

            var card = new Grid { Width = w, Height = h, Opacity = 0.9 };
            if (cut)
                card.OpacityMask = new LinearGradientBrush(
                    [new GradientStop(Colors.Black, 0), new GradientStop(Colors.Black, (w - 48) / w), new GradientStop(Colors.Transparent, 1)], 0);
            card.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(5),
                Background = (Brush?)row.TryFindResource("SolidBackgroundFillColorTertiaryBrush") ?? Brushes.DimGray,
                BorderBrush = (Brush?)row.TryFindResource("AccentFillColorDefaultBrush") ?? Brushes.SteelBlue,
                BorderThickness = new Thickness(1),
            });
            card.Children.Add(new Image { Source = bmp, Stretch = Stretch.None });
            if (count > 1)
                card.Children.Add(new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -8, -8, 0), MinWidth = 20, Height = 20, CornerRadius = new CornerRadius(10), Padding = new Thickness(6, 0, 6, 0),
                    Background = (Brush?)row.TryFindResource("AccentFillColorDefaultBrush") ?? Brushes.SteelBlue,
                    Child = new TextBlock
                    {
                        Text = count.ToString("N0"), FontSize = 11.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Foreground = (Brush?)row.TryFindResource("TextOnAccentFillColorPrimaryBrush") ?? Brushes.White,
                    },
                });
            card.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.35 };
            card.Measure(new Size(w, h));
            card.Arrange(new Rect(0, 0, w, h));
            var grab = row.PointFromScreen(CursorScreen());
            grab.X = Math.Clamp(grab.X, 0, w - 24); // grabbed far right on a long row: keep the ghost by the mouse
            grab.Y = Math.Clamp(grab.Y, 0, h);
            return new DragGhost(root, layer, source, card, grab);
        }
        catch { return null; } // a missing ghost must never stop the drag
    }

    private void OnGiveFeedback(object sender, GiveFeedbackEventArgs e) => Follow();

    /// <summary>Moves to the mouse; hides while the mouse is outside this window.</summary>
    private void Follow()
    {
        var p = _root.PointFromScreen(CursorScreen());
        var inside = p.X >= 0 && p.Y >= 0 && p.X <= _root.RenderSize.Width && p.Y <= _root.RenderSize.Height;
        var pos = new Point(p.X - _grab.X, p.Y - _grab.Y);
        if (inside == _visible && pos == _pos) return;
        _visible = inside;
        _pos = pos;
        _visual.Visibility = inside ? Visibility.Visible : Visibility.Hidden;
        InvalidateArrange();
    }

    public void Dispose()
    {
        DragDrop.RemoveGiveFeedbackHandler(_source, OnGiveFeedback);
        _layer.Remove(this);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _visual;

    protected override Size MeasureOverride(Size constraint)
    {
        _visual.Measure(constraint);
        return _root.RenderSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _visual.Arrange(new Rect(_pos, _visual.DesiredSize));
        return finalSize;
    }

    private static Point CursorScreen()
    {
        GetCursorPos(out var pt);
        return new Point(pt.X, pt.Y);
    }

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT pt);
}

/// <summary>A line across the top or bottom of a row: where a dragged row will be put.</summary>
public sealed class InsertionLine : Adorner
{
    private readonly bool _below;
    private readonly Pen _pen;

    private InsertionLine(UIElement row, bool below, Brush brush) : base(row)
    {
        _below = below;
        // Not frozen: the accent brush is the theme's live one, which can't be.
        _pen = new Pen(brush, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        IsHitTestVisible = false;
    }

    private static InsertionLine? _current;

    /// <summary>Shows the line on <paramref name="row"/> (replacing any other); null hides it.</summary>
    public static void Show(FrameworkElement? row, bool below)
    {
        if (_current != null && _current.AdornedElement == row && _current._below == below) return;
        Hide();
        if (row == null || AdornerLayer.GetAdornerLayer(row) is not { } layer) return;
        var brush = (Brush?)row.TryFindResource("AccentFillColorDefaultBrush") ?? Brushes.SteelBlue;
        _current = new InsertionLine(row, below, brush);
        layer.Add(_current);
    }

    public static void Hide()
    {
        if (_current == null) return;
        AdornerLayer.GetAdornerLayer(_current.AdornedElement)?.Remove(_current);
        _current = null;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = AdornedElement.RenderSize;
        var y = _below ? size.Height : 0;
        dc.DrawLine(_pen, new Point(4, y), new Point(size.Width - 4, y));
        dc.DrawEllipse(_pen.Brush, null, new Point(4, y), 3, 3);
    }
}
