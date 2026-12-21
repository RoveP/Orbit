using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Orbit.Core;
using Orbit.ViewModels;

namespace Orbit.Views;

/// <summary>Small dialog: tag name, icon and color. Used for "Create new tag" and "Edit tag".</summary>
public partial class TagDialog : Window
{
    private readonly long? _editingId;

    public string TagName => NameBox.Text.Trim();
    public string TagColor { get; private set; } = TagPalette.Colors[8].Hex;
    public string TagIcon { get; private set; } = "●";

    /// <summary>The rainbow swatch that opens the any-color picker.</summary>
    public RadioButton CustomSwatch { get; private set; } = null!;

    private TagDialog(Window owner, string heading, string okText, string name, string? color, string? icon, long? editingId)
    {
        InitializeComponent();
        Owner = owner;
        _editingId = editingId;
        Title = heading;
        Heading.Text = heading;
        OkButton.Content = okText;
        NameBox.Text = name;
        TagColor = color ?? SuggestColor();
        TagIcon = icon ?? "●";

        var icons = new (string Glyph, string Name)[]
        {
            ("●", "Orb"), ("👥", "Team / group"), ("★", "Feature"), ("⬢", "Repository"),
            ("\uE943", "Code"), ("▰", "Folder"), ("▮", "File"), ("⬟", "Project"), ("✹", "Bug"),
            ("◆", "Tag"), ("♥", "Favorite"), ("⚑", "Flag"), ("!", "Important"),
            ("▲", "Priority"), ("✓", "Done"), ("✚", "Health"), ("⚡", "Quick"),
            ("✦", "Sparkle"), ("☁", "Cloud"), ("⌂", "Home"), ("✉", "Mail"),
            ("✎", "Writing"), ("♬", "Music"), ("$", "Finance"), ("∞", "Ongoing"),
            ("?", "Question"), ("■", "Square"), ("☀", "Sun"), ("⬣", "Hexagon")
        };
        foreach (var (glyph, label) in icons)
        {
            var rb = new RadioButton
            {
                Style = (Style)FindResource("TagIconChoice"), Content = glyph, ToolTip = label,
                GroupName = "icon", IsChecked = glyph == TagIcon,
            };
            rb.Checked += (_, _) => TagIcon = glyph;
            Icons.Children.Add(rb);
        }

        // The palette, then any custom colors already used by tags, then the custom-color swatch.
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
                GroupName = "c",
                IsChecked = hex.Equals(TagColor, StringComparison.OrdinalIgnoreCase),
            };
            rb.Checked += (_, _) => { TagColor = hex; Picker.Visibility = Visibility.Collapsed; };
            Swatches.Children.Add(rb);
        }
        var rainbow = new System.Windows.Media.LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        foreach (var (stop, hex) in new[] { (0.0, "#E5484D"), (0.25, "#FFB224"), (0.5, "#30A46C"), (0.75, "#3E63DD"), (1.0, "#8E4EC6") })
            rainbow.GradientStops.Add(new System.Windows.Media.GradientStop((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex), stop));
        CustomSwatch = new RadioButton { Style = (Style)FindResource("Swatch"), Background = rainbow, ToolTip = "Custom color…", GroupName = "c" };
        CustomSwatch.Checked += (_, _) => { Picker.SetColor(TagColor); Picker.Visibility = Visibility.Visible; };
        Swatches.Children.Add(CustomSwatch);
        Picker.ColorChanged += hex => TagColor = hex;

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

    private static string SuggestColor()
    {
        var used = App.Tags.GetTags().GroupBy(t => t.Color).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        return TagPalette.Colors.OrderBy(c => used.GetValueOrDefault(c.Hex)).First().Hex;
    }

    /// <summary>Asks for a new tag and creates it. Returns the tag, or null if cancelled.</summary>
    public static Tag? CreateNew(Window owner, string initialName = "")
    {
        var d = new TagDialog(owner, "New tag", "Create", initialName, null, null, null);
        if (d.ShowDialog() != true) return null;
        return App.Tags.CreateTag(d.TagName, d.TagColor, d.TagIcon);
    }

    /// <summary>Edits name, icon and color of an existing tag. Returns true if changed.</summary>
    public static bool Edit(Window owner, Tag tag, bool customColor = false)
    {
        var d = new TagDialog(owner, "Edit tag", "Save", tag.Name, tag.Color, tag.Icon, tag.Id);
        if (customColor) d.CustomSwatch.IsChecked = true;
        if (d.ShowDialog() != true) return false;
        if (d.TagName != tag.Name) App.Tags.RenameTag(tag.Id, d.TagName);
        if (!d.TagColor.Equals(tag.Color, StringComparison.OrdinalIgnoreCase)) App.Tags.SetTagColor(tag.Id, d.TagColor);
        if (d.TagIcon != tag.Icon) App.Tags.SetTagIcon(tag.Id, d.TagIcon);
        return true;
    }

    private void NameBox_TextChanged(object sender, TextChangedEventArgs e) => Validate();

    private void Validate()
    {
        if (OkButton == null) return;
        var existing = TagName.Length == 0 ? null : App.Tags.FindTag(TagName);
        var clash = existing != null && existing.Id != _editingId;
        ErrorText.Text = clash ? $"There's already a tag called '{existing!.Name}'." : "";
        ErrorText.Visibility = clash ? Visibility.Visible : Visibility.Collapsed;
        OkButton.IsEnabled = TagName.Length > 0 && !clash;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!OkButton.IsEnabled) return;
        DialogResult = true;
    }
}
