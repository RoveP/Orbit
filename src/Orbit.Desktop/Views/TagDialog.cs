using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views;

/// <summary>
/// Creates and edits values (Squad: Red) and attributes (Squad), as the WPF app's TagDialog. The attribute decides the icon
/// (a value shows a note instead of the picker); the value decides the color (an attribute has none, so no colors).
/// </summary>
public sealed class TagDialog : Window
{
    private readonly long? _editingId;
    private readonly bool _isAttribute;
    private bool _colorPicked; // the user chose a color, so choosing an attribute won't replace it
    private readonly TextBox _name;
    private readonly TextBlock _hint = new() { FontSize = 11.5, Opacity = 0.6, TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _attribute = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel _iconNote = new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private readonly WrapPanel _icons = new();
    private readonly WrapPanel _swatches = new();
    private readonly TextBlock _error = new() { Foreground = new SolidColorBrush(Color.Parse("#E5484D")), FontSize = 12, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _ok;

    public string TagName => _name.Text?.Trim() ?? "";
    public string TagColor { get; private set; } = TagPalette.Colors[8].Hex;
    public string TagIcon { get; private set; } = TagIcons.Default;
    /// <summary>The attribute chosen for a value (null: Tags, which was deleted and will be created again).</summary>
    public long? AttributeId => (_attribute.SelectedItem as ComboBoxItem)?.Tag as long?;

    private TagDialog(string heading, string okText, string name, string? color, string? icon, long? editingId, bool isAttribute = false, long? attributeId = null)
    {
        _editingId = editingId;
        _isAttribute = isAttribute;
        Title = heading;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        this[!BackgroundProperty] = this.GetResourceObservable("OrbitChromeBrush").ToBinding();
        TagIcon = TagIcons.Normalize(icon); // old symbols ("●"…) become icon names

        _name = new TextBox { Text = name, FontSize = 14 };
        _name.TextChanged += (_, _) => Validate();
        _ok = new Button { Content = okText, IsDefault = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) => { if (_ok.IsEnabled) Close(true); };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => Close(false);

        // Attribute of a value. Without one given: Tags (offered even after it was deleted: it comes back when used).
        foreach (var a in TagCatalog.Attributes) _attribute.Items.Add(new ComboBoxItem { Content = a.Name, Tag = (long?)a.Id });
        if (!isAttribute && App.Tags.FindAttribute(TagStore.DefaultAttribute) == null)
            _attribute.Items.Add(new ComboBoxItem { Content = TagStore.DefaultAttribute, Tag = null });
        attributeId ??= App.Tags.FindAttribute(TagStore.DefaultAttribute)?.Id;
        _attribute.SelectedItem = _attribute.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (long?)i.Tag == attributeId)
                                  ?? _attribute.Items.OfType<ComboBoxItem>().FirstOrDefault();
        _attribute.SelectionChanged += (_, _) => { UpdateForAttribute(); Validate(); };
        TagColor = color ?? SuggestColor(AttributeId);

        _hint.Text = isAttribute
            ? "An attribute groups values, like Squad for Red, Blue and Green. Its values all get this icon; each value has its own color."
            : "Tip: type \"Squad: Red\" to make Red a value of Squad (created if needed).";
        _hint.IsVisible = isAttribute || editingId == null;

        // Every icon in the TagIcons folders, drawn in the text color.
        TagIcons.Reload(); // pick up icons added since Orbit started
        var iconButtons = new List<ToggleButton>();
        foreach (var ic in TagIcons.All)
        {
            var glyph = new TagGlyph { Icon = ic.Key, Width = 18, Height = 18 };
            glyph[!TagGlyph.FillProperty] = glyph.GetResourceObservable("TextControlForeground").ToBinding();
            var tb = new ToggleButton { Content = glyph, IsChecked = ic.Key == TagIcon, Classes = { "iconchoice" } };
            ToolTip.SetTip(tb, ic.Title);
            var key = ic.Key;
            tb.Click += (_, _) =>
            {
                TagIcon = key;
                foreach (var b in iconButtons) b.IsChecked = b == tb;
            };
            iconButtons.Add(tb);
            _icons.Children.Add(tb);
        }

        // The palette, then any custom colors already used.
        var colors = TagPalette.Colors.ToList();
        foreach (var used in App.Tags.GetTags().Select(t => t.Color).Append(TagColor).Distinct(StringComparer.OrdinalIgnoreCase))
            if (!colors.Any(c => c.Hex.Equals(used, StringComparison.OrdinalIgnoreCase))) colors.Add((used, used));
        foreach (var (cname, hex) in colors)
        {
            var sw = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 6, 6),
                Background = TagLook.Brush(hex), BorderThickness = new Thickness(2.5), Cursor = new Cursor(StandardCursorType.Hand), Tag = hex,
            };
            ToolTip.SetTip(sw, cname);
            sw.Tapped += (_, _) => { _colorPicked = true; SelectSwatch(hex); };
            _swatches.Children.Add(sw);
        }
        SelectSwatch(TagColor);

        var panel = new StackPanel { Margin = new Thickness(20, 16, 20, 18), Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = heading, FontSize = 18, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        panel.Children.Add(_name);
        panel.Children.Add(_hint);
        if (!isAttribute)
        {
            panel.Children.Add(Label("Attribute"));
            panel.Children.Add(_attribute);
        }
        panel.Children.Add(Label("Icon"));
        panel.Children.Add(isAttribute ? _icons : _iconNote);
        if (!isAttribute)
        {
            panel.Children.Add(Label("Color"));
            panel.Children.Add(_swatches);
        }
        panel.Children.Add(_error);
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0),
            Children = { cancel, _ok },
        });
        Content = panel;
        UpdateForAttribute();
        Validate();
        Opened += (_, _) => { _name.Focus(); _name.SelectAll(); };
    }

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12, Opacity = 0.7, Margin = new Thickness(0, 8, 0, 0) };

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
        foreach (var b in _swatches.Children.OfType<Border>())
            b.BorderBrush = b.Tag is string h && h.Equals(hex, StringComparison.OrdinalIgnoreCase)
                ? (IBrush?)this.FindResource("TextControlForeground") ?? Brushes.Gray : Brushes.Transparent;
    }

    /// <summary>A value shows its attribute's icon instead of the picker; a new one starts with a color its siblings don't use.</summary>
    private void UpdateForAttribute()
    {
        if (_isAttribute) return;
        var attr = AttributeId is { } id ? App.Tags.GetAttribute(id) : null;
        var (name, icon) = attr != null ? (attr.Name, attr.Icon) : (TagStore.DefaultAttribute, "tag");
        _iconNote.Children.Clear();
        var glyph = new TagGlyph { Icon = icon, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) };
        glyph[!TagGlyph.FillProperty] = glyph.GetResourceObservable("TextControlForeground").ToBinding();
        _iconNote.Children.Add(glyph);
        _iconNote.Children.Add(new TextBlock
        {
            Text = $"Every value of {name} has this icon. To change it, right-click {name} in the sidebar.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, MaxWidth = 310,
        });
        if (_editingId == null && !_colorPicked) SelectSwatch(SuggestColor(attr?.Id));
    }

    private void Validate()
    {
        var error = TagName.Length == 0 ? null : _isAttribute ? AttributeError() : ValueError();
        _error.Text = error ?? "";
        _error.IsVisible = error != null;
        _ok.IsEnabled = TagName.Length > 0 && error == null;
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

    // ---------- entry points ----------

    /// <summary>Asks for a new value and creates it (in <paramref name="attributeId"/>, else Tags). Returns it, or null if cancelled.</summary>
    public static async Task<Tag?> CreateValue(Window owner, long? attributeId = null, string initialName = "")
    {
        var heading = attributeId is { } a && App.Tags.GetAttribute(a) is { } attr ? $"New {attr.Name} value" : "New value";
        var d = new TagDialog(heading, "Create", initialName, null, null, null, attributeId: attributeId);
        if (!await d.ShowDialog<bool>(owner)) return null;
        try
        {
            // "Squad: Red" puts Red in Squad whatever attribute is chosen.
            var tag = TagStore.SplitAttribute(d.TagName) != null ? App.Tags.CreateTag(d.TagName, d.TagColor)
                : d.AttributeId is { } id ? App.Tags.CreateValue(id, d.TagName, d.TagColor) : App.Tags.CreateTag(d.TagName, d.TagColor);
            TagCatalog.AfterOwnWrite();
            return tag;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            await MessageWindow.Show(owner, "New value", ex.Message);
            return null;
        }
    }

    /// <summary>Edits a value's name, attribute and color. Returns true if saved.</summary>
    public static async Task<bool> EditValue(Window owner, Tag tag)
    {
        var d = new TagDialog($"Edit {tag.AttributeName} value", "Save", tag.Name, tag.Color, tag.Icon, tag.Id, attributeId: tag.AttributeId);
        if (!await d.ShowDialog<bool>(owner)) return false;
        try
        {
            var to = d.AttributeId ?? App.Tags.CreateAttribute(TagStore.DefaultAttribute, "tag").Id;
            if (to != tag.AttributeId) App.Tags.SetTagAttribute(tag.Id, to);
            if (d.TagName != tag.Name) App.Tags.RenameTag(tag.Id, d.TagName);
            if (!d.TagColor.Equals(tag.Color, StringComparison.OrdinalIgnoreCase)) App.Tags.SetTagColor(tag.Id, d.TagColor);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            await MessageWindow.Show(owner, "Edit value", ex.Message);
        }
        TagCatalog.AfterOwnWrite();
        return true;
    }

    /// <summary>Asks for a new attribute and creates it. Returns it, or null if cancelled.</summary>
    public static async Task<TagAttribute?> CreateAttribute(Window owner, string? initialValueName = null)
    {
        var d = new TagDialog("New attribute", "Create", "", null, null, null, isAttribute: true);
        if (initialValueName != null) d._hint.Text = $"An attribute groups values, like Squad for Red, Blue and Green. \"{initialValueName}\" becomes one of its values.";
        if (!await d.ShowDialog<bool>(owner)) return null;
        try
        {
            var a = App.Tags.CreateAttribute(d.TagName, d.TagIcon);
            TagCatalog.AfterOwnWrite();
            return a;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            await MessageWindow.Show(owner, "New attribute", ex.Message);
            return null;
        }
    }

    /// <summary>Edits an attribute's name and icon (and so its values' icon). Returns true if saved.</summary>
    public static async Task<bool> EditAttribute(Window owner, TagAttribute attr)
    {
        var d = new TagDialog("Edit attribute", "Save", attr.Name, null, attr.Icon, attr.Id, isAttribute: true);
        if (!await d.ShowDialog<bool>(owner)) return false;
        try
        {
            if (d.TagName != attr.Name) App.Tags.RenameAttribute(attr.Id, d.TagName);
            if (d.TagIcon != attr.Icon) App.Tags.SetAttributeIcon(attr.Id, d.TagIcon);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            await MessageWindow.Show(owner, "Edit attribute", ex.Message);
        }
        TagCatalog.AfterOwnWrite();
        return true;
    }
}
