using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Orbit.Desktop.Services;
using Location = Orbit.Desktop.ViewModels.Location;

namespace Orbit.Desktop.Views;

/// <summary>A new tab: what Orbit is about (attributes, finding by them, Orbits, still a file explorer) and how to start, by hand or with an AI assistant.</summary>
public partial class WelcomePage : UserControl
{
    /// <summary>Where a button should go; the pane opens it in this tab.</summary>
    public event Action<Location>? NavigateRequested;
    /// <summary>The window, for the dialogs.</summary>
    public event Func<MainWindow?>? WindowRequested;

    private static bool Mac => OperatingSystem.IsMacOS();

    public WelcomePage()
    {
        InitializeComponent();
        AttributesKey.Text = Mac ? "⌘G" : "Ctrl+G";
        CombineKey.Text = Mac ? "⌘" : "Ctrl";
        BrowseText.Text = $"Open folders, drives, and cloud storage from Locations. Browse in tabs, preview files, open archives, and search across your {(Mac ? "Mac" : "PC")}.";
        foreach (var (key, text) in new[]
                 {
                     (Mac ? "⌘G" : "Ctrl+G", "Set attributes on the selection"), (Mac ? "⇧⌘P" : "Ctrl+Shift+P", "Command palette: everything by name"),
                     (Mac ? "⌘T" : "Ctrl+T", "New tab"), (Mac ? "⌘F" : "Ctrl+F", "Search or filter"), (Mac ? "⌥P" : "Alt+P", "Show or hide the preview"), ("F2", "Rename"),
                 })
            Keys.Children.Add(KeyRow(key, text));

        NewAttribute.Click += (_, _) => WindowRequested?.Invoke()?.NewAttribute();
        NewOrbit.Click += (_, _) => WindowRequested?.Invoke()?.NewOrbit(null);
        NewRule.Click += (_, _) => { if (WindowRequested?.Invoke() is { } w) _ = RuleDialog.Create(w, null); };
        GoHome.Click += (_, _) => NavigateRequested?.Invoke(Location.Start);
        CopySetup.Click += (_, _) => Copy(CopySetup, SetupPrompt(OrbitxPath()));
        AddHandler(Button.ClickEvent, (_, e) => { if (e.Source is Button { Tag: string prompt } b && b.Classes.Contains("copyprompt")) Copy(b, prompt); });

        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty && IsVisible) UpdateStatus(); };
        AttachedToVisualTree += (_, _) => { TagCatalog.Changed += UpdateStatus; Orbits.Changed += UpdateStatus; UpdateStatus(); };
        DetachedFromVisualTree += (_, _) => { TagCatalog.Changed -= UpdateStatus; Orbits.Changed -= UpdateStatus; };
    }

    private static Control KeyRow(string key, string text)
    {
        var cap = new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(0, 0, 12, 0), BorderThickness = new Thickness(1, 1, 1, 2), MinWidth = 64,
            Child = new TextBlock { Text = key, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center },
        };
        cap[!Border.BackgroundProperty] = cap.GetResourceObservable("ControlFillColorDefaultBrush").ToBinding();
        cap[!Border.BorderBrushProperty] = cap.GetResourceObservable("ControlStrokeColorDefaultBrush").ToBinding();
        return new StackPanel
        {
            Orientation = Orientation.Horizontal, Width = 380, Margin = new Thickness(0, 0, 0, 10),
            Children = { cap, new TextBlock { Text = text, FontSize = 13, Classes = { "secondary" }, VerticalAlignment = VerticalAlignment.Center } },
        };
    }

    private void UpdateStatus()
    {
        if (!IsVisible) return;
        var attrs = TagCatalog.Attributes.Count;
        var tagged = App.Tags.GetTags().Sum(t => t.Count);
        var orbits = Orbits.All.Count;
        Status.Text = attrs == 0 && orbits == 0
            ? "Start by making an attribute, then give some files its values."
            : $"You have {Plural(attrs, "attribute")} and {Plural(orbits, "Orbit")}, and have given files {Plural(tagged, "value")}.";
    }

    private static string Plural(int n, string word) => $"{n:N0} {word}{(n == 1 ? "" : "s")}";

    /// <summary>Copies a text; the button says so for a moment.</summary>
    private async void Copy(Button b, string text)
    {
        if (b.Content is "Copied" || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var label = b.Content;
        try { await clipboard.SetTextAsync(text); } catch { return; } // the clipboard can be busy
        b.Content = "Copied";
        await Task.Delay(1500);
        b.Content = label;
    }

    // ---------- connecting an AI assistant ----------

    /// <summary>The command-line tool, which sits next to the app.</summary>
    public static string OrbitxPath() => Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "orbitx.exe" : "orbitx");

    /// <summary>The setup prompt: the assistant it's pasted into connects itself (and nothing else) to Orbit.</summary>
    public static string SetupPrompt(string orbitx) => $$"""
        Connect yourself to Orbit, my file explorer, by adding its MCP server to your own MCP settings.

        The server is a local (stdio) MCP server: the command is "{{orbitx}}" with the argument "mcp". Name it "orbit".

        1. Check that the file exists. If it doesn't, stop and tell me to install Orbit.
        2. Work out which app you are running in and where it keeps its MCP servers, for this user on this {{(Mac ? "Mac" : "PC")}}.{{(Mac ? $"""

           Claude Desktop: "mcpServers" in ~/Library/Application Support/Claude/claude_desktop_config.json.
           Claude Code: claude mcp add --scope user orbit -- "{orbitx}" mcp
        """ : "")}}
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
