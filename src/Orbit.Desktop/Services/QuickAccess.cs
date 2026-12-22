using Orbit.Core;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Services;

/// <summary>
/// Folders pinned to Quick access: they show among the sidebar's places and on the Home page. An attribute selection is
/// pinned by saving it as an Orbit, as in the WPF app.
/// </summary>
public static class QuickAccess
{
    /// <summary>Raised after a folder was pinned, unpinned or moved.</summary>
    public static event Action? Changed;

    public static bool IsPinned(string folder) => App.Settings.Pinned.Any(p => Same(p, folder));

    private static bool Same(string a, string b) => Path.TrimEndingDirectorySeparator(a).Equals(Path.TrimEndingDirectorySeparator(b), FileIdentity.PathComparison);

    public static void Toggle(string folder)
    {
        if (App.Settings.Pinned.RemoveAll(p => Same(p, folder)) == 0) App.Settings.Pinned.Add(folder);
        Save();
    }

    public static void Move(string folder, int delta)
    {
        var pins = App.Settings.Pinned;
        var i = pins.FindIndex(p => Same(p, folder));
        if (i < 0 || i + delta < 0 || i + delta >= pins.Count) return;
        (pins[i], pins[i + delta]) = (pins[i + delta], pins[i]);
        Save();
    }

    private static void Save()
    {
        App.Settings.Save();
        Changed?.Invoke();
    }

    public static List<PlaceViewModel> Pinned() => App.Settings.Pinned.Where(Directory.Exists)
        .Select(p => new PlaceViewModel(Path.GetFileName(Path.TrimEndingDirectorySeparator(p)) is { Length: > 0 } n ? n : p, p, "pinned")).ToList();

    public static string MenuText(string folder) => IsPinned(folder) ? "Unpin from Quick access" : "Pin to Quick access";
}
