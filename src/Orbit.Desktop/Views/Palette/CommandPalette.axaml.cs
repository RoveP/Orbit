using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views.Palette;

/// <summary>A group label in the palette's list (not selectable).</summary>
public sealed record PaletteHeaderRow(string Label);

/// <summary>An item in the palette's list; <see cref="IsSelected"/> marks the one Enter runs.</summary>
public sealed class PaletteItemRow(PaletteItem item) : ObservableObject
{
    public PaletteItem Item { get; } = item;
    public bool HasBrush => Item.IconBrush != null;

    private bool _isSelected;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}

/// <summary>
/// Ctrl+Shift+P (Cmd+Shift+P): type to find any command, view, value or folder; Enter or a click runs it, Escape or a
/// click outside closes it. An overlay over the window's content (in its <see cref="OverlayLayer"/>) rather than a window
/// of its own: it can't end up behind the window or on another screen, it needs no focus juggling on macOS, and it shows
/// in the window's screenshots.
/// </summary>
public partial class CommandPalette : UserControl
{
    // Most recently run first, across palettes in this session: ties in the ranking go to these.
    private static readonly List<string> Recent = [];
    // Enough to scroll through; more would only slow typing down.
    private const int MaxRows = 200;

    private readonly IReadOnlyList<PaletteItem> _all = [];
    private readonly ObservableCollection<object> _rows = [];
    private readonly List<PaletteItemRow> _items = [];
    private readonly TaskCompletionSource<PaletteItem?> _done = new();
    private int _selected = -1;
    private OverlayLayer? _layer;
    private IInputElement? _focusBefore;

    public CommandPalette(IReadOnlyList<PaletteItem> items)
    {
        _all = items;
        InitializeComponent();
        Results.ItemsSource = _rows;
        // Tunnel: the arrows, Enter and Escape must reach the palette before the text box uses them.
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        Filter();
    }

    /// <summary>For the XAML previewer only.</summary>
    public CommandPalette() : this([]) { }

    /// <summary>Shows the palette over <paramref name="owner"/> and waits until it closes. Returns the item run, or null.</summary>
    public static Task<PaletteItem?> ShowAsync(TopLevel owner, IReadOnlyList<PaletteItem> items, string query = "") =>
        Open(owner, items, query).Completion;

    /// <summary>Shows the palette over <paramref name="owner"/> (closing one already open there) and returns it.</summary>
    public static CommandPalette Open(TopLevel owner, IReadOnlyList<PaletteItem> items, string query = "")
    {
        var layer = OverlayLayer.GetOverlayLayer(owner) ?? throw new InvalidOperationException("The window has no overlay layer.");
        foreach (var open in layer.Children.OfType<CommandPalette>().ToList()) open.Close();
        var palette = new CommandPalette(items) { _layer = layer, _focusBefore = owner.FocusManager?.GetFocusedElement() };
        palette.Fit();
        layer.PropertyChanged += palette.OnLayerPropertyChanged;
        layer.Children.Add(palette);
        palette.QueryText = query;
        // Focus once it's in the visual tree and laid out.
        Dispatcher.UIThread.Post(() => palette.Query.Focus(), DispatcherPriority.Loaded);
        return palette;
    }

    /// <summary>Completes when the palette closes, with the item that was run (null when closed without running one).</summary>
    public Task<PaletteItem?> Completion => _done.Task;

    public bool IsOpen => _layer != null;

    /// <summary>What's typed.</summary>
    public string QueryText
    {
        get => Query.Text ?? "";
        set => Query.Text = value;
    }

    /// <summary>The text box, for typing into it from tests.</summary>
    public TextBox QueryBox => Query;

    /// <summary>The items listed now, in list order (grouped, best group first).</summary>
    public IReadOnlyList<PaletteItem> Shown => _items.Select(r => r.Item).ToList();

    /// <summary>The item Enter runs.</summary>
    public PaletteItem? SelectedItem => _selected >= 0 ? _items[_selected].Item : null;

    // The overlay layer places children at their own size: keep the palette as big as the window, for the scrim.
    private void Fit()
    {
        if (_layer == null) return;
        Width = _layer.Bounds.Width;
        Height = _layer.Bounds.Height;
    }

    private void OnLayerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == BoundsProperty) Fit();
    }

    private void OnQueryChanged(object? sender, TextChangedEventArgs e) => Filter();

    /// <summary>
    /// Lists the matches under their group labels. Groups come in the order of their best match, so the best match of all
    /// is the first row and selected. With nothing typed, the last few items run come first, under Recent, so running
    /// one again is Enter; the rest follow in the order given.
    /// </summary>
    private void Filter()
    {
        _rows.Clear();
        _items.Clear();
        IEnumerable<IGrouping<string, PaletteItem>> groups;
        if (QueryText.Trim().Length == 0)
        {
            var recent = Recent.Select(t => _all.FirstOrDefault(i => i.Title == t)).OfType<PaletteItem>().Take(5).ToList();
            groups = recent.GroupBy(_ => PaletteGroups.Recent)
                .Concat(_all.Except(recent).Take(MaxRows).GroupBy(i => i.Group ?? ""));
        }
        else groups = PaletteMatcher.Rank(_all, QueryText, Recent).Take(MaxRows).GroupBy(i => i.Group ?? "");
        foreach (var group in groups)
        {
            if (group.Key.Length > 0) _rows.Add(new PaletteHeaderRow(group.Key.ToUpperInvariant()));
            foreach (var item in group)
            {
                var row = new PaletteItemRow(item);
                _rows.Add(row);
                _items.Add(row);
            }
        }
        _selected = -1;
        Select(_items.Count > 0 ? 0 : -1);
        Empty.IsVisible = _items.Count == 0;
        Scroller.IsVisible = _items.Count > 0;
    }

    private void Select(int index)
    {
        if (_selected >= 0 && _selected < _items.Count) _items[_selected].IsSelected = false;
        _selected = index;
        if (index < 0) return;
        _items[index].IsSelected = true;
        // The first item: scroll its group label into view too.
        if (index == 0) Scroller.Offset = default;
        else Results.ContainerFromItem(_items[index])?.BringIntoView();
    }

    private void Move(int by, bool wrap)
    {
        var n = _items.Count;
        if (n == 0) return;
        Select(wrap ? ((_selected + by) % n + n) % n : Math.Clamp(_selected + by, 0, n - 1));
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Down: Move(1, wrap: true); break;
            case Key.Up: Move(-1, wrap: true); break;
            case Key.PageDown: Move(8, wrap: false); break;
            case Key.PageUp: Move(-8, wrap: false); break;
            case Key.Enter: RunSelected(); break;
            default: return;
        }
        e.Handled = true;
    }

    // Keys the text box didn't use stop here: the window's shortcuts must not act behind the palette.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        e.Handled = true;
    }

    private void OnRowReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || sender is not Control { DataContext: PaletteItemRow row }) return;
        Select(_items.IndexOf(row));
        RunSelected();
        e.Handled = true;
    }

    private void OnScrimPressed(object? sender, PointerPressedEventArgs e)
    {
        Close();
        e.Handled = true;
    }

    /// <summary>Runs the selected item, after closing, so focus and any dialog it opens land on the window.</summary>
    public void RunSelected()
    {
        if (SelectedItem is not { } item) return;
        Recent.Remove(item.Title);
        Recent.Insert(0, item.Title);
        Close(item);
        Dispatcher.UIThread.Post(async () => await item.Run(), DispatcherPriority.Input);
    }

    /// <summary>Closes without running anything.</summary>
    public void Close() => Close(null);

    private void Close(PaletteItem? ran)
    {
        if (_layer is not { } layer) return;
        _layer = null;
        layer.PropertyChanged -= OnLayerPropertyChanged;
        layer.Children.Remove(this);
        _focusBefore?.Focus();
        _done.TrySetResult(ran);
    }
}
