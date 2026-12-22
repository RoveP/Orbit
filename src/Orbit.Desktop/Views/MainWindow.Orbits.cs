using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;
using Location = Orbit.Desktop.ViewModels.Location;

namespace Orbit.Desktop.Views;

/// <summary>
/// The sidebar's Orbits: click to show, Cmd/Ctrl+click for a new tab, middle-click for one behind this, drag to reorder,
/// right-click for the rest. Also the menu of pinned folders among the places. As the WPF app's sidebar.
/// </summary>
public partial class MainWindow
{
    /// <summary>The row of <paramref name="list"/> under a visual, and its container.</summary>
    private static (T? Row, Control? Container) RowOf<T>(ItemsControl list, object? source) where T : class
    {
        for (var v = source as Visual; v != null && v != list; v = v.GetVisualParent())
            if (v is ContentPresenter { DataContext: T row } cp && list.ContainerFromItem(row) == cp) return (row, cp);
        return (null, null);
    }

    private (OrbitViewModel? Row, Control? Container) OrbitAtY(double y)
    {
        foreach (var o in Vm.OrbitRows)
            if (OrbitsList.ContainerFromItem(o) is Control c && c.TranslatePoint(default, OrbitsList) is { } p && y >= p.Y && y < p.Y + c.Bounds.Height) return (o, c);
        return (null, null);
    }

    private void OnOrbitPressed(object? sender, PointerPressedEventArgs e)
    {
        var (row, container) = RowOf<OrbitViewModel>(OrbitsList, e.Source);
        if (row == null) return;
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsMiddleButtonPressed) { Vm.ActivePane.AddTab(row.Target, select: false); e.Handled = true; return; }
        if (!props.IsLeftButtonPressed) return;
        _pressedRow = row;
        _pressedContainer = container;
        _pressPoint = e.GetPosition(OrbitsList);
        _draggingRow = false;
        _rowPointer = e.Pointer;
        e.Pointer.Capture(OrbitsList);
        e.Handled = true;
    }

    private void OnOrbitMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedRow is not OrbitViewModel source || e.Pointer != _rowPointer) return;
        var pos = e.GetPosition(OrbitsList);
        if (!_draggingRow)
        {
            if (Math.Abs(pos.X - _pressPoint.X) < 5 && Math.Abs(pos.Y - _pressPoint.Y) < 5) return;
            _draggingRow = true;
            StartGhost();
        }
        MoveGhost(e.GetPosition(DragLayer));
        if (_insertLine == null) return;
        var (target, container) = OrbitAtY(pos.Y);
        _insertLine.IsVisible = target != null && target != source;
        if (target == null || target == source || container?.TranslatePoint(default, DragLayer) is not { } at) return;
        var below = Vm.OrbitRows.IndexOf(source) < Vm.OrbitRows.IndexOf(target);
        _insertLine.Width = container.Bounds.Width - 20;
        Canvas.SetLeft(_insertLine, at.X + 10);
        Canvas.SetTop(_insertLine, at.Y + (below ? container.Bounds.Height : 0) - 1);
    }

    private void OnOrbitReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressedRow is not OrbitViewModel row || e.Pointer != _rowPointer) return;
        var dragged = _draggingRow;
        var y = e.GetPosition(OrbitsList).Y;
        EndTagDrag();
        e.Pointer.Capture(null);
        if (dragged) { if (OrbitAtY(y).Row is { } target) Orbits.MoveTo(row.Id, target.Id); return; }
        if (CommandKey(e.KeyModifiers)) Vm.NewTab(row.Target);
        else Vm.ActiveTab?.Navigate(row.Target);
        ActivePaneView?.FocusList();
    }

    // ---------- making and editing ----------

    public void NewAttribute() => _ = TagDialog.CreateAttribute(this);

    /// <summary>Asks for a new Orbit (starting from <paramref name="from"/>) and shows it.</summary>
    public async void NewOrbit(Location? from)
    {
        if (await OrbitDialog.Create(this, from) is { } o) Vm.ActiveTab?.Navigate(Orbits.ViewOf(o));
    }

    public async void EditOrbit(string id, bool rename = false)
    {
        if (Orbits.Get(id) is { } o) await OrbitDialog.Edit(this, o, rename);
    }

    /// <summary>"Save as Orbit…" for an attribute or value row: from the whole selection when the row is part of it, else from the row.</summary>
    private MenuItem SaveAsOrbitItem(object row, bool selected)
    {
        var whole = selected && Vm.SelectedView is { } v && v.TagIds.Length + v.AttributeIds.Length > 1 ? v : null;
        return Item("Save as Orbit…", () => NewOrbit(whole ?? Vm.LocationOf(row)), tip: whole != null ? "Saves everything selected as one Orbit" : null);
    }

    // ---------- right-click ----------

    /// <summary>In the Orbits section: an Orbit's menu, or (anywhere else in it) New Orbit.</summary>
    private void OnOrbitsContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var (row, _) = RowOf<OrbitViewModel>(OrbitsList, e.Source);
        var m = row != null ? OrbitMenu(row) : new ContextMenu { Items = { Item("New Orbit…", () => NewOrbit(Vm.SelectedView)) } };
        m.Placement = PlacementMode.Pointer;
        m.Open(OrbitsSection);
        e.Handled = true;
    }

    private ContextMenu OrbitMenu(OrbitViewModel o)
    {
        var m = new ContextMenu();
        var index = Vm.OrbitRows.IndexOf(o);
        m.Items.Add(Item("Open in new tab", () => Vm.NewTab(o.Target)));
        m.Items.Add(Item("Open in new window", () => App.OpenWindow(new WindowViewModel(start: o.Target))));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Rename…", () => EditOrbit(o.Id, rename: true)));
        m.Items.Add(Item("Edit…", () => EditOrbit(o.Id), tip: "Change what it shows"));
        m.Items.Add(ColorMenu(o.Color, hex => Orbits.SetColor(o.Id, hex)));
        m.Items.Add(Item("Move up", () => Orbits.Move(o.Id, -1), enabled: index > 0));
        m.Items.Add(Item("Move down", () => Orbits.Move(o.Id, +1), enabled: index < Vm.OrbitRows.Count - 1));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Delete…", async () =>
        {
            if (await MessageWindow.Confirm(this, "Orbits", $"Delete the Orbit \"{o.Name}\"?", "Only the saved view goes; files and attributes are not touched.", "Delete", destructive: true))
                Orbits.Delete(o.Id);
        }));
        m.Items.Add(new Separator());
        m.Items.Add(Item("New Orbit…", () => NewOrbit(Vm.SelectedView)));
        return m;
    }

    /// <summary>The palette as a submenu, with the current color checked, and any other color.</summary>
    private MenuItem ColorMenu(string current, Action<string> set)
    {
        var colors = new MenuItem { Header = "Color" };
        foreach (var (name, hex) in TagPalette.Colors)
        {
            var ci = new MenuItem
            {
                Header = name, ToggleType = MenuItemToggleType.CheckBox, IsChecked = hex.Equals(current, StringComparison.OrdinalIgnoreCase),
                Icon = new Ellipse { Width = 12, Height = 12, Fill = TagLook.Brush(hex), Stroke = new SolidColorBrush(Color.FromArgb(0x66, 0x80, 0x80, 0x80)), StrokeThickness = 1 },
            };
            ci.Click += (_, _) => set(hex);
            colors.Items.Add(ci);
        }
        colors.Items.Add(new Separator());
        colors.Items.Add(Item("Custom color…", async () => { if (await DialogParts.AskColor(this, current) is { } hex) set(hex); }));
        return colors;
    }

    /// <summary>The Attributes heading: make one, or open or fold them all.</summary>
    private void OnTagsSectionContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var m = new ContextMenu { Placement = PlacementMode.Pointer };
        m.Items.Add(Item("New attribute…", NewAttribute));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Expand all", () => WindowViewModel.SetAllAttributesExpanded(true)));
        m.Items.Add(Item("Collapse all", () => WindowViewModel.SetAllAttributesExpanded(false)));
        m.Open(TagsSection);
        e.Handled = true;
    }

    /// <summary>A folder among the places: open it elsewhere, its rules, and moving or unpinning a pinned one.</summary>
    private void OnPlacesContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        e.Handled = true;
        if (sender is not ItemsControl list || RowOf<PlaceViewModel>(list, e.Source).Row is not { } p) return;
        var m = new ContextMenu { Placement = PlacementMode.Pointer };
        m.Items.Add(Item("Open in new tab", () => Vm.NewTab(WindowViewModel.LocationOf(p))));
        m.Items.Add(Item("Open in new window", () => App.OpenWindow(new WindowViewModel(start: WindowViewModel.LocationOf(p)))));
        if (p.Path.Length > 0) m.Items.Add(Item(Rules.MenuText(p.Path), () => _ = RulesDialog.Show(this, p.Path)));
        if (p.Kind == "pinned")
        {
            var i = App.Settings.Pinned.IndexOf(p.Path);
            m.Items.Add(new Separator());
            m.Items.Add(Item("Move up", () => QuickAccess.Move(p.Path, -1), enabled: i > 0));
            m.Items.Add(Item("Move down", () => QuickAccess.Move(p.Path, +1), enabled: i < App.Settings.Pinned.Count - 1));
            m.Items.Add(Item("Unpin from Quick access", () => QuickAccess.Toggle(p.Path)));
        }
        m.Open(list);
    }
}
