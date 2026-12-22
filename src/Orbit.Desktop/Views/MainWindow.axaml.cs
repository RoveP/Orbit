using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views;

/// <summary>Icons for XAML ({x:Static v:Icons.Back}).</summary>
public static class Icons
{
    public static TagIcon Back => UiIcons.Back;
    public static TagIcon Forward => UiIcons.Forward;
    public static TagIcon Up => UiIcons.Up;
    public static TagIcon Refresh => UiIcons.Refresh;
    public static TagIcon Search => UiIcons.Search;
    public static TagIcon? Tag => TagIcons.Find("tag");
}

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // Mouse back/forward buttons
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (DataContext is not MainViewModel vm) return;
            var props = e.GetCurrentPoint(this).Properties;
            if (props.IsXButton1Pressed) vm.BackCommand.Execute(null);
            else if (props.IsXButton2Pressed) vm.ForwardCommand.Execute(null);
        }, handledEventsToo: true);
        AddHandler(ContextRequestedEvent, OnContextRequested);
    }

    /// <summary>The selected rows of the list, in list order.</summary>
    public IReadOnlyList<ItemRow> SelectedRows =>
        Vm == null ? [] : Vm.Items.Where(r => List.SelectedItems?.Contains(r) == true).ToList();

    /// <summary>Right-click: the Attributes menu on the list, and value, attribute and heading menus in the sidebar.</summary>
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (Vm is not { } vm || e.Source is not Control source) return;
        List<Control>? items = null;
        if (source == AttributesHeader) items = TagMenus.ForAttributesSection(this, vm);
        else if (source.DataContext is SidebarEntry entry) items = TagMenus.ForSidebar(this, vm, entry);
        else if (source.FindAncestorOfType<ListBox>(includeSelf: true) == List) items = TagMenus.ForItems(this, vm, SelectedRows);
        if (items == null) return;
        ShowMenu(items, source, PlacementMode.Pointer);
        e.Handled = true;
    }

    private void ShowMenu(List<Control> items, Control target, PlacementMode placement)
    {
        var menu = new ContextMenu { ItemsSource = items, Placement = placement, PlacementTarget = target };
        menu.Open(target);
    }

    /// <summary>The Attributes menu for the selection, under the selected row (keyboard) or a button.</summary>
    public void OpenAttributesMenu(Control? at = null)
    {
        if (Vm is not { } vm) return;
        var rows = SelectedRows;
        var target = at ?? (rows.Count > 0 ? List.ContainerFromItem(rows[0]) : null) ?? List;
        ShowMenu(TagMenus.ForItems(this, vm, rows), target, PlacementMode.BottomEdgeAlignedLeft);
    }

    private void OnAttributesButton(object? sender, RoutedEventArgs e) => OpenAttributesMenu(AttributesButton);

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void OnListDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (List.SelectedItem is ItemRow row) Vm?.Open(row);
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (e.Key == Key.Enter && List.SelectedItem is ItemRow row) { vm.Open(row); e.Handled = true; }
        else if (e.Key == Key.Back) { vm.UpCommand.Execute(null); e.Handled = true; }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Vm is not { } vm || e.Handled) return;
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        var cmd = e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if ((alt && e.Key == Key.Left) || (cmd && e.Key == Key.OemOpenBrackets)) { vm.BackCommand.Execute(null); e.Handled = true; }
        else if ((alt && e.Key == Key.Right) || (cmd && e.Key == Key.OemCloseBrackets)) { vm.ForwardCommand.Execute(null); e.Handled = true; }
        else if ((alt && e.Key == Key.Up) || (cmd && e.Key == Key.Up)) { vm.UpCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.F5) { vm.RefreshCommand.Execute(null); e.Handled = true; }
        else if (e.Key == Key.G && (cmd || e.KeyModifiers.HasFlag(KeyModifiers.Control))) { OpenAttributesMenu(); e.Handled = true; }
    }
}
