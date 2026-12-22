namespace Orbit.Desktop.Services.Files;

/// <summary>Something in the Recycle Bin (Windows) or Trash (macOS).</summary>
/// <param name="Path">Where it is now, inside the Recycle Bin or Trash.</param>
/// <param name="OriginalPath">Where it was deleted from. Null when unknown: macOS keeps it only for items Orbit trashed.</param>
/// <param name="Deleted">When it was deleted, when known.</param>
/// <param name="Size">Its size in bytes (a folder: everything in it).</param>
public sealed record TrashItem(string Name, string Path, string? OriginalPath, DateTime? Deleted, long Size, bool IsDirectory)
{
    /// <summary>Whether it can be put back: only when its original location is known.</summary>
    public bool CanRestore => OriginalPath != null;

    /// <summary>Windows: the $I file that holds the original path and date; it goes when the item is restored or deleted.</summary>
    internal string? InfoPath { get; init; }
}

/// <summary>What happened to one item sent to the Recycle Bin or Trash.</summary>
/// <param name="Trashed">It left its place. False when the user cancelled (Windows asks when an item can't be recycled) or it failed.</param>
/// <param name="TrashPath">Where it went, when the system says (needed to put it back).</param>
/// <param name="Error">Why it failed, for the user. Null when it worked or the user cancelled.</param>
public sealed record TrashResult(string OriginalPath, bool Trashed, string? TrashPath, string? Error);

/// <summary>
/// The Recycle Bin on Windows and the Trash on macOS: sending items there, listing what's there, restoring and deleting
/// for good. Items keep their file id in there (same volume), so restored items get their tags back by themselves.
/// Every method does disk work: call it off the UI thread (<see cref="FileOperations"/> does).
/// </summary>
public static class Trash
{
    /// <summary>"Recycle Bin" or "Trash", for menus and messages.</summary>
    public static string Name => OperatingSystem.IsMacOS() ? "Trash" : "Recycle Bin";

    /// <summary>
    /// Sends items to the Recycle Bin / Trash. Windows may ask (its own dialog) when an item is too big or on a drive
    /// without a Recycle Bin, offering to delete it for good.
    /// </summary>
    public static IReadOnlyList<TrashResult> MoveToTrash(IReadOnlyList<string> paths)
    {
        paths = paths.Select(FileNames.Trim).ToList();
        if (paths.Count == 0) return [];
        if (OperatingSystem.IsWindows()) return WindowsRecycleBin.MoveToTrash(paths);
        if (OperatingSystem.IsMacOS()) return MacTrash.MoveToTrash(paths);
        throw new PlatformNotSupportedException();
    }

    /// <summary>Everything in the Recycle Bin / Trash, newest first where the date is known.</summary>
    public static IReadOnlyList<TrashItem> List()
    {
        var items = OperatingSystem.IsWindows() ? WindowsRecycleBin.List(null)
            : OperatingSystem.IsMacOS() ? MacTrash.List()
            : [];
        return items.OrderByDescending(i => i.Deleted ?? DateTime.MinValue).ToList();
    }

    /// <summary>Puts items back where they were deleted from ("name (2)" if that name is taken now). Returns where each went.</summary>
    public static Task<IReadOnlyList<string>> RestoreAsync(IReadOnlyList<TrashItem> items) =>
        Task.Run<IReadOnlyList<string>>(() => items.Select(Restore).ToList());

    /// <summary>Deletes items in the Recycle Bin / Trash for good.</summary>
    public static Task DeletePermanentlyAsync(IReadOnlyList<TrashItem> items) => Task.Run(() =>
    {
        foreach (var item in items)
        {
            Delete.Permanently(item.Path);
            if (item.InfoPath != null) TryDeleteFile(item.InfoPath);
            if (OperatingSystem.IsMacOS()) MacTrash.Forget(item.Path);
        }
    });

    /// <summary>Empties the Recycle Bin on every drive / the Trash on every volume, without asking: ask the user first.</summary>
    public static Task EmptyAsync() => Task.Run(() =>
    {
        if (OperatingSystem.IsWindows()) WindowsRecycleBin.Empty();
        else DeletePermanentlyAsync(List()).GetAwaiter().GetResult();
    });

    /// <summary>Puts one item back. Returns where it went.</summary>
    internal static string Restore(TrashItem item)
    {
        if (item.OriginalPath == null)
            throw new FileOperationException($"Orbit doesn't know where \"{item.Name}\" was deleted from. Put it back from {Name} in Finder.");
        if (!Path.Exists(item.Path))
            throw new FileOperationException($"\"{item.Name}\" isn't in the {Name} any more (emptied, or deleted for good).");
        var folder = Path.GetDirectoryName(item.OriginalPath)!;
        Directory.CreateDirectory(folder);
        var dest = FileNames.Unique(folder, Path.GetFileName(item.OriginalPath), item.IsDirectory);
        try
        {
            // Same volume: a rename, so the item keeps its file id, and with it its tags.
            if (item.IsDirectory) Directory.Move(item.Path, dest);
            else File.Move(item.Path, dest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FileOperationException($"Couldn't put \"{item.Name}\" back: {ex.Message}", ex);
        }
        if (item.InfoPath != null) TryDeleteFile(item.InfoPath);
        if (OperatingSystem.IsMacOS()) MacTrash.Forget(item.Path);
        return dest;
    }

    /// <summary>The item at a path in the Recycle Bin / Trash that Orbit put there itself, to undo that delete.</summary>
    internal static TrashItem At(string trashPath, string originalPath)
    {
        var isDir = Directory.Exists(trashPath);
        var name = Path.GetFileName(originalPath);
        string? info = null;
        if (OperatingSystem.IsWindows() && Path.GetFileName(trashPath).StartsWith("$R", StringComparison.OrdinalIgnoreCase))
            info = Path.Combine(Path.GetDirectoryName(trashPath)!, "$I" + Path.GetFileName(trashPath)[2..]);
        return new TrashItem(name, trashPath, originalPath, null, 0, isDir) { InfoPath = info };
    }

    internal static void TryDeleteFile(string path) { try { File.Delete(path); } catch { /* already gone or locked: harmless */ } }

    internal static long SizeOf(string path)
    {
        try
        {
            if (File.Exists(path)) return new FileInfo(path).Length;
            return new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
                .Sum(f => f.Length);
        }
        catch { return 0; }
    }
}

/// <summary>Deleting for good, including read-only files (which Directory.Delete refuses).</summary>
internal static class Delete
{
    public static void Permanently(string path)
    {
        var info = new FileInfo(path);
        var isLink = info.LinkTarget != null;
        if (!isLink && !Path.Exists(path)) return;
        var isDir = info.Attributes.HasFlag(FileAttributes.Directory);
        if (isDir && !isLink)
        {
            foreach (var f in Directory.EnumerateFileSystemEntries(path, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }))
                try { if (File.GetAttributes(f).HasFlag(FileAttributes.ReadOnly)) File.SetAttributes(f, FileAttributes.Normal); } catch { }
            Directory.Delete(path, recursive: true);
        }
        else if (isDir) Directory.Delete(path); // a link to a folder: only the link goes, not what it points to
        else
        {
            if (!isLink && info.IsReadOnly) info.IsReadOnly = false;
            File.Delete(path);
        }
    }
}
