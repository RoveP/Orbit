using System.Text.Json;
using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>How a list is sorted. Attribute sorts by the values of one attribute. Same numbers as the WPF app's, so settings carry over.</summary>
public enum SortColumn { Name, Tags, Modified, Type, Size, Location, Attribute }

/// <summary>How a list is grouped. Attribute groups by the values of one attribute.</summary>
public enum GroupBy { None, Name, Type, Modified, Size, Tags, Location, Attribute }

/// <summary>A remembered view. Grouping by attributes nests one level per entry of <see cref="GroupAttributes"/>.</summary>
public sealed record FolderView(int IconSize, SortColumn Sort, bool Descending, SortColumn? ThenBy, bool ThenDescending, GroupBy Group,
    long? GroupAttribute = null, long? SortAttribute = null, long[]? GroupAttributes = null);

/// <summary>
/// Orbit's settings: settings.json in Orbit's data folder (ORBIT_SETTINGS overrides it, for tests). The same file and
/// format as the WPF app, so switching keeps the sidebar order, pins, session and views.
/// </summary>
public sealed class AppSettings
{
    public bool DualPane { get; set; }
    public bool ShowHidden { get; set; }
    public bool BackgroundHintShown { get; set; }
    public double SidebarWidth { get; set; } = 250;
    public List<string> Pinned { get; set; } = [];
    /// <summary>Orbits as earlier versions kept them; read only to move them into the tag database.</summary>
    public List<OrbitDef> Orbits { get; set; } = [];
    /// <summary>Rules as earlier versions kept them (they live in the tag database now).</summary>
    public List<RuleDef> Rules { get; set; } = [];
    /// <summary>When the rules last looked at their folders; at start they catch up on what arrived after it.</summary>
    public DateTime? RulesCheckedAt { get; set; }
    public bool OrbitsExpanded { get; set; } = true;
    public bool PlacesExpanded { get; set; } = true;
    public List<long> TagOrder { get; set; } = [];
    public List<long> AttributeOrder { get; set; } = [];
    public List<long> CollapsedAttributes { get; set; } = [];
    public bool TagsInOneColumn { get; set; }
    public bool QuickAccessExpanded { get; set; } = true;
    public bool CloudExpanded { get; set; } = true;
    public bool DrivesExpanded { get; set; } = true;
    public bool TagsExpanded { get; set; } = true;
    /// <summary>Open tabs per pane, as serialized locations.</summary>
    public List<List<string>> PaneTabs { get; set; } = [];
    public List<int> PaneSelectedTab { get; set; } = [];
    public double Left { get; set; } = double.NaN;
    public double Top { get; set; } = double.NaN;
    public double Width { get; set; } = 1280;
    public double Height { get; set; } = 780;
    public bool Maximized { get; set; }
    public bool ShowPreview { get; set; } = true;
    public double PreviewWidth { get; set; } = 380;
    public bool PreviewOnByDefault { get; set; } = true;
    /// <summary>View for new tabs: 0 = details, otherwise the icon size of the last icon view picked.</summary>
    public int IconSize { get; set; }
    /// <summary>View, sort and grouping remembered per folder (and per tag view / archive).</summary>
    public Dictionary<string, FolderView> FolderViews { get; set; } = [];
    public FolderView? DefaultView { get; set; }
    /// <summary>Recently opened files (newest first), for the Home page. Kept here on every system.</summary>
    public List<string> RecentFiles { get; set; } = [];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };

    public static string FilePath => Environment.GetEnvironmentVariable("ORBIT_SETTINGS") is { Length: > 0 } test ? test
        : Path.Combine(AppPaths.DataFolder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) is { } s)
            {
                if (!s.PreviewOnByDefault) { s.ShowPreview = true; s.PreviewOnByDefault = true; }
                return s;
            }
        }
        catch { /* corrupt settings: start fresh */ }
        return Defaults();
    }

    public static AppSettings Defaults()
    {
        var s = new AppSettings();
        foreach (var p in Places.Folders().Where(p => p.Icon != "home")) s.Pinned.Add(p.Path);
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { /* best effort */ }
    }
}
