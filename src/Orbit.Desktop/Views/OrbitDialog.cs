using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;
using Location = Orbit.Desktop.ViewModels.Location;

namespace Orbit.Desktop.Views;

/// <summary>What the Orbit and rule dialogs share: their frame, captions, and rows of attributes and values.</summary>
internal static class DialogParts
{
    public static void Frame(Window w, string title, double width)
    {
        w.Title = title;
        w.Width = width;
        w.SizeToContent = SizeToContent.Height;
        w.CanResize = false;
        w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        w.ShowInTaskbar = false;
        w[!Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty] = w.GetResourceObservable("OrbitChromeBrush").ToBinding();
    }

    public static TextBlock Heading(string text, double below = 12) => new() { Text = text, FontSize = 18, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, below) };
    /// <summary>A caption over a field.</summary>
    public static TextBlock Label(string text, double above = 0) => new() { Text = text, FontSize = 12, Classes = { "secondary" }, Margin = new Thickness(0, above, 0, 6) };
    public static TextBlock Hint(string text, double above = 0, double below = 0, double size = 11.5) =>
        new() { Text = text, FontSize = size, Classes = { "tertiary" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, above, 0, below) };
    public static TextBlock Error() => new() { Foreground = new SolidColorBrush(Color.Parse("#E5484D")), FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 8, 0, 0) };

    public static Button Button(string text, Action click, bool isDefault = false, bool isCancel = false)
    {
        var b = new Button { Content = text, IsDefault = isDefault, IsCancel = isCancel, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (isDefault) b.Classes.Add("accent");
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>The buttons at the bottom right: OK first, then Cancel, as in the WPF app.</summary>
    public static StackPanel Buttons(params Control[] buttons)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        p.Children.AddRange(buttons);
        return p;
    }

    /// <summary>An icon and a name. Without a brush it's an attribute.</summary>
    public static StackPanel Named(string icon, IBrush? brush, string text, bool bold, double size = 15)
    {
        var glyph = brush == null ? MainWindow.AttributeGlyph(icon) : new TagGlyph { Icon = icon, Fill = brush };
        glyph.Width = glyph.Height = size;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { glyph, new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal } },
        };
    }

    /// <summary>A bordered list that scrolls when it gets long.</summary>
    public static Border Scrolled(Control content, double maxHeight, Thickness? padding = null)
    {
        var b = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = padding ?? new Thickness(8, 4), Child = new ScrollViewer { MaxHeight = maxHeight, Content = content } };
        b[!Border.BorderBrushProperty] = b.GetResourceObservable("ControlStrokeColorDefaultBrush").ToBinding();
        return b;
    }

    /// <summary>A color to pick: a dot, with a ring when it's the chosen one.</summary>
    public static Panel Swatch(IBrush fill, string tip, bool on)
    {
        var ring = new Ellipse { StrokeThickness = 2, IsVisible = on };
        ring[!Shape.StrokeProperty] = ring.GetResourceObservable("TextFillColorPrimaryBrush").ToBinding();
        var p = new Panel
        {
            Width = 26, Height = 26, Margin = new Thickness(0, 0, 6, 6), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand),
            Children = { ring, new Ellipse { Fill = fill, Stroke = Menus.DotStroke, StrokeThickness = 1, Margin = new Thickness(4) } },
        };
        ToolTip.SetTip(p, tip);
        return p;
    }

    /// <summary>Asks for a color as text ("#3E63DD", or a name from the palette). Null when cancelled.</summary>
    public static async Task<string?> AskColor(Window owner, string current)
    {
        while (await PromptWindow.Ask(owner, "Custom color", "A color like #3E63DD", current, "Use") is { } text)
        {
            if (TagPalette.Parse(text) is { } hex) return hex;
            await MessageWindow.Show(owner, "Custom color", $"\"{text}\" isn't a color. Type it as # and six digits or letters A to F, like #3E63DD.");
            current = text;
        }
        return null;
    }
}

/// <summary>Creates or edits an Orbit: its name, which attributes and values it shows (all or any of them), and its color.</summary>
public sealed class OrbitDialog : Window
{
    private readonly string? _editingId;
    private readonly long[] _exclude;
    private readonly List<(CheckBox Box, bool IsAttribute, long Id)> _choices = [];
    private readonly StackPanel _list = new();
    private readonly WrapPanel _swatches = new();
    private readonly TextBox _name;
    private readonly RadioButton _all = new() { Content = "All of these", GroupName = "orbitmatch" };
    private readonly RadioButton _any = new() { Content = "Any of these", GroupName = "orbitmatch" };
    private readonly TextBlock _error = DialogParts.Error();
    private readonly Button _ok;
    private string _color;

    public OrbitDialog(string heading, string okText, string name, Location? view, string? editingId, string? color = null)
    {
        DialogParts.Frame(this, heading, 380);
        _editingId = editingId;
        _exclude = view?.Exclude ?? [];
        _color = color ?? Orbits.DefaultColor;
        _name = new TextBox { Text = name, FontSize = 14 };
        _name.TextChanged += (_, _) => Validate();
        (view?.Match == TagMatch.Any ? _any : _all).IsChecked = true;
        _ok = DialogParts.Button(okText, Accept, isDefault: true);

        foreach (var a in TagCatalog.Attributes)
        {
            Add(DialogParts.Named(a.Icon, null, a.Name, bold: true), true, a.Id, view?.AttributeIds.Contains(a.Id) == true, 0, $"Any value of {a.Name}");
            foreach (var v in TagCatalog.ValuesOf(a.Id))
                Add(DialogParts.Named(v.Icon, TagLook.Brush(v.Color), v.Name, bold: false), false, v.Id, view?.TagIds.Contains(v.Id) == true, 24, null);
        }
        if (_choices.Count == 0) _list.Children.Add(DialogParts.Hint("No attributes yet: make an attribute first."));
        FillSwatches();

        Content = new StackPanel
        {
            Margin = new Thickness(20, 16, 20, 18),
            Children =
            {
                DialogParts.Heading(heading), _name, DialogParts.Hint("A saved view of your attributes, like Red team or UI tests.", 4, 12),
                DialogParts.Label("Shows items that have"),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Margin = new Thickness(0, 0, 0, 10), Children = { _all, _any } },
                DialogParts.Scrolled(_list, 320),
                DialogParts.Hint("Tick an attribute for any of its values (Team: Red, Blue or Green), or tick single values.", 6),
                DialogParts.Label("Color", 12), _swatches, _error,
                DialogParts.Buttons(_ok, DialogParts.Button("Cancel", () => Close(false), isCancel: true)),
            },
        };
        Opened += (_, _) => { _name.Focus(); _name.SelectAll(); };
        Validate();
    }

    private void Add(Control content, bool isAttribute, long id, bool isChecked, double indent, string? tip)
    {
        var box = new CheckBox { Content = content, IsChecked = isChecked, Margin = new Thickness(indent, 2, 0, 2), MinHeight = 0, Padding = new Thickness(8, 0, 0, 0) };
        if (tip != null) ToolTip.SetTip(box, tip);
        box.IsCheckedChanged += (_, _) => Validate();
        _list.Children.Add(box);
        _choices.Add((box, isAttribute, id));
    }

    /// <summary>The palette, the Orbit's own color if it isn't in it, and a swatch for any other color.</summary>
    private void FillSwatches()
    {
        _swatches.Children.Clear();
        var colors = TagPalette.Colors.ToList();
        if (!colors.Any(c => c.Hex.Equals(_color, StringComparison.OrdinalIgnoreCase))) colors.Add((_color, _color));
        Panel Swatch(IBrush fill, string tip, bool on)
        {
            var p = DialogParts.Swatch(fill, tip, on);
            _swatches.Children.Add(p);
            return p;
        }
        foreach (var (name, hex) in colors)
            Swatch(TagLook.Brush(hex), name, hex.Equals(_color, StringComparison.OrdinalIgnoreCase)).Tapped += (_, _) => { _color = hex; FillSwatches(); };
        var rainbow = new LinearGradientBrush { StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight };
        foreach (var (stop, hex) in new[] { (0.0, "#E5484D"), (0.25, "#FFB224"), (0.5, "#30A46C"), (0.75, "#3E63DD"), (1.0, "#8E4EC6") })
            rainbow.GradientStops.Add(new GradientStop(Color.Parse(hex), stop));
        Swatch(rainbow, "Custom color…", false).Tapped += async (_, _) =>
        {
            if (await DialogParts.AskColor(this, _color) is { } hex) { _color = hex; FillSwatches(); }
        };
    }

    /// <summary>The view the dialog describes.</summary>
    private Location View()
    {
        var picked = _choices.Where(c => c.Box.IsChecked == true).ToList();
        return new Location(picked.Where(c => !c.IsAttribute).Select(c => c.Id).ToArray(), _any.IsChecked == true ? TagMatch.Any : TagMatch.All,
            _exclude, picked.Where(c => c.IsAttribute).Select(c => c.Id).ToArray());
    }

    private void Validate()
    {
        _error.IsVisible = false;
        _ok.IsEnabled = (_name.Text ?? "").Trim().Length > 0 && _choices.Any(c => c.Box.IsChecked == true);
    }

    private void Accept()
    {
        if (!_ok.IsEnabled) return;
        if (Orbits.NameError(_name.Text ?? "", _editingId) is { } error)
        {
            _error.Text = error;
            _error.IsVisible = true;
            return;
        }
        Close(true);
    }

    // ---------- entry points ----------

    /// <summary>Asks for a new Orbit, starting from a view (the sidebar selection or a tab). Returns it, or null.</summary>
    public static async Task<OrbitDef?> Create(Window owner, Location? from)
    {
        var d = new OrbitDialog("New Orbit", "Create", from is { IsEmptyTagView: false } ? TabViewModel.TagTitle(from) : "", from, null);
        return await d.ShowDialog<bool>(owner) ? Orbits.Create(d._name.Text!, d.View(), d._color) : null;
    }

    /// <summary>Edits an Orbit's name and what it shows. Returns true if saved.</summary>
    public static async Task<bool> Edit(Window owner, OrbitDef o, bool rename = false)
    {
        var d = new OrbitDialog(rename ? "Rename Orbit" : "Edit Orbit", "Save", o.Name, Orbits.ViewOf(o), o.Id, o.Color);
        if (!await d.ShowDialog<bool>(owner)) return false;
        Orbits.Update(o.Id, d._name.Text!, d.View(), d._color);
        return true;
    }
}
