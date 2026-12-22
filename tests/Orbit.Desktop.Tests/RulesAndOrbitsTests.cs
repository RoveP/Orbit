using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.Threading;
using Orbit.Core;
using Orbit.Desktop.Services.Rules;
using Orbit.Desktop.Views;

namespace Orbit.Desktop.Tests;

/// <summary>The rules engine (watching folders, downloads, catching up) and the Orbit and rule dialogs.</summary>
public sealed class RulesAndOrbitsTests : IDisposable
{
    private static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(200);

    private readonly World _w = new();
    private RulesEngine? _engine;

    public void Dispose()
    {
        _engine?.Dispose();
        _w.Dispose();
    }

    private RulesEngine Engine => _engine ??= new RulesEngine(_w.Services, Delay);

    private Tag Value(string fullName) => _w.Store.FindTag(fullName) ?? _w.Store.CreateTag(fullName);

    private RuleDef Rule(string folder, string value, bool subfolders = false, string[]? extensions = null, string? pattern = null,
        RuleTarget target = RuleTarget.Both) =>
        _w.Store.SaveRule(new RuleDef("", _w.Folder(folder), subfolders, [Value(value).Id], extensions, pattern, target));

    /// <summary>Runs UI work until the condition holds (or fails after a while: watchers can be slow on a busy machine).</summary>
    private static bool WaitFor(Func<bool> condition, int seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return true;
            Thread.Sleep(25);
        }
        return condition();
    }

    /// <summary>Long enough for the engine to have acted on anything it was going to act on.</summary>
    private static void Settle() => WaitFor(() => false, 1);

    // ---------- the engine ----------

    [AvaloniaFact]
    public void A_rule_tags_a_file_created_in_its_folder_but_not_one_in_a_subfolder()
    {
        Rule("Inbox", "Team: Red");
        Engine.Start();
        var direct = _w.File("Inbox/a.txt");
        var nested = _w.File("Inbox/Sub/b.txt");

        Assert.True(WaitFor(() => _w.TagsOf(direct).Contains("Team: Red")));
        Settle();
        Assert.Empty(_w.TagsOf(nested));
        Assert.Equal(["Team: Red"], _w.TagsOf(_w.P("Inbox/Sub"))); // the subfolder itself arrived in Inbox
    }

    [AvaloniaFact]
    public void With_subfolders_a_rule_tags_what_arrives_in_them()
    {
        Rule("Inbox", "Team: Red", subfolders: true);
        Engine.Start();
        var nested = _w.File("Inbox/Sub/Deeper/b.txt");
        Assert.True(WaitFor(() => _w.TagsOf(nested).Contains("Team: Red")));
    }

    [AvaloniaFact]
    public void A_rule_takes_only_its_extensions_names_and_kind()
    {
        Rule("Docs", "Tags: Reports", extensions: ["md"], pattern: "*report*", target: RuleTarget.Files);
        Engine.Start();
        var wrongExt = _w.File("Docs/report-2.txt");
        var wrongName = _w.File("Docs/notes.md");
        var folder = _w.Folder("Docs/old report.md");
        var right = _w.File("Docs/report-1.md");

        Assert.True(WaitFor(() => _w.TagsOf(right).Length > 0));
        Settle();
        Assert.Empty(_w.TagsOf(wrongExt));
        Assert.Empty(_w.TagsOf(wrongName));
        Assert.Empty(_w.TagsOf(folder));
    }

    [AvaloniaTheory]
    [InlineData(".crdownload")]
    [InlineData(".partial")]
    [InlineData(".opdownload")]
    public void A_download_gets_its_values_when_it_finishes(string suffix)
    {
        Rule("Downloads", "Tags: Bills");
        Engine.Start();
        var partial = _w.File("Downloads/invoice.pdf" + suffix, "half");
        Settle();
        Assert.Empty(_w.TagsOf(partial));

        var done = _w.P("Downloads/invoice.pdf");
        File.Move(partial, done);
        Assert.True(WaitFor(() => _w.TagsOf(done).Contains("Tags: Bills")));
    }

    [AvaloniaFact]
    public void At_start_it_catches_up_on_what_arrived_while_not_running()
    {
        Rule("Inbox", "Team: Red");
        var old = _w.File("Inbox/old.txt");
        File.SetCreationTimeUtc(old, DateTime.UtcNow.AddHours(-3));
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-3));
        var arrived = _w.File("Inbox/new.txt");
        var before = DateTime.UtcNow.AddHours(-1);
        _w.Settings.RulesCheckedAt = before;

        Engine.Start();
        Assert.True(WaitFor(() => _w.TagsOf(arrived).Contains("Team: Red")));
        Assert.Empty(_w.TagsOf(old)); // was there before it last looked
        Assert.True(_w.Settings.RulesCheckedAt > before);
    }

    [AvaloniaFact]
    public void The_first_start_does_not_tag_what_is_already_there()
    {
        Rule("Inbox", "Team: Red");
        var there = _w.File("Inbox/there.txt");
        Assert.Null(_w.Settings.RulesCheckedAt);
        Engine.Start();
        Settle();
        Assert.Empty(_w.TagsOf(there));
        Assert.NotNull(_w.Settings.RulesCheckedAt);
    }

    [AvaloniaFact]
    public void ApplyToExisting_counts_the_items_that_got_values()
    {
        var rule = Rule("Inbox", "Team: Red", extensions: ["txt"]);
        _w.File("Inbox/a.txt");
        _w.File("Inbox/b.txt");
        _w.Tag("Team: Red", _w.File("Inbox/c.txt")); // has it already
        _w.File("Inbox/d.pdf"); // not taken

        Assert.Equal(2, Engine.ApplyToExisting(rule));
        Assert.Equal(["Team: Red"], _w.TagsOf(_w.P("Inbox/a.txt")));
        Assert.Empty(_w.TagsOf(_w.P("Inbox/d.pdf")));
        Assert.Equal(0, Engine.ApplyToExisting(rule));
    }

    [AvaloniaFact]
    public void Rules_never_remove_values()
    {
        var rule = Rule("Inbox", "Team: Red");
        var file = _w.File("Inbox/a.txt");
        _w.Tag("Tags: Urgent", file);
        Engine.ApplyToExisting(rule);
        Assert.Equal(["Tags: Urgent", "Team: Red"], _w.TagsOf(file));

        // A value removed by hand stays removed, even when the file is edited later.
        Engine.Start();
        File.SetCreationTimeUtc(file, DateTime.UtcNow.AddHours(-1));
        _w.Store.RemoveTag([file], Value("Team: Red").Id);
        File.AppendAllText(file, "more");
        Settle();
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(file));
    }

    [AvaloniaFact]
    public void A_rule_made_after_start_is_watched_once_rules_change()
    {
        Engine.Start();
        Rule("Later", "Team: Blue");
        _w.Services.RaiseRulesChanged();
        var file = _w.File("Later/x.txt");
        Assert.True(WaitFor(() => _w.TagsOf(file).Contains("Team: Blue")));
    }

    // ---------- the dialogs ----------

    private static Window Owner()
    {
        var owner = new Window { Width = 900, Height = 700 };
        owner.Show();
        return owner;
    }

    private static T Dialog<T>(Window owner) where T : Window
    {
        WaitFor(() => owner.OwnedWindows.OfType<T>().Any(), 2);
        return owner.OwnedWindows.OfType<T>().Single();
    }

    private static T Named<T>(Window w, string name) where T : Control => w.GetLogicalDescendants().OfType<T>().First(c => c.Name == name);
    private static CheckBox Check(Window w, long valueId) => Named<CheckBox>(w, $"Value{valueId}");
    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static T Done<T>(Task<T> task)
    {
        Assert.True(WaitFor(() => task.IsCompleted, 10), "the dialog didn't close");
        return task.Result;
    }

    [AvaloniaFact]
    public void OrbitDialog_saves_values_left_out_values_match_and_color()
    {
        var red = Value("Team: Red");
        var urgent = Value("Tags: Urgent");
        Value("Team: Blue");
        _w.Store.AddTag([_w.File("a.txt"), _w.File("b.txt")], red.Id);
        _w.Store.AddTag([_w.P("b.txt")], urgent.Id);
        var owner = Owner();

        var task = OrbitDialog.ShowAsync(owner, _w.Store, null);
        var d = Dialog<OrbitDialog>(owner);
        Named<TextBox>(d, "NameBox").Text = "Red, not urgent";
        Check(d, red.Id).IsChecked = true;
        Named<ToggleButton>(d, $"Without{urgent.Id}").IsChecked = true;
        Named<RadioButton>(d, "AnyBox").IsChecked = true;
        Click(Named<WrapPanel>(d, "Swatches").Children.OfType<Button>().First(b => Equals(b.Tag, "#3E63DD")));
        WaitFor(() => Named<TextBlock>(d, "CountText").Text == "1 item");
        Assert.Equal("1 item", Named<TextBlock>(d, "CountText").Text);

        Click(Named<Button>(d, "OkButton"));
        var saved = Done(task);
        Assert.NotNull(saved);
        Assert.Equal("Red, not urgent", saved.Name);
        Assert.Equal($"tags:any:{red.Id}:{urgent.Id}", saved.View);
        Assert.Equal("#3E63DD", saved.Color);
        Assert.Equal(saved, Assert.Single(_w.Store.GetOrbits()));
        owner.Close();
    }

    [AvaloniaFact]
    public void OrbitDialog_edits_an_Orbit_with_attributes_and_saves_on_Enter()
    {
        var red = Value("Team: Red");
        var team = _w.Store.GetAttribute(red.AttributeId!.Value)!;
        var urgent = Value("Tags: Urgent");
        var orbit = _w.Store.SaveOrbit(new OrbitDef("", "Urgent", OrbitDef.ViewOf([urgent.Id], TagMatch.All), "#E5484D"));
        var owner = Owner();

        var task = OrbitDialog.ShowAsync(owner, _w.Store, orbit);
        var d = Dialog<OrbitDialog>(owner);
        Assert.True(Check(d, urgent.Id).IsChecked);
        Named<CheckBox>(d, $"Attribute{team.Id}").IsChecked = true;
        d.Activate();
        d.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        var saved = Done(task);
        Assert.NotNull(saved);
        Assert.Equal(orbit.Id, saved.Id);
        Assert.Equal($"tags:all:{urgent.Id}::{team.Id}", saved.View);
        Assert.Equal("#E5484D", saved.Color);
        owner.Close();
    }

    [AvaloniaFact]
    public void OrbitDialog_refuses_a_name_in_use_and_cancels_on_Escape()
    {
        var red = Value("Team: Red");
        _w.Store.SaveOrbit(new OrbitDef("", "Red team", OrbitDef.ViewOf([red.Id], TagMatch.All)));
        var owner = Owner();

        var task = OrbitDialog.ShowAsync(owner, _w.Store, null, startValues: [red.Id]);
        var d = Dialog<OrbitDialog>(owner);
        Assert.Equal("Red", Named<TextBox>(d, "NameBox").Text);
        Named<TextBox>(d, "NameBox").Text = "red team";
        Click(Named<Button>(d, "OkButton"));
        _w.Pump();
        Assert.False(task.IsCompleted);

        d.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Null(Done(task));
        Assert.Single(_w.Store.GetOrbits());
        owner.Close();
    }

    [AvaloniaFact]
    public void RuleDialog_saves_the_rule_and_gives_its_values_to_what_is_there()
    {
        var bills = Value("Tags: Bills");
        var folder = _w.Folder("Downloads");
        var existing = _w.File("Downloads/report-may.md");
        var other = _w.File("Downloads/photo.jpg");
        var owner = Owner();

        var task = RuleDialog.ShowAsync(owner, _w.Services, Engine, null, folder);
        var d = Dialog<RuleDialog>(owner);
        Assert.Equal(folder, Named<TextBox>(d, "FolderBox").Text);
        Named<CheckBox>(d, "SubfoldersBox").IsChecked = true;
        Named<RadioButton>(d, "FilesBox").IsChecked = true;
        Named<TextBox>(d, "ExtensionsBox").Text = "md, .TXT";
        Named<TextBox>(d, "NameBox").Text = "report";
        Assert.False(Named<Button>(d, "OkButton").IsEnabled); // no values yet
        Check(d, bills.Id).IsChecked = true;
        Assert.Equal("Files placed in Downloads or its subfolders, ending .md or .txt, named report, get Tags: Bills.", Named<TextBlock>(d, "SummaryText").Text);

        Click(Named<Button>(d, "OkButton"));
        var saved = Done(task);
        Assert.NotNull(saved);
        Assert.Equal(new RuleDef(saved.Id, folder, true, [bills.Id], ["md", "txt"], "report", RuleTarget.Files), saved, new RuleEquality());
        Assert.Single(_w.Store.GetRules());
        Assert.Equal(["Tags: Bills"], _w.TagsOf(existing));
        Assert.Empty(_w.TagsOf(other));
        owner.Close();
    }

    [AvaloniaFact]
    public void RuleDialog_refuses_a_folder_that_does_not_exist()
    {
        var bills = Value("Tags: Bills");
        var owner = Owner();
        var task = RuleDialog.ShowAsync(owner, _w.Services, Engine, null, Path.Combine(_w.Root, "nowhere"));
        var d = Dialog<RuleDialog>(owner);
        Check(d, bills.Id).IsChecked = true;
        Click(Named<Button>(d, "OkButton"));
        _w.Pump();
        Assert.False(task.IsCompleted);
        Assert.Empty(_w.Store.GetRules());
        Click(Named<Button>(d, "CancelButton"));
        Assert.Null(Done(task));
        owner.Close();
    }

    [AvaloniaFact]
    public void RulesDialog_lists_rules_as_sentences_and_switches_them_off()
    {
        var rule = Rule("Inbox", "Team: Red", subfolders: true);
        Rule("Docs", "Tags: Notes", extensions: ["md"]);
        var owner = Owner();
        var d = RulesDialog.Create(_w.Services, Engine);
        _ = d.ShowDialog(owner);
        _w.Pump();

        var texts = d.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Everything placed in Inbox or its subfolders gets Team: Red", texts);
        Assert.Contains("Files placed in Docs, ending .md, get Tags: Notes", texts);

        d.GetLogicalDescendants().OfType<ToggleSwitch>().First(t => Equals(t.Tag, rule.Id)).IsChecked = false;
        Assert.False(_w.Store.GetRules().First(r => r.Id == rule.Id).Enabled);
        d.Close();
        owner.Close();
    }

    [AvaloniaFact]
    public void RulesDialog_for_a_folder_shows_only_its_rules()
    {
        Rule("Inbox", "Team: Red", subfolders: true);
        Rule("Docs", "Tags: Notes");
        var owner = Owner();
        var d = RulesDialog.Create(_w.Services, Engine, _w.Folder("Inbox/Sub"));
        _ = d.ShowDialog(owner);
        _w.Pump();
        var texts = d.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Rules for Sub", texts);
        Assert.Contains("Everything placed in Inbox or its subfolders gets Team: Red", texts);
        Assert.DoesNotContain(texts, t => t?.Contains("Docs") == true);
        Assert.True(Named<Button>(d, "ShowAllButton").IsVisible);
        d.Close();
        owner.Close();
    }

    [AvaloniaFact]
    public void Dialog_screenshots_in_light_and_dark()
    {
        var red = Value("Team: Red");
        Value("Team: Blue");
        Value("Team: Green");
        var urgent = Value("Tags: Urgent");
        Value("Tags: Bills");
        Value("Feature: Checkout");
        _w.Store.AddTag([_w.File("Inbox/a.txt")], red.Id);
        var orbit = _w.Store.SaveOrbit(new OrbitDef("", "Red team", OrbitDef.ViewOf([red.Id], TagMatch.All, [urgent.Id]), "#E5484D"));
        var rule = Rule("Inbox", "Team: Red", subfolders: true, extensions: ["pdf"]);
        Rule("Downloads", "Tags: Bills", pattern: "*invoice*");
        _w.Store.SaveRule(rule with { Id = "", Folder = _w.Folder("Notes"), Enabled = false });

        var app = Avalonia.Application.Current!;
        try
        {
            foreach (var (theme, name) in new[] { (ThemeVariant.Light, "light"), (ThemeVariant.Dark, "dark") })
            {
                app.RequestedThemeVariant = theme;
                Window[] dialogs = [OrbitDialog.Create(_w.Store, orbit), RuleDialog.Create(_w.Services, rule), RulesDialog.Create(_w.Services, Engine)];
                string[] names = ["orbit-dialog", "rule-dialog", "rules-dialog"];
                for (var i = 0; i < dialogs.Length; i++)
                {
                    dialogs[i].Show();
                    _w.Pump();
                    WaitFor(() => false, 1); // the Orbit's count comes in the background
                    _w.Screenshot($"{names[i]}-{name}", dialogs[i]);
                    dialogs[i].Close();
                }
            }
        }
        finally { app.RequestedThemeVariant = ThemeVariant.Default; }
    }

    /// <summary>Records compare arrays by reference: compare rules by what's in them.</summary>
    private sealed class RuleEquality : IEqualityComparer<RuleDef>
    {
        public bool Equals(RuleDef? a, RuleDef? b) => a != null && b != null && a.Id == b.Id && a.Folder == b.Folder && a.Subfolders == b.Subfolders
            && a.Values.SequenceEqual(b.Values) && (a.Extensions ?? []).SequenceEqual(b.Extensions ?? []) && a.NamePattern == b.NamePattern
            && a.Target == b.Target && a.Enabled == b.Enabled;
        public int GetHashCode(RuleDef r) => r.Id.GetHashCode();
    }
}
