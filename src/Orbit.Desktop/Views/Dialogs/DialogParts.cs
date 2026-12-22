using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Orbit.Core;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.Views;

/// <summary>What the Orbit and rule dialogs share, in the look of <see cref="Dialogs"/>: the window, headings, buttons and color swatches.</summary>
internal static class DialogParts
{
    /// <summary>Sets up a dialog window: sized to its content, centered on its owner, its background following light and dark mode.</summary>
    public static void Shell(Window w, string title)
    {
        w.Title = title;
        w.SizeToContent = SizeToContent.WidthAndHeight;
        w.CanResize = false;
        w.ShowInTaskbar = false;
        w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        w.Bind(Window.BackgroundProperty, w.GetResourceObservable("OrbitContentBrush"));
    }

    public static TextBlock Heading(string text) => new() { Text = text, FontSize = 17, FontWeight = FontWeight.SemiBold };

    /// <summary>A small label above a field.</summary>
    public static TextBlock Label(string text, double top = 6) => new() { Text = text, Opacity = 0.75, Margin = new Thickness(0, top, 0, 0) };

    /// <summary>Explaining text under a field.</summary>
    public static TextBlock Hint(string text) => Subtle(new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap });

    public static TextBlock Error() => new() { Foreground = new SolidColorBrush(Color.Parse("#E5484D")), FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };

    public static T Subtle<T>(T text) where T : TextBlock
    {
        text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable("OrbitSubtleTextBrush"));
        return text;
    }

    /// <summary>A bordered, scrolling box for a list.</summary>
    public static Border Box(Control content, double maxHeight)
    {
        content.Margin = new Thickness(0, 0, 14, 0); // room for the scroll bar
        // Opening with ticks further down: show the first one.
        content.AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            content.GetLogicalDescendants().OfType<CheckBox>().FirstOrDefault(c => c.IsChecked == true)?.BringIntoView(),
            Avalonia.Threading.DispatcherPriority.Loaded);
        var b = new Border
        {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 4),
            Child = new ScrollViewer { MaxHeight = maxHeight, Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled },
        };
        b.Bind(Border.BorderBrushProperty, b.GetResourceObservable("OrbitDividerBrush"));
        return b;
    }

    /// <summary>Cancel and OK at the bottom right. Returns the row and the OK button (to enable or disable).</summary>
    public static (StackPanel Row, Button Ok) Buttons(string okText, Action ok, Action cancel)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var c = new Button { Name = "CancelButton", Content = "Cancel", MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center };
        c.Click += (_, _) => cancel();
        var o = new Button { Name = "OkButton", Content = okText, MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center };
        o.Classes.Add("accent");
        o.Click += (_, _) => ok();
        row.Children.Add(c);
        row.Children.Add(o);
        return (row, o);
    }

    /// <summary>The palette as round swatches; a ring in the color itself marks the picked one. <paramref name="picked"/> is told the hex.</summary>
    public static WrapPanel Swatches(string initial, Action<string> picked)
    {
        var current = initial;
        var colors = TagPalette.Colors.ToList();
        // A color set elsewhere (orbitx) that isn't in the palette stays pickable.
        if (!colors.Any(c => c.Hex.Equals(initial, StringComparison.OrdinalIgnoreCase))) colors.Add((initial, initial));
        var panel = new WrapPanel { Name = "Swatches", MaxWidth = 380 };
        var dots = new List<(string Hex, Border Ring)>();
        void Mark() { foreach (var (hex, ring) in dots) ring.BorderBrush = hex.Equals(current, StringComparison.OrdinalIgnoreCase) ? ring.Tag as IBrush : Brushes.Transparent; }
        foreach (var (name, hex) in colors)
        {
            var fill = new SolidColorBrush(Color.TryParse(hex, out var c) ? c : Colors.Gray);
            var ring = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(2), Tag = fill,
                Child = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = fill },
            };
            var b = new Button { Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 4), Background = Brushes.Transparent, CornerRadius = new CornerRadius(14), Content = ring, Tag = hex };
            ToolTip.SetTip(b, name);
            b.Click += (_, _) => { current = hex; Mark(); picked(hex); };
            dots.Add((hex, ring));
            panel.Children.Add(b);
        }
        Mark();
        return panel;
    }

    /// <summary>The icon of an attribute (in the subtle text color) or of a value (in its color).</summary>
    public static TagGlyph Glyph(string? icon, string? color)
    {
        var g = new TagGlyph { Icon = TagIcons.Find(icon), Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
        if (color == null) g.Bind(TagGlyph.BrushProperty, g.GetResourceObservable("OrbitSubtleTextBrush"));
        else g.Brush = new SolidColorBrush(Color.TryParse(color, out var c) ? c : Colors.Gray);
        return g;
    }

    /// <summary>Attributes and their values, in the order the sidebar shows them.</summary>
    public static List<(TagAttribute Attribute, List<Tag> Values)> AttributesWithValues(TagStore store)
    {
        var order = AppServices.Current?.Store == store ? AppServices.Current.Order : null;
        var attrs = order?.Sort(store.GetAttributes()) ?? store.GetAttributes().OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);
        return attrs.Select(a => (a, (order?.Sort(store.GetValues(a.Id)) ?? store.GetValues(a.Id).OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)).ToList())).ToList();
    }

    /// <summary>"Team: Red", or just "Urgent" for a value without an attribute.</summary>
    public static string? ValueName(TagStore store, long id) => store.GetTag(id)?.FullName;
}
