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
    /// Copies a prompt that has an AI assistant connect the user's AI apps to Orbit's MCP server, with this install's
    /// orbitx filled in (it sits next to Orbit.exe when installed; a dev build falls back to the install location).
    /// </summary>
    private async void CopyMcp_Click(object sender, RoutedEventArgs e)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "orbitx.exe");
        if (!File.Exists(exe))
            exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Orbit", "orbitx.exe");
        try { Clipboard.SetText(SetupPrompt(exe)); } catch { return; } // the clipboard can be busy
        CopyMcpButton.Content = "Copied";
        await Task.Delay(1500);
        CopyMcpButton.Content = "Copy setup prompt";
    }

    /// <summary>The setup prompt: the assistant it's pasted into connects itself (and nothing else) to Orbit.</summary>
    public static string SetupPrompt(string orbitx) => $$"""
        Connect yourself to Orbit, my file explorer, by adding its MCP server to your own MCP settings.

        The server is a local (stdio) MCP server: the command is "{{orbitx}}" with the argument "mcp". Name it "orbit".

        1. Check that the file exists. If it doesn't, stop and tell me to install Orbit.
        2. Work out which app you are running in and where it keeps its MCP servers, for this user on this PC.
           If you only accept remote (HTTP) MCP servers, tell me that you can't use Orbit, and stop.
        3. If "orbit" is already there, show me the entry and stop.
        4. Show me the file (or command) and the exact entry you'll add, and wait for my OK. Keep every other setting,
           and back up the file before you change it.
        5. If you can't change your own settings, tell me exactly where to add the entry and what to paste.
        6. Afterwards, tell me whether I need to restart you, and suggest a first prompt to try, such as
           "List my Orbit attributes".

        Only set up Orbit for yourself: don't change other apps' settings, my files or their tags.
        """;

    /// <summary>Asks first (the window's dialog), then hides the banner once Orbit opens folders.</summary>
    private void MakeDefault_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow w && w.OfferDefaultExplorer()) DefaultBanner.Visibility = Visibility.Collapsed;
    }

    private void Page_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!(bool)e.NewValue) return;
        DefaultBanner.Visibility = DefaultExplorer.IsDefault ? Visibility.Collapsed : Visibility.Visible;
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
