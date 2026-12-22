using System.Globalization;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views.Palette;

/// <summary>
/// The palette's items that come from the tag database and places: Orbits and attributes (Views), values (Values) and
/// folders (Folders). The window adds its own commands to these.
/// </summary>
public static class PaletteItems
{
    /// <summary>
    /// Views, values and folders. <paramref name="show"/> opens a location; <paramref name="addValue"/>, when given (there
    /// is a selection), gives the selected items a value, and each value also gets an "Add value" item.
    /// </summary>
    public static List<PaletteItem> Build(AppServices app, Action<NavLocation> show, Func<Tag, Task>? addValue = null,
        IEnumerable<(string Name, string Path)>? folders = null) =>
        [.. Views(app, show), .. Values(app, show, addValue), .. Folders(folders ?? [], show)];

    /// <summary>"Orbit: Red checkout" for each Orbit, and "Show any Team" for each attribute.</summary>
    public static IEnumerable<PaletteItem> Views(AppServices app, Action<NavLocation> show)
    {
        var store = app.Store;
        foreach (var o in store.GetOrbits())
            if (NavLocation.ParseTags(o.View) is { } nav)
                yield return new PaletteItem("Orbit: " + o.Name, null, PaletteGroups.Views, TagIcons.Find("orbit"),
                    Brush(o.Color ?? "#8B5CF6"), Run(show, nav with { OrbitId = o.Id }), ["view"]);
        foreach (var a in app.Order.Sort(store.GetAttributes()))
            yield return new PaletteItem("Show any " + a.Name, null, PaletteGroups.Views, TagIcons.Find(a.Icon), null,
                Run(show, new TagNav([], [a.Id], TagMatch.All, [])), ["attribute", "view"]);
    }

    /// <summary>"Show Team: Red" for each value, and with <paramref name="addValue"/> also "Add value Team: Red".</summary>
    public static IEnumerable<PaletteItem> Values(AppServices app, Action<NavLocation> show, Func<Tag, Task>? addValue = null)
    {
        var store = app.Store;
        var values = app.Order.Sort(store.GetTags()).ToList();
        var icons = store.GetAttributes().ToDictionary(a => a.Id, a => TagIcons.Find(a.Icon));
        foreach (var v in values)
        {
            var icon = v.AttributeId is { } id && icons.TryGetValue(id, out var i) ? i : TagIcons.Find(v.Icon);
            var count = v.Count == 0 ? null : v.Count == 1 ? "1 item" : v.Count.ToString("N0", CultureInfo.CurrentCulture) + " items";
            yield return new PaletteItem("Show " + v.FullName, count, PaletteGroups.Values, icon, Brush(v.Color),
                Run(show, new TagNav([v.Id], [], TagMatch.All, [])), ["tag", "value"]);
        }
        if (addValue == null) yield break;
        // After the Show items: with equal scores, showing is the likelier wish.
        foreach (var v in values)
        {
            var icon = v.AttributeId is { } id && icons.TryGetValue(id, out var i) ? i : TagIcons.Find(v.Icon);
            yield return new PaletteItem("Add value " + v.FullName, "To the selection", PaletteGroups.Values, icon, Brush(v.Color),
                () => addValue(v), ["tag", "give", "set"]);
        }
    }

    /// <summary>A "Go to" item per folder (pinned, cloud, drives…), with its path as keywords so "docs" finds Documents' path too.</summary>
    public static IEnumerable<PaletteItem> Folders(IEnumerable<(string Name, string Path)> folders, Action<NavLocation> show) =>
        folders.Select(f => new PaletteItem("Go to " + f.Name, ShortPath(f.Path), PaletteGroups.Folders, TagIcons.Find("folder"), null,
            Run(show, new FolderNav(f.Path)), ["folder", f.Path]));

    /// <summary>The path with the home folder as ~, short enough for the subtitle.</summary>
    private static string ShortPath(string path)
    {
        var home = Places.Home;
        return path.StartsWith(home, StringComparison.OrdinalIgnoreCase) && path.Length > home.Length ? "~" + path[home.Length..] : path;
    }

    private static Func<Task> Run(Action<NavLocation> show, NavLocation where) => () =>
    {
        show(where);
        return Task.CompletedTask;
    };

    private static IBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.TryParse(hex, out var c) ? c : Colors.Gray);
}
