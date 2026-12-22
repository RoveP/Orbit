using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views;

/// <summary>Creates or edits a folder rule: the folder, what it takes (files/folders, extension, name) and the values it gives.</summary>
public sealed class RuleDialog : Window
{
    private readonly RuleDef? _editing;
    private readonly List<(CheckBox Box, long Id)> _values = [];
    private readonly TextBox _folder = new();
    private readonly CheckBox _subfolders = new() { Content = "or any of its subfolders", Margin = new Thickness(0, 6, 0, 0) };
    private readonly RadioButton _both = new() { Content = "Files and folders", GroupName = "ruletarget" };
    private readonly RadioButton _files = new() { Content = "Files", GroupName = "ruletarget" };
    private readonly RadioButton _folders = new() { Content = "Folders", GroupName = "ruletarget" };
    private readonly TextBox _extensions = new();
    private readonly TextBox _name = new();
    private readonly CheckBox _existing;
    private readonly TextBlock _summary = new() { FontSize = 12, Classes = { "accent" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
    private readonly TextBlock _error = DialogParts.Error();
    private readonly Button _ok;

    public RuleDialog(RuleDef? rule, string? folder)
    {
        _editing = rule;
        var heading = rule == null ? "New rule" : "Edit rule";
        DialogParts.Frame(this, heading, 440);
        _ok = DialogParts.Button(rule == null ? "Create" : "Save", Accept, isDefault: true);
        _folder.Text = rule?.Folder ?? folder ?? "";
        _subfolders.IsChecked = rule?.Subfolders ?? false;
        (rule?.Target switch { RuleTarget.Files => _files, RuleTarget.Folders => _folders, _ => _both }).IsChecked = true;
        _extensions.Text = string.Join(", ", rule?.Extensions ?? []);
        ToolTip.SetTip(_extensions, "One or more, like: md, txt (empty: any)");
        _name.Text = rule?.NamePattern ?? "";
        ToolTip.SetTip(_name, "Part of the name, or a pattern with * and ?, like *invoice* (empty: any)");
        // Editing: re-applying to what's there is a choice, not the default (it was done when the rule was made).
        _existing = new CheckBox
        {
            IsChecked = rule == null, Margin = new Thickness(0, 12, 0, 0),
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = rule == null ? "Also give them to what's already there" : "Give them now to what's already there (also items whose values you removed)",
            },
        };

        var choices = new StackPanel();
        foreach (var a in TagCatalog.Attributes)
        {
            var values = TagCatalog.ValuesOf(a.Id).ToList();
            if (values.Count == 0) continue;
            var head = DialogParts.Named(a.Icon, null, a.Name, bold: true, size: 14);
            head.Margin = new Thickness(0, 4, 0, 2);
            choices.Children.Add(head);
            foreach (var v in values)
            {
                var box = new CheckBox
                {
                    Content = DialogParts.Named(v.Icon, TagLook.Brush(v.Color), v.Name, bold: false, size: 14), IsChecked = rule?.Values.Contains(v.Id) == true,
                    Margin = new Thickness(20, 1, 0, 1), MinHeight = 0, Padding = new Thickness(8, 0, 0, 0),
                };
                box.IsCheckedChanged += (_, _) => Validate();
                choices.Children.Add(box);
                _values.Add((box, v.Id));
            }
        }
        if (_values.Count == 0) choices.Children.Add(DialogParts.Hint("No values yet: make an attribute and a value first."));

        foreach (var t in new[] { _folder, _extensions, _name }) t.TextChanged += (_, _) => Validate();
        foreach (var r in new[] { _both, _files, _folders }) r.IsCheckedChanged += (_, _) => Validate();
        _subfolders.IsCheckedChanged += (_, _) => Validate();

        var browse = new Button { Content = "Browse…", Margin = new Thickness(6, 0, 0, 0), [Grid.ColumnProperty] = 1 };
        browse.Click += (_, _) => Browse();
        Grid Pair(string label, Control box) => new()
        {
            ColumnDefinitions = new ColumnDefinitions("74,*"), Margin = new Thickness(0, 0, 0, 6),
            Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center }, Column1(box) },
        };
        Content = new StackPanel
        {
            Margin = new Thickness(20, 16, 20, 18),
            Children =
            {
                DialogParts.Heading(heading, 4),
                DialogParts.Hint("Give attribute values automatically to what arrives in a folder: created, saved, downloaded, moved or copied there.", below: 14, size: 12),
                DialogParts.Label("When something arrives in"),
                new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { _folder, browse } },
                _subfolders,
                DialogParts.Label("Only if", 14),
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Margin = new Thickness(0, 0, 0, 8), Children = { _both, _files, _folders } },
                Pair("Extension", _extensions), Pair("Name", _name),
                DialogParts.Hint("Extension: md, txt. Name: a word it contains, or a pattern like invoice-*.pdf. Leave empty for anything.", above: -2),
                DialogParts.Label("Gets these values", 14),
                DialogParts.Scrolled(choices, 240),
                _existing, _summary, _error,
                DialogParts.Buttons(_ok, DialogParts.Button("Cancel", () => Close(false), isCancel: true)),
            },
        };
        Validate();
    }

    private static Control Column1(Control c) { Grid.SetColumn(c, 1); return c; }

    /// <summary>The rule the dialog describes.</summary>
    private RuleDef Rule()
    {
        var exts = (_extensions.Text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Trim().TrimStart('*').TrimStart('.').ToLowerInvariant()).Where(e => e.Length > 0).Distinct().ToArray();
        return new RuleDef(_editing?.Id ?? "", FolderPath(), _subfolders.IsChecked == true,
            _values.Where(v => v.Box.IsChecked == true).Select(v => v.Id).ToArray(),
            exts.Length > 0 ? exts : null, (_name.Text ?? "").Trim() is { Length: > 0 } n ? n : null,
            _files.IsChecked == true ? RuleTarget.Files : _folders.IsChecked == true ? RuleTarget.Folders : RuleTarget.Both,
            _editing?.Enabled ?? true);
    }

    /// <summary>The folder as typed, with ~ for the user's folder as in the path bar.</summary>
    private string FolderPath()
    {
        var f = (_folder.Text ?? "").Trim();
        if (f == "~" || f.StartsWith("~/")) f = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + f[1..];
        return f.Length > 1 ? Path.TrimEndingDirectorySeparator(f) : f;
    }

    private void Validate()
    {
        _error.IsVisible = false;
        var r = Rule();
        _ok.IsEnabled = r.Folder.Length > 0 && r.Values.Length > 0;
        _summary.Text = _ok.IsEnabled ? Rules.Describe(r) + "." : "";
    }

    private async void Browse()
    {
        var start = Directory.Exists(FolderPath()) ? await StorageProvider.TryGetFolderFromPathAsync(FolderPath()) : null;
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder for the rule", SuggestedStartLocation = start });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is { } path) _folder.Text = path;
    }

    private void Accept()
    {
        if (!_ok.IsEnabled) return;
        if (!Path.IsPathFullyQualified(FolderPath()) || !Directory.Exists(FolderPath()))
        {
            _error.Text = "That folder doesn't exist.";
            _error.IsVisible = true;
            return;
        }
        Close(true);
    }

    // ---------- entry points ----------

    /// <summary>Asks for a new rule (on a folder, if given). Returns it, or null.</summary>
    public static async Task<RuleDef?> Create(Window owner, string? folder)
    {
        var d = new RuleDialog(null, folder);
        if (!await d.ShowDialog<bool>(owner)) return null;
        var rule = Rules.Add(d.Rule());
        if (d._existing.IsChecked == true) await ApplyExisting(rule);
        return rule;
    }

    /// <summary>Edits a rule. Returns true if saved.</summary>
    public static async Task<bool> Edit(Window owner, RuleDef rule)
    {
        var d = new RuleDialog(rule, null);
        if (!await d.ShowDialog<bool>(owner)) return false;
        var updated = d.Rule();
        Rules.Update(updated);
        if (d._existing.IsChecked == true) await ApplyExisting(Rules.Get(updated.Id) ?? updated);
        return true;
    }

    /// <summary>Gives the rule's values to what's already in its folder (looked up in the background).</summary>
    private static async Task ApplyExisting(RuleDef rule)
    {
        var paths = await Task.Run(() => rule.Existing());
        if (paths.Count > 0) Rules.ApplyTo(paths, [rule]);
    }
}

/// <summary>Lists the folder rules (all, or those on one folder): turn them on and off, edit, delete, make new ones.</summary>
public sealed class RulesDialog : Window
{
    private readonly StackPanel _list = new();
    private readonly TextBlock _heading = DialogParts.Heading("Rules", 4);
    private readonly Button _showAll;
    private string? _folder;

    public RulesDialog(string? folder)
    {
        DialogParts.Frame(this, "Rules", 620);
        _folder = folder;
        var add = DialogParts.Button("New rule…", async () => { if (await RuleDialog.Create(this, _folder) != null) Fill(); });
        add.Classes.Add("accent");
        add.MinWidth = 110;
        _showAll = DialogParts.Button("Show all rules", () => { _folder = null; Fill(); });
        var buttons = DialogParts.Buttons(_showAll, DialogParts.Button("Close", () => Close(), isCancel: true));
        buttons.Margin = default;
        Content = new StackPanel
        {
            Margin = new Thickness(20, 16, 20, 18),
            Children =
            {
                _heading,
                DialogParts.Hint("Rules give values automatically to what arrives in a folder while Orbit is open, and catch up on what arrived while it wasn't. "
                    + "They only add values: one you remove from a file stays removed.", below: 12, size: 12),
                DialogParts.Scrolled(_list, 380, new Thickness(4)),
                new Panel { Margin = new Thickness(0, 14, 0, 0), Children = { add, buttons } },
            },
        };
        Fill();
    }

    private void Fill()
    {
        _list.Children.Clear();
        var rules = _folder == null ? Rules.All.ToList() : Rules.For(_folder).Concat(Rules.On(_folder)).Distinct().ToList();
        _heading.Text = _folder == null ? "Rules" : "Rules for " + Rules.FolderName(_folder);
        _showAll.IsVisible = _folder != null && Rules.All.Count > rules.Count;
        if (rules.Count == 0) _list.Children.Add(DialogParts.Hint(_folder == null ? "No rules yet." : "No rules here yet.", 10, 10, 14));
        foreach (var r in rules)
        {
            var on = new CheckBox { IsChecked = r.Enabled, MinWidth = 0, MinHeight = 0, Margin = new Thickness(0, 2, 4, 0), VerticalAlignment = VerticalAlignment.Top };
            ToolTip.SetTip(on, "On");
            on.Click += (_, _) => { Rules.Update(r with { Enabled = on.IsChecked == true }); Fill(); };
            var text = new StackPanel
            {
                Opacity = r.Enabled ? 1 : 0.5, VerticalAlignment = VerticalAlignment.Center, [Grid.ColumnProperty] = 1,
                Children =
                {
                    new TextBlock { Text = Rules.Describe(r), FontSize = 13, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = r.Folder, FontSize = 11.5, Classes = { "tertiary" }, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) },
                },
            };
            var edit = IconButton("EditIcon", "Edit this rule", 2);
            edit.Click += async (_, _) => { if (await RuleDialog.Edit(this, r)) Fill(); };
            var delete = IconButton("TrashIcon", "Delete this rule", 3);
            delete.Click += async (_, _) =>
            {
                if (!await MessageWindow.Confirm(this, "Delete rule", "Delete this rule? Values it already gave stay.", Rules.Describe(r), "Delete", destructive: true)) return;
                Rules.Delete(r.Id);
                Fill();
            };
            _list.Children.Add(new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), Margin = new Thickness(6, 4, 4, 4), Children = { on, text, edit, delete } });
        }
    }

    private Button IconButton(string icon, string tip, int column)
    {
        var b = new Button { Content = new Symbol { Key = icon }, Width = 30, Height = 30, Classes = { "flat" }, VerticalAlignment = VerticalAlignment.Center, [Grid.ColumnProperty] = column };
        ToolTip.SetTip(b, tip);
        return b;
    }

    /// <summary>Shows the rules (for a folder, if given; a folder without any opens straight to a new rule).</summary>
    public static async Task Show(Window owner, string? folder)
    {
        if (folder != null && Rules.For(folder).Count == 0 && Rules.On(folder).Count == 0) await RuleDialog.Create(owner, folder);
        else await new RulesDialog(folder).ShowDialog(owner);
    }
}
