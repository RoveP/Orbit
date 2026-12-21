using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Orbit.Core;
using Orbit.ViewModels;

namespace Orbit.Views;

/// <summary>
/// Small dialog to create and edit values (Squad: Red) and attributes (Squad). The attribute decides the icon (a value
/// shows a note instead of the picker); the value decides the color (an attribute has none, so its dialog has no colors).
/// </summary>
public partial class TagDialog : Window
{
    private readonly long? _editingId;
    private readonly bool _isAttribute;
    private bool _colorPicked; // the user chose a color, so choosing an attribute won't replace it

    public string TagName => NameBox.Text.Trim();
    public string TagColor { get; private set; } = TagPalette.Colors[8].Hex;
    public string TagIcon { get; private set; } = Services.TagIcons.Default;
    /// <summary>The attribute chosen for a value (null: Tags, which was deleted and will be created again).</summary>
    public long? AttributeId => (AttributeBox.SelectedItem as ComboBoxItem)?.Tag as long?;

    /// <summary>The rainbow swatch that opens the any-color picker.</summary>
    public RadioButton CustomSwatch { get; private set; } = null!;

    private TagDialog(Window owner, string heading, string okText, string name, string? color, string? icon, long? editingId,
        bool isAttribute = false, long? attributeId = null)
    {
        InitializeComponent();
        Owner = owner;
        _editingId = editingId;
        _isAttribute = isAttribute;
        Title = heading;
        Heading.Text = heading;
        OkButton.Content = okText;
        NameBox.Text = name;
        TagIcon = Services.TagIcons.Normalize(icon); // old symbols ("●"…) become icon names

        // Attribute of a value. Without one given: Tags (offered even after it was deleted: it comes back when used).
        AttributeRow.Visibility = isAttribute ? Visibility.Collapsed : Visibility.Visible;
        var attrs = Services.TagSort.SortedAttributes(App.Tags.GetAttributes()).ToList();
        foreach (var a in attrs) AttributeBox.Items.Add(new ComboBoxItem { Content = a.Name, Tag = (long?)a.Id });
        if (!isAttribute && App.Tags.FindAttribute(TagStore.DefaultAttribute) == null)
            AttributeBox.Items.Add(new ComboBoxItem { Content = TagStore.DefaultAttribute, Tag = null });
        attributeId ??= App.Tags.FindAttribute(TagStore.DefaultAttribute)?.Id;
        AttributeBox.SelectedItem = AttributeBox.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (long?)i.Tag == attributeId)
                                    ?? AttributeBox.Items.Cast<ComboBoxItem>().FirstOrDefault();
        TagColor = color ?? SuggestColor(AttributeId);
        if (isAttribute)
        {
            NameHint.Text = "Its values all get this icon. Each value has its own color.";
        }
        else NameHint.Visibility = editingId == null ? Visibility.Visible : Visibility.Collapsed;

        // Every icon in the TagIcons folders (see Services.TagIcons), drawn in the text color.
        Services.TagIcons.Reload(); // pick up icons added since Orbit started
        foreach (var ic in Services.TagIcons.All)
        {
            var glyph = new TagGlyph { Icon = ic.Key, Width = 18, Height = 18 };
            glyph.SetResourceReference(TagGlyph.FillProperty, "TextFillColorPrimaryBrush");
            var rb = new RadioButton
            {
                Style = (Style)FindResource("TagIconChoice"), Content = glyph, ToolTip = ic.Title,
                GroupName = "icon", IsChecked = ic.Key == TagIcon,
            };
            var key = ic.Key;
            rb.Checked += (_, _) => TagIcon = key;
            Icons.Children.Add(rb);
        }

        // The palette, then any custom colors already used, then the custom-color swatch.
        var colors = TagPalette.Colors.ToList();
        foreach (var used in App.Tags.GetTags().Select(t => t.Color).Append(TagColor).Distinct(StringComparer.OrdinalIgnoreCase))
            if (!colors.Any(c => c.Hex.Equals(used, StringComparison.OrdinalIgnoreCase))) colors.Add((used, used));
        foreach (var (cname, hex) in colors)
        {
            var rb = new RadioButton
            {
                Style = (Style)FindResource("Swatch"),
                Background = TagBrushes.For(hex),
                ToolTip = cname,
                Tag = hex,
                GroupName = "c",
                IsChecked = hex.Equals(TagColor, StringComparison.OrdinalIgnoreCase),
            };
            rb.Checked += (_, _) => { TagColor = hex; Picker.Visibility = Visibility.Collapsed; };
            rb.PreviewMouseLeftButtonDown += (_, _) => _colorPicked = true;
            Swatches.Children.Add(rb);
        }
        var rainbow = new System.Windows.Media.LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        foreach (var (stop, hex) in new[] { (0.0, "#E5484D"), (0.25, "#FFB224"), (0.5, "#30A46C"), (0.75, "#3E63DD"), (1.0, "#8E4EC6") })
            rainbow.GradientStops.Add(new System.Windows.Media.GradientStop((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex), stop));
        CustomSwatch = new RadioButton { Style = (Style)FindResource("Swatch"), Background = rainbow, ToolTip = "Custom color…", GroupName = "c" };
        CustomSwatch.Checked += (_, _) => { _colorPicked = true; Picker.SetColor(TagColor); Picker.Visibility = Visibility.Visible; };
        Swatches.Children.Add(CustomSwatch);
        Picker.ColorChanged += hex => TagColor = hex;

        if (isAttribute) ColorLabel.Visibility = Swatches.Visibility = Visibility.Collapsed;
        UpdateForAttribute();

        // Open next to the mouse, like a flyout.
        var p = owner.PointToScreen(Mouse.GetPosition(owner));
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(owner);
        Left = p.X / dpi.DpiScaleX - 40;
        Top = p.Y / dpi.DpiScaleY - 20;
        Loaded += (_, _) =>
        {
            var wa = SystemParameters.WorkArea;
            Left = Math.Clamp(Left, wa.Left, wa.Right - ActualWidth);
            Top = Math.Clamp(Top, wa.Top, wa.Bottom - ActualHeight);
            NameBox.Focus();
            NameBox.SelectAll();
        };
        Validate();
    }

    /// <summary>The palette color least used by the values of <paramref name="attributeId"/>.</summary>
    private static string SuggestColor(long? attributeId)
    {
        var used = App.Tags.GetTags().Where(t => t.AttributeId == attributeId).Select(t => t.Color)
            .GroupBy(c => c, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        return TagPalette.Colors.OrderBy(c => used.GetValueOrDefault(c.Hex)).First().Hex;
    }

    private void SelectSwatch(string hex)
    {
        TagColor = hex;
        foreach (var rb in Swatches.Children.OfType<RadioButton>())
            rb.IsChecked = rb.Tag is string h && h.Equals(hex, StringComparison.OrdinalIgnoreCase);
    }

    private void AttributeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OkButton == null) return; // still loading
        UpdateForAttribute();
        Validate();
    }

    /// <summary>A value shows its attribute's icon instead of the picker; a new one starts with a color its siblings don't use.</summary>
    private void UpdateForAttribute()
    {
        if (_isAttribute) return;
        Icons.Visibility = Visibility.Collapsed;
        var attr = AttributeId is { } id ? App.Tags.GetAttribute(id) : null;
        var (name, icon) = attr != null ? (attr.Name, attr.Icon) : (TagStore.DefaultAttribute, "tag");
        IconNote.Visibility = Visibility.Visible;
        IconNote.Inlines.Clear();
        IconNote.Inlines.Add(new System.Windows.Documents.InlineUIContainer(
            new TagGlyph { Icon = icon, Fill = TagBrushes.AttributeIcon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, -3) }));
        IconNote.Inlines.Add(new System.Windows.Documents.Run($"Every value of {name} has this icon. To change it, right-click {name} in the sidebar."));
        if (_editingId == null && !_colorPicked) SelectSwatch(SuggestColor(attr?.Id));
    }

    /// <summary>Asks for a new value and creates it (in <paramref name="attributeId"/>, else Tags). Returns it, or null if cancelled.</summary>
    public static Tag? CreateNew(Window owner, string initialName = "", long? attributeId = null)
    {
        var heading = attributeId is { } a && App.Tags.GetAttribute(a) is { } attr ? $"New {attr.Name} value" : "New value";
        var d = new TagDialog(owner, heading, "Create", initialName, null, null, null, attributeId: attributeId);
        if (d.ShowDialog() != true) return null;
        try
        {
            // "Squad: Red" puts Red in Squad whatever attribute is chosen.
            if (TagStore.SplitAttribute(d.TagName) != null) return App.Tags.CreateTag(d.TagName, d.TagColor);
            return d.AttributeId is { } id ? App.Tags.CreateValue(id, d.TagName, d.TagColor) : App.Tags.CreateTag(d.TagName, d.TagColor);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            MessageBox.Show(owner, ex.Message, "New value");
            return null;
        }
    }

    /// <summary>Edits a value's name, attribute and color. Returns true if changed.</summary>
    public static bool Edit(Window owner, Tag tag, bool customColor = false)
    {
        var d = new TagDialog(owner, $"Edit {tag.AttributeName} value", "Save", tag.Name, tag.Color, tag.Icon, tag.Id, attributeId: tag.AttributeId);
        if (customColor) d.CustomSwatch.IsChecked = true;
        if (d.ShowDialog() != true) return false;
        try
        {
            var to = d.AttributeId ?? App.Tags.CreateAttribute(TagStore.DefaultAttribute, "tag").Id;
            if (to != tag.AttributeId) App.Tags.SetTagAttribute(tag.Id, to);
            if (d.TagName != tag.Name) App.Tags.RenameTag(tag.Id, d.TagName);
            if (!d.TagColor.Equals(tag.Color, StringComparison.OrdinalIgnoreCase)) App.Tags.SetTagColor(tag.Id, d.TagColor);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            MessageBox.Show(owner, ex.Message, "Edit value");
        }
        return true;
    }

    /// <summary>Asks for a new attribute and creates it. Returns it, or null if cancelled.</summary>
    public static TagAttribute? CreateAttribute(Window owner, string? initialValueName = null)
    {
        var d = new TagDialog(owner, "New attribute", "Create", "", null, null, null, isAttribute: true);
        if (initialValueName != null) d.NameHint.Text = $"An attribute groups values, like Squad for Red, Blue and Green. \"{initialValueName}\" becomes one of its values.";
        if (d.ShowDialog() != true) return null;
        try { return App.Tags.CreateAttribute(d.TagName, d.TagIcon); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            MessageBox.Show(owner, ex.Message, "New attribute");
            return null;
        }
    }

    /// <summary>Edits an attribute's name and icon (and so its values' icon). Returns true if changed.</summary>
    public static bool EditAttribute(Window owner, TagAttribute attr)
    {
        var d = new TagDialog(owner, "Edit attribute", "Save", attr.Name, null, attr.Icon, attr.Id, isAttribute: true);
        if (d.ShowDialog() != true) return false;
        try
        {
            if (d.TagName != attr.Name) App.Tags.RenameAttribute(attr.Id, d.TagName);
            if (d.TagIcon != attr.Icon) App.Tags.SetAttributeIcon(attr.Id, d.TagIcon);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            MessageBox.Show(owner, ex.Message, "Edit attribute");
        }
        return true;
    }

    /// <summary>For the screenshot hook: "new", "value:&lt;attribute&gt;" or "attribute", not shown yet.</summary>
    internal static TagDialog ForScreenshot(Window owner, string kind) => kind switch
    {
        "attribute" => new TagDialog(owner, "New attribute", "Create", "", null, null, null, isAttribute: true),
        _ when kind.StartsWith("value:") && App.Tags.FindAttribute(kind[6..]) is { } a
            => new TagDialog(owner, $"New {a.Name} value", "Create", "Purple", null, null, null, attributeId: a.Id),
        _ => new TagDialog(owner, "New value", "Create", "", null, null, null),
    };

    private void NameBox_TextChanged(object sender, TextChangedEventArgs e) => Validate();

    private void Validate()
    {
        if (OkButton == null) return;
        var error = TagName.Length == 0 ? null : _isAttribute ? AttributeError() : ValueError();
        ErrorText.Text = error ?? "";
        ErrorText.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
        OkButton.IsEnabled = TagName.Length > 0 && error == null;
    }

    private string? AttributeError()
    {
        if (TagName.Contains(':')) return "An attribute name can't contain ':'.";
        if (TagStore.ReservedAttributeNames.Contains(TagName, StringComparer.OrdinalIgnoreCase))
            return $"'{TagName}' is a search word ({TagName.ToLowerInvariant()}:…), so it can't be an attribute name.";
        var existing = App.Tags.FindAttribute(TagName);
        return existing != null && existing.Id != _editingId ? $"There's already an attribute called '{existing.Name}'." : null;
    }

    private string? ValueError()
    {
        // Names only have to be unique within their attribute.
        Tag? existing;
        if (_editingId == null && TagStore.SplitAttribute(TagName) is var (a, v))
        {
            if (TagStore.ReservedAttributeNames.Contains(a, StringComparer.OrdinalIgnoreCase))
                return $"'{a}' is a search word, so it can't be an attribute name.";
            existing = App.Tags.FindAttribute(a) is { } at ? App.Tags.GetValues(at.Id).FirstOrDefault(t => t.Name.Equals(v, StringComparison.OrdinalIgnoreCase)) : null;
        }
        else existing = AttributeId is { } attr ? App.Tags.GetValues(attr).FirstOrDefault(t => t.Name.Equals(TagName, StringComparison.OrdinalIgnoreCase)) : null;
        return existing != null && existing.Id != _editingId ? $"'{existing.FullName}' already exists." : null;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!OkButton.IsEnabled) return;
        DialogResult = true;
    }
}
