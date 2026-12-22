using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;

namespace Orbit.Desktop.Services.Platform;

/// <summary>
/// Files on the clipboard, as Explorer and Finder put them there and paste them: copy or cut in Orbit, paste in Explorer or
/// Finder, and the other way round.
/// </summary>
/// <remarks>
/// Windows marks a cut with the "Preferred DropEffect" format (2 = move), which Explorer writes and reads. Finder has no cut
/// (it moves on paste with ⌥⌘V), so on macOS Orbit remembers what it cut itself: pasted in Orbit while still on the clipboard,
/// it moves. Copying anything else, even the same files in Finder, replaces it and pastes as a copy.
/// </remarks>
public static class ClipboardFiles
{
    private const int DropEffectCopy = 5, DropEffectMove = 2; // Explorer writes copy as copy|link (5)

    private static readonly DataFormat<byte[]> DropEffect = DataFormat.CreateBytesPlatformFormat("Preferred DropEffect");

    /// <summary>What this Orbit last put on the clipboard as a cut, for systems with no cut on the clipboard.</summary>
    private static DataTransfer? _cut;

    public static async Task SetAsync(TopLevel topLevel, IReadOnlyList<string> paths, bool cut)
    {
        if (topLevel.Clipboard is not { } clipboard || paths.Count == 0) return;
        var data = new DataTransfer();
        // One item per file: on macOS each becomes its own pasteboard item, as Finder writes them.
        foreach (var p in paths)
            if (await StorageItem(topLevel, p) is { } item) data.Add(DataTransferItem.CreateFile(item));
        if (data.Items.Count == 0) return;
        if (OperatingSystem.IsWindows())
            data.Items[0].Set(DropEffect, BitConverter.GetBytes(cut ? DropEffectMove : DropEffectCopy));
        await clipboard.SetDataAsync(data);
        // Stays on the clipboard after Orbit quits, as Explorer's does (Windows only; does nothing elsewhere).
        try { await clipboard.FlushAsync(); } catch { /* not supported here */ }
        _cut = cut ? data : null;
    }

    /// <summary>The files on the clipboard and whether they were cut; null when there are none.</summary>
    public static async Task<(IReadOnlyList<string> Paths, bool Cut)?> GetAsync(TopLevel topLevel)
    {
        if (topLevel.Clipboard is not { } clipboard) return null;
        try
        {
            using var data = await clipboard.TryGetDataAsync();
            if (data == null || await data.TryGetFilesAsync() is not { Length: > 0 } items) return null;
            var paths = items.Select(i => i.TryGetLocalPath()).OfType<string>().ToList();
            if (paths.Count == 0) return null;

            bool cut;
            if (OperatingSystem.IsWindows() && data.Contains(DropEffect))
                cut = await data.TryGetValueAsync(DropEffect) is { Length: >= 4 } effect && (BitConverter.ToInt32(effect) & DropEffectMove) != 0;
            else
                cut = _cut != null && ReferenceEquals(await clipboard.TryGetInProcessDataAsync(), _cut);
            return (paths, cut);
        }
        catch { return null; } // the clipboard is busy or holds something unreadable
    }

    /// <summary>A pasted cut is done: forget it, so pasting again copies (as Explorer does).</summary>
    public static void ForgetCut() => _cut = null;

    /// <summary>The system's item for a path (Avalonia's own, which the clipboard knows how to write); null if it has none.</summary>
    private static async Task<IStorageItem?> StorageItem(TopLevel topLevel, string path)
    {
        var full = Path.GetFullPath(path);
        try
        {
            return Directory.Exists(full)
                ? await topLevel.StorageProvider.TryGetFolderFromPathAsync(full)
                : await topLevel.StorageProvider.TryGetFileFromPathAsync(full);
        }
        catch { return null; }
    }
}
