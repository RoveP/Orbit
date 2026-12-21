using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Orbit.Views;

/// <summary>Small any-color picker: a saturation/brightness square, a hue bar and a hex box.</summary>
public sealed class ColorPicker : StackPanel
{
    private readonly Border _sv = new() { Height = 120, CornerRadius = new CornerRadius(6), ClipToBounds = true, Cursor = Cursors.Cross };
    private readonly Canvas _svCanvas = new();
    private readonly Ellipse _svThumb = new() { Width = 12, Height = 12, Stroke = Brushes.White, StrokeThickness = 2, IsHitTestVisible = false };
    private readonly Border _hue = new() { Height = 12, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 10, 0, 0), Cursor = Cursors.Hand };
    private readonly Canvas _hueCanvas = new();
    private readonly Ellipse _hueThumb = new() { Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 2, IsHitTestVisible = false };
    private readonly TextBox _hex = new() { Width = 96, FontFamily = new FontFamily("Consolas"), VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Border _preview = new() { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Margin = new Thickness(10, 0, 0, 0) };
    private double _h, _s = 0.7, _v = 0.8;
    private bool _updating;

    public event Action<string>? ColorChanged;

    public string Hex { get; private set; } = "#000000";

    public ColorPicker()
    {
        var svBack = new Border { Background = new LinearGradientBrush(Colors.White, Colors.Transparent, 0) };
        var hueLayer = new Border();
        var black = new Border { Background = new LinearGradientBrush(Colors.Transparent, Colors.Black, 90) };
        var svGrid = new Grid();
        svGrid.Children.Add(hueLayer);
        svGrid.Children.Add(svBack);
        svGrid.Children.Add(black);
        svGrid.Children.Add(_svCanvas);
        _svCanvas.Children.Add(_svThumb);
        _sv.Child = svGrid;
        _sv.Tag = hueLayer;
        Children.Add(_sv);

        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (var i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(FromHsv(i * 60 % 360, 1, 1), i / 6.0));
        var hueGrid = new Grid();
        hueGrid.Children.Add(new Border { Background = rainbow, CornerRadius = new CornerRadius(6) });
        hueGrid.Children.Add(_hueCanvas);
        _hueCanvas.Children.Add(_hueThumb);
        _hue.Child = hueGrid;
        Children.Add(_hue);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        row.Children.Add(new TextBlock { Text = "Hex", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        row.Children.Add(_hex);
        row.Children.Add(_preview);
        Children.Add(row);

        Hook(_sv, p => { _s = Math.Clamp(p.X / _sv.ActualWidth, 0, 1); _v = 1 - Math.Clamp(p.Y / _sv.ActualHeight, 0, 1); Update(true); });
        Hook(_hue, p => { _h = Math.Clamp(p.X / _hue.ActualWidth, 0, 1) * 359.9; Update(true); });
        _sv.SizeChanged += (_, _) => Update(false);
        _hex.TextChanged += (_, _) =>
        {
            if (_updating) return;
            if (Core.TagPalette.Parse(_hex.Text) is { } hex && !hex.Equals(Hex, StringComparison.OrdinalIgnoreCase)) SetColor(hex, raise: true, keepText: true);
        };
    }

    public void SetColor(string hex, bool raise = false, bool keepText = false)
    {
        Color c;
        try { c = (Color)ColorConverter.ConvertFromString(hex); } catch { return; }
        ToHsv(c, out var h, out _s, out _v);
        if (_s > 0.01 && _v > 0.01) _h = h; // keep the hue when picking grays and black
        Update(raise, keepText);
    }

    private void Hook(FrameworkElement el, Action<Point> set)
    {
        el.MouseLeftButtonDown += (_, e) => { el.CaptureMouse(); set(e.GetPosition(el)); e.Handled = true; };
        el.MouseMove += (_, e) => { if (el.IsMouseCaptured) set(e.GetPosition(el)); };
        el.MouseLeftButtonUp += (_, _) => el.ReleaseMouseCapture();
    }

    private void Update(bool raise, bool keepText = false)
    {
        var c = FromHsv(_h, _s, _v);
        Hex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        ((Border)_sv.Tag).Background = new SolidColorBrush(FromHsv(_h, 1, 1));
        _preview.Background = new SolidColorBrush(c);
        Canvas.SetLeft(_svThumb, _s * _sv.ActualWidth - 6);
        Canvas.SetTop(_svThumb, (1 - _v) * _sv.ActualHeight - 6);
        _svThumb.Stroke = _v > 0.55 && _s < 0.4 ? Brushes.Black : Brushes.White;
        Canvas.SetLeft(_hueThumb, _h / 360 * _hue.ActualWidth - 7);
        Canvas.SetTop(_hueThumb, -1);
        if (!keepText)
        {
            _updating = true;
            _hex.Text = Hex;
            _updating = false;
        }
        if (raise) ColorChanged?.Invoke(Hex);
    }

    private static Color FromHsv(double h, double s, double v)
    {
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = (int)(h / 60) switch
        {
            0 => (c, x, 0.0), 1 => (x, c, 0.0), 2 => (0.0, c, x),
            3 => (0.0, x, c), 4 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    private static void ToHsv(Color c, out double h, out double s, out double v)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        s = max == 0 ? 0 : d / max;
        v = max;
    }
}
