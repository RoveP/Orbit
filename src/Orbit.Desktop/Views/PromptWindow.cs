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
        Title = title;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        // A plain Window has no background in Avalonia's Fluent theme (black in dark mode): use the app's own surface color.
        this[!BackgroundProperty] = this.GetResourceObservable("OrbitChromeBrush").ToBinding();

        _box = new TextBox { Text = text };
        var ok = new Button { Content = okText, IsDefault = true, Classes = { "accent" }, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => Close(_box.Text?.Trim());
        cancel.Click += (_, _) => Close(null);

        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(_box);
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
            Children = { cancel, ok },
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
