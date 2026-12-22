using System.Windows;
using System.Windows.Controls;
using Orbit.Core;
using Orbit.Services;
using Orbit.ViewModels;

namespace Orbit.Views;

/// <summary>Creates or edits an Orbit: its name, and which attributes and values it shows (all or any of them).</summary>
public partial class OrbitDialog : Window
{
    private readonly string? _editingId;
    private readonly long[] _exclude;
    private readonly List<(CheckBox Box, bool IsAttribute, long Id)> _choices = [];
    private string _color;

    private OrbitDialog(Window owner, string heading, string okText, string name, TagLocation? view, string? editingId, string? color = null, bool pickColor = false)
    {
        InitializeComponent();
        _color = color ?? Orbits.DefaultColor;
        AddSwatches(pickColor);
        Owner = owner;
        Title = heading;
        Heading.Text = heading;
        OkButton.Content = okText;
        _editingId = editingId;
        _exclude = view?.Exclude ?? [];
        NameBox.Text = name;
        (view?.Match == TagMatch.Any ? AnyBox : AllBox).IsChecked = true;

        var tags = App.Tags.GetTags();
        foreach (var a in TagSort.SortedAttributes(App.Tags.GetAttributes()))
        {
            Add(a.Icon, TagBrushes.AttributeIcon, a.Name, true, a.Id, view?.AnyOf.Contains(a.Id) == true, 0);
            foreach (var v in TagSort.Sorted(tags.Where(t => t.AttributeId == a.Id), t => t.Id, t => t.Name))
                Add(v.Icon, TagBrushes.For(v.Color), v.Name, false, v.Id, view?.Include.Contains(v.Id) == true, 22);
        }
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
        Validate();
    }

    /// <summary>The palette, the Orbit's own color if it isn't in it, and a swatch for any color.</summary>
    private void AddSwatches(bool openPicker)
    {
        var colors = TagPalette.Colors.ToList();
        if (!colors.Any(c => c.Hex.Equals(_color, StringComparison.OrdinalIgnoreCase))) colors.Add((_color, _color));
        foreach (var (cname, hex) in colors)
        {
            var rb = new RadioButton { Style = (Style)FindResource("Swatch"), Background = TagBrushes.For(hex), ToolTip = cname, GroupName = "c",
                IsChecked = hex.Equals(_color, StringComparison.OrdinalIgnoreCase) };
            rb.Checked += (_, _) => { _color = hex; Picker.Visibility = Visibility.Collapsed; };
            Swatches.Children.Add(rb);
        }
        var rainbow = new System.Windows.Media.LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        foreach (var (stop, hex) in new[] { (0.0, "#E5484D"), (0.25, "#FFB224"), (0.5, "#30A46C"), (0.75, "#3E63DD"), (1.0, "#8E4EC6") })
            rainbow.GradientStops.Add(new System.Windows.Media.GradientStop((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex), stop));
        var custom = new RadioButton { Style = (Style)FindResource("Swatch"), Background = rainbow, ToolTip = "Custom color…", GroupName = "c" };
        custom.Checked += (_, _) => { Picker.SetColor(_color); Picker.Visibility = Visibility.Visible; };
        Swatches.Children.Add(custom);
        Picker.ColorChanged += hex => _color = hex;
        if (openPicker) custom.IsChecked = true;
    }

    private void Add(string icon, System.Windows.Media.Brush brush, string text, bool isAttribute, long id, bool isChecked, double indent)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TagGlyph { Icon = icon, Fill = brush, Width = 15, Height = 15, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, FontWeight = isAttribute ? FontWeights.SemiBold : FontWeights.Normal });
        var box = new CheckBox
        {
            Content = content, IsChecked = isChecked, Margin = new Thickness(indent, 2, 0, 2), MinHeight = 0,
            ToolTip = isAttribute ? $"Any value of {text}" : null,
        };
        box.Checked += (_, _) => Validate();
        box.Unchecked += (_, _) => Validate();
        Choices.Children.Add(box);
        _choices.Add((box, isAttribute, id));
    }

    /// <summary>The view the dialog describes.</summary>
    private TagLocation View()
    {
        var picked = _choices.Where(c => c.Box.IsChecked == true).ToList();
        var attrs = picked.Where(c => c.IsAttribute).Select(c => c.Id).ToArray();
        return new TagLocation(picked.Where(c => !c.IsAttribute).Select(c => c.Id).ToArray(), AnyBox.IsChecked == true ? TagMatch.Any : TagMatch.All,
            _exclude, attrs.Length > 0 ? attrs : null);
    }

    private void Input_Changed(object sender, TextChangedEventArgs e) => Validate();

    private void Validate()
    {
        if (OkButton == null) return;
        ErrorText.Visibility = Visibility.Collapsed;
        OkButton.IsEnabled = NameBox.Text.Trim().Length > 0 && _choices.Any(c => c.Box.IsChecked == true);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (Orbits.NameError(NameBox.Text, _editingId) is { } error)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        DialogResult = true;
    }

    /// <summary>For screenshots: the dialog editing the first Orbit, not shown modally.</summary>
    internal static Window ForScreenshot(Window owner) =>
        Orbits.All.FirstOrDefault() is { } o ? new OrbitDialog(owner, "Edit Orbit", "Save", o.Name, Orbits.ViewOf(o), o.Id, o.Color) : new OrbitDialog(owner, "New Orbit", "Create", "", null, null);

    /// <summary>Asks for a new Orbit, starting from a view (the sidebar selection or a tab). Returns it, or null.</summary>
    public static OrbitDef? Create(Window owner, TagLocation? from)
    {
        var name = from is { IsEmpty: false } ? TabViewModel.TagTitle(from) : "";
        var d = new OrbitDialog(owner, "New Orbit", "Create", name, from, null);
        return d.ShowDialog() == true ? Orbits.Create(d.NameBox.Text, d.View(), d._color) : null;
    }

    /// <summary>Edits an Orbit's name and what it shows. Returns true if saved.</summary>
    public static bool Edit(Window owner, OrbitDef o, bool rename = false, bool customColor = false)
    {
        var d = new OrbitDialog(owner, rename ? "Rename Orbit" : "Edit Orbit", "Save", o.Name, Orbits.ViewOf(o), o.Id, o.Color, customColor);
        if (d.ShowDialog() != true) return false;
        Orbits.Update(o.Id, d.NameBox.Text, d.View(), d._color);
        return true;
    }
}
