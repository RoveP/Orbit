using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Orbit.Views;

/// <summary>Shows a TextBlock's full text as a tooltip, but only when it doesn't fit and is cut off with "…".</summary>
public static class TrimmedToolTip
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(TrimmedToolTip),
        new PropertyMetadata(false, (d, e) =>
        {
            if (d is not TextBlock tb || e.NewValue is not true) return;
            tb.ToolTip = "";
            tb.ToolTipOpening += (_, args) =>
            {
                if (IsTrimmed(tb)) tb.ToolTip = tb.Text;
                else args.Handled = true;
            };
        }));

    public static bool GetEnabled(DependencyObject d) => (bool)d.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject d, bool v) => d.SetValue(EnabledProperty, v);

    public static bool IsTrimmed(TextBlock tb)
    {
        if (string.IsNullOrEmpty(tb.Text) || tb.ActualWidth <= 0) return false;
        var ft = new FormattedText(tb.Text, System.Globalization.CultureInfo.CurrentUICulture, tb.FlowDirection,
            new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, Brushes.Black,
            VisualTreeHelper.GetDpi(tb).PixelsPerDip);
        if (tb.TextWrapping == TextWrapping.NoWrap) return ft.Width > tb.ActualWidth + 0.5;
        ft.MaxTextWidth = tb.ActualWidth;
        return ft.Height > tb.ActualHeight + 0.5;
    }
}
