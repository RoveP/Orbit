using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Orbit.Core;
using Orbit.Desktop.ViewModels;
using Orbit.Desktop.Views;

namespace Orbit.Desktop.Tests;

/// <summary>Giving files values from the Attributes menu, and managing values and attributes.</summary>
public sealed class TaggingTests : IDisposable
{
    private readonly World _w = new();
    public void Dispose() => _w.Dispose();

    private ListBox List => _w.Window.FindControl<ListBox>("List")!;
    private ItemRow Row(string name) => _w.Vm.Tab.Rows.First(r => r.Name == name);

    private void Select(params string[] names)
    {
        List.SelectedItems!.Clear();
        foreach (var n in names) List.SelectedItems.Add(Row(n));
        _w.Pump();
    }

    private static string HeaderText(MenuItem m) => m.Header as string ?? (m.Header as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "";
    private static MenuItem Find(IEnumerable<Control> items, string header) =>
        items.OfType<MenuItem>().First(m => HeaderText(m) == header || HeaderText(m).StartsWith(header + "  "));
    private static List<Control> Sub(IEnumerable<Control> items, string header) => (List<Control>)Find(items, header).ItemsSource!;
    private static void Click(MenuItem m) => m.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    private string? Count(string attr, string value) => _w.Vm.Attributes.First(a => a.Name == attr).Values.First(v => v.Name == value).Count;

    private void Setup()
    {
        _w.Folder("Projects/Notes");
        _w.File("Projects/photo.jpg");
        _w.File("Projects/budget.xlsx");
        _w.Folder("Projects/Returns");
        _w.Tag("Team: Blue", _w.P("Projects/Returns"));
        _w.Tag("Team: Red", _w.P("Projects/budget.xlsx"));
        _w.Tag("Urgent", _w.P("Projects/budget.xlsx"));
        _w.Show(new FolderNav(_w.P("Projects")));
    }

    [AvaloniaFact]
    public void Menu_lists_attributes_and_toggles_a_value_on_every_selected_item()
    {
        Setup();
        Select("Notes", "photo.jpg");
        var menu = TagMenus.ForItems(_w.Window, _w.Vm, _w.Window.SelectedRows);
        Assert.Equal(["Tags", "Team", "New value…"], menu.OfType<MenuItem>().Select(HeaderText));

        var blue = Find(Sub(menu, "Team"), "Blue");
        Assert.False(blue.IsChecked);
        Assert.True(blue.StaysOpenOnClick);

        Click(blue);
        _w.Pump();
        Assert.Contains("Team: Blue", _w.TagsOf(_w.P("Projects/Notes")));
        Assert.Contains("Team: Blue", _w.TagsOf(_w.P("Projects/photo.jpg")));
        Assert.True(blue.IsChecked);
        Assert.Contains(Row("Notes").Chips, c => c.FullName == "Team: Blue");
        Assert.Equal("3", Count("Team", "Blue"));

        Click(blue);
        _w.Pump();
        Assert.DoesNotContain("Team: Blue", _w.TagsOf(_w.P("Projects/Notes")));
        Assert.Equal("1", Count("Team", "Blue"));
    }

    [AvaloniaFact]
    public void A_value_only_some_items_have_is_marked_and_a_click_gives_it_to_all()
    {
        Setup();
        Select("budget.xlsx", "photo.jpg");
        var urgent = Find(Sub(TagMenus.ForItems(_w.Window, _w.Vm, _w.Window.SelectedRows), "Tags"), "Urgent");
        Assert.Equal("Urgent  (some)", HeaderText(urgent));
        Assert.False(urgent.IsChecked);
        Click(urgent);
        Assert.Contains("Tags: Urgent", _w.TagsOf(_w.P("Projects/photo.jpg")));
    }

    [AvaloniaFact]
    public void Without_a_selection_the_menu_only_explains()
    {
        Setup();
        Select();
        var menu = TagMenus.ForItems(_w.Window, _w.Vm, _w.Window.SelectedRows);
        Assert.Single(menu);
        Assert.False(((MenuItem)menu[0]).IsEnabled);
    }

    [AvaloniaFact]
    public void New_rename_recolor_and_delete_values_and_attributes()
    {
        Setup();
        Select("photo.jpg");
        var vm = _w.Vm;
        var acme = vm.NewValue("Client: Acme", "#3E63DD", null, _w.Window.SelectedRows);
        Assert.Contains(vm.Attributes, a => a.Name == "Client" && a.Values.Any(v => v.Name == "Acme"));
        Assert.Contains("Client: Acme", _w.TagsOf(_w.P("Projects/photo.jpg")));

        vm.RenameValue(acme.Id, "Acme Corp");
        Assert.Equal("1", Count("Client", "Acme Corp"));
        Assert.Contains(Row("photo.jpg").Chips, c => c.Name == "Acme Corp");
        Assert.Throws<InvalidOperationException>(() => vm.RenameValue(_w.Store.FindTag("Team: Red")!.Id, "Blue"));

        vm.RecolorValue(acme.Id, "Green");
        Assert.Equal("#30A46C", _w.Store.GetTag(acme.Id)!.Color);

        vm.ToggleCommand.Execute(vm.Attributes.First(a => a.Name == "Team"));
        vm.DeleteValue(acme.Id);
        Assert.DoesNotContain(_w.TagsOf(_w.P("Projects/photo.jpg")), t => t.StartsWith("Client:"));
        Assert.False(vm.Attributes.First(a => a.Name == "Team").IsExpanded); // folded stays folded

        vm.DeleteAttribute(_w.Store.FindAttribute("Client")!.Id);
        Assert.DoesNotContain(vm.Attributes, a => a.Name == "Client");
        Assert.Throws<ArgumentException>(() => vm.NewAttribute("Team: x"));
    }

    [AvaloniaFact]
    public void Viewing_a_value_that_gets_deleted_goes_home()
    {
        Setup();
        var red = _w.Store.FindTag("Team: Red")!;
        _w.Show(new TagNav([red.Id], [], TagMatch.All, []));
        Assert.Single(_w.Vm.Tab.Rows);
        _w.Vm.DeleteValue(red.Id);
        _w.Pump(waitForLoad: true);
        Assert.IsType<HomeNav>(_w.Vm.Tab.Current);
    }

    [AvaloniaFact]
    public void Right_click_opens_the_right_menu()
    {
        Setup();
        Select("Notes");
        bool Opens(Control c)
        {
            var e = new ContextRequestedEventArgs();
            c.RaiseEvent(e);
            return e.Handled;
        }
        var buttons = _w.Window.GetVisualDescendants().OfType<Button>().ToList();
        Assert.True(Opens(buttons.First(b => b.DataContext is SidebarEntry { Name: "Red" })));
        Assert.True(Opens(_w.Window.FindControl<DockPanel>("AttributesHeader")!));
        Assert.True(Opens((Control)List.ContainerFromItem(Row("Notes"))!));
        _w.Screenshot("tagging-menu");
    }

    [AvaloniaFact]
    public void Dialogs_render()
    {
        var p = Dialogs.CreatePrompt("New value", "Name", "Team: Purple", "Create", true, "#8E4EC6", "hint");
        p.Show();
        _w.Screenshot("dialog-prompt", p);
        p.Close();
        var c = Dialogs.CreateMessage("Delete Team: Red?", "It's taken off 2 items.", "Delete", "Cancel", true);
        c.Show();
        _w.Screenshot("dialog-confirm", c);
        c.Close();
    }
}
