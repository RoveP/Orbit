using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>
/// Cut, Copy and Paste of files, through the system clipboard (so they go to and come from Finder or Explorer too).
/// Cut is Orbit's own: the files show faded and move when they are pasted in Orbit; pasted elsewhere they are copied.
/// </summary>
public static class FileClipboard
{
    private static HashSet<string> _cut = new(FileIdentity.PathComparer);

    /// <summary>Raised when other files are cut, or none are anymore.</summary>
    public static event Action? CutChanged;

    public static bool IsCut(string path) => _cut.Count > 0 && _cut.Contains(path);

    private static void SetCut(IEnumerable<string> paths)
    {
        var next = paths.ToHashSet(FileIdentity.PathComparer);
        if (next.Count == 0 && _cut.Count == 0) return;
        _cut = next;
        CutChanged?.Invoke();
    }

    public static async Task Put(IClipboard clipboard, IStorageProvider storage, IReadOnlyList<(string Path, bool IsDirectory)> items, bool cut)
    {
        var data = new DataTransfer();
        foreach (var i in items)
        {
            IStorageItem? file = i.IsDirectory ? await storage.TryGetFolderFromPathAsync(i.Path) : await storage.TryGetFileFromPathAsync(i.Path);
            if (file != null) data.Add(DataTransferItem.CreateFile(file));
        }
        if (data.Items.Count == 0) return;
        await clipboard.SetDataAsync(data);
        SetCut(cut ? items.Select(i => i.Path) : []);
    }

    /// <summary>The files on the clipboard, and whether pasting them moves them.</summary>
    public static async Task<(List<string> Paths, bool Move)> Get(IClipboard clipboard)
    {
        var paths = (await clipboard.TryGetFilesAsync() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>()
            .Select(p => p.Length > 1 ? Path.TrimEndingDirectorySeparator(p) : p).ToList();
        // Something else was copied since: what was cut stays.
        var move = paths.Count > 0 && paths.Count == _cut.Count && paths.All(IsCut);
        if (!move) SetCut([]);
        return (paths, move);
    }

    /// <summary>After cut files were moved: they can't be pasted again.</summary>
    public static async Task Moved(IClipboard clipboard)
    {
        SetCut([]);
        await clipboard.ClearAsync();
    }
}
