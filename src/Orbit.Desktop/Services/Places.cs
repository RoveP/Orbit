using System.Diagnostics;

namespace Orbit.Desktop.Services;

public sealed record Place(string Name, string Path, string Icon);

/// <summary>The usual folders and the drives (Windows) or volumes (macOS), for the sidebar's Locations.</summary>
public static class Places
{
    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static IEnumerable<Place> Folders()
    {
        var home = Home;
        yield return new Place("Home", home, "home");
        foreach (var (name, path) in new[]
                 {
                     ("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
                     ("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
                     ("Downloads", Path.Combine(home, "Downloads")),
                     ("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
                 })
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) yield return new Place(name, path, "folder");
    }

    public static IEnumerable<Place> Drives()
    {
        if (OperatingSystem.IsMacOS())
        {
            yield return new Place("Macintosh HD", "/", "drive");
            if (!Directory.Exists("/Volumes")) yield break;
            foreach (var v in Directory.EnumerateDirectories("/Volumes").Order(StringComparer.OrdinalIgnoreCase))
            {
                // The startup disk is also listed in /Volumes, as a link to /.
                if (new DirectoryInfo(v).LinkTarget == "/") continue;
                yield return new Place(Path.GetFileName(v), v, "drive");
            }
            yield break;
        }
        foreach (var d in DriveInfo.GetDrives())
        {
            string? label = null;
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Network)) continue;
                label = d.VolumeLabel;
            }
            catch { continue; }
            var letter = d.Name.TrimEnd('\\');
            yield return new Place(string.IsNullOrEmpty(label) ? $"Local Disk ({letter})" : $"{label} ({letter})", d.Name, "drive");
        }
    }

    /// <summary>Opens a file with its default app.</summary>
    public static void Open(string path)
    {
        try
        {
            if (OperatingSystem.IsMacOS()) Process.Start("open", [path]);
            else Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch { /* no app for it, or it was deleted meanwhile */ }
    }
}
