using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Orbit.Desktop.Views;

/// <summary>A small modal with a message and OK (and optionally Cancel): confirmations and errors.</summary>
public sealed class MessageWindow : Window
{
    private MessageWindow(string title, string heading, string text, string okText, string? cancelText, bool destructive)
    {
        DialogParts.Frame(this, title, 420);

        var ok = new Button { Content = okText, IsDefault = cancelText == null || !destructive, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add(destructive ? "danger" : "accent");
        ok.Click += (_, _) => Close(true);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        if (cancelText != null)
        {
            var cancel = new Button { Content = cancelText, IsCancel = true, IsDefault = destructive, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
            cancel.Click += (_, _) => Close(false);
            buttons.Children.Add(cancel);
        }
        Content = new StackPanel
        {
            Margin = new Thickness(20, 16, 20, 18),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = heading, FontWeight = FontWeight.SemiBold, FontSize = 15, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsVisible = text.Length > 0, Classes = { "secondary" } },
                buttons,
            },
        };
    }

    /// <summary>Asks to go ahead. True for OK. A destructive question makes Cancel the default button.</summary>
    public static async Task<bool> Confirm(Window owner, string title, string heading, string text, string okText, bool destructive = false) =>
        await new MessageWindow(title, heading, text, okText, "Cancel", destructive).ShowDialog<bool>(owner);

    public static Task Show(Window owner, string title, string text) =>
        new MessageWindow(title, title, text, "OK", null, false).ShowDialog<bool>(owner);
}
