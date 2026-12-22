using Avalonia.Headless.XUnit;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Tests;

/// <summary>Tabs, the search box, sorting and grouping.</summary>
public sealed class TabsTests : IDisposable
{
    private readonly World _w = new();
    public void Dispose() => _w.Dispose();

    /// <summary>Stands in for Everything or Spotlight: answers with the files below the scope whose names have every word.</summary>
    private sealed class FakeSearch(string root) : IFileSearch
    {
        public string Name => "Everything";
        public List<string> Queries { get; } = [];
        public void Dispose() { }

        public Task<FileSearchResult> SearchAsync(string query, int maxResults = 5000, CancellationToken ct = default)
        {
            Queries.Add(query);
            var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !w.StartsWith('"') && !w.StartsWith('!') && !w.Contains(':')).ToList();
            var items = Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
                .Where(p => !p.EndsWith(".tags.db") && words.All(w => Path.GetFileName(p).Contains(w, StringComparison.OrdinalIgnoreCase)))
                .Select(p => FileIdentity.GetEntry(p)!).ToList();
            return Task.FromResult(new FileSearchResult(items.Count, items));
        }
    }

    private string Root => _w.P("f");

    private void Setup()
    {
        _w.File("f/b.txt", new string('x', 300));
        _w.File("f/a10.md", "x");
        _w.File("f/a2.md", new string('x', 50));
        _w.Folder("f/Zeta");
        _w.File("f/Zeta/inner report.pdf");
        _w.File("f/Zeta/deep/report notes.txt");
        _w.Tag("Team: Red", _w.P("f/b.txt"), _w.P("f/a2.md"));
        _w.Tag("Team: Blue", _w.P("f/a2.md"), _w.P("f/Zeta/inner report.pdf"));
    }

    private string[] Names() => _w.Vm.Tab.Rows.Select(r => r.Name).ToArray();

    [AvaloniaFact]
    public void Folders_list_folders_first_in_natural_order_and_sort_by_column()
    {
        Setup();
        _w.Show(new FolderNav(Root));
        Assert.Equal(["Zeta", "a2.md", "a10.md", "b.txt"], Names());

        _w.Vm.Tab.SortBy(SortColumn.Size); // biggest first
        Assert.Equal(["Zeta", "b.txt", "a2.md", "a10.md"], Names());
        _w.Vm.Tab.SortBy(SortColumn.Size);
        Assert.Equal(["Zeta", "a10.md", "a2.md", "b.txt"], Names());

        // The view is remembered for the folder.
        Assert.Equal(SortColumn.Size, _w.Settings.FolderViews[FolderKey(Root)].Sort);
        _w.Show(new FolderNav(_w.P("f/Zeta")));
        Assert.Equal(SortColumn.Name, _w.Vm.Tab.Sort);
        _w.Vm.Tab.BackCommand.Execute(null);
        _w.Pump(waitForLoad: true);
        Assert.Equal(SortColumn.Size, _w.Vm.Tab.Sort);
    }

    [AvaloniaFact]
    public void Grouping_by_an_attribute_shows_an_item_under_each_of_its_values()
    {
        Setup();
        _w.Show(new FolderNav(Root));
        var team = _w.Store.FindAttribute("Team")!;
        _w.Vm.Tab.GroupItemsBy(GroupBy.Attribute, team.Id);
        var items = _w.Vm.Tab.Items.ToList();
        var headers = items.OfType<GroupHeader>().Select(h => (h.Name, h.Count)).ToList();
        Assert.Contains(("Red", 2), headers);
        Assert.Contains(("Blue", 1), headers);
        Assert.Equal(("No Team", 2), headers[^1]); // "No …" last
        Assert.Equal(2, items.OfType<ItemRow>().Count(r => r.Name == "a2.md"));
        Assert.Equal(4, _w.Vm.Tab.Rows.Count); // each once

        _w.Vm.Tab.ToggleGroup(items.OfType<GroupHeader>().First(h => h.Name == "Red"));
        Assert.True(_w.Vm.Tab.Items.OfType<GroupHeader>().First(h => h.Name == "Red").IsCollapsed);
        Assert.Equal(1, _w.Vm.Tab.Items.OfType<ItemRow>().Count(r => r.Name == "a2.md"));
        _w.Screenshot("grouped-by-team");

        _w.Vm.Tab.GroupItemsBy(GroupBy.Type);
        // The system's type names (Windows: "File folder", "MD File"…), in order
        string[] types = [Orbit.Desktop.Services.FileTypes.NameOf("x", "x", true), Orbit.Desktop.Services.FileTypes.NameOf("a.md", "a.md", false),
                          Orbit.Desktop.Services.FileTypes.NameOf("a.txt", "a.txt", false)];
        Assert.Equal(types.Order(StringComparer.CurrentCultureIgnoreCase), _w.Vm.Tab.Items.OfType<GroupHeader>().Select(h => h.Name));
    }

    [AvaloniaFact]
    public void The_search_box_filters_value_views_with_the_search_language()
    {
        Setup();
        var red = _w.Store.FindTag("Team: Red")!;
        _w.Show(new TagNav([], [red.AttributeId!.Value], TagMatch.All, []));
        Assert.Equal(3, _w.Vm.Tab.Rows.Count);
        _w.Vm.Tab.SearchText = "ext:md";
        Assert.Equal(["a2.md"], Names());
        _w.Vm.Tab.SearchText = "-team:blue";
        Assert.Equal(["b.txt"], Names());
        _w.Vm.Tab.SearchText = "team:purple";
        Assert.Empty(Names());
        Assert.Contains("no value called \"Team: purple\"", _w.Vm.Tab.Status);
        _w.Vm.Tab.SearchText = "size:>100";
        Assert.Equal(["b.txt"], Names());
    }

    [AvaloniaFact]
    public void Searching_in_a_folder_searches_everything_below_it()
    {
        Setup();
        var engine = new FakeSearch(Root);
        _w.Services.SetSearch(engine);
        _w.Show(new FolderNav(Root));
        _w.Vm.Tab.SearchText = "report";
        _w.Vm.Tab.SubmitSearch();
        _w.Pump(waitForLoad: true);
        Assert.Equal(["inner report.pdf", "report notes.txt"], Names().Order().ToArray());
        Assert.StartsWith($"\"{Root}{Path.DirectorySeparatorChar}\" report", engine.Queries[^1]);
        Assert.True(_w.Vm.Tab.ShowLocationColumn);
        _w.Screenshot("folder-search");

        // Value terms are checked by Orbit (here the tag database answers directly).
        _w.Vm.Tab.SearchText = "team:blue ext:pdf";
        _w.Vm.Tab.SubmitSearch();
        _w.Pump(waitForLoad: true);
        Assert.Equal(["inner report.pdf"], Names());

        // Clearing the box lists the folder again.
        _w.Vm.Tab.SearchText = "";
        _w.Vm.Tab.SubmitSearch();
        _w.Pump(waitForLoad: true);
        Assert.Equal(4, Names().Length);
    }

    [AvaloniaFact]
    public void Enter_on_the_home_page_searches_the_computer()
    {
        Setup();
        _w.Services.SetSearch(new FakeSearch(Root));
        _w.Show(new HomeNav());
        Assert.True(_w.Vm.Tab.IsPage);
        _w.Vm.Tab.SearchText = "notes";
        _w.Vm.Tab.SubmitSearch();
        _w.Pump(waitForLoad: true);
        Assert.Equal(new SearchNav("notes"), _w.Vm.Tab.Current);
        Assert.Equal(["report notes.txt"], Names());
        _w.Vm.Tab.UpCommand.Execute(null);
        Assert.IsType<HomeNav>(_w.Vm.Tab.Current);
    }

    [AvaloniaFact]
    public void Tabs_open_close_and_come_back_next_time()
    {
        Setup();
        _w.Show(new FolderNav(Root));
        var vm = _w.Vm;
        var red = _w.Store.FindTag("Team: Red")!;
        vm.NewTab(new TagNav([red.Id], [], TagMatch.All, []));
        vm.NewTab(new FolderNav(_w.P("f/Zeta")), select: false);
        _w.Pump(waitForLoad: true);
        Assert.Equal(3, vm.Tabs.Count);
        Assert.Equal("Red", vm.Tab.Title.Replace("Team: ", ""));
        Assert.Equal(["Root", "tags", "Zeta"], vm.Tabs.Select(t => t.Current switch { FolderNav f when f.Path == Root => "Root", TagNav => "tags", _ => t.Title }).ToArray());
        _w.Screenshot("tabs");

        // The session is saved as it changes, in the WPF app's format.
        Assert.Equal([Root, $"tags:all:{red.Id}:", _w.P("f/Zeta")], _w.Settings.PaneTabs[0]);
        Assert.Equal(1, _w.Settings.PaneSelectedTab[0]);

        vm.CloseTab(vm.Tab);
        Assert.Equal(2, vm.Tabs.Count);
        Assert.Equal(_w.P("f/Zeta"), ((FolderNav)vm.Tab.Current).Path);
        vm.CloseTab(vm.Tabs[0]);
        vm.CloseTab(vm.Tabs[0]);
        Assert.Single(vm.Tabs); // the last tab is replaced by Welcome
        Assert.IsType<WelcomeNav>(vm.Tab.Current);

        _w.Settings.PaneTabs[0] = [Root, "start:", "search:report"];
        _w.Settings.PaneSelectedTab[0] = 1;
        var restored = new MainViewModel(_w.Services);
        restored.RestoreSession();
        Assert.Equal(3, restored.Tabs.Count);
        Assert.IsType<HomeNav>(restored.Tab.Current);
        Assert.Equal(new SearchNav("report"), restored.Tabs[2].Current);
        restored.Dispose();
    }

    [AvaloniaFact]
    public void Icons_view()
    {
        Setup();
        _w.Show(new FolderNav(Root));
        _w.Vm.Tab.SetIconSize(96);
        Assert.True(_w.Vm.Tab.IsIcons);
        _w.Screenshot("icons");
        Assert.Equal(96, _w.Settings.FolderViews[FolderKey(Root)].IconSize);
    }

    /// <summary>How a folder's view is saved: the key the first Orbit used, so views carry over.</summary>
    private static string FolderKey(string path) => "f:" + path.TrimEnd('\\', '/').ToLowerInvariant();
}
