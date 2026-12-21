namespace Orbit.Core;

/// <summary>
/// Where Orbit keeps its data: %LOCALAPPDATA%\Orbit on Windows, ~/Library/Application Support/Orbit on macOS,
/// ~/.local/share/Orbit on Linux (.NET's LocalApplicationData on each). The app used to be called TagExplorer; the first time anything asks,
/// the old %LOCALAPPDATA%\TagExplorer data (tags and settings) is copied over. The old folder is left as it was, as a backup.
/// </summary>
public static class AppPaths
{
    public const string Name = "Orbit";
    private const string OldName = "TagExplorer";
    private static readonly object Gate = new();
    private static bool _migrated;

    public static string DataFolder
    {
        get
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var folder = Path.Combine(root, Name);
            lock (Gate)
            {
                if (_migrated) return folder;
                _migrated = true;
                try { MigrateFrom(Path.Combine(root, OldName), folder); } catch { /* start fresh rather than fail */ }
            }
            return folder;
        }
    }

    private static void MigrateFrom(string old, string folder)
    {
        if (!Directory.Exists(old) || File.Exists(Path.Combine(folder, "tags.db")) || File.Exists(Path.Combine(folder, "settings.json"))) return;
        Directory.CreateDirectory(folder);
        // The -wal and -shm files hold recent changes that may not be in tags.db yet: copy them together.
        foreach (var f in new[] { "tags.db", "tags.db-wal", "tags.db-shm", "settings.json" })
        {
            var src = Path.Combine(old, f);
            if (File.Exists(src)) File.Copy(src, Path.Combine(folder, f), overwrite: false);
        }
    }
}
