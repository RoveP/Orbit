using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;
using Orbit.Desktop.Views.Pages;
using Orbit.Desktop.Views.Palette;

namespace Orbit.Desktop.Tests;

/// <summary>The Welcome and Home pages and the command palette.</summary>
public sealed class PagesTests : IDisposable
{
    private readonly World _w = new();
    private Window? _window;

    public void Dispose()
    {
        _window?.Close();
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
        _w.Dispose();
    }

    /// <summary>Records what the pages ask of the tab.</summary>
    private sealed class FakeHost(AppServices app) : IPageHost
    {
        public AppServices App { get; } = app;
        public List<(NavLocation Location, bool NewTab)> Navigated { get; } = [];
        public List<string> Searched { get; } = [];
        public List<string> Opened { get; } = [];
        public List<string> Commands { get; } = [];
        public void Navigate(NavLocation location, bool newTab = false) => Navigated.Add((location, newTab));
        public void Search(string query) => Searched.Add(query);
        public void OpenFile(string path) => Opened.Add(path);
        public void RunCommand(string id) => Commands.Add(id);
        public IReadOnlyList<(string Name, string Path)> QuickAccess { get; set; } = [];
        public IReadOnlyList<(string Name, string Path)> CloudFolders { get; set; } = [];
        public IReadOnlyList<string> RecentFiles { get; set; } = [];
        public IReadOnlyList<(string Name, string Path)> Drives { get; set; } = [];
    }

    private FakeHost Host() => new(_w.Services)
    {
        QuickAccess = [("Projects", _w.Folder("Projects")), ("Documents", _w.Folder("Documents")), ("Downloads", _w.Folder("Downloads"))],
        CloudFolders = [("OneDrive", _w.Folder("OneDrive"))],
        RecentFiles = [_w.File("Projects/budget.xlsx"), _w.File("Documents/notes.md"), _w.P("gone.txt")],
        Drives = Places.Drives().Select(d => (d.Name, d.Path)).Take(2).ToList(),
    };

    private void Setup()
    {
        _w.Tag("Team: Red", _w.File("Projects/a.txt"), _w.File("Projects/b.txt"));
        _w.Tag("Team: Blue", _w.File("Projects/c.txt"));
        _w.Tag("Feature: Checkout", _w.File("Projects/d.txt"));
        _w.Store.CreateValue(_w.Store.GetAttributes().First(a => a.Name == "Feature").Id, "Search", null);
        _w.Tag("Tags: Urgent", _w.P("Projects/a.txt"));
        var red = _w.Store.GetTags().First(t => t.FullName == "Team: Red").Id;
        var checkout = _w.Store.GetTags().First(t => t.FullName == "Feature: Checkout").Id;
        _w.Store.SaveOrbit(new OrbitDef("", "Red checkout", OrbitDef.ViewOf([red, checkout], TagMatch.All), "#12A594"));
    }

    private Window Show(Control page, int width = 1280, int height = 800)
    {
        _window?.Close();
        _window = new Window { Content = page, Width = width, Height = height, Background = Brushes("OrbitContentBrush") };
        _window.Show();
        _w.Pump();
        return _window;
    }

    private static Avalonia.Media.IBrush? Brushes(string key) =>
        Application.Current!.TryGetResource(key, Application.Current.ActualThemeVariant, out var v) ? v as Avalonia.Media.IBrush : null;

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static T Find<T>(Control root, Func<T, bool> where) where T : Control =>
        root.GetVisualDescendants().OfType<T>().First(where);

    private static Button ButtonFor<T>(Control root, Func<T, bool> where) =>
        Find<Button>(root, b => b.DataContext is T t && where(t));

    private void Type(Window window, TextBox box, string text)
    {
        box.Focus();
        window.KeyTextInput(text);
        _w.Pump();
    }

    private void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        window.KeyRelease(key, RawInputModifiers.None, physical, null);
        _w.Pump();
    }

    // ---------- Home ----------

    [AvaloniaFact]
    public void Home_shows_each_attribute_with_its_values_and_counts_in_order()
    {
        Setup();
        var page = new HomePage(Host());
        Show(page);

        var columns = page.GetVisualDescendants().OfType<ItemsControl>().First(i => i.Name == "Attributes").ItemsSource!.Cast<HomeAttribute>().ToList();
        Assert.Equal(["Feature", "Tags", "Team"], columns.Select(c => c.Name));
        var team = columns.Single(c => c.Name == "Team");
        Assert.Equal([("Blue", "1"), ("Red", "2")], team.Values.Select(v => (v.Name, v.Count!)));
        Assert.Equal("3", team.Count);
        // A value nothing has shows no count.
        Assert.Null(columns.Single(c => c.Name == "Feature").Values.Single(v => v.Name == "Search").Count);

        // Drawn too, not only listed.
        Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Checkout");

        // The sidebar's order wins over names.
        var teamId = _w.Store.GetAttributes().First(a => a.Name == "Team").Id;
        _w.Services.Order.MoveAttribute(columns.Select(c => c.Id).ToList(), teamId, 0);
        _w.Services.RaiseTagsChanged();
        _w.Pump();
        var reordered = page.GetVisualDescendants().OfType<ItemsControl>().First(i => i.Name == "Attributes").ItemsSource!.Cast<HomeAttribute>();
        Assert.Equal(["Team", "Feature", "Tags"], reordered.Select(c => c.Name));
    }

    [AvaloniaFact]
    public void Home_clicks_navigate_and_open()
    {
        Setup();
        var host = Host();
        var page = new HomePage(host);
        Show(page);
        var red = _w.Store.GetTags().First(t => t.FullName == "Team: Red");
        var team = _w.Store.GetAttributes().First(a => a.Name == "Team");

        Click(ButtonFor<HomeValue>(page, v => v.FullName == "Team: Red"));
        Click(ButtonFor<HomeAttribute>(page, a => a.Name == "Team"));
        Click(ButtonFor<HomeFolder>(page, f => f.Name == "Projects"));
        Click(ButtonFor<HomeOrbit>(page, o => o.Name == "Red checkout"));
        Assert.Equal(new TagNav([red.Id], [], TagMatch.All, []), host.Navigated[0].Location);
        Assert.Equal(new TagNav([], [team.Id], TagMatch.All, []), host.Navigated[1].Location);
        Assert.Equal(new FolderNav(_w.P("Projects")), host.Navigated[2].Location);
        Assert.IsType<TagNav>(host.Navigated[3].Location);
        Assert.NotNull(((TagNav)host.Navigated[3].Location).OrbitId);
        Assert.All(host.Navigated, n => Assert.False(n.NewTab));

        // A middle click opens in a new tab.
        var blue = ButtonFor<HomeValue>(page, v => v.Name == "Blue");
        var window = _window!;
        var at = blue.TranslatePoint(new Point(20, 8), window)!.Value;
        window.MouseDown(at, MouseButton.Middle);
        window.MouseUp(at, MouseButton.Middle);
        _w.Pump();
        Assert.Equal((new TagNav([_w.Store.GetTags().First(t => t.Name == "Blue").Id], [], TagMatch.All, []), true), host.Navigated[^1]);

        // Recent files that are gone are left out; the others open.
        var recent = page.GetVisualDescendants().OfType<ItemsControl>().First(i => i.Name == "Recent").ItemsSource!.Cast<HomeRecent>().ToList();
        Assert.Equal(["budget.xlsx", "notes.md"], recent.Select(r => r.Name));
        Click(ButtonFor<HomeRecent>(page, r => r.Name == "notes.md"));
        Assert.Equal([_w.P("Documents/notes.md")], host.Opened);
    }

    [AvaloniaFact]
    public void Enter_in_Home_search_box_searches_the_computer()
    {
        var host = Host();
        var page = new HomePage(host);
        var window = Show(page);
        var box = Find<TextBox>(page, b => b.Name == "SearchBox");

        Press(window, Key.Enter, PhysicalKey.Enter); // nothing typed: nothing to search
        Type(window, box, "invoice 2024");
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(["invoice 2024"], host.Searched);
    }

    [AvaloniaFact]
    public void Home_follows_changes_while_shown_and_stops_when_removed()
    {
        Setup();
        var page = new HomePage(Host());
        var window = Show(page);
        var list = page.GetVisualDescendants().OfType<ItemsControl>().First(i => i.Name == "Attributes");

        _w.Tag("Client: Acme", _w.P("Projects/a.txt"));
        _w.Services.RaiseTagsChanged();
        _w.Pump();
        Assert.Contains(list.ItemsSource!.Cast<HomeAttribute>(), a => a.Name == "Client");

        var orbits = page.GetVisualDescendants().OfType<ItemsControl>().First(i => i.Name == "Orbits");
        _w.Store.SaveOrbit(new OrbitDef("", "Blue", OrbitDef.ViewOf([_w.Store.GetTags().First(t => t.Name == "Blue").Id], TagMatch.All)));
        _w.Services.RaiseOrbitsChanged();
        _w.Pump();
        Assert.Equal(["Red checkout", "Blue"], orbits.ItemsSource!.Cast<HomeOrbit>().Select(o => o.Name));

        window.Content = null;
        _w.Pump();
        var before = list.ItemsSource;
        _w.Services.RaiseTagsChanged();
        Assert.Same(before, list.ItemsSource);
    }

    // ---------- Welcome ----------

    [AvaloniaFact]
    public void Welcome_buttons_run_their_commands_and_its_search_box_searches()
    {
        var host = Host();
        var page = new WelcomePage(host);
        var window = Show(page);

        foreach (var name in new[] { "NewAttributeButton", "NewOrbitButton", "NewRuleButton", "HomeButton" })
            Click(Find<Button>(page, b => b.Name == name));
        Assert.Equal([PageCommands.NewAttribute, PageCommands.NewOrbit, PageCommands.NewRule, PageCommands.Home], host.Commands);

        Type(window, Find<TextBox>(page, b => b.Name == "SearchBox"), "report");
        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.Equal(["report"], host.Searched);

        // Keys as the system names them.
        var mod = OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
        Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == mod + "+Shift+P");
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains(" PC") == true);
    }

    [AvaloniaFact]
    public void Welcome_counts_what_was_made_and_the_setup_prompt_names_orbitx()
    {
        var host = Host();
        var page = new WelcomePage(host);
        Show(page);
        Assert.Equal("Start by making an attribute, then give some files its values.", Find<TextBlock>(page, t => t.Name == "Status").Text);

        Setup();
        _window!.Content = null;
        _window.Content = page;
        _w.Pump();
        Assert.Equal("You have 3 attributes and 1 Orbit, and have given files 5 values.", Find<TextBlock>(page, t => t.Name == "Status").Text);

        var prompt = WelcomePage.SetupPrompt("/x/orbitx");
        Assert.Contains("\"/x/orbitx\" with the argument \"mcp\"", prompt);
        Assert.Contains("on this computer", prompt);
    }

    // ---------- Palette ----------

    private List<string> _ran = [];

    private List<PaletteItem> PaletteItemsFor(bool withSelection = true)
    {
        _ran = [];
        var items = new List<PaletteItem>
        {
            new("New tab", KeyNames.Of("Mod+T"), PaletteGroups.Commands, null, null, () => { _ran.Add("New tab"); return Task.CompletedTask; }),
            new("New attribute…", null, PaletteGroups.Commands, null, null, () => { _ran.Add("New attribute"); return Task.CompletedTask; }),
            new("Toggle preview", KeyNames.Of("Alt+P"), PaletteGroups.Commands, null, null, () => { _ran.Add("Toggle preview"); return Task.CompletedTask; }),
        };
        items.AddRange(PaletteItems.Build(_w.Services, nav => _ran.Add("show " + nav),
            withSelection ? t => { _ran.Add("add " + t.FullName); return Task.CompletedTask; } : null,
            [("Projects", _w.P("Projects")), ("Documents", _w.P("Documents"))]));
        return items;
    }

    [AvaloniaFact]
    public void Palette_items_for_values_views_and_folders()
    {
        Setup();
        var titles = PaletteItems.Build(_w.Services, _ => { }, _ => Task.CompletedTask, [("Projects", _w.P("Projects"))]).Select(i => (i.Group, i.Title)).ToList();
        Assert.Contains((PaletteGroups.Views, "Orbit: Red checkout"), titles);
        Assert.Contains((PaletteGroups.Views, "Show any Team"), titles);
        Assert.Contains((PaletteGroups.Values, "Show Team: Red"), titles);
        Assert.Contains((PaletteGroups.Values, "Add value Team: Red"), titles);
        Assert.Contains((PaletteGroups.Folders, "Go to Projects"), titles);
        // Without a selection there's nothing to add values to.
        Assert.DoesNotContain(PaletteItems.Build(_w.Services, _ => { }), i => i.Title.StartsWith("Add value"));
    }

    [AvaloniaFact]
    public void Palette_matches_abbreviations_and_ranks_whole_words_first()
    {
        Setup();
        var items = PaletteItemsFor();
        string[] Top(string q, int n = 3) => PaletteMatcher.Rank(items, q, []).Take(n).Select(i => i.Title).ToArray();

        Assert.Equal(["Show Team: Red", "Add value Team: Red"], Top("tm red", 2));
        Assert.DoesNotContain("Show Team: Blue", PaletteMatcher.Rank(items, "tm red", []).Select(i => i.Title));
        Assert.Equal("Add value Team: Red", Top("add tag red", 1)[0]);
        Assert.Equal("Go to Projects", Top("proj", 1)[0]);
        // A word's start beats the middle of a word, and the title beats the keywords.
        Assert.Equal(["Add value Team: Red", "Orbit: Red checkout", "Show Team: Red"], Top("red").Order());
        Assert.Equal("Show any Feature", Top("feat", 1)[0]);
        Assert.Equal("New tab", Top("tab", 1)[0]);
        Assert.Empty(PaletteMatcher.Rank(items, "zzz", []));
        // Ties go to what was run last.
        Assert.Equal("Toggle preview", PaletteMatcher.Rank(items, "", ["Toggle preview"])[0].Title);
    }

    [AvaloniaFact]
    public void Palette_filters_runs_the_chosen_item_with_Enter_and_closes()
    {
        Setup();
        var window = Show(new HomePage(Host()));
        var palette = CommandPalette.Open(window, PaletteItemsFor());
        _w.Pump();
        Assert.True(palette.QueryBox.IsFocused);
        Assert.Equal(palette.Shown[0], palette.SelectedItem);
        Assert.Equal(PaletteItemsFor().Count, palette.Shown.Count);

        window.KeyTextInput("tm red");
        _w.Pump();
        Assert.Equal("tm red", palette.QueryText);
        Assert.Equal(["Show Team: Red", "Add value Team: Red"], palette.Shown.Select(i => i.Title));
        Assert.Equal("Show Team: Red", palette.SelectedItem?.Title);
        _w.Screenshot("palette-query", window);

        Press(window, Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("Add value Team: Red", palette.SelectedItem?.Title);
        Press(window, Key.Down, PhysicalKey.ArrowDown); // wraps
        Assert.Equal("Show Team: Red", palette.SelectedItem?.Title);
        Press(window, Key.Up, PhysicalKey.ArrowUp);
        Press(window, Key.Enter, PhysicalKey.Enter);

        Assert.False(palette.IsOpen);
        Assert.True(palette.Completion.IsCompleted);
        Assert.Equal("Add value Team: Red", palette.Completion.Result?.Title);
        Assert.Equal(["add Team: Red"], _ran);
        Assert.Empty(OverlayChildren(window));
    }

    [AvaloniaFact]
    public void Palette_closes_on_Escape_and_runs_a_clicked_item()
    {
        Setup();
        var window = Show(new HomePage(Host()));
        var palette = CommandPalette.Open(window, PaletteItemsFor());
        _w.Pump();
        Press(window, Key.Escape, PhysicalKey.Escape);
        Assert.False(palette.IsOpen);
        Assert.Null(palette.Completion.Result);
        Assert.Empty(_ran);

        palette = CommandPalette.Open(window, PaletteItemsFor(), "projects");
        _w.Pump();
        var row = palette.GetVisualDescendants().OfType<Border>().First(b => b.DataContext is PaletteItemRow { Item.Title: "Go to Projects" });
        var at = row.TranslatePoint(new Point(40, 10), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        _w.Pump();
        Assert.False(palette.IsOpen);
        Assert.Equal(["show " + new FolderNav(_w.P("Projects"))], _ran);

        // Next time, with nothing typed, it's first: Enter runs it again.
        palette = CommandPalette.Open(window, PaletteItemsFor());
        _w.Pump();
        Assert.Equal("Go to Projects", palette.SelectedItem?.Title);
        Assert.Equal(1, palette.Shown.Count(i => i.Title == "Go to Projects"));
        palette.Close();

        // A click outside the card closes it too.
        palette = CommandPalette.Open(window, PaletteItemsFor());
        _w.Pump();
        window.MouseDown(new Point(20, 760), MouseButton.Left);
        window.MouseUp(new Point(20, 760), MouseButton.Left);
        _w.Pump();
        Assert.False(palette.IsOpen);
        Assert.Empty(_ran);
    }

    private static IEnumerable<CommandPalette> OverlayChildren(Window w) =>
        Avalonia.Controls.Primitives.OverlayLayer.GetOverlayLayer(w)!.Children.OfType<CommandPalette>();

    // ---------- Screenshots ----------

    [AvaloniaFact]
    public void Screenshots_of_Home_and_Welcome()
    {
        Setup();
        _w.Tag("Client: Acme with a long name that will not fit", _w.P("Projects/b.txt"));
        foreach (var dark in new[] { false, true })
        {
            Application.Current!.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            var theme = dark ? "dark" : "light";
            _w.Screenshot($"home-{theme}", Show(new HomePage(Host())));
            _w.Screenshot($"welcome-{theme}", Show(new WelcomePage(Host())));
        }
        Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
        _w.Screenshot("home-narrow", Show(new HomePage(Host()), 650, 800));
        _w.Screenshot("welcome-narrow", Show(new WelcomePage(Host()), 650, 800));
        var welcome = new WelcomePage(Host());
        var window = Show(welcome);
        welcome.GetVisualDescendants().OfType<ScrollViewer>().First().Offset = new Vector(0, 640);
        _w.Screenshot("welcome-steps", window);
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        window = Show(new HomePage(Host()));
        CommandPalette.Open(window, PaletteItemsFor());
        _w.Pump();
        _w.Screenshot("palette-dark", window);
    }
}
