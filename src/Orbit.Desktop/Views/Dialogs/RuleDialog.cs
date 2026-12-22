using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.Services.Rules;
using static Orbit.Desktop.Views.DialogParts;

namespace Orbit.Desktop.Views;

/// <summary>
/// Creates or edits a folder rule: the folder (and whether its subfolders count), what it takes (files, folders,
/// extensions, a name) and the values it gives; optionally gives them to what's already there. Enter saves, Escape cancels.
/// </summary>
public sealed class RuleDialog : Window
{
    private readonly AppServices _app;
    private readonly RuleDef? _existing;
    private readonly TextBox _folder = new() { Name = "FolderBox", PlaceholderText = "Folder" };
    private readonly CheckBox _subfolders = new() { Name = "SubfoldersBox", Content = "or any of its subfolders" };
    private readonly RadioButton _both = new() { Name = "BothBox", Content = "Files and folders", GroupName = "target", Margin = new Thickness(0, 0, 14, 0) };
    private readonly RadioButton _files = new() { Name = "FilesBox", Content = "Files", GroupName = "target", Margin = new Thickness(0, 0, 14, 0) };
    private readonly RadioButton _folders = new() { Name = "FoldersBox", Content = "Folders", GroupName = "target" };
    private readonly TextBox _extensions = new() { Name = "ExtensionsBox", PlaceholderText = "Any (or like: md, txt)" };
    private readonly TextBox _pattern = new() { Name = "NameBox", PlaceholderText = "Any (a word, or like invoice-*.pdf)" };
    private readonly CheckBox _enabled = new() { Name = "EnabledBox", Content = "On" };
    private readonly CheckBox _applyExisting = new() { Name = "ExistingBox" };
    private readonly TextBlock _summary = new() { Name = "SummaryText", TextWrapping = TextWrapping.Wrap };
    private readonly Border _summaryBox = new() { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7), Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _error = Error();
    private readonly Button _ok;
    private readonly List<(CheckBox Box, long Id)> _values = [];

    private RuleDialog(AppServices app, RuleDef? existing, string? folder)
    {
        _app = app;
        _existing = existing;
        var title = existing == null ? "New rule" : "Edit rule";
        Shell(this, title);

        _folder.Text = existing?.Folder ?? folder ?? "";
        _subfolders.IsChecked = existing?.Subfolders ?? false;
        (existing?.Target switch { RuleTarget.Files => _files, RuleTarget.Folders => _folders, _ => _both }).IsChecked = true;
        _extensions.Text = string.Join(", ", existing?.Extensions ?? []);
        _pattern.Text = existing?.NamePattern ?? "";
        _enabled.IsChecked = existing?.Enabled ?? true;
        // Editing: giving the values again to what's there is a choice, not the default (it was done when the rule was made).
        _applyExisting.IsChecked = existing == null;
        _applyExisting.Content = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = existing == null ? "Also give them to what's already there" : "Give them now to what's already there (also items whose values were removed)",
        };

        var browse = new Button { Name = "BrowseButton", Content = "Browse…", Margin = new Thickness(6, 0, 0, 0) };
        browse.Click += async (_, _) => await Browse();
        var folderRow = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        folderRow.Children.Add(browse);
        folderRow.Children.Add(_folder);

        var filters = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto"), RowSpacing = 6 };
        void AddFilter(int row, string label, TextBox box)
        {
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            Grid.SetRow(l, row);
            Grid.SetRow(box, row);
            Grid.SetColumn(box, 1);
            filters.Children.Add(l);
            filters.Children.Add(box);
        }
        AddFilter(0, "Extension", _extensions);
        AddFilter(1, "Name", _pattern);

        var panel = new StackPanel { Spacing = 6, Width = 420 };
        panel.Children.Add(Heading(title));
        panel.Children.Add(Hint("Give values automatically to what arrives in a folder: created, saved, downloaded, moved or copied there."));
        panel.Children.Add(Label("When something arrives in", 8));
        panel.Children.Add(folderRow);
        panel.Children.Add(_subfolders);
        panel.Children.Add(Label("Only if it is", 8));
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _both, _files, _folders } });
        panel.Children.Add(filters);
        panel.Children.Add(Hint("Extension: md, txt. Name: a word it contains, or a pattern with * and ?. Empty: anything."));
        panel.Children.Add(Label("It gets these values", 8));
        panel.Children.Add(Box(Choices(existing?.Values ?? []), 220));
        panel.Children.Add(_enabled);
        panel.Children.Add(_applyExisting);
        // The rule as a sentence, on a tint of the accent color (readable in light and dark).
        _summaryBox.Child = _summary;
        _summaryBox.Bind(Border.BackgroundProperty, _summaryBox.GetResourceObservable("SystemAccentColor", c => c is Color col ? new SolidColorBrush(col, 0.14) : null));
        panel.Children.Add(_summaryBox);
        panel.Children.Add(_error);
        var (buttons, ok) = Buttons(existing == null ? "Create" : "Save", Ok, () => Close(null));
        _ok = ok;
        panel.Children.Add(buttons);
        Content = new Border { Padding = new Thickness(22, 18), Child = panel };

        foreach (var t in new[] { _folder, _extensions, _pattern }) t.TextChanged += (_, _) => Validate();
        foreach (var c in new CheckBox[] { _subfolders, _enabled }) c.IsCheckedChanged += (_, _) => Validate();
        foreach (var r in new[] { _both, _files, _folders }) r.IsCheckedChanged += (_, _) => Validate();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Ok(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Close(null); e.Handled = true; }
        };
        Opened += (_, _) => (string.IsNullOrEmpty(_folder.Text) ? _folder : _extensions).Focus();
        Validate();
    }

    // No theme of its own: look like any window.
    protected override Type StyleKeyOverride => typeof(Window);

    /// <summary>
    /// Asks for a new rule (on <paramref name="folder"/>, if given) or edits <paramref name="existing"/>. Saves it, gives
    /// its values to what's already there when asked (through <paramref name="engine"/>), and returns it as saved, or
    /// null when cancelled.
    /// </summary>
    public static async Task<RuleDef?> ShowAsync(Window owner, AppServices app, RulesEngine engine, RuleDef? existing, string? folder = null)
    {
        var d = Create(app, existing, folder);
        var saved = await d.ShowDialog<RuleDef?>(owner);
        if (saved != null && d._applyExisting.IsChecked == true)
            await Task.Run(() => engine.ApplyToExisting(saved));
        return saved;
    }

    /// <summary>The dialog's window, not shown yet (for showing, or rendering on its own).</summary>
    public static RuleDialog Create(AppServices app, RuleDef? existing, string? folder = null) => new(app, existing, folder);

    private StackPanel Choices(long[] selected)
    {
        var list = new StackPanel { Name = "Choices" };
        foreach (var (attr, values) in AttributesWithValues(_app.Store))
        {
            if (values.Count == 0) continue;
            list.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 4, 0, 2),
                Children = { Glyph(attr.Icon, null), new TextBlock { Text = attr.Name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center } },
            });
            foreach (var v in values)
            {
                var box = new CheckBox
                {
                    Name = $"Value{v.Id}", IsChecked = selected.Contains(v.Id), Margin = new Thickness(20, 0, 0, 0), MinHeight = 0,
                    Content = new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 6,
                        Children = { Glyph(v.Icon, v.Color), new TextBlock { Text = v.Name, VerticalAlignment = VerticalAlignment.Center } },
                    },
                };
                box.IsCheckedChanged += (_, _) => Validate();
                list.Children.Add(box);
                _values.Add((box, v.Id));
            }
        }
        if (_values.Count == 0) list.Children.Add(Hint("No values yet: make an attribute and a value first."));
        return list;
    }

    /// <summary>The rule the dialog describes.</summary>
    private RuleDef Rule()
    {
        var exts = (_extensions.Text ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Trim().TrimStart('*').TrimStart('.').ToLowerInvariant()).Where(e => e.Length > 0).Distinct().ToArray();
        return new RuleDef(_existing?.Id ?? "", (_folder.Text ?? "").Trim().Trim('"'), _subfolders.IsChecked == true,
            _values.Where(v => v.Box.IsChecked == true).Select(v => v.Id).ToArray(),
            exts.Length > 0 ? exts : null, (_pattern.Text ?? "").Trim() is { Length: > 0 } n ? n : null,
            _files.IsChecked == true ? RuleTarget.Files : _folders.IsChecked == true ? RuleTarget.Folders : RuleTarget.Both,
            _enabled.IsChecked == true);
    }

    private void Validate()
    {
        _error.IsVisible = false;
        var r = Rule();
        var ok = r.Folder.Length > 0 && r.Values.Length > 0;
        _ok.IsEnabled = ok;
        _summary.Text = ok ? r.Describe(id => ValueName(_app.Store, id)) + (r.Enabled ? "." : ". (Off for now.)") : "";
        _summaryBox.IsVisible = ok;
    }

    private async Task Browse()
    {
        var start = Directory.Exists(_folder.Text?.Trim()) ? await StorageProvider.TryGetFolderFromPathAsync(_folder.Text!.Trim()) : null;
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Folder for the rule", SuggestedStartLocation = start });
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) _folder.Text = path;
    }

    private void Ok()
    {
        if (!_ok.IsEnabled) return;
        var rule = Rule();
        if (!Directory.Exists(rule.Folder))
        {
            _error.Text = "That folder doesn't exist.";
            _error.IsVisible = true;
            return;
        }
        var saved = _app.Store.SaveRule(rule);
        _app.RaiseRulesChanged();
        Close(saved);
    }
}
