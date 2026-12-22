using System.Windows.Media;
using Orbit.Core;
using Orbit.ViewModels;

namespace Orbit.Services;

/// <summary>A saved, named view of attributes (Red team, UI tests). <see cref="View"/> is a serialized <see cref="TagLocation"/>.
/// <see cref="Color"/>: the color of its icon (null: <see cref="Orbits.DefaultColor"/>).</summary>
public sealed record OrbitDef(string Id, string Name, string View, string? Color = null);

/// <summary>
/// Orbits: named attribute views in their own sidebar section. Each remembers its own view, sort and grouping
/// (<see cref="TabViewModel.ViewKey"/> "o:id"), and tabs showing one follow it when it is edited.
/// </summary>
public static class Orbits
{
    public static IReadOnlyList<OrbitDef> All => App.Settings.Orbits;

    /// <summary>Every Orbit has the Orbit icon; the color is its own.</summary>
    public const string Icon = "orbit";
    public const string DefaultColor = "#8E4EC6";

    public static OrbitDef? Get(string? id) => id == null ? null : App.Settings.Orbits.FirstOrDefault(o => o.Id == id);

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
        var o = new OrbitDef(Guid.NewGuid().ToString("N")[..10], name.Trim(), Store(view), color ?? DefaultColor);
        App.Settings.Orbits.Add(o);
        AppEvents.RaiseOrbitsChanged();
        return o;
    }

    public static void Update(string id, string name, TagLocation view, string? color = null)
    {
        var list = App.Settings.Orbits;
        var i = list.FindIndex(o => o.Id == id);
        if (i < 0) return;
        list[i] = list[i] with { Name = name.Trim(), View = Store(view), Color = color ?? list[i].Color };
        AppEvents.RaiseOrbitsChanged();
    }

    public static void SetColor(string id, string color)
    {
        var list = App.Settings.Orbits;
        var i = list.FindIndex(o => o.Id == id);
        if (i < 0) return;
        list[i] = list[i] with { Color = color };
        AppEvents.RaiseOrbitsChanged();
    }

    /// <summary>The icon an Orbit shows: the Orbit icon in its color.</summary>
    public static (string Icon, Brush Brush) IconOf(OrbitDef o) => (Icon, TagBrushes.For(o.Color ?? DefaultColor));

    public static void Delete(string id)
    {
        if (App.Settings.Orbits.RemoveAll(o => o.Id == id) == 0) return;
        App.Settings.FolderViews.Remove("o:" + id);
        AppEvents.RaiseOrbitsChanged();
    }

    /// <summary>Moves an Orbit up or down the list.</summary>
    public static void Move(string id, int delta)
    {
        var list = App.Settings.Orbits;
        var i = list.FindIndex(o => o.Id == id);
        var j = i + delta;
        if (i < 0 || j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        AppEvents.RaiseOrbitsChanged();
    }

    /// <summary>Moves an Orbit to where another one is (dragging in the sidebar).</summary>
    public static void MoveTo(string id, string targetId)
    {
        var list = App.Settings.Orbits;
        var from = list.FindIndex(o => o.Id == id);
        var to = list.FindIndex(o => o.Id == targetId);
        if (from < 0 || to < 0 || from == to) return;
        var o = list[from];
        list.RemoveAt(from);
        list.Insert(to, o);
        AppEvents.RaiseOrbitsChanged();
    }

    private static string Store(TagLocation t) => (t with { Orbit = null }).Normalized().Serialize();

    /// <summary>Attribute selections pinned to Quick access (before Orbits) become Orbits, named like their tab.</summary>
    public static void MigratePins()
    {
        var pins = App.Settings.Pinned.Where(p => p.StartsWith("tags:")).ToList();
        if (pins.Count == 0) return;
        foreach (var p in pins)
        {
            if (Location.Parse(p) is not TagLocation { IsEmpty: false } t) continue;
            var name = TabViewModel.TagTitle(t);
            for (var n = 2; NameError(name, null) != null; n++) name = $"{TabViewModel.TagTitle(t)} ({n})";
            App.Settings.Orbits.Add(new OrbitDef(Guid.NewGuid().ToString("N")[..10], name, Store(t)));
        }
        App.Settings.Pinned.RemoveAll(p => p.StartsWith("tags:"));
        App.Settings.Save();
    }
}
