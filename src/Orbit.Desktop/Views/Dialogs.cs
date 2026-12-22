using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Orbit.Core;

namespace Orbit.Desktop.Views;

/// <summary>What a name dialog gave back: the text, and the color picked (null when it shows no colors).</summary>
public sealed record PromptResult(string Text, string? Color);

/// <summary>Small dialogs: a name (with colors, for values), a yes/no question and a message. Enter is OK, Escape cancels.</summary>
public static class Dialogs
{
    public static Task<PromptResult?> PromptAsync(Window owner, string title, string label, string initial = "", string okText = "OK",
        bool colors = false, string? color = null, string? hint = null) =>
        CreatePrompt(title, label, initial, okText, colors, color, hint).ShowDialog<PromptResult?>(owner);

    public static async Task<bool> ConfirmAsync(Window owner, string title, string message, string okText, bool destructive = false) =>
        await CreateMessage(title, message, okText, "Cancel", destructive).ShowDialog<bool?>(owner) == true;

    public static Task ShowErrorAsync(Window owner, string message) =>
        CreateMessage("Orbit", message, "OK", null, false).ShowDialog<bool?>(owner);

    /// <summary>The name dialog (separate from showing it, so it can be rendered on its own).</summary>
    public static Window CreatePrompt(string title, string label, string initial, string okText, bool colors, string? color, string? hint)
    {
        var w = Shell(title);
        var box = new TextBox { Text = initial, MinWidth = 340 };
        var picked = TagPalette.Parse(color) ?? (colors ? TagPalette.Colors[0].Hex : null);
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Heading(title));
        panel.Children.Add(new TextBlock { Text = label, Opacity = 0.75 });
        panel.Children.Add(box);
        if (hint != null) panel.Children.Add(new TextBlock { Text = hint, FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap, MaxWidth = 340 });

        if (colors)
        {
            var swatches = new WrapPanel { Margin = new Thickness(0, 2, 0, 0), MaxWidth = 380 };
            var dots = new List<(string Hex, Border Ring)>();
            void Mark() { foreach (var (hex, ring) in dots) ring.BorderBrush = hex.Equals(picked, StringComparison.OrdinalIgnoreCase) ? ring.Tag as IBrush : Brushes.Transparent; }
            foreach (var (name, hex) in TagPalette.Colors)
            {
                var fill = new SolidColorBrush(Color.Parse(hex));
                // A ring in the color itself, around the dot, marks the chosen one.
                var ring = new Border
                {
                    Width = 28, Height = 28, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(2), Tag = fill,
                    Child = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = fill },
                };
                var b = new Button { Padding = new Thickness(0), Margin = new Thickness(0, 0, 4, 4), Background = Brushes.Transparent, CornerRadius = new CornerRadius(14), Content = ring };
                ToolTip.SetTip(b, name);
                b.Click += (_, _) => { picked = hex; Mark(); };
                dots.Add((hex, ring));
                swatches.Children.Add(b);
            }
            Mark();
            panel.Children.Add(new TextBlock { Text = "Color", Opacity = 0.75, Margin = new Thickness(0, 6, 0, 0) });
            panel.Children.Add(swatches);
        }

        void Ok()
        {
            if (string.IsNullOrWhiteSpace(box.Text)) return;
            w.Close(new PromptResult(box.Text.Trim(), picked));
        }
        panel.Children.Add(Buttons(okText, "Cancel", false, Ok, () => w.Close(null)));
        w.Content = new Border { Padding = new Thickness(22, 18), Child = panel };
        w.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Ok(); e.Handled = true; }
            else if (e.Key == Key.Escape) { w.Close(null); e.Handled = true; }
        };
        w.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        return w;
    }

    public static Window CreateMessage(string title, string message, string okText, string? cancelText, bool destructive)
    {
        var w = Shell(title);
        var panel = new StackPanel { Spacing = 12, MaxWidth = 380 };
        if (title != "Orbit") panel.Children.Add(Heading(title));
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(Buttons(okText, cancelText, destructive, () => w.Close(true), () => w.Close(false)));
        w.Content = new Border { Padding = new Thickness(22, 18), Child = panel };
        w.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { w.Close(true); e.Handled = true; }
            else if (e.Key == Key.Escape) { w.Close(false); e.Handled = true; }
        };
        return w;
    }

    private static Window Shell(string title)
    {
        var w = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        // Follows light and dark mode, like the text does.
        w.Bind(Window.BackgroundProperty, w.GetResourceObservable("OrbitContentBrush"));
        return w;
    }

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 17, FontWeight = FontWeight.SemiBold };

    private static StackPanel Buttons(string okText, string? cancelText, bool destructive, Action ok, Action cancel)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        if (cancelText != null)
        {
            var c = new Button { Content = cancelText, MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center };
            c.Click += (_, _) => cancel();
            row.Children.Add(c);
        }
        var o = new Button { Content = okText, MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center };
        if (destructive)
        {
            o.Background = new SolidColorBrush(Color.Parse("#D93036"));
            o.Foreground = Brushes.White;
        }
        else o.Classes.Add("accent");
        o.Click += (_, _) => ok();
        row.Children.Add(o);
        return row;
    }
}
