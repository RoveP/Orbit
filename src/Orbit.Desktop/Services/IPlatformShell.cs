namespace Orbit.Desktop.Services;

/// <summary>An app that can open a file, for the Open With menu.</summary>
public sealed record AppChoice(string Name, string Path, bool IsDefault);

/// <summary>A place in the sidebar: a well-known folder or a mounted volume.</summary>
public sealed record Place(string Name, string Path, string Kind);

/// <summary>
/// Everything that differs between macOS and Windows: opening files, the Open With list, revealing in Finder/Explorer,
/// Quick Look, the terminal, the trash and the list of volumes. The rest of the app is the same on both.
/// </summary>
public interface IPlatformShell
{
    /// <summary>"Finder" or "Explorer", for menu labels.</summary>
    string FileManagerName { get; }
    /// <summary>"Trash" or "Recycle Bin".</summary>
    string TrashName { get; }
    bool SupportsQuickLook { get; }

    void Open(string path);
    IReadOnlyList<AppChoice> GetOpenWithApps(string path);
    void OpenWith(string path, AppChoice app);
    void Reveal(string path);
    /// <summary>Shows the files in Quick Look. <paramref name="toggle"/>: closes it when it already shows them (Space again, as in Finder).</summary>
    void QuickLook(IReadOnlyList<string> paths, bool toggle);
    void OpenTerminal(string folder);
    /// <summary>Moves to the trash. Returns an error message, or null on success; <paramref name="trashedTo"/> is where it went, when known.</summary>
    string? MoveToTrash(string path, out string? trashedTo);
    IReadOnlyList<Place> GetVolumes();
}

public static class PlatformShell
{
    public static IPlatformShell Create() =>
        OperatingSystem.IsMacOS() ? new MacShell() :
        OperatingSystem.IsWindows() ? new WindowsShell() :
        new WindowsShell(); // TODO: a Linux shell (xdg-open, gio trash). Windows' Process.Start fallbacks are close enough for now.
}
