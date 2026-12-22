using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views;

/// <summary>
/// The sidebar's attributes and values: click to show (Cmd/Ctrl+click to combine, Option/Alt+click to hide a value,
/// middle-click for a new tab), the caret folds an attribute, drag to reorder or to move a value to another attribute,
/// right-click for the rest. Clicking the Attributes title filters them; files dropped on a value get it. As the WPF app's sidebar.
/// </summary>
public partial class MainWindow
{
    /// <summary>The sidebar row (attribute or value) under a visual, and its container.</summary>
    private (object? Row, Control? Container) RowAt(object? source)
    {
        for (var v = source as Visual; v != null && v != TagsList; v = v.GetVisualParent())
            if (v is ContentPresenter cp && cp.GetVisualParent() is Panel && cp.DataContext is AttributeViewModel or TagViewModel)
                return (cp.DataContext, cp);
        return (null, null);
    }

    /// <summary>The row whose container is under <paramref name="y"/> (in TagsList's coordinates).</summary>
    private (object? Row, Control? Container) RowAtY(double y)
    {
        foreach (var row in Vm.Tags)
            if (TagsList.ContainerFromItem(row) is Control c && c.TranslatePoint(default, TagsList) is { } p && y >= p.Y && y < p.Y + c.Bounds.Height)
                return (row, c);
        return (null, null);
    }

    // ---------- click and drag ----------

    private object? _pressedRow;
    private Control? _pressedContainer;
    private Point _pressPoint;
    private bool _draggingRow;
    private IPointer? _rowPointer;
    private Border? _ghost;
    private Rectangle? _insertLine;
    private Control? _dropTarget;

    private void OnTagRowPressed(object? sender, PointerPressedEventArgs e)
    {
        var (row, container) = RowAt(e.Source);
        if (row == null) return;
        var props = e.GetCurrentPoint(TagsList).Properties;
        if (props.IsMiddleButtonPressed)
        {
            Vm.NewTab(Vm.LocationOf(row));
            e.Handled = true;
            return;
        }
        if (!props.IsLeftButtonPressed) return;
        // The caret folds an attribute open or shut without showing it.
        if (row is AttributeViewModel attr && (e.Source as Visual)?.FindAncestorOfType<Border>(true) is { Name: "Caret" })
        {
            WindowViewModel.ToggleAttribute(attr);
            e.Handled = true;
            return;
        }
        _pressedRow = row;
        _pressedContainer = container;
        _pressPoint = e.GetPosition(TagsList);
        _draggingRow = false;
        _rowPointer = e.Pointer;
        e.Pointer.Capture(TagsList);
        e.Handled = true;
    }

    private void OnTagRowMoved(object? sender, PointerEventArgs e)
    {
        if (_pressedRow == null || e.Pointer != _rowPointer) return;
        var pos = e.GetPosition(TagsList);
        if (!_draggingRow)
        {
            if (Math.Abs(pos.X - _pressPoint.X) < 5 && Math.Abs(pos.Y - _pressPoint.Y) < 5) return;
            _draggingRow = true;
            StartGhost();
        }
        MoveGhost(e.GetPosition(DragLayer));
        ShowDrop(pos.Y);
    }

    private void OnTagRowReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_pressedRow == null || e.Pointer != _rowPointer) return;
        var row = _pressedRow;
        var dragged = _draggingRow;
        var y = e.GetPosition(TagsList).Y;
        var mods = e.KeyModifiers;
        EndTagDrag();
        e.Pointer.Capture(null);
        if (dragged) { Drop(row, y); return; }
        if (mods.HasFlag(KeyModifiers.Alt) && row is TagViewModel t) Vm.ExcludeTag(t);
        else Vm.ClickTag(row, CommandKey(mods));
        ActivePaneView?.FocusList();
    }

    private void EndTagDrag()
    {
        if (_pressedRow is TagViewModel t) t.IsDragged = false;
        if (_pressedRow is AttributeViewModel a) a.IsDragged = false;
        if (_pressedRow is OrbitViewModel o) o.IsDragged = false;
        _pressedRow = null;
        _pressedContainer = null;
        _draggingRow = false;
        _rowPointer = null;
        DragLayer.Children.Clear();
        _ghost = null;
        _insertLine = null;
        SetDropTarget(null);
    }

    /// <summary>The dragged row travels with the pointer (a picture of it); the row itself fades in place.</summary>
    private void StartGhost()
    {
        if (_pressedContainer is not { } c) return;
        // A picture of the row (taken before it fades), on the sidebar's color, with a shadow.
        var scale = RenderScaling;
        var bmp = new Avalonia.Media.Imaging.RenderTargetBitmap(
            new PixelSize(Math.Max(1, (int)(c.Bounds.Width * scale)), Math.Max(1, (int)(c.Bounds.Height * scale))), new Vector(96 * scale, 96 * scale));
        bmp.Render(c);
        var picture = new Image { Width = c.Bounds.Width, Height = c.Bounds.Height, Stretch = Stretch.Fill, Source = bmp };
        _ghost = new Border
        {
            Width = c.Bounds.Width, Height = c.Bounds.Height, CornerRadius = new CornerRadius(5), Opacity = 0.92,
            BoxShadow = BoxShadows.Parse("0 3 10 0 #40000000"), Child = picture,
        };
        _ghost[!Border.BackgroundProperty] = _ghost.GetResourceObservable("OrbitChromeBrush").ToBinding();
        DragLayer.Children.Add(_ghost);
        _insertLine = new Rectangle { Height = 2, IsVisible = false, RadiusX = 1, RadiusY = 1 };
        _insertLine[!Shape.FillProperty] = _insertLine.GetResourceObservable("AccentFillColorDefaultBrush").ToBinding();
        DragLayer.Children.Add(_insertLine);
        if (_pressedRow is TagViewModel t) t.IsDragged = true;
        if (_pressedRow is AttributeViewModel a) a.IsDragged = true;
        if (_pressedRow is OrbitViewModel o) o.IsDragged = true;
    }

    private void MoveGhost(Point p)
    {
        if (_ghost == null) return;
        Canvas.SetLeft(_ghost, 8);
        Canvas.SetTop(_ghost, p.Y - _ghost.Height / 2);
    }

    private enum TagDrop { None, ReorderTag, ReorderAttribute, MoveIntoAttribute }

    /// <summary>What dropping <paramref name="source"/> on <paramref name="target"/> does, as in the WPF app.</summary>
    private static (TagDrop Kind, object? Target) DropKind(object source, object? target)
    {
        switch (source)
        {
            case TagViewModel s:
                return target switch
                {
                    // A value onto another of the same attribute reorders; onto a value of another attribute, or onto an
                    // attribute row, moves it into that attribute.
                    TagViewModel t when t.Id == s.Id => (TagDrop.None, null),
                    TagViewModel t when t.AttributeId == s.AttributeId => (TagDrop.ReorderTag, t),
                    TagViewModel t => (TagDrop.MoveIntoAttribute, t),
                    AttributeViewModel a when a.Id != s.AttributeId => (TagDrop.MoveIntoAttribute, a),
                    _ => (TagDrop.None, null),
                };
            case AttributeViewModel s:
                // An attribute onto another attribute's row reorders the attributes.
                return target is AttributeViewModel ta && ta.Id != s.Id ? (TagDrop.ReorderAttribute, ta) : (TagDrop.None, null);
        }
        return (TagDrop.None, null);
    }

    private void ShowDrop(double y)
    {
        if (_pressedRow == null || _insertLine == null) return;
        var (row, container) = RowAtY(y);
        var (kind, _) = DropKind(_pressedRow, row);
        SetDropTarget(kind == TagDrop.MoveIntoAttribute ? container : null);
        if (kind is TagDrop.ReorderTag or TagDrop.ReorderAttribute && container != null && container.TranslatePoint(default, DragLayer) is { } at)
        {
            // Moving down puts it after the target row, moving up before it (see TagCatalog.MoveTag).
            var below = Vm.Tags.IndexOf(_pressedRow) < Vm.Tags.IndexOf(row!);
            _insertLine.Width = container.Bounds.Width - 20;
            Canvas.SetLeft(_insertLine, at.X + 10);
            Canvas.SetTop(_insertLine, at.Y + (below ? container.Bounds.Height : 0) - 1);
            _insertLine.IsVisible = true;
        }
        else _insertLine.IsVisible = false;
    }

    private void SetDropTarget(Control? c)
    {
        if (_dropTarget == c) return;
        _dropTarget?.Classes.Remove("droptarget");
        _dropTarget = c;
        c?.Classes.Add("droptarget");
    }

    private async void Drop(object source, double y)
    {
        var (row, _) = RowAtY(y);
        var (kind, target) = DropKind(source, row);
        try
        {
            switch (kind)
            {
                case TagDrop.ReorderTag:
                    TagCatalog.MoveTag(((TagViewModel)source).Id, ((TagViewModel)target!).Id);
                    break;
                case TagDrop.ReorderAttribute:
                    TagCatalog.MoveAttribute(((AttributeViewModel)source).Id, ((AttributeViewModel)target!).Id);
                    break;
                case TagDrop.MoveIntoAttribute:
                    var to = target is AttributeViewModel a ? a.Id : ((TagViewModel)target!).AttributeId;
                    if (to is { } id) await MoveTagTo((TagViewModel)source, id);
                    break;
            }
        }
        catch (Exception ex) { await MessageWindow.Show(this, "Attributes", ex.Message); }
    }

    private async Task MoveTagTo(TagViewModel t, long attributeId)
    {
        if (t.AttributeId == attributeId) return;
        try { App.Tags.SetTagAttribute(t.Id, attributeId); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { await MessageWindow.Show(this, "Attribute", ex.Message); return; }
        TagCatalog.AfterOwnWrite();
    }

    // ---------- files dropped on a value ----------

    /// <summary>The value files would be given if dropped here. Attribute rows take no files, as in the WPF app.</summary>
    private (TagViewModel? Tag, Control? Container) FileDropTarget(DragEventArgs e)
    {
        if (PaneView.DraggingFromArchive || !e.DataTransfer.Contains(DataFormat.File) || !TagsList.IsEffectivelyVisible) return (null, null);
        var (row, container) = RowAtY(e.GetPosition(TagsList).Y);
        return row is TagViewModel t ? (t, container) : (null, null);
    }

    /// <summary>
    /// Link: the files stay where they are. Copy where the source offers no link. Never Move: a source may delete its files after one.
    /// </summary>
    private static DragDropEffects TagEffect(DragDropEffects offered) =>
        offered.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : offered & DragDropEffects.Copy;

    private void OnSidebarDragOver(object? sender, DragEventArgs e)
    {
        var (tag, container) = FileDropTarget(e);
        e.DragEffects = tag != null ? TagEffect(e.DragEffects) : DragDropEffects.None;
        SetDropTarget(e.DragEffects != DragDropEffects.None ? container : null);
        e.Handled = true;
    }

    private async void OnSidebarDrop(object? sender, DragEventArgs e)
    {
        SetDropTarget(null);
        var (tag, _) = FileDropTarget(e);
        e.DragEffects = tag != null ? TagEffect(e.DragEffects) : DragDropEffects.None;
        e.Handled = true;
        if (tag == null || e.DragEffects == DragDropEffects.None) return;
        // Read the files now: the dragged data is gone once this handler returns.
        var paths = (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count == 0) return;
        try { App.Tags.AddTag(paths, tag.Id); }
        catch (Exception ex) { await MessageWindow.Show(this, "Attributes", ex.Message); return; }
        TagCatalog.AfterOwnWrite();
    }

    // ---------- filter ----------

    private void OnTagsHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Vm.TagsExpanded = true; // filtering a folded list would show nothing
        TagsHeader.IsVisible = ExpandAllButton.IsVisible = false;
        TagSearchField.IsVisible = true;
        e.Handled = true;
        // After the click is done and the box is laid out.
        Dispatcher.UIThread.Post(() => TagSearchBox.Focus(), DispatcherPriority.Input);
    }

    private void OnTagSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        Vm.TagFilter = "";
        TagSearchField.IsVisible = false;
        TagsHeader.IsVisible = ExpandAllButton.IsVisible = true;
        ActivePaneView?.FocusList();
        e.Handled = true;
    }

    // ---------- right-click ----------

    private void OnTagRowContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var (row, _) = RowAt(e.Source);
        var menu = row switch
        {
            TagViewModel t => TagRowMenu(t),
            AttributeViewModel a => AttributeRowMenu(a),
            _ => null,
        };
        e.Handled = true;
        if (menu == null) return;
        menu.Placement = PlacementMode.Pointer;
        menu.Open(TagsList);
    }

    private static MenuItem Item(string header, Action action, bool enabled = true, string? tip = null)
    {
        return Menus.Item(header, action, enabled, icon: IconOf(header), tip: tip);
    }

    /// <summary>The icon the sidebar's menu entries have, by what they do.</summary>
    private static string? IconOf(string header) => header switch
    {
        "Open in new tab" => "PlusIcon", "Open in new window" => "WindowIcon", "Refresh" => "RefreshIcon",
        "Move up" => "UpIcon", "Move down" => "DownIcon", "Unpin from Quick access" => "PinIcon",
        "Show values" or "Expand all" => "ChevronsDown", "Hide values" or "Collapse all" => "ChevronsUp",
        _ when header.StartsWith("New ") || header.StartsWith("Save as") => "PlusIcon",
        _ when header.StartsWith("Delete") => "TrashIcon",
        _ when header.StartsWith("Edit") || header.StartsWith("Rename") => "EditIcon",
        _ when header.StartsWith("Hide items") => "EyeIcon",
        _ when header.Contains("ule") => "RuleIcon",
        _ => null,
    };

    public static TagGlyph AttributeGlyph(string icon)
    {
        var g = new TagGlyph { Icon = icon, Width = 16, Height = 16 };
        g[!TagGlyph.FillProperty] = g.GetResourceObservable("TextFillColorSecondaryBrush").ToBinding();
        return g;
    }

    private ContextMenu TagRowMenu(TagViewModel t)
    {
        var m = new ContextMenu();
        m.Items.Add(Item("Open in new tab", () => Vm.NewTab(new ViewModels.Location([t.Id], TagMatch.All))));
        m.Items.Add(Item("Open in new window", () => App.OpenWindow(new WindowViewModel(start: new ViewModels.Location([t.Id], TagMatch.All)))));
        m.Items.Add(SaveAsOrbitItem(t, t.IsSelected));
        m.Items.Add(Item("Hide items with this value", () => Vm.ExcludeTag(t), tip: OperatingSystem.IsMacOS() ? "Option+click" : "Alt+click"));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Edit name and color…", async () => await TagDialog.EditValue(this, t.Tag)));
        m.Items.Add(ColorMenu(t.Color, hex => { App.Tags.SetTagColor(t.Id, hex); TagCatalog.AfterOwnWrite(); }));

        // Attribute: move the value to another one.
        var move = new MenuItem { Header = "Attribute" };
        foreach (var a in TagCatalog.Attributes)
        {
            var id = a.Id;
            var mi = new MenuItem { Header = a.Name, ToggleType = MenuItemToggleType.CheckBox, IsChecked = t.AttributeId == a.Id, Icon = AttributeGlyph(a.Icon) };
            mi.Click += async (_, _) => await MoveTagTo(t, id);
            move.Items.Add(mi);
        }
        move.Items.Add(new Separator());
        move.Items.Add(Item("New attribute…", async () =>
        {
            if (await TagDialog.CreateAttribute(this, initialValueName: t.Name) is { } a) await MoveTagTo(t, a.Id);
        }));
        m.Items.Add(move);
        if (App.Tags.ColonTags().Count > 0) m.Items.Add(Item("Turn \"Key: Value\" values into attributes…", ConvertColonTags));

        m.Items.Add(new Separator());
        m.Items.Add(Item("Delete value…", async () =>
        {
            var text = t.Count == 0 ? "" : $"It will be removed from {t.Count} item{(t.Count == 1 ? "" : "s")}. The files themselves are not touched. This can't be undone.";
            if (!await MessageWindow.Confirm(this, "Delete value", $"Delete \"{t.FullName}\"?", text, "Delete", destructive: true)) return;
            App.Tags.DeleteTag(t.Id);
            TagCatalog.AfterOwnWrite();
        }));
        return m;
    }

    private ContextMenu AttributeRowMenu(AttributeViewModel a)
    {
        var m = new ContextMenu();
        m.Items.Add(Item("Open in new tab", () => Vm.NewTab(Vm.LocationOf(a))));
        m.Items.Add(SaveAsOrbitItem(a, a.IsSelected));
        m.Items.Add(Item(a.IsExpanded ? "Hide values" : "Show values", () => WindowViewModel.ToggleAttribute(a)));
        m.Items.Add(new Separator());
        m.Items.Add(Item("New value…", async () => await TagDialog.CreateValue(this, a.Id)));
        m.Items.Add(Item("Edit attribute…", async () => await TagDialog.EditAttribute(this, a.Attribute)));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Delete attribute…", async () =>
        {
            var values = App.Tags.GetValues(a.Id);
            var text = values.Count == 0 ? ""
                : $"Its {values.Count} value{(values.Count == 1 ? "" : "s")} ({string.Join(", ", values.Take(5).Select(v => v.Name))}{(values.Count > 5 ? ", …" : "")}) "
                  + "will be removed from every item. The files themselves are not touched. This can't be undone.\n\n"
                  + "To keep a value, move it to another attribute first (right-click it → Attribute).";
            if (!await MessageWindow.Confirm(this, "Delete attribute", $"Delete the attribute \"{a.Name}\"?", text, "Delete", destructive: true)) return;
            App.Tags.DeleteAttribute(a.Id);
            TagCatalog.AfterOwnWrite();
        }));
        return m;
    }

    /// <summary>Lists the values named "Key: Value" (old plain tags, now in Tags) and, if you agree, makes each a value of the attribute Key.</summary>
    private async void ConvertColonTags()
    {
        var todo = App.Tags.ColonTags();
        if (todo.Count == 0) return;
        var lines = todo.GroupBy(x => x.Attribute, StringComparer.OrdinalIgnoreCase)
            .Select(g => $"  {g.First().Attribute}: {string.Join(", ", g.Select(x => x.Value))}").Take(15).ToList();
        if (todo.Select(x => x.Attribute).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 15) lines.Add("  …");
        var text = $"{string.Join("\n", lines)}\n\nEach keeps its files and color; the values of an attribute share its icon. The database is backed up first (tags.db.before-convert).";
        if (!await MessageWindow.Confirm(this, "Turn values into attributes", $"Turn {todo.Count} value{(todo.Count == 1 ? "" : "s")} named \"Key: Value\" into attributes?", text, "Convert")) return;
        try { App.Tags.ConvertColonTags(); }
        catch (Exception ex) { await MessageWindow.Show(this, "Attributes", ex.Message); }
        TagCatalog.AfterOwnWrite();
    }
}
