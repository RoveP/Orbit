using System.Text.Json;
using System.Text.Json.Serialization;
using Orbit.Core;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Services;

/// <summary>
/// A folder's view. <paramref name="SortAttribute"/>: the attribute for Sort by an attribute. <paramref name="GroupAttributes"/>: the
/// attributes grouped by, outermost first (<paramref name="GroupAttribute"/> is the first of them, as earlier versions stored it).
/// </summary>
public sealed record FolderView(int IconSize, SortColumn Sort, bool Descending, SortColumn? ThenBy, bool ThenDescending, GroupBy Group,
    long? GroupAttribute = null, long? SortAttribute = null, long[]? GroupAttributes = null)
{
    public static readonly FolderView Default = new(0, SortColumn.Name, false, null, false, GroupBy.None);
}

public sealed class PaneSession
{
    public List<string> Tabs { get; set; } = [];
    public int Selected { get; set; }
}

public sealed class WindowSession
{
    /// <summary>Top-left corner in screen pixels; null lets the OS place the window.</summary>
    public int? X { get; set; }
    public int? Y { get; set; }
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 780;
    public bool Maximized { get; set; }
    public int ActivePane { get; set; }
    public List<PaneSession> Panes { get; set; } = [];
}

/// <summary>
/// The desktop app's own settings: open windows (tabs, panes, size and position) and the per-folder views.
/// Stored as desktop-settings.json next to the tag database's default folder, apart from the WPF app's settings.json.
/// ORBIT_DESKTOP_SETTINGS points it at another file (for testing).
/// </summary>
public sealed class DesktopSettings
{
    public List<WindowSession> Windows { get; set; } = [];
    /// <summary>Remembered views, keyed by <see cref="Location.ViewKey"/>.</summary>
    public Dictionary<string, FolderView> FolderViews { get; set; } = [];
    /// <summary>The view of folders that have none of their own ("Use this view for all folders").</summary>
    public FolderView? DefaultView { get; set; }
    /// <summary>The icon size Cmd+1 switches to: the last one used.</summary>
    public int LastIconSize { get; set; } = 128;
    public bool PlacesExpanded { get; set; } = true;
    public bool TagsExpanded { get; set; } = true;
    public bool QuickAccessExpanded { get; set; } = true;
    public bool CloudExpanded { get; set; } = true;
    public bool DrivesExpanded { get; set; } = true;
    /// <summary>The sidebar's width (its right edge drags).</summary>
    public double SidebarWidth { get; set; } = 250;
    /// <summary>List files whose name starts with a dot, and other hidden ones.</summary>
    public bool ShowHidden { get; set; }
    /// <summary>Folders pinned to Quick access (the sidebar's places and the Home page), in order.</summary>
    public List<string> Pinned { get; set; } = [];
    /// <summary>When the folder rules last looked at what arrived (UTC); the next start catches up from here.</summary>
    public DateTime? RulesCheckedAt { get; set; }
    /// <summary>Order of values in the sidebar (drag to reorder), within their attribute; ones not listed come after, by name.</summary>
    public List<long> TagOrder { get; set; } = [];
    /// <summary>Order of attributes in the sidebar (drag to reorder); ones not listed come after, by name.</summary>
    public List<long> AttributeOrder { get; set; } = [];
    /// <summary>Attributes folded shut in the sidebar.</summary>
    public List<long> CollapsedAttributes { get; set; } = [];
    /// <summary>Details list: every value in one Attributes column, instead of a column per attribute.</summary>
    public bool TagsInOneColumn { get; set; }
    /// <summary>The preview pane beside the list (Option+P / Alt+P), and its width.</summary>
    public bool ShowPreview { get; set; } = true;
    public double PreviewWidth { get; set; } = 340;
    /// <summary>Files opened from Orbit, newest first, where the system doesn't keep such a list (see <see cref="Services.RecentFiles"/>).</summary>
    public List<RecentFiles.Recent> RecentFiles { get; set; } = [];
    /// <summary>The order was taken over from the WPF app's settings (done once).</summary>
    public bool OrderImported { get; set; }

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string FilePath => Environment.GetEnvironmentVariable("ORBIT_DESKTOP_SETTINGS") is { Length: > 0 } p
        ? p
        : Path.Combine(AppPaths.DataFolder, "desktop-settings.json");

    public static DesktopSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<DesktopSettings>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch { /* a broken file: start fresh */ }
        return new();
    }

    public void Save()
    {
        try
        {
            if (FolderViews.Count > 5000)
                foreach (var k in FolderViews.Keys.Take(1000).ToList()) FolderViews.Remove(k);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            // Write a temp file and swap it in, so a crash mid-write can't leave half a file.
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { /* best effort */ }
    }

    public FolderView ViewFor(Location loc) =>
        FolderViews.TryGetValue(loc.ViewKey, out var v) ? v : DefaultView ?? FolderView.Default;

    public void Remember(Location loc, FolderView v)
    {
        FolderViews[loc.ViewKey] = v;
        if (v.IconSize > 0) LastIconSize = v.IconSize;
    }

    /// <summary>Makes this view the default and forgets the per-folder ones.</summary>
    public void UseEverywhere(FolderView v)
    {
        DefaultView = v;
        FolderViews.Clear();
        if (v.IconSize > 0) LastIconSize = v.IconSize;
    }
}
