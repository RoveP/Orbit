using System.Windows;
using System.Windows.Controls;
using Orbit.Services;
using Orbit.ViewModels;

namespace Orbit.Views;

/// <summary>A new tab: what Orbit is about (attributes, finding by them, Orbits, still a file explorer) and how to start.</summary>
public partial class WelcomePage : UserControl
{
    /// <summary>Where a button should go; the pane opens it in this tab.</summary>
    public event Action<Location>? NavigateRequested;

    public WelcomePage()
    {
        InitializeComponent();
        var purple = TagBrushes.For(Orbits.DefaultColor);
        // The app's own icon, from its biggest picture (the .ico also has small ones that would blur when scaled up).
        if (Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"))?.Stream is { } ico)
            using (ico)
                Logo.Source = System.Windows.Media.Imaging.BitmapDecoder.Create(ico, System.Windows.Media.Imaging.BitmapCreateOptions.None,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames.MaxBy(f => f.PixelWidth);
        OrbitGlyph.Fill = purple;
        AttributesGlyph.Fill = TagBrushes.For("#E5484D");
        FilterGlyph.Fill = TagBrushes.For("#FFB224");
        RulesGlyph.Fill = TagBrushes.For("#F76B15");
        AiGlyph.Fill = TagBrushes.For("#12A594");
        LocationsGlyph.Fill = TagBrushes.For("#3E63DD");
        Keys.ItemsSource = new Dictionary<string, string>
        {
            ["Ctrl+G"] = "Set attributes on the selection",
            ["Ctrl+Shift+P"] = "Command palette: everything by name",
            ["Ctrl+T"] = "New tab",
            ["Ctrl+F"] = "Search or filter",
            ["Alt+P"] = "Show or hide the preview",
            ["F2"] = "Rename",
        };
    }

    /// <summary>Copies an example request; the button says so for a moment.</summary>
    private async void CopyPrompt_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string prompt } b) return;
        try { Clipboard.SetText(prompt); } catch { return; } // the clipboard can be busy
        b.Content = "Copied";
        await Task.Delay(1500);
        b.Content = "Copy";
    }

    /// <summary>
    /// Copies the MCP server settings for AI apps, with this install's orbitx (it sits next to Orbit.exe when installed;
    /// a dev build falls back to the install location).
    /// </summary>
    private async void CopyMcp_Click(object sender, RoutedEventArgs e)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "orbitx.exe");
        if (!File.Exists(exe))
            exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Orbit", "orbitx.exe");
        var settings = new { mcpServers = new { orbit = new { command = exe, args = new[] { "mcp" } } } };
        var text = System.Text.Json.JsonSerializer.Serialize(settings, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        try { Clipboard.SetText(text); } catch { return; } // the clipboard can be busy
        CopyMcpButton.Content = "Copied";
        await Task.Delay(1500);
        CopyMcpButton.Content = "Copy MCP settings";
    }

    private void Page_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!(bool)e.NewValue) return;
        var attrs = App.Tags.GetAttributes().Count;
        var tagged = App.Tags.GetTags().Sum(t => t.Count);
        var orbits = Orbits.All.Count;
        Status.Text = attrs == 0 && orbits == 0
            ? "Start by making an attribute, then give some files its values."
            : $"You have {Plural(attrs, "attribute")} and {Plural(orbits, "Orbit")}, and have given files {Plural(tagged, "value")}.";
    }

    private static string Plural(int n, string word) => $"{n:N0} {word}{(n == 1 ? "" : "s")}";

    private void NewAttribute_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NewAttribute();
    private void NewOrbit_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.NewOrbit(null);
    private void NewRule_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } w) RuleDialog.Create(w, null);
    }

    private void Home_Click(object sender, RoutedEventArgs e) => NavigateRequested?.Invoke(new StartLocation());
}
