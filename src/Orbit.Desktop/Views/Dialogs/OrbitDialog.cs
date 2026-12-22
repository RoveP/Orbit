using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Orbit.Core;
using Orbit.Desktop.Services;
using static Orbit.Desktop.Views.DialogParts;

namespace Orbit.Desktop.Views;

/// <summary>
/// Creates or edits an Orbit: its name, color, and what it shows: values, attributes (any of their values), values to
/// leave out, and whether items need all of them or any. Shows how many items that is now. Enter saves, Escape cancels.
/// </summary>
public sealed class OrbitDialog : Window
{
    public const string DefaultColor = "#8E4EC6";

    private readonly TagStore _store;
    private readonly OrbitDef? _existing;
    private readonly TextBox _name = new() { Name = "NameBox", PlaceholderText = "Name, like Red team or UI tests" };
    private readonly RadioButton _all = new() { Name = "AllBox", Content = "All of these", GroupName = "match", Margin = new Thickness(0, 0, 18, 0) };
    private readonly RadioButton _any = new() { Name = "AnyBox", Content = "Any of these", GroupName = "match" };
    private readonly TextBlock _count = Subtle(new TextBlock { Name = "CountText", FontSize = 12, Margin = new Thickness(0, 6, 0, 0) });
    private readonly TextBlock _error = Error();
    private readonly Button _ok;
    private readonly List<(CheckBox Box, long Id)> _attributes = [];
    private readonly List<(CheckBox Box, ToggleButton Exclude, long Id)> _values = [];
    private string _color;
    private int _countVersion;

    private OrbitDialog(TagStore store, OrbitDef? existing, long[]? startValues, long[]? startAttributes)
    {
        _store = store;
        _existing = existing;
        var (values, match, exclude, attributes) = existing?.Parts() ?? (startValues ?? [], TagMatch.All, [], startAttributes ?? []);
        _color = existing?.Color ?? DefaultColor;

        var title = existing == null ? "New Orbit" : "Edit Orbit";
        Shell(this, title);
        _name.Text = existing?.Name ?? SuggestedName(values, attributes);
        (match == TagMatch.Any ? _any : _all).IsChecked = true;

        var panel = new StackPanel { Spacing = 6, Width = 380 };
        panel.Children.Add(Heading(title));
        panel.Children.Add(_name);
        panel.Children.Add(Hint("A saved view of your attributes, in the sidebar."));
        panel.Children.Add(Label("Shows items that have", 8));
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { _all, _any } });
        panel.Children.Add(Box(Choices(values, exclude, attributes), 300));
        panel.Children.Add(Hint("Tick an attribute for any of its values, or single values. Without leaves out items that have that value."));
        panel.Children.Add(_count);
        panel.Children.Add(Label("Color", 8));
        panel.Children.Add(Swatches(_color, hex => _color = hex));
        panel.Children.Add(_error);
        var (buttons, ok) = Buttons(existing == null ? "Create" : "Save", Ok, () => Close(null));
        _ok = ok;
        panel.Children.Add(buttons);
        Content = new Border { Padding = new Thickness(22, 18), Child = panel };

        _name.TextChanged += (_, _) => Validate();
        _all.IsCheckedChanged += (_, _) => Changed();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Ok(); e.Handled = true; }
            else if (e.Key == Key.Escape) { Close(null); e.Handled = true; }
        };
        Opened += (_, _) => { _name.Focus(); _name.SelectAll(); };
        Changed();
    }

    /// <summary>
    /// Asks for a new Orbit (starting from <paramref name="startValues"/> and <paramref name="startAttributes"/>, say the
    /// sidebar selection) or edits <paramref name="existing"/>. Saves it and returns it as saved, or null when cancelled.
    /// </summary>
    public static Task<OrbitDef?> ShowAsync(Window owner, TagStore store, OrbitDef? existing, long[]? startValues = null, long[]? startAttributes = null) =>
        Create(store, existing, startValues, startAttributes).ShowDialog<OrbitDef?>(owner);

    /// <summary>The dialog's window, not shown yet (for showing, or rendering on its own).</summary>
    public static OrbitDialog Create(TagStore store, OrbitDef? existing, long[]? startValues = null, long[]? startAttributes = null) =>
        new OrbitDialog(store, existing, startValues, startAttributes);

    // No theme of its own: look like any window.
    protected override Type StyleKeyOverride => typeof(Window);

    private string SuggestedName(long[] values, long[] attributes) =>
        string.Join(" + ", attributes.Select(a => _store.GetAttribute(a)?.Name).Concat(values.Select(v => _store.GetTag(v)?.Name)).OfType<string>());

    /// <summary>Each attribute (tick for any of its values) and under it its values, each with "Without" to leave it out.</summary>
    private StackPanel Choices(long[] values, long[] exclude, long[] attributes)
    {
        var list = new StackPanel { Name = "Choices" };
        foreach (var (attr, attrValues) in AttributesWithValues(_store))
        {
            var a = new CheckBox
            {
                Name = $"Attribute{attr.Id}", IsChecked = attributes.Contains(attr.Id), Margin = new Thickness(0, 2), MinHeight = 0,
                Content = Row(Glyph(attr.Icon, null), new TextBlock { Text = attr.Name, FontWeight = FontWeight.SemiBold }),
            };
            ToolTip.SetTip(a, $"Any value of {attr.Name}");
            a.IsCheckedChanged += (_, _) => Changed();
            list.Children.Add(a);
            _attributes.Add((a, attr.Id));
            foreach (var v in attrValues)
            {
                var label = new TextBlock { Text = v.Name };
                var box = new CheckBox { Name = $"Value{v.Id}", IsChecked = values.Contains(v.Id), MinHeight = 0, Content = Row(Glyph(v.Icon, v.Color), label) };
                var without = new ToggleButton
                {
                    Content = "Without", FontSize = 11, Padding = new Thickness(6, 1), MinHeight = 0, Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0), Name = $"Without{v.Id}", IsChecked = exclude.Contains(v.Id), VerticalAlignment = VerticalAlignment.Center,
                };
                ToolTip.SetTip(without, $"Leave out items that have {v.Name}");
                void Show()
                {
                    label.TextDecorations = without.IsChecked == true ? TextDecorations.Strikethrough : null;
                    without.Opacity = without.IsChecked == true ? 1 : 0.55;
                }
                // Showing and leaving out the same value can't both be meant: the last click wins.
                box.IsCheckedChanged += (_, _) => { if (box.IsChecked == true) without.IsChecked = false; Changed(); };
                without.IsCheckedChanged += (_, _) => { if (without.IsChecked == true) box.IsChecked = false; Show(); Changed(); };
                Show();
                var row = new DockPanel { Margin = new Thickness(22, 1, 0, 1) };
                DockPanel.SetDock(without, Dock.Right);
                row.Children.Add(without);
                row.Children.Add(box);
                list.Children.Add(row);
                _values.Add((box, without, v.Id));
            }
        }
        if (_attributes.Count == 0)
            list.Children.Add(Hint("No attributes yet: make an attribute and a value first."));
        return list;
    }

    private static StackPanel Row(Control icon, TextBlock text)
    {
        text.VerticalAlignment = VerticalAlignment.Center;
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { icon, text } };
    }

    private (long[] Values, TagMatch Match, long[] Exclude, long[] Attributes) Picked() => (
        _values.Where(v => v.Box.IsChecked == true).Select(v => v.Id).ToArray(),
        _any.IsChecked == true ? TagMatch.Any : TagMatch.All,
        _values.Where(v => v.Exclude.IsChecked == true).Select(v => v.Id).ToArray(),
        _attributes.Where(a => a.Box.IsChecked == true).Select(a => a.Id).ToArray());

    private void Changed()
    {
        Validate();
        CountItems();
    }

    private void Validate()
    {
        var (values, _, _, attributes) = Picked();
        _error.IsVisible = false;
        _ok.IsEnabled = !string.IsNullOrWhiteSpace(_name.Text) && values.Length + attributes.Length > 0;
    }

    /// <summary>How many items the Orbit shows now. Counted in the background: it checks where each item is now.</summary>
    private void CountItems()
    {
        var (values, match, exclude, attributes) = Picked();
        var version = ++_countVersion;
        if (values.Length + attributes.Length == 0)
        {
            _count.Text = "Tick what it shows.";
            return;
        }
        var groups = attributes.Select(a => (IReadOnlyCollection<long>)_store.GetValues(a).Select(v => v.Id).ToArray())
            .Concat(values.Select(v => (IReadOnlyCollection<long>)[v])).ToList();
        Task.Run(() =>
        {
            try { return _store.QueryGroups(groups, match, exclude).Count(i => !i.Missing); }
            catch { return -1; }
        }).ContinueWith(t => Dispatcher.UIThread.Post(() =>
        {
            if (version != _countVersion) return; // a newer count is on its way
            _count.Text = t.Result switch { < 0 => "", 0 => "No items yet", 1 => "1 item", var n => $"{n} items" };
        }));
    }

    private void Ok()
    {
        if (!_ok.IsEnabled) return;
        var name = _name.Text!.Trim();
        if (_store.GetOrbits().Any(o => o.Id != _existing?.Id && o.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            _error.Text = $"There is already an Orbit called '{name}'.";
            _error.IsVisible = true;
            return;
        }
        var (values, match, exclude, attributes) = Picked();
        var saved = _store.SaveOrbit(new OrbitDef(_existing?.Id ?? "", name, OrbitDef.ViewOf(values, match, exclude, attributes), _color));
        if (AppServices.Current?.Store == _store) AppServices.Current.RaiseOrbitsChanged();
        Close(saved);
    }
}
