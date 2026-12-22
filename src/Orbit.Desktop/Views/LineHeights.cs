using Avalonia.Data.Converters;

namespace Orbit.Desktop.Views;

public static class LineHeights
{
    /// <summary>The height of a line of Segoe UI at a font size (WPF's own line height there): 1.33 times it.</summary>
    public static readonly IValueConverter Segoe = new FuncValueConverter<double, double>(size => Math.Round(size * 1.33, 1));
}
