namespace Orbit.Desktop.Services.Files;

/// <summary>Checking names the user types, and the names copies and new items get.</summary>
internal static class FileNames
{
    private static readonly char[] Invalid = Path.GetInvalidFileNameChars(); // per platform: Windows has many, macOS '/' and NUL
    private static readonly HashSet<string> WindowsReserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>The name as it will be used, or a <see cref="FileOperationException"/> saying what's wrong with it.</summary>
    public static string Validate(string? name)
    {
        var n = (name ?? "").Trim();
        // Windows drops trailing dots and spaces itself, so "a." would silently become "a": do it here, visibly.
        if (OperatingSystem.IsWindows()) n = n.TrimEnd('.', ' ');
        if (n.Length == 0 || n is "." or "..") throw new FileOperationException("Type a name.");
        var bad = n.Where(c => Invalid.Contains(c)).Distinct().ToList();
        if (bad.Count > 0)
        {
            var shown = string.Join(" ", bad.Where(c => !char.IsControl(c)));
            throw new FileOperationException(shown.Length > 0
                ? $"A name can't contain {shown}"
                : "A name can't contain control characters.");
        }
        if (OperatingSystem.IsWindows() && WindowsReserved.Contains(Path.GetFileNameWithoutExtension(n)))
            throw new FileOperationException($"\"{n}\" is reserved by Windows. Choose another name.");
        if (n.Length > 255) throw new FileOperationException("That name is too long.");
        return n;
    }

    /// <summary>Like Explorer, for a copy in the same folder: "a - Copy.txt", then "a - Copy (2).txt", ….</summary>
    /// <param name="planned">Paths not made yet but already promised to other items of the same operation (also for <see cref="Unique"/>).</param>
    public static string CopyName(string folder, string name, bool isDirectory, ISet<string>? planned = null)
    {
        var (stem, ext) = Split(name, isDirectory);
        var candidate = Path.Combine(folder, $"{stem} - Copy{ext}");
        for (var i = 2; Taken(candidate, planned); i++) candidate = Path.Combine(folder, $"{stem} - Copy ({i}){ext}");
        return candidate;
    }

    /// <summary>The name itself if it's free, otherwise "a (2).txt", "a (3).txt", ….</summary>
    public static string Unique(string folder, string name, bool isDirectory, ISet<string>? planned = null)
    {
        var candidate = Path.Combine(folder, name);
        if (!Taken(candidate, planned)) return candidate;
        var (stem, ext) = Split(name, isDirectory);
        for (var i = 2; ; i++)
        {
            candidate = Path.Combine(folder, $"{stem} ({i}){ext}");
            if (!Taken(candidate, planned)) return candidate;
        }
    }

    public static bool Taken(string path, ISet<string>? planned) => Path.Exists(path) || planned?.Contains(path) == true;

    // A folder named "v1.2" has no extension: its copy is "v1.2 - Copy", not "v1 - Copy.2".
    private static (string Stem, string Ext) Split(string name, bool isDirectory) =>
        isDirectory ? (name, "") : (Path.GetFileNameWithoutExtension(name), Path.GetExtension(name));

    /// <summary>"\"a.txt\"" for one item, "3 items" for more: the end of an undo label.</summary>
    public static string Count(IReadOnlyCollection<string> paths) =>
        paths.Count == 1 ? $"\"{Path.GetFileName(Trim(paths.First()))}\"" : $"{paths.Count} items";

    /// <summary>The path without a trailing separator (except a root like C:\ or /).</summary>
    public static string Trim(string path) =>
        path.Length > 1 && Path.GetPathRoot(path) != path ? path.TrimEnd('\\', '/') : path;

    public static bool Same(string a, string b) => string.Equals(Trim(a), Trim(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or inside it.</summary>
    public static bool IsInside(string path, string folder)
    {
        path = Trim(Path.GetFullPath(path));
        folder = Trim(Path.GetFullPath(folder));
        return path.Equals(folder, StringComparison.OrdinalIgnoreCase)
               || path.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static string? Parent(string path) => Path.GetDirectoryName(Trim(path));
}
