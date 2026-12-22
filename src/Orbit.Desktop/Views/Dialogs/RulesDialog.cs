using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.Services.Rules;
using static Orbit.Desktop.Views.DialogParts;

namespace Orbit.Desktop.Views;

/// <summary>
/// The folder rules (all, or those that apply to one folder), each as its sentence: switch them on and off, edit, delete,
/// make new ones. Escape closes.
/// </summary>
public sealed class RulesDialog : Window
{
    private readonly AppServices _app;
    private readonly RulesEngine _engine;
    private readonly StackPanel _list = new() { Name = "RuleList", Spacing = 2 };
    private readonly TextBlock _heading = Heading("Rules");
    private readonly Button _showAll = new() { Name = "ShowAllButton", Content = "Show all rules" };
    private string? _folder;

    private RulesDialog(AppServices app, RulesEngine engine, string? folder)
    {
        _app = app;
        _engine = engine;
        _folder = folder;
        Shell(this, "Rules");

        var add = new Button { Name = "NewRuleButton", Content = "New rule…" };
        add.Classes.Add("accent");
        add.Click += async (_, _) =>
        {
            if (await RuleDialog.ShowAsync(this, _app, _engine, null, _folder) != null) Fill();
        };
        _showAll.Click += (_, _) => { _folder = null; Fill(); };
        var close = new Button { Name = "CloseButton", Content = "Close", MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => Close();

        var bottom = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(close, Dock.Right);
        bottom.Children.Add(close);
        bottom.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { add, _showAll } });

        var panel = new StackPanel { Spacing = 6, Width = 520 };
        panel.Children.Add(_heading);
        panel.Children.Add(Hint("What arrives in these folders gets values automatically, while Orbit runs (and when it starts, for what arrived meanwhile)."));
        panel.Children.Add(Box(_list, 420));
        panel.Children.Add(bottom);
        Content = new Border { Padding = new Thickness(22, 18), Child = panel };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        };
        Fill();
    }

    // No theme of its own: look like any window.
    protected override Type StyleKeyOverride => typeof(Window);

    /// <summary>
    /// Shows the rules (those that apply to <paramref name="folder"/>, if given). A folder without any opens straight to a
    /// new rule for it, as there would be nothing to list.
    /// </summary>
    public static async Task ShowAsync(Window owner, AppServices app, RulesEngine engine, string? folder = null)
    {
        if (folder != null && For(app, folder).Count == 0)
        {
            await RuleDialog.ShowAsync(owner, app, engine, null, folder);
            return;
        }
        await Create(app, engine, folder).ShowDialog(owner);
    }

    /// <summary>The dialog's window, not shown yet (for showing, or rendering on its own).</summary>
    public static RulesDialog Create(AppServices app, RulesEngine engine, string? folder = null) => new(app, engine, folder);

    /// <summary>The rules set on this folder, and those on folders above it that include subfolders.</summary>
    private static List<RuleDef> For(AppServices app, string folder)
    {
        var f = RuleDef.CleanFolder(folder);
        return app.Store.GetRules().Where(r => r.Covers(f) || r.Folder.Equals(f, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void Fill()
    {
        _list.Children.Clear();
        var all = _app.Store.GetRules();
        var rules = _folder == null ? all : For(_app, _folder);
        _heading.Text = _folder == null ? "Rules" : "Rules for " + FolderName(_folder);
        _showAll.IsVisible = _folder != null && all.Count > rules.Count;
        if (rules.Count == 0)
        {
            _list.Children.Add(Subtle(new TextBlock { Text = _folder == null ? "No rules yet." : "No rules here yet.", Margin = new Thickness(4, 10) }));
            return;
        }
        foreach (var r in rules) _list.Children.Add(Row(r));
    }

    private Control Row(RuleDef r)
    {
        var on = new ToggleSwitch { IsChecked = r.Enabled, OnContent = null, OffContent = null, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, Tag = r.Id };
        ToolTip.SetTip(on, r.Enabled ? "On: switch off" : "Off: switch on");
        on.IsCheckedChanged += (_, _) =>
        {
            _app.Store.SaveRule(r with { Enabled = on.IsChecked == true });
            _app.RaiseRulesChanged();
            Fill();
        };
        var edit = new Button { Content = "Edit", Classes = { "tool" }, VerticalAlignment = VerticalAlignment.Center };
        edit.Click += async (_, _) =>
        {
            if (await RuleDialog.ShowAsync(this, _app, _engine, r) != null) Fill();
        };
        var delete = new Button { Content = "Delete", Classes = { "tool" }, VerticalAlignment = VerticalAlignment.Center };
        delete.Click += async (_, _) =>
        {
            if (!await Dialogs.ConfirmAsync(this, "Delete rule", "Delete this rule? Values it already gave stay.\n\n" + Describe(r), "Delete", destructive: true)) return;
            _app.Store.DeleteRule(r.Id);
            _app.RaiseRulesChanged();
            Fill();
        };

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Opacity = r.Enabled ? 1 : 0.55, Margin = new Thickness(4, 0, 8, 0) };
        text.Children.Add(new TextBlock { Text = Describe(r), TextWrapping = TextWrapping.Wrap });
        text.Children.Add(Subtle(new TextBlock { Text = r.Folder, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis }));

        var row = new DockPanel { Margin = new Thickness(0, 4), Tag = r.Id };
        DockPanel.SetDock(on, Dock.Left);
        DockPanel.SetDock(delete, Dock.Right);
        DockPanel.SetDock(edit, Dock.Right);
        row.Children.Add(on);
        row.Children.Add(delete);
        row.Children.Add(edit);
        row.Children.Add(text);
        return row;
    }

    private string Describe(RuleDef r) => r.Describe(id => ValueName(_app.Store, id));

    private static string FolderName(string folder) => Path.GetFileName(folder.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : folder;
}
