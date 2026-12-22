using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views.Pages;

/// <summary>
/// What the Welcome and Home pages need from the tab they're shown in: where to go when something is clicked, and the
/// places to list. The main window implements it once and hands it to both pages.
/// </summary>
public interface IPageHost
{
    AppServices App { get; }

    /// <summary>Shows a folder or values. <paramref name="newTab"/>: a middle click or Ctrl/Cmd+click, opened behind this tab.</summary>
    void Navigate(NavLocation location, bool newTab = false);

    /// <summary>Searches the whole computer for what was typed in a page's search box.</summary>
    void Search(string query);

    /// <summary>Opens a file in its app (a recent file on Home).</summary>
    void OpenFile(string path);

    /// <summary>Runs one of the window's commands: "new-attribute", "new-orbit", "new-rule", "home", "palette".</summary>
    void RunCommand(string id);

    /// <summary>Pinned folders, in the sidebar's order.</summary>
    IReadOnlyList<(string Name, string Path)> QuickAccess { get; }

    /// <summary>OneDrive, iCloud Drive, Dropbox and other synced folders.</summary>
    IReadOnlyList<(string Name, string Path)> CloudFolders { get; }

    /// <summary>Files opened lately, newest first.</summary>
    IReadOnlyList<string> RecentFiles { get; }

    /// <summary>Drives (Windows) or volumes (macOS).</summary>
    IReadOnlyList<(string Name, string Path)> Drives { get; }
}

/// <summary>The commands the pages' buttons run through <see cref="IPageHost.RunCommand"/>.</summary>
public static class PageCommands
{
    public const string NewAttribute = "new-attribute";
    public const string NewOrbit = "new-orbit";
    public const string NewRule = "new-rule";
    public const string Home = "home";
    public const string Palette = "palette";
}
