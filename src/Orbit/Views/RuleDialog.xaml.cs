using Orbit.Core;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Orbit.Services;
using Orbit.ViewModels;

namespace Orbit.Views;

/// <summary>Creates or edits a folder rule: the folder, what it takes (files/folders, extension, name) and the values it gives.</summary>
public partial class RuleDialog : Window
{
    private readonly RuleDef? _editing;
    private readonly List<(CheckBox Box, long Id)> _values = [];

    private RuleDialog(Window owner, RuleDef? rule, string? folder)
    {
        InitializeComponent();
        Owner = owner;
        _editing = rule;
        var heading = rule == null ? "New rule" : "Edit rule";
        Title = heading;
        Heading.Text = heading;
        OkButton.Content = rule == null ? "Create" : "Save";
        FolderBox.Text = rule?.Folder ?? folder ?? "";
        SubfoldersBox.IsChecked = rule?.Subfolders ?? false;
        (rule?.Target switch { RuleTarget.Files => FilesBox, RuleTarget.Folders => FoldersBox, _ => BothBox }).IsChecked = true;
        ExtBox.Text = string.Join(", ", rule?.Extensions ?? []);
        NameBox.Text = rule?.NamePattern ?? "";
        // Editing: re-applying to what's there is a choice, not the default (it was done when the rule was made).
        ExistingBox.IsChecked = rule == null;
        if (rule != null) ExistingText.Text = "Give them now to what's already there (also items whose values you removed)";

        var tags = App.Tags.GetTags();
        foreach (var a in TagSort.SortedAttributes(App.Tags.GetAttributes()))
        {
            var values = TagSort.Sorted(tags.Where(t => t.AttributeId == a.Id), t => t.Id, t => t.Name).ToList();
            if (values.Count == 0) continue;
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 2) };
            head.Children.Add(new TagGlyph { Icon = a.Icon, Fill = TagBrushes.AttributeIcon, Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(new TextBlock { Text = a.Name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            Choices.Children.Add(head);
            foreach (var v in values)
            {
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(new TagGlyph { Icon = v.Icon, Fill = TagBrushes.For(v.Color), Width = 14, Height = 14, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
                content.Children.Add(new TextBlock { Text = v.Name, VerticalAlignment = VerticalAlignment.Center });
                var box = new CheckBox { Content = content, IsChecked = rule?.Values.Contains(v.Id) == true, Margin = new Thickness(20, 1, 0, 1), MinHeight = 0 };
                box.Checked += (_, _) => Validate();
                box.Unchecked += (_, _) => Validate();
                Choices.Children.Add(box);
                _values.Add((box, v.Id));
            }
        }
        if (_values.Count == 0)
            Choices.Children.Add(new TextBlock { Text = "No values yet: make an attribute and a value first.", Margin = new Thickness(0, 6, 0, 6), Foreground = (System.Windows.Media.Brush)FindResource("TextFillColorTertiaryBrush") });
        foreach (var rb in new[] { BothBox, FilesBox, FoldersBox }) rb.Checked += (_, _) => Validate();
        SubfoldersBox.Checked += (_, _) => Validate();
        SubfoldersBox.Unchecked += (_, _) => Validate();
        Validate();
    }

    /// <summary>The rule the dialog describes.</summary>
    private RuleDef Rule()
    {
        var exts = ExtBox.Text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries).Select(e => e.Trim().TrimStart('*').TrimStart('.').ToLowerInvariant())
            .Where(e => e.Length > 0).Distinct().ToArray();
        return new RuleDef(_editing?.Id ?? "", FolderBox.Text.Trim(), SubfoldersBox.IsChecked == true,
            _values.Where(v => v.Box.IsChecked == true).Select(v => v.Id).ToArray(),
            exts.Length > 0 ? exts : null, NameBox.Text.Trim() is { Length: > 0 } n ? n : null,
            FilesBox.IsChecked == true ? RuleTarget.Files : FoldersBox.IsChecked == true ? RuleTarget.Folders : RuleTarget.Both,
            _editing?.Enabled ?? true);
    }

    private void Input_Changed(object sender, TextChangedEventArgs e) => Validate();

    private void Validate()
    {
        if (OkButton == null) return;
        ErrorText.Visibility = Visibility.Collapsed;
        var r = Rule();
        var ok = r.Folder.Length > 0 && r.Values.Length > 0;
        OkButton.IsEnabled = ok;
        Summary.Text = ok ? Rules.Describe(r with { Folder = r.Folder.TrimEnd('\\') }) + "." : "";
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Folder for the rule" };
        if (Directory.Exists(FolderBox.Text.Trim())) d.InitialDirectory = FolderBox.Text.Trim();
        if (d.ShowDialog(this) == true) FolderBox.Text = d.FolderName;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!Directory.Exists(FolderBox.Text.Trim()))
        {
            ErrorText.Text = "That folder doesn't exist.";
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        DialogResult = true;
    }

    /// <summary>For screenshots: the dialog for a new rule on a folder, not shown modally.</summary>
    internal static Window ForScreenshot(Window owner, string folder) =>
        Rules.All.FirstOrDefault() is { } r ? new RuleDialog(owner, r, null) : new RuleDialog(owner, null, folder);

    /// <summary>Asks for a new rule (on a folder, if given). Returns it, or null.</summary>
    public static RuleDef? Create(Window owner, string? folder)
    {
        var d = new RuleDialog(owner, null, folder);
        if (d.ShowDialog() != true) return null;
        var rule = Rules.Add(d.Rule());
        if (d.ExistingBox.IsChecked == true) ApplyExisting(rule);
        return rule;
    }

    /// <summary>Edits a rule. Returns true if saved.</summary>
    public static bool Edit(Window owner, RuleDef rule)
    {
        var d = new RuleDialog(owner, rule, null);
        if (d.ShowDialog() != true) return false;
        var updated = d.Rule();
        Rules.Update(updated);
        if (d.ExistingBox.IsChecked == true) ApplyExisting(Rules.Get(updated.Id) ?? updated);
        return true;
    }

    /// <summary>Gives the rule's values to what's already in its folder, in the background.</summary>
    private static void ApplyExisting(RuleDef rule)
    {
        _ = Task.Run(() => Rules.Existing(rule)).ContinueWith(t =>
        {
            if (t.Result.Count > 0) Rules.ApplyTo(t.Result, [rule]);
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }
}
