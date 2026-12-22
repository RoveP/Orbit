using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Orbit.Views;

public sealed class BoolToVisibility : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var b = value switch
        {
            bool x => x,
            int i => i != 0,
            string s => s.Length > 0,
            null => false,
            _ => true,
        };
        return b ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility v && (v == Visibility.Visible) ^ Invert;
}

/// <summary>
/// A group header's value: [group name, tab] → the value's icon ("icon"), its color ("brush") or whether there is one
/// ("vis"). Looks among the attributes the tab groups by, so "Red" finds Team: Red.
/// </summary>
public sealed class GroupValueConverter : IMultiValueConverter
{
    public object? Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        Orbit.Core.Tag? tag = null;
        if (values.Length > 1 && values[0] is string name && values[1] is ViewModels.TabViewModel { GroupBy: ViewModels.GroupBy.Attribute } tab)
            tag = tab.GroupAttributes.SelectMany(a => App.Tags.GetValues(a)).FirstOrDefault(t => t.Name == name);
        return parameter switch
        {
            "icon" => tag?.Icon,
            "brush" => tag != null ? ViewModels.TagBrushes.For(tag.Color) : null,
            _ => tag != null ? Visibility.Visible : Visibility.Collapsed,
        };
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
