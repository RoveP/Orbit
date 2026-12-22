using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.Views.Pages;

/// <summary>A shortcut on the Welcome page, with the keys as the system names them.</summary>
public sealed record KeyHint(string Keys, string Text);

/// <summary>
/// A new tab: what Orbit is about (attributes, finding by them, Orbits, rules, AI, still a file explorer), how to start
/// (each step in Orbit next to a prompt for an AI assistant) and the handy keys. Its buttons run the window's commands.
/// </summary>
public partial class WelcomePage : UserControl
{
    private readonly IPageHost? _host;
    private IPageHost Host => _host ?? throw new InvalidOperationException("The page has no host.");

    public WelcomePage(IPageHost host)
    {
        _host = host;
        InitializeComponent();
        Setup();
    }

    /// <summary>For the XAML previewer only: shows the layout without counts.</summary>
    public WelcomePage()
    {
        InitializeComponent();
        Setup();
    }

    private void Setup()
    {
        // The app's own icon, decoded from its biggest picture (the .ico also has small ones that would blur when scaled up).
        try
        {
            using var ico = AssetLoader.Open(new Uri("avares://Orbit.Desktop/Assets/app.ico"));
            Logo.Source = new Bitmap(ico);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or NotSupportedException) { /* no logo */ }
        // The same colors as the WPF page: fixed value colors, not theme colors.
        OrbitGlyph.Icon = TagIcons.Find("orbit"); OrbitGlyph.Brush = HomeFormat.Brush("#8B5CF6");
        AttributesGlyph.Icon = TagIcons.Find("tag"); AttributesGlyph.Brush = HomeFormat.Brush("#E5484D");
        FilterGlyph.Icon = TagIcons.Find("star"); FilterGlyph.Brush = HomeFormat.Brush("#FFB224");
        RulesGlyph.Icon = TagIcons.Find("bolt"); RulesGlyph.Brush = HomeFormat.Brush("#F76B15");
        AiGlyph.Icon = TagIcons.Find("sparkle"); AiGlyph.Brush = HomeFormat.Brush("#12A594");
        LocationsGlyph.Icon = TagIcons.Find("folder"); LocationsGlyph.Brush = HomeFormat.Brush("#3E63DD");
        Keys.ItemsSource = new KeyHint[]
        {
            new(KeyNames.Of("Mod+G"), "Set attributes on the selection"),
            new(KeyNames.Of("Mod+Shift+P"), "Command palette: everything by name"),
            new(KeyNames.Of("Mod+T"), "New tab"),
            new(KeyNames.Of("Mod+F"), "Search or filter"),
            new(KeyNames.Of("Alt+P"), "Show or hide the preview"),
            new(OperatingSystem.IsMacOS() ? "Return" : "F2", "Rename"),
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_host != null) UpdateStatus();
    }

    /// <summary>What the user has made so far, or where to begin.</summary>
    private void UpdateStatus()
    {
        var store = Host.App.Store;
        var attrs = store.GetAttributes().Count;
        var values = store.GetTags();
        var given = values.Sum(t => t.Count);
        var orbits = store.GetOrbits().Count;
        // Every database has the attribute Tags, so "nothing made yet" means no values and no Orbits.
        Status.Text = values.Count == 0 && orbits == 0
            ? "Start by making an attribute, then give some files its values."
            : $"You have {Plural(attrs, "attribute")} and {Plural(orbits, "Orbit")}, and have given files {Plural(given, "value")}.";
    }

    private static string Plural(int n, string word) => $"{n:N0} {word}{(n == 1 ? "" : "s")}";

    private void OnCommand(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id }) Host.RunCommand(id);
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(SearchBox.Text)) return;
        Host.Search(SearchBox.Text.Trim());
        e.Handled = true;
    }

    /// <summary>Copies an example request; the button says so for a moment.</summary>
    private async void OnCopyPrompt(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: string prompt } b) await CopyAsync(b, prompt, "Copy");
    }

    private async void OnCopySetup(object? sender, RoutedEventArgs e) =>
        await CopyAsync(CopySetupButton, SetupPrompt(OrbitxPath()), "Copy setup prompt");

    private async Task CopyAsync(Button button, string text, string label)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        try { await clipboard.SetTextAsync(text); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return; } // the clipboard can be busy (another app holds it)
        button.Content = "Copied";
        await Task.Delay(1500);
        button.Content = label;
    }

    /// <summary>
    /// This install's orbitx: next to Orbit when installed; a development build falls back to where the installer puts it.
    /// </summary>
    public static string OrbitxPath()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "orbitx.exe" : "orbitx");
        if (File.Exists(exe)) return exe;
        return OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Orbit", "orbitx.exe")
            : "/Applications/Orbit.app/Contents/MacOS/orbitx";
    }

    /// <summary>The setup prompt: the assistant it's pasted into connects itself (and nothing else) to Orbit.</summary>
    public static string SetupPrompt(string orbitx) => $$"""
        Connect yourself to Orbit, my file explorer, by adding its MCP server to your own MCP settings.

        The server is a local (stdio) MCP server: the command is "{{orbitx}}" with the argument "mcp". Name it "orbit".

        1. Check that the file exists. If it doesn't, stop and tell me to install Orbit.
        2. Work out which app you are running in and where it keeps its MCP servers, for this user on this computer.
           If you only accept remote (HTTP) MCP servers, tell me that you can't use Orbit, and stop.
        3. If "orbit" is already there, show me the entry and stop.
        4. Show me the file (or command) and the exact entry you'll add, and wait for my OK. Keep every other setting,
           and back up the file before you change it.
        5. If you can't change your own settings, tell me exactly where to add the entry and what to paste.
        6. Afterwards, tell me whether I need to restart you, and suggest a first prompt to try, such as
           "List my Orbit attributes".

        Only set up Orbit for yourself: don't change other apps' settings, my files or their tags.
        """;
}
