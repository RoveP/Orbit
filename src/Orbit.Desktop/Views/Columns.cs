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

/// <summary>An attribute's column: its values on each row.</summary>
public sealed record AttributeColumn(long Id, string Name, TagIcon? Icon);

/// <summary>
/// The widths of the details view's columns, shared by the header and every row, so dragging a header edge resizes the
/// column in all rows at once. Fixed widths, as the first Orbit had them: a narrow window scrolls sideways.
/// </summary>
public sealed class ColumnLayout : ObservableObject
{
    private readonly Dictionary<Column, double> _widths = new()
    {
        [Column.Name] = 320, [Column.Location] = 260, [Column.Modified] = 150, [Column.Type] = 140, [Column.Size] = 150,
    };
    private readonly Dictionary<long, double> _attributeWidths = [];
    private bool _showLocation;
    private IReadOnlyList<AttributeColumn> _attributes = [];

    public const double MinName = 160, MinWidth = 50, AttributeWidth = 130;

    /// <summary>
    /// A column's width. Values is the attributes' columns together (one per attribute shown), or nothing when no item
    /// has a value.
    /// </summary>
    public double this[Column c]
    {
        get => c switch
        {
            Column.Location when !_showLocation => 0,
            Column.Values => _attributes.Sum(a => WidthOf(a.Id)),
            _ => _widths.GetValueOrDefault(c),
        };
        set
        {
            if (c == Column.Values) return;
            _widths[c] = Math.Max(MinWidth, value);
            OnPropertyChanged("Item[]");
        }
    }

    /// <summary>The attributes with a column, in sidebar order: those an item in the list has a value of.</summary>
    public IReadOnlyList<AttributeColumn> Attributes
    {
        get => _attributes;
        set
        {
            if (_attributes.SequenceEqual(value)) return;
            _attributes = value;
            OnPropertyChanged();
            OnPropertyChanged("Item[]");
        }
    }

    public double WidthOf(long attribute) => _attributeWidths.GetValueOrDefault(attribute, AttributeWidth);

    public void SetWidthOf(long attribute, double width)
    {
        _attributeWidths[attribute] = Math.Max(MinWidth, width);
        OnPropertyChanged("Item[]");
    }

    /// <summary>Each attribute column's left edge (inside the Values column) and width.</summary>
    public IEnumerable<(AttributeColumn Attribute, double X, double Width)> ArrangeAttributes(double total)
    {
        var x = 0.0;
        foreach (var a in _attributes)
        {
            var w = WidthOf(a.Id);
            yield return (a, x, w);
            x += w;
        }
    }

    /// <summary>The Location column: shown in views that gather items from many folders.</summary>
    public bool ShowLocation
    {
        get => _showLocation;
        set { if (Set(ref _showLocation, value)) OnPropertyChanged("Item[]"); }
    }

    /// <summary>Each column's left edge and width.</summary>
    public IEnumerable<(Column Column, double X, double Width)> Arrange(double total = 0)
    {
        var x = 0.0;
        foreach (var c in Enum.GetValues<Column>())
        {
            var w = this[c];
            yield return (c, x, w);
            x += w;
        }
    }

    /// <summary>All the columns together.</summary>
    public double Total => Enum.GetValues<Column>().Sum(c => this[c]);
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

    /// <summary>Room left and right of each cell's content (a row's cells: 6, as WPF's GridView had).</summary>
    public static readonly StyledProperty<double> CellPaddingProperty = AvaloniaProperty.Register<ColumnsPanel, double>(nameof(CellPadding));
    public double CellPadding { get => GetValue(CellPaddingProperty); set => SetValue(CellPaddingProperty, value); }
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

    private IEnumerable<(Control Child, double X, double Width)> Cells()
    {
        var layout = GetLayout(this) ?? new ColumnLayout();
        var columns = layout.Arrange().ToDictionary(c => c.Column);
        var pad = CellPadding;
        foreach (var child in Children)
        {
            var column = GetColumn(child);
            var (_, x, w) = columns[column];
            // The attributes' cells pad each attribute's column themselves
            if (column == Column.Values || w <= 0) yield return (child, x, w);
            else yield return (child, x + pad, Math.Max(0, w - 2 * pad));
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = 0.0;
        foreach (var (child, _, w) in Cells())
        {
            child.Measure(new Size(w, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }
        return new Size((GetLayout(this) ?? new ColumnLayout()).Total, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (child, x, w) in Cells())
            child.Arrange(new Rect(x, 0, w, finalSize.Height));
        return finalSize;
    }
}

/// <summary>The details view's header: click a column to sort by it (again to flip), drag its right edge to resize it.</summary>
public sealed class ColumnHeader : ColumnsPanel
{
    private static readonly (Column Column, string Title, SortColumn Sort)[] Defs =
    [
        (Column.Name, "Name", SortColumn.Name),
        (Column.Values, "Attributes", SortColumn.Tags),
        (Column.Location, "Location", SortColumn.Location),
        (Column.Modified, "Date modified", SortColumn.Modified),
        (Column.Type, "Type", SortColumn.Type),
        (Column.Size, "Size", SortColumn.Size),
    ];

    private TabViewModel? _tab;

    /// <summary>A column's right edge: drag it to resize the column. A short line marks it.</summary>
    internal static Thumb Gripper() => new()
    {
        Width = 8,
        HorizontalAlignment = HorizontalAlignment.Right,
        Margin = new Thickness(0, 0, -4, 0),
        Cursor = new Cursor(StandardCursorType.SizeWestEast),
        Template = new FuncControlTemplate<Thumb>((_, _) => new Border
        {
            Background = Brushes.Transparent,
            Child = new Border
            {
                Width = 1, Height = 14,
                [!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("OrbitDividerBrush"),
            },
        }),
    };

    public ColumnHeader()
    {
        foreach (var (column, title, sort) in Defs)
        {
            if (column == Column.Values)
            {
                var attributes = new AttributeHeaders(this);
                SetColumn(attributes, Column.Values);
                Children.Add(attributes);
                continue;
            }
            var button = new Button
            {
                Content = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                Classes = { "header" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            button.Click += (_, _) => _tab?.SortBy(sort);
            var thumb = Gripper();
            thumb.DragDelta += (_, e) => { if (GetLayout(this) is { } layout) layout[column] += e.Vector.X; };
            var cell = new Panel { Children = { button, thumb } };
            SetColumn(cell, column);
            Children.Add(cell);
        }
    }

    /// <summary>The tab whose sort the header shows and changes.</summary>
    public TabViewModel? Tab
    {
        get => _tab;
        set => _tab = value;
    }
}

/// <summary>The attributes' headers: icon and name, click to sort by the attribute, drag the right edge to resize.</summary>
internal sealed class AttributeHeaders : Panel
{
    private readonly ColumnHeader _header;
    private ColumnLayout? _layout;
    private readonly List<(AttributeColumn Attribute, Control Cell)> _cells = [];

    public AttributeHeaders(ColumnHeader header) => _header = header;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _layout = ColumnsPanel.GetLayout(this);
        if (_layout != null) _layout.PropertyChanged += OnLayoutChanged;
        Rebuild();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_layout != null) _layout.PropertyChanged -= OnLayoutChanged;
        _layout = null;
    }

    private void OnLayoutChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ColumnLayout.Attributes)) Rebuild();
        else InvalidateArrange();
    }

    private void Rebuild()
    {
        Children.Clear();
        _cells.Clear();
        foreach (var a in _layout?.Attributes ?? [])
        {
            var label = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    new TagGlyph { Icon = a.Icon, Width = 13, Height = 13, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
                                   [!TagGlyph.BrushProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("OrbitSubtleTextBrush") },
                    new TextBlock { Text = a.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                },
            };
            var button = new Button { Content = label, Classes = { "header" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            ToolTip.SetTip(button, $"{a.Name}: its values. Click to sort.");
            var id = a.Id;
            button.Click += (_, _) => _header.Tab?.SortBy(SortColumn.Attribute, id);
            var thumb = ColumnHeader.Gripper();
            thumb.DragDelta += (_, e) => _layout?.SetWidthOf(id, _layout.WidthOf(id) + e.Vector.X);
            var cell = new Panel { Children = { button, thumb } };
            Children.Add(cell);
            _cells.Add((a, cell));
        }
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = 0.0;
        foreach (var (a, x, w) in Layout(availableSize.Width))
        {
            var cell = _cells.First(c => c.Attribute == a).Cell;
            cell.Measure(new Size(w, availableSize.Height));
            height = Math.Max(height, cell.DesiredSize.Height);
        }
        return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (a, x, w) in Layout(finalSize.Width))
            _cells.First(c => c.Attribute == a).Cell.Arrange(new Rect(x, 0, w, finalSize.Height));
        return finalSize;
    }

    private IEnumerable<(AttributeColumn, double, double)> Layout(double total) =>
        _layout == null || double.IsInfinity(total) ? [] : _layout.ArrangeAttributes(total).Where(c => _cells.Any(x => x.Attribute == c.Attribute)).Select(c => (c.Attribute, c.X, c.Width));
}

/// <summary>A row's values, each in its attribute's column (see <see cref="ColumnLayout.Attributes"/>).</summary>
public sealed class AttributeCells : Panel
{
    public static readonly StyledProperty<IReadOnlyList<TagChip>?> ChipsProperty =
        AvaloniaProperty.Register<AttributeCells, IReadOnlyList<TagChip>?>(nameof(Chips));

    /// <summary>How a chip looks (the window's Chip template).</summary>
    public static readonly StyledProperty<IDataTemplate?> ChipTemplateProperty =
        AvaloniaProperty.Register<AttributeCells, IDataTemplate?>(nameof(ChipTemplate));

    public IReadOnlyList<TagChip>? Chips { get => GetValue(ChipsProperty); set => SetValue(ChipsProperty, value); }
    public IDataTemplate? ChipTemplate { get => GetValue(ChipTemplateProperty); set => SetValue(ChipTemplateProperty, value); }

    private ColumnLayout? _layout;
    private readonly Dictionary<long, StackPanel> _cells = [];

    public AttributeCells() => ClipToBounds = true;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ChipsProperty || change.Property == ChipTemplateProperty) Rebuild();
        else if (change.Property == ColumnsPanel.LayoutProperty) Attach();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Attach();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_layout != null) _layout.PropertyChanged -= OnLayoutChanged;
        _layout = null;
    }

    private void Attach()
    {
        var layout = this.IsAttachedToVisualTree() ? ColumnsPanel.GetLayout(this) : null;
        if (layout == _layout) return;
        if (_layout != null) _layout.PropertyChanged -= OnLayoutChanged;
        _layout = layout;
        if (_layout != null) _layout.PropertyChanged += OnLayoutChanged;
        Rebuild();
    }

    private void OnLayoutChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ColumnLayout.Attributes)) Rebuild();
        else InvalidateMeasure();
    }

    private void Rebuild()
    {
        Children.Clear();
        _cells.Clear();
        if (_layout == null || Chips is not { Count: > 0 } chips) return;
        foreach (var a in _layout.Attributes)
        {
            var mine = chips.Where(c => c.AttributeId == a.Id).ToList();
            if (mine.Count == 0) continue;
            var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
            foreach (var chip in mine) panel.Children.Add(ChipTemplate?.Build(chip) is { } c ? WithContext(c, chip) : new TextBlock { Text = chip.Name });
            _cells[a.Id] = panel;
            Children.Add(panel);
        }
        InvalidateMeasure();
    }

    private static Control WithContext(Control c, TagChip chip)
    {
        c.DataContext = chip;
        return c;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var height = 0.0;
        foreach (var (panel, _, w) in Cells(availableSize.Width))
        {
            panel.Measure(new Size(Math.Max(0, w - 12), availableSize.Height));
            height = Math.Max(height, panel.DesiredSize.Height);
        }
        return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (panel, x, w) in Cells(finalSize.Width))
            panel.Arrange(new Rect(x + 6, 0, Math.Max(0, w - 12), finalSize.Height));
        return finalSize;
    }

    private IEnumerable<(StackPanel, double, double)> Cells(double total)
    {
        if (_layout == null || double.IsInfinity(total)) yield break;
        foreach (var (a, x, w) in _layout.ArrangeAttributes(total))
            if (_cells.TryGetValue(a.Id, out var panel)) yield return (panel, x, w);
    }
}
