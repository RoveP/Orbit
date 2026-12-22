using System.Windows.Media;
using Orbit.Core;
using Orbit.ViewModels;

namespace Orbit.Services;

/// <summary>
/// Orbits: named attribute views in their own sidebar section. Each remembers its own view, sort and grouping
/// (<see cref="TabViewModel.ViewKey"/> "o:id"), and tabs showing one follow it when it is edited.
/// </summary>
public static class Orbits
{
    private static List<OrbitDef>? _cache;
    private static bool _watching;

    /// <summary>Kept in the tag database (orbitx and AI agents can make them too); this is a cached copy.</summary>
    public static IReadOnlyList<OrbitDef> All => _cache ??= App.Tags.GetOrbits();

    private static void Saved()
    {
        _cache = null;
        AppEvents.RaiseOrbitsChanged();
    }

    /// <summary>Orbits made or changed with orbitx show up: the tag database changed elsewhere, so look again.</summary>
    private static void Reload()
    {
        var before = _cache;
        _cache = null;
        if (before == null || !before.SequenceEqual(All)) AppEvents.RaiseOrbitsChanged();
    }

    /// <summary>Every Orbit has the Orbit icon; the color is its own.</summary>
    public const string Icon = "orbit";
    public const string DefaultColor = "#8E4EC6";

    public static OrbitDef? Get(string? id) => id == null ? null : All.FirstOrDefault(o => o.Id == id);

    /// <summary>The Orbit's view, marked as the Orbit (so tabs show its name and remember its view).</summary>
    public static TagLocation ViewOf(OrbitDef o) =>
        (Location.Parse(o.View) as TagLocation ?? new TagLocation([], TagMatch.All, [])) with { Orbit = o.Id };

    public static TagLocation? Resolve(string id) => Get(id) is { } o ? ViewOf(o) : null;

    /// <summary>Why a name can't be used, or null.</summary>
    public static string? NameError(string name, string? exceptId)
    {
        name = name.Trim();
        if (name.Length == 0) return "Give it a name.";
        return All.Any(o => o.Id != exceptId && o.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase))
            ? $"There is already an Orbit called '{name}'." : null;
    }

    public static OrbitDef Create(string name, TagLocation view, string? color = null)
    {
        var o = App.Tags.SaveOrbit(new OrbitDef("", name.Trim(), Store(view), color ?? DefaultColor));
        Saved();
        return o;
    }

    public static void Update(string id, string name, TagLocation view, string? color = null)
    {
        if (Get(id) is not { } o) return;
        App.Tags.SaveOrbit(o with { Name = name.Trim(), View = Store(view), Color = color ?? o.Color });
        Saved();
    }

    public static void SetColor(string id, string color)
    {
        if (Get(id) is not { } o) return;
        App.Tags.SaveOrbit(o with { Color = color });
        Saved();
    }

    /// <summary>The icon an Orbit shows: the Orbit icon in its color.</summary>
    public static (string Icon, Brush Brush) IconOf(OrbitDef o) => (Icon, TagBrushes.For(o.Color ?? DefaultColor));

    public static void Delete(string id)
    {
        if (!App.Tags.DeleteOrbit(id)) return;
        App.Settings.FolderViews.Remove("o:" + id);
        Saved();
    }

    /// <summary>Moves an Orbit up or down the list.</summary>
    public static void Move(string id, int delta)
    {
        var list = All.ToList();
        var i = list.FindIndex(o => o.Id == id);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        App.Tags.SetOrbitOrder(list.Select(o => o.Id).ToList());
        Saved();
    }

    /// <summary>Moves an Orbit to where another one is (dragging in the sidebar).</summary>
    public static void MoveTo(string id, string targetId)
    {
        var list = All.ToList();
        var from = list.FindIndex(o => o.Id == id);
        var to = list.FindIndex(o => o.Id == targetId);
        if (from < 0 || to < 0 || from == to) return;
        var o = list[from];
        list.RemoveAt(from);
        list.Insert(to, o);
        App.Tags.SetOrbitOrder(list.Select(x => x.Id).ToList());
        Saved();
    }

    private static string Store(TagLocation t) => (t with { Orbit = null }).Normalized().Serialize();

    /// <summary>
    /// Brings Orbits kept in settings by earlier versions into the tag database, turns attribute selections pinned to
    /// Quick access (before Orbits) into Orbits, and starts following changes made with orbitx.
    /// </summary>
    public static void MigratePins()
    {
        if (!_watching)
        {
            _watching = true;
            AppEvents.TagsChanged += Reload;
        }
        if (App.Settings.Orbits.Count > 0)
        {
            foreach (var o in App.Settings.Orbits) App.Tags.SaveOrbit(o);
            App.Settings.Orbits.Clear();
            _cache = null;
            AppEvents.RaiseOrbitsChanged(); // saves the settings too
        }
        var pins = App.Settings.Pinned.Where(p => p.StartsWith("tags:")).ToList();
        if (pins.Count == 0) return;
        foreach (var p in pins)
        {
            if (Location.Parse(p) is not TagLocation { IsEmpty: false } t) continue;
            var name = TabViewModel.TagTitle(t);
            for (var n = 2; NameError(name, null) != null; n++) name = $"{TabViewModel.TagTitle(t)} ({n})";
            App.Tags.SaveOrbit(new OrbitDef("", name, Store(t)));
            _cache = null;
        }
        App.Settings.Pinned.RemoveAll(p => p.StartsWith("tags:"));
        App.Settings.Save();
    }
}
