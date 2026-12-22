using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Orbit.Core;
using Orbit.Desktop.Services.Archives;
using Orbit.Desktop.ViewModels;
using Orbit.Desktop.Views.Pages;
using Orbit.Desktop.Views.Preview;
using Orbit.Desktop.Services.Preview;

namespace Orbit.Desktop.Tests;

/// <summary>The modules working together in the window: file commands with undo, archives, the preview, the pages.</summary>
public sealed class WindowTests : IDisposable
{
    private readonly World _w = new();
    public void Dispose() => _w.Dispose();

    private string Root => _w.Folder("f");
    private ItemRow Row(string name) => _w.Vm.Tab.Rows.First(r => r.Name == name);
    private string[] Names() => _w.Vm.Tab.Rows.Select(r => r.Name).ToArray();

    private void Run(Task t)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (!t.IsCompleted && DateTime.UtcNow < until) _w.Pump();
        Assert.True(t.IsCompleted, "timed out");
        t.GetAwaiter().GetResult();
        _w.Pump(waitForLoad: true);
    }

    [AvaloniaFact]
    public void Copy_paste_rename_and_undo_keep_values()
    {
        _w.File("f/report.txt", "hello");
        _w.Folder("f/Archive");
        _w.Tag("Team: Red", _w.P("f/report.txt"));
        _w.Show(new FolderNav(Root));
        var win = _w.Window;

        win.Select([Row("report.txt")]);
        win.Copy(cut: false);
        win.Select([Row("Archive")]);
        Run(win.PasteAsync());
        Assert.True(File.Exists(_w.P("f/Archive/report.txt")));
        Assert.Equal(["Team: Red"], _w.TagsOf(_w.P("f/Archive/report.txt")));

        // Pasting into the folder shown makes "report - Copy.txt", selected.
        win.Select([]);
        Run(win.PasteAsync());
        Assert.Contains("report - Copy.txt", Names());
        Assert.Equal(["report - Copy.txt"], win.SelectedRows.Select(r => r.Name).ToArray());

        // Undo takes the copy away again.
        Assert.StartsWith("Undo copy", _w.Services.Undo.UndoLabel);
        Run(_w.Services.Undo.UndoAsync());
        Run(_w.Vm.Tab.LoadAsync());
        Assert.DoesNotContain("report - Copy.txt", Names());

        // Rename keeps the values (they follow the file).
        win.Select([Row("report.txt")]);
        Run(_w.Services.FileOps.RenameAsync(_w.P("f/report.txt"), "final.txt"));
        _w.Vm.Tab.RefreshCommand.Execute(null);
        _w.Pump(waitForLoad: true);
        Assert.Equal(["Team: Red"], _w.TagsOf(_w.P("f/final.txt")));
    }

    [AvaloniaFact]
    public void Delete_goes_to_the_trash_and_undo_brings_it_back_with_its_values()
    {
        _w.File("f/a.txt");
        _w.File("f/b.txt");
        _w.Tag("Urgent", _w.P("f/a.txt"));
        _w.Show(new FolderNav(Root));
        var win = _w.Window;
        win.Select([Row("a.txt")]);
        Run(win.DeleteAsync(permanently: false));
        Assert.Equal(["b.txt"], Names());
        Assert.Equal(["b.txt"], win.SelectedRows.Select(r => r.Name).ToArray()); // the next row is selected

        Run(_w.Services.Undo.UndoAsync());
        Assert.True(File.Exists(_w.P("f/a.txt")));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(_w.P("f/a.txt")));
    }

    [AvaloniaFact]
    public void Giving_a_value_can_be_undone()
    {
        _w.File("f/a.txt");
        var red = _w.Store.CreateTag("Team: Red");
        _w.Show(new FolderNav(Root));
        _w.Vm.SetValue([Row("a.txt")], red.Id, true);
        Assert.Equal(["Team: Red"], _w.TagsOf(_w.P("f/a.txt")));
        Assert.StartsWith("Undo add \"Team: Red\" on a.txt", _w.Services.Undo.UndoLabel);
        Run(_w.Services.Undo.UndoAsync());
        Assert.Empty(_w.TagsOf(_w.P("f/a.txt")));
        Assert.Empty(Row("a.txt").Chips);
        Run(_w.Services.Undo.RedoAsync());
        Assert.Single(Row("a.txt").Chips);
    }

    [AvaloniaFact]
    public void Zips_open_as_folders_and_files_in_them_can_be_copied_out()
    {
        _w.File("f/src/notes.md", "# hi");
        _w.File("f/src/sub/deep.txt", "deep");
        var zip = _w.Services.ArchiveOps.CompressAsync([_w.P("f/src")], ArchiveFormat.Zip, CancellationToken.None).GetAwaiter().GetResult();
        _w.Show(new FolderNav(Root));
        _w.Vm.Tab.Open(Row(Path.GetFileName(zip)));
        _w.Pump(waitForLoad: true);
        Assert.IsType<ArchiveNav>(_w.Vm.Tab.Current);
        Assert.Equal(["src"], Names());
        _w.Vm.Tab.Open(Row("src"));
        _w.Pump(waitForLoad: true);
        Assert.Equal(["sub", "notes.md"], Names());
        _w.Screenshot("archive");

        var win = _w.Window;
        win.Select([Row("notes.md")]);
        win.Copy(cut: false);
        _w.Show(new FolderNav(_w.Folder("f/out")));
        Run(win.PasteAsync());
        Assert.Equal("# hi", File.ReadAllText(_w.P("f/out/notes.md")));

        _w.Vm.Tab.UpCommand.Execute(null); // back to f
        _w.Pump(waitForLoad: true);
        Assert.Equal(Root, ((FolderNav)_w.Vm.Tab.Current).Path);
    }

    [AvaloniaFact]
    public void The_preview_shows_the_selected_file()
    {
        _w.File("f/readme.md", "# Title\n\nSome *text*.");
        _w.Show(new FolderNav(Root));
        _w.Services.Settings.ShowPreview = true;
        _w.Window.ShowPreview(true);
        _w.Window.Select([Row("readme.md")]);
        var pane = _w.Window.GetVisualDescendants().OfType<PreviewPane>().Single();
        var until = DateTime.UtcNow.AddSeconds(10);
        while ((pane.IsLoading || pane.Shown == null) && DateTime.UtcNow < until) _w.Pump();
        Assert.Equal(_w.P("f/readme.md"), pane.Path);
        Assert.Equal(PreviewKind.Markdown, pane.Shown);
        _w.Screenshot("window-preview");

        _w.Window.ShowPreview(false);
        _w.Pump();
        Assert.False(pane.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void Home_is_a_page_in_the_tab()
    {
        _w.Tag("Team: Red", _w.File("f/a.txt"));
        _w.Show(new HomeNav());
        var home = _w.Window.GetVisualDescendants().OfType<HomePage>().SingleOrDefault();
        Assert.NotNull(home);
        _w.Screenshot("window-home");
        _w.Vm.Tab.Navigate(new WelcomeNav());
        _w.Pump();
        Assert.Single(_w.Window.GetVisualDescendants().OfType<WelcomePage>());
        _w.Vm.Tab.Navigate(new FolderNav(Root));
        _w.Pump(waitForLoad: true);
        Assert.Empty(_w.Window.GetVisualDescendants().OfType<WelcomePage>());
    }

    [AvaloniaFact]
    public void Item_menu_has_the_file_commands()
    {
        _w.File("f/a.txt");
        _w.Folder("f/Sub");
        _w.Show(new FolderNav(Root));
        _w.Window.Select([Row("Sub")]);
        var menu = (List<Control>)typeof(Views.MainWindow).GetMethod("ItemMenu", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(_w.Window, [_w.Vm, _w.Window.SelectedRows])!;
        var headers = menu.OfType<MenuItem>().Select(m => m.Header as string).ToList();
        foreach (var h in new[] { "Open", "Open in new tab", "Attributes", "Cut", "Copy", "Rename…", "Pin to Quick access", "New rule for this folder…" })
            Assert.Contains(h, headers);
    }
}

/// <summary>Dragging onto folders and values, and the address box.</summary>
public sealed class DragAndAddressTests : IDisposable
{
    private readonly World _w = new();
    public void Dispose() => _w.Dispose();

    private string Root => _w.Folder("f");
    private ItemRow Row(string name) => _w.Vm.Tab.Rows.First(r => r.Name == name);

    private void Drop(Control target, params string[] paths)
    {
        var data = new Avalonia.Input.DataTransfer();
        var item = new Avalonia.Input.DataTransferItem();
        item.Set(Views.MainWindow.OrbitPaths, string.Join('\n', paths));
        data.Add(item);
        var at = target.TranslatePoint(new Avalonia.Point(target.Bounds.Width / 2, target.Bounds.Height / 2), _w.Window)!.Value;
        foreach (var type in new[] { Avalonia.Input.Raw.RawDragEventType.DragEnter, Avalonia.Input.Raw.RawDragEventType.DragOver, Avalonia.Input.Raw.RawDragEventType.Drop })
            Avalonia.Headless.HeadlessWindowExtensions.DragDrop(_w.Window, at, type, data, Avalonia.Input.DragDropEffects.Copy | Avalonia.Input.DragDropEffects.Move | Avalonia.Input.DragDropEffects.Link, Avalonia.Input.RawInputModifiers.None);
        var until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until) { _w.Pump(); Thread.Sleep(20); if (!Directory.Exists(paths[0]) && !File.Exists(paths[0]) || _w.Store.GetTagIds(paths[0]).Length > 0) break; }
        _w.Pump(waitForLoad: true);
    }

    private Control ContainerOf(object item) =>
        _w.Window.GetVisualDescendants().OfType<Control>().First(c => c is ListBoxItem or Button && c.DataContext == item);

    [AvaloniaFact]
    public void Dropping_on_a_folder_moves_and_on_a_value_tags()
    {
        _w.File("f/a.txt");
        _w.Folder("f/Into");
        var red = _w.Store.CreateTag("Team: Red");
        _w.Show(new FolderNav(Root));

        var redRow = _w.Vm.Attributes.SelectMany(a => a.Values).First(v => v.ValueId == red.Id);
        Drop(ContainerOf(redRow), _w.P("f/a.txt"));
        Assert.Equal(["Team: Red"], _w.TagsOf(_w.P("f/a.txt")));

        Drop(ContainerOf(Row("Into")), _w.P("f/a.txt"));
        Assert.True(File.Exists(_w.P("f/Into/a.txt")));
        Assert.Equal(["Team: Red"], _w.TagsOf(_w.P("f/Into/a.txt"))); // the value went with it
    }

    [AvaloniaFact]
    public void The_address_box_goes_to_folders_and_views()
    {
        _w.Folder("f/Deep/er");
        _w.Show(new FolderNav(Root));
        var box = _w.Window.FindControl<TextBox>("AddressBox")!;
        void Go(string text)
        {
            _w.Window.EditAddress();
            box.Text = text;
            box.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            _w.Pump(waitForLoad: true);
        }
        Go(_w.P("f/Deep/er"));
        Assert.Equal(_w.P("f/Deep/er"), ((FolderNav)_w.Vm.Tab.Current).Path);
        Assert.False(box.IsVisible);
        Go("search:report");
        Assert.Equal(new SearchNav("report"), _w.Vm.Tab.Current);
        Go("");
        Assert.IsType<HomeNav>(_w.Vm.Tab.Current);
    }
}
