using Avalonia.Media;
using Orbit.Core;
using Orbit.Desktop.ViewModels;
using Location = Orbit.Desktop.ViewModels.Location;

namespace Orbit.Desktop.Services;

/// <summary>
/// Orbits: named attribute views in their own sidebar section, as in the WPF app. Each remembers its own view, sort and grouping,
/// and tabs showing one follow it when it is edited. They are kept in the tag database (orbitx and AI agents can make them too);
/// this is a cached copy.
/// </summary>
public static class Orbits
{
    /// <summary>Every Orbit has the Orbit icon; the color is its own.</summary>
    public const string Icon = "orbit";
    public const string DefaultColor = "#8E4EC6";

    private static List<OrbitDef>? _cache;

    public static IReadOnlyList<OrbitDef> All => _cache ??= App.Tags.GetOrbits();

    /// <summary>Raised on the UI thread: Orbits were made, edited, reordered or deleted (here, or with orbitx).</summary>
    public static event Action? Changed;

    /// <summary>Follows changes made elsewhere. Called once, before any window opens.</summary>
    public static void Start() => TagCatalog.Changed += Reload;

    private static void Reload()
    {
        var before = _cache;
        _cache = null;
        if (before == null || !before.SequenceEqual(All)) Changed?.Invoke();
    }

    private static void Saved()
    {
        App.Tags.CheckExternalChange(); // our own write: don't report it as someone else's
        _cache = null;
        App.Settings.Save();
        Changed?.Invoke();
    }

    public static OrbitDef? Get(string? id) => id == null ? null : All.FirstOrDefault(o => o.Id == id);

    public static IBrush BrushOf(OrbitDef o) => TagLook.Brush(o.Color ?? DefaultColor);

    /// <summary>The Orbit's view, marked as the Orbit (so tabs show its name and remember its view). Values deleted since are left out.</summary>
    public static Location ViewOf(OrbitDef o)
    {
        var (values, match, exclude, attributes) = o.Parts();
        return new Location(values.Where(TagCatalog.Exists).ToArray(), match, exclude.Where(TagCatalog.Exists).ToArray(),
            attributes.Where(TagCatalog.AttributeExists).ToArray()).AsOrbit(o.Id);
    }

    public static Location? Resolve(string? id) => Get(id) is { } o ? ViewOf(o) : null;

    /// <summary>Why a name can't be used, or null.</summary>
    public static string? NameError(string name, string? exceptId)
    {
        name = name.Trim();
        if (name.Length == 0) return "Give it a name.";
        return All.Any(o => o.Id != exceptId && o.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase))
            ? $"There is already an Orbit called '{name}'." : null;
    }

    private static string Store(Location v) => OrbitDef.ViewOf(v.TagIds, v.Match, v.Exclude, v.AttributeIds);

    public static OrbitDef Create(string name, Location view, string? color = null)
    {
        var o = App.Tags.SaveOrbit(new OrbitDef("", name.Trim(), Store(view), color ?? DefaultColor));
        Saved();
        return o;
    }

    public static void Update(string id, string name, Location view, string? color = null)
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

    public static void Delete(string id)
    {
        if (!App.Tags.DeleteOrbit(id)) return;
        App.Settings.FolderViews.Remove("o:" + id);
        Saved();
    }

    /// <summary>Moves an Orbit up or down the list.</summary>
    public static void Move(string id, int delta)
    {
        var i = All.ToList().FindIndex(o => o.Id == id);
        if (i >= 0 && i + delta >= 0 && i + delta < All.Count) MoveTo(id, All[i + delta].Id);
    }

    /// <summary>Moves an Orbit to where another one is (dragging in the sidebar).</summary>
    public static void MoveTo(string id, string targetId)
    {
        var ids = All.Select(o => o.Id).ToList();
        var from = ids.IndexOf(id);
        var to = ids.IndexOf(targetId);
        if (from < 0 || to < 0 || from == to) return;
        ids.RemoveAt(from);
        ids.Insert(to, id);
        App.Tags.SetOrbitOrder(ids);
        Saved();
    }
}
