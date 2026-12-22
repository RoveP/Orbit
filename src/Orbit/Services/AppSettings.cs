using Orbit.Core;
using Orbit.ViewModels;
using System.Text.Json;

namespace Orbit.Services;

public sealed class AppSettings
{
    public bool DualPane { get; set; }
    public bool ShowHidden { get; set; }
    /// <summary>The "Orbit is still running" tray note has been shown once.</summary>
    public bool BackgroundHintShown { get; set; }
    public double SidebarWidth { get; set; } = 250;
    public List<string> Pinned { get; set; } = [];
    /// <summary>Orbits as earlier versions kept them; they move to the tag database at start.</summary>
    public List<OrbitDef> Orbits { get; set; } = [];
    /// <summary>Automatic rules: what arrives in a folder gets values (see <see cref="Rules"/>).</summary>
    public List<RuleDef> Rules { get; set; } = [];
    /// <summary>When the rules last looked at their folders; at start they catch up on what arrived after it.</summary>
    public DateTime? RulesCheckedAt { get; set; }
    public bool OrbitsExpanded { get; set; } = true;
    /// <summary>The Locations section (quick access, cloud, drives): the regular file explorer.</summary>
    public bool PlacesExpanded { get; set; } = true;
    public List<long> TagOrder { get; set; } = [];
    /// <summary>Order of attributes in the sidebar (drag to reorder); ones not listed come after, by name.</summary>
    public List<long> AttributeOrder { get; set; } = [];
    /// <summary>Attributes folded shut in the sidebar.</summary>
    public List<long> CollapsedAttributes { get; set; } = [];
    /// <summary>Details list: every value in one Attributes column, instead of a column per attribute.</summary>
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
    /// <summary>False only in settings saved before the preview pane was on by default (see <see cref="Load"/>).</summary>
    public bool PreviewOnByDefault { get; set; }
    /// <summary>View for new tabs: 0 = details, otherwise the icon size of the last icon view picked.</summary>
    public int IconSize { get; set; }
    /// <summary>View, sort and grouping remembered per folder (and per tag view / archive), keyed by <see cref="TabViewModel.ViewKey"/>.</summary>
    public Dictionary<string, FolderView> FolderViews { get; set; } = [];
    /// <summary>For places without a remembered view.</summary>
    public FolderView? DefaultView { get; set; }

    private static string FilePath => Environment.GetEnvironmentVariable("ORBIT_SETTINGS") is { Length: > 0 } test ? test
        : Path.Combine(Orbit.Core.AppPaths.DataFolder, "settings.json");

    public static AppSettings Load()
    {
        if (App.IsTestRun) return Defaults();
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) is { } s)
            {
                // The preview became "on by default" (selecting something previews it); switch it on once for settings
                // saved before that. Hiding it afterwards (Alt+P) is remembered as usual.
                if (!s.PreviewOnByDefault) { s.ShowPreview = true; s.PreviewOnByDefault = true; }
                return s;
            }
        }
        catch { /* corrupt settings: start fresh */ }
        return Defaults();
    }

    private static AppSettings Defaults()
    {
        var s = new AppSettings { PreviewOnByDefault = true };
        foreach (var f in new[]
                 {
                     Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments,
                     Environment.SpecialFolder.MyPictures,
                 })
            s.Pinned.Add(Environment.GetFolderPath(f));
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        if (Directory.Exists(downloads)) s.Pinned.Insert(1, downloads);
        return s;
    }

    public void Save()
    {
        if (App.IsTestRun) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { /* best effort */ }
    }
}

/// <summary>A remembered view. Grouping by attributes nests one level per entry of <see cref="GroupAttributes"/> (older settings: <see cref="GroupAttribute"/>).</summary>
public sealed record FolderView(int IconSize, SortColumn Sort, bool Descending, SortColumn? ThenBy, bool ThenDescending, GroupBy Group, long? GroupAttribute = null, long? SortAttribute = null, long[]? GroupAttributes = null);
