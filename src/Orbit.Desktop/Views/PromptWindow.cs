using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Orbit.Core;

namespace Orbit.Desktop.Views;

/// <summary>A small modal that asks for a name (rename, new folder, new file).</summary>
public sealed class PromptWindow : Window
{
    private readonly TextBox _box;

    public PromptWindow(string title, string label, string text, string okText, bool selectStem = false)
    {
        DialogParts.Frame(this, title, 360);

        _box = new TextBox { Text = text };
        var ok = new Button { Content = okText, IsDefault = true, Classes = { "accent" }, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => Close(_box.Text?.Trim());
        cancel.Click += (_, _) => Close(null);

        var panel = new StackPanel { Margin = new Thickness(20, 16, 20, 18), Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = label, FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(_box);
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { ok, cancel },
        });
        Content = panel;

        Opened += (_, _) =>
        {
            _box.Focus();
            // Select the name without its extension, as Finder and Explorer do.
            var stemEnd = selectStem && Path.GetExtension(text) is { Length: > 0 } ext && ext.Length < text.Length ? text.Length - ext.Length : text.Length;
            _box.SelectionStart = 0;
            _box.SelectionEnd = stemEnd;
        };
    }

    public static async Task<string?> Ask(Window owner, string title, string label, string text, string okText, bool selectStem = false)
    {
        var r = await new PromptWindow(title, label, text, okText, selectStem).ShowDialog<string?>(owner);
        return string.IsNullOrWhiteSpace(r) ? null : r;
    }
}
