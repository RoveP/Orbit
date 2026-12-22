using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views;

/// <summary>Menu entries as the WPF app's: a 14 px outline icon, the text, and the shortcut small at the right.</summary>
public static class Menus
{
    public static MenuItem Item(string header, Action action, bool enabled = true, string? gesture = null, string? icon = null, bool bold = false, string? tip = null)
    {
        var mi = Sub(header, icon);
        mi.IsEnabled = enabled;
        if (bold) mi.FontWeight = FontWeight.SemiBold;
        if (tip != null) ToolTip.SetTip(mi, tip);
        if (gesture != null)
            mi.Header = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children =
                {
                    new TextBlock { Text = header },
                    Gesture(gesture),
                },
            };
        mi.Click += (_, _) => action();
        return mi;
    }

    private static TextBlock Gesture(string text)
    {
        var t = new TextBlock
        {
            Text = text, FontSize = 11, FontWeight = FontWeight.Normal, Margin = new Thickness(25, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Height = 15, ClipToBounds = false, [Grid.ColumnProperty] = 1,
        };
        t[!TextBlock.ForegroundProperty] = t.GetResourceObservable("TextFillColorDisabledBrush").ToBinding();
        return t;
    }

    /// <summary>An entry with a submenu (or the start of a plain one).</summary>
    public static MenuItem Sub(string header, string? icon = null) => new() { Header = header, Icon = icon == null ? null : Glyph(icon) };

    public static MenuItem Check(string header, bool isChecked, Action action, string? gesture = null, string? icon = null, string? tip = null)
    {
        var mi = Item(header, action, gesture: gesture, icon: icon, tip: tip);
        mi.ToggleType = MenuItemToggleType.CheckBox;
        mi.IsChecked = isChecked;
        return mi;
    }

    public static Control Glyph(string key) => new Symbol { Key = key, Size = 14, Width = 16 };

    // ---------- marks in the Attributes menu ----------

    public static readonly IBrush DotStroke = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb(0x66, 0x80, 0x80, 0x80));

    /// <summary>A color as a dot, as in color menus.</summary>
    public static Control Dot(string color) => new Ellipse { Width = 12, Height = 12, Fill = TagLook.Brush(color), Stroke = DotStroke, StrokeThickness = 1 };

    private static Symbol Mark(bool all, double size) => new() { Key = all ? "CheckIcon" : "DashIcon", Size = size, Thickness = 1.5, Foreground = Brushes.White };

    /// <summary>A value: a dot in its color, with a check when every item has it, a dash when some do.</summary>
    public static Control ValueIcon(string color, bool? onAll)
    {
        var g = new Panel { Width = 16, Height = 16, Children = { Dot(color) } };
        if (onAll is { } all) g.Children.Add(Mark(all, 7));
        return g;
    }

    /// <summary>An attribute's icon; with a check when every item has one of its values, a dash when some do.</summary>
    public static Control AttributeIcon(string icon, bool? onAll)
    {
        var g = new Panel { Width = 16, Height = 16, Children = { MainWindow.AttributeGlyph(icon) } };
        if (onAll is { } all)
            g.Children.Add(new Border
            {
                Width = 9, Height = 9, CornerRadius = new CornerRadius(4.5), Background = TagLook.Brush("#3E63DD"), Child = Mark(all, 5),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -2),
            });
        return g;
    }
}
