using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views;

/// <summary>A group's heading in both list views: the value's icon in its color, its name, how many, and a line. A group of groups is larger, in the accent color.</summary>
public sealed class GroupHeading : UserControl
{
    public static readonly StyledProperty<object?> KeyProperty = AvaloniaProperty.Register<GroupHeading, object?>(nameof(Key));
    public static readonly StyledProperty<int> CountProperty = AvaloniaProperty.Register<GroupHeading, int>(nameof(Count));

    public object? Key { get => GetValue(KeyProperty); set => SetValue(KeyProperty, value); }
    public int Count { get => GetValue(CountProperty); set => SetValue(CountProperty, value); }

    /// <summary>In the icon view, which spaces its headings differently.</summary>
    public bool InIcons { get; set; }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == KeyProperty || change.Property == CountProperty) Build();
    }

    private void Build()
    {
        if (Key is not GroupKey k) { Content = null; return; }
        var name = new TextBlock { Text = k.Name, FontWeight = FontWeight.SemiBold, FontSize = k.IsOuter ? 15 : 13, VerticalAlignment = VerticalAlignment.Center };
        if (k.IsOuter) name[!TextBlock.ForegroundProperty] = name.GetResourceObservable("AccentTextFillColorPrimaryBrush").ToBinding();
        var count = new TextBlock { Text = $" ({Count:N0})", FontSize = 13, Classes = { "tertiary" }, VerticalAlignment = VerticalAlignment.Center, [Grid.ColumnProperty] = 2 };
        var line = new Border { Height = 1, Margin = new Thickness(10, 1, 12, 0), VerticalAlignment = VerticalAlignment.Center, [Grid.ColumnProperty] = 3 };
        line[!Border.BackgroundProperty] = line.GetResourceObservable("DividerStrokeColorDefaultBrush").ToBinding();
        Grid.SetColumn(name, 1);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto,*"), Children = { name, count, line } };
        if (k.HasIcon) row.Children.Add(new TagGlyph { Icon = k.Icon, Fill = k.Brush, Width = 14, Height = 14, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
        // As the WPF app's group headers; the details list starts 2 px in.
        row.Margin = InIcons ? k.IsOuter ? new Thickness(2, 14, 0, 2) : new Thickness(4, 8, 0, 6)
            : k.IsOuter ? new Thickness(6, 16, 0, 2) : new Thickness(8, 10, 0, 4);
        Content = row;
    }
}
