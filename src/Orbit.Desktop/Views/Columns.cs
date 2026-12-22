using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views;

public enum Column { Name, Values, Location, Modified, Type, Size }

/// <summary>
/// The widths of the details view's columns, shared by the header and every row, so dragging a header edge resizes the
/// column in all rows at once. Name takes what the others leave.
/// </summary>
public sealed class ColumnLayout : ObservableObject
{
    private readonly Dictionary<Column, double> _widths = new()
    {
        [Column.Values] = 230, [Column.Location] = 240, [Column.Modified] = 150, [Column.Type] = 110, [Column.Size] = 80,
    };
    private bool _showLocation;

    public const double MinName = 160, MinWidth = 50;

    public double this[Column c]
    {
        get => c == Column.Location && !_showLocation ? 0 : _widths.GetValueOrDefault(c);
        set { _widths[c] = Math.Max(MinWidth, value); OnPropertyChanged("Item[]"); }
    }

    /// <summary>The Location column: shown in views that gather items from many folders.</summary>
    public bool ShowLocation
    {
        get => _showLocation;
        set { if (Set(ref _showLocation, value)) OnPropertyChanged("Item[]"); }
    }

    /// <summary>Each column's left edge and width for a row this wide.</summary>
    public IEnumerable<(Column Column, double X, double Width)> Arrange(double total)
    {
        var others = Enum.GetValues<Column>().Where(c => c != Column.Name).ToList();
        var fixedWidth = others.Sum(c => this[c]);
        // Too narrow (a small window, the preview open): the other columns give up width in proportion, so every
        // column stays on screen, rather than the last ones being cut off.
        var scale = fixedWidth > 0 && total - fixedWidth < MinName ? Math.Max(0.4, (total - MinName) / fixedWidth) : 1;
        var x = 0.0;
        var name = Math.Max(MinName, total - fixedWidth * scale);
        foreach (var c in Enum.GetValues<Column>())
        {
            var w = c == Column.Name ? name : this[c] * scale;
            yield return (c, x, w);
            x += w;
        }
    }
}

/// <summary>
/// Lays its children out in the columns of the <see cref="ColumnLayout"/> set on it or an ancestor (the list sets it
/// once; every row inherits it). Each child says which column it is with <c>ColumnsPanel.Column</c>.
/// </summary>
public class ColumnsPanel : Panel
{
    public static readonly AttachedProperty<ColumnLayout?> LayoutProperty =
        AvaloniaProperty.RegisterAttached<ColumnsPanel, Control, ColumnLayout?>("Layout", inherits: true);

    public static readonly AttachedProperty<Column> ColumnProperty =
        AvaloniaProperty.RegisterAttached<ColumnsPanel, Control, Column>("Column");

    public static ColumnLayout? GetLayout(Control c) => c.GetValue(LayoutProperty);
    public static void SetLayout(Control c, ColumnLayout? value) => c.SetValue(LayoutProperty, value);
    public static Column GetColumn(Control c) => c.GetValue(ColumnProperty);
    public static void SetColumn(Control c, Column value) => c.SetValue(ColumnProperty, value);

    private ColumnLayout? _subscribed;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LayoutProperty) Subscribe();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Subscribe();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_subscribed != null) _subscribed.PropertyChanged -= OnLayoutChanged;
        _subscribed = null;
    }

    /// <summary>Listens to the layout while on screen (rows come and go as the list scrolls, so never longer).</summary>
    private void Subscribe()
    {
        var layout = this.IsAttachedToVisualTree() ? GetLayout(this) : null;
        if (layout != _subscribed)
        {
            if (_subscribed != null) _subscribed.PropertyChanged -= OnLayoutChanged;
            _subscribed = layout;
            if (layout != null) layout.PropertyChanged += OnLayoutChanged;
        }
        InvalidateMeasure();
    }

    private void OnLayoutChanged(object? sender, PropertyChangedEventArgs e) => InvalidateMeasure();

    private IEnumerable<(Control Child, double X, double Width)> Cells(double total)
    {
        var layout = GetLayout(this) ?? new ColumnLayout();
        var columns = layout.Arrange(total).ToDictionary(c => c.Column);
        foreach (var child in Children)
        {
            var (_, x, w) = columns[GetColumn(child)];
            yield return (child, x, w);
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var total = double.IsInfinity(availableSize.Width) ? 1000 : availableSize.Width;
        var height = 0.0;
        foreach (var (child, _, w) in Cells(total))
        {
            child.Measure(new Size(w, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size(total, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (child, x, w) in Cells(finalSize.Width))
            child.Arrange(new Rect(x, 0, w, finalSize.Height));
        return finalSize;
    }
}

/// <summary>The details view's header: click a column to sort by it (again to flip), drag its right edge to resize it.</summary>
public sealed class ColumnHeader : ColumnsPanel
{
    private static readonly (Column Column, string Title, SortColumn Sort, bool Right)[] Defs =
    [
        (Column.Name, "Name", SortColumn.Name, false),
        (Column.Values, "Attributes", SortColumn.Tags, false),
        (Column.Location, "Location", SortColumn.Location, false),
        (Column.Modified, "Date modified", SortColumn.Modified, false),
        (Column.Type, "Type", SortColumn.Type, false),
        (Column.Size, "Size", SortColumn.Size, true),
    ];

    private readonly Dictionary<Column, TextBlock> _arrows = [];
    private TabViewModel? _tab;

    public ColumnHeader()
    {
        foreach (var (column, title, sort, right) in Defs)
        {
            var arrow = new TextBlock { FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0) };
            _arrows[column] = arrow;
            var label = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
                Children = { new TextBlock { Text = title, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, arrow },
            };
            var button = new Button
            {
                Content = label,
                Classes = { "header" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = right ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            };
            button.Click += (_, _) => _tab?.SortBy(sort);
            var cell = new Panel { Children = { button } };
            if (column != Column.Size)
            {
                // Each column's right edge resizes it (Name's resizes the column after it, as Name takes the rest).
                var thumb = new Thumb
                {
                    Width = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 0, -4, 0),
                    Cursor = new Cursor(StandardCursorType.SizeWestEast),
                    Template = new FuncControlTemplate<Thumb>((_, _) => new Border { Background = Brushes.Transparent }),
                };
                thumb.DragDelta += (_, e) =>
                {
                    if (GetLayout(this) is not { } layout) return;
                    if (column == Column.Name) layout[Column.Values] -= e.Vector.X;
                    else layout[column] += e.Vector.X;
                };
                cell.Children.Add(thumb);
            }
            SetColumn(cell, column);
            Children.Add(cell);
        }
    }

    /// <summary>The tab whose sort the header shows and changes.</summary>
    public TabViewModel? Tab
    {
        get => _tab;
        set
        {
            if (_tab != null) _tab.PropertyChanged -= OnTabChanged;
            _tab = value;
            if (_tab != null) _tab.PropertyChanged += OnTabChanged;
            UpdateArrows();
        }
    }

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TabViewModel.Sort) or nameof(TabViewModel.Descending)) UpdateArrows();
    }

    private void UpdateArrows()
    {
        foreach (var (column, _, sort, _) in Defs)
            _arrows[column].Text = _tab?.Sort == sort ? (_tab.Descending ? "▼" : "▲") : "";
    }
}
