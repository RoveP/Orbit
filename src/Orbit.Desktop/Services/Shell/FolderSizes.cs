using System.Collections.Concurrent;
using System.IO.Enumeration;
using System.Runtime.Versioning;
using Orbit.Core;

namespace Orbit.Desktop.Services.Shell;

/// <summary>
/// Folder sizes, on demand. On Windows asks Everything first (instant when its "index folder sizes" option is on), then
/// adds up the rest in the background; on macOS always adds them up (Spotlight has no folder sizes). Results are also
/// remembered for the session, so a refresh or another tab can show the last known size while it is worked out again.
/// </summary>
public static class FolderSizes
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly ConcurrentDictionary<string, long> Cache = new(PathComparer);
    private static readonly char[] Separators = ['\\', '/'];

    /// <summary>The last size worked out for a folder this session, or null.</summary>
    public static long? Cached(string folder) => Cache.TryGetValue(Trim(folder), out var s) ? s : null;

    /// <summary>Something changed at <paramref name="path"/>: forgets its size and that of every folder it is in.</summary>
    public static void Forget(string path)
    {
        var f = Trim(path);
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        foreach (var k in Cache.Keys)
            if (f.StartsWith(k, cmp) && (f.Length == k.Length || f[k.Length] is '\\' or '/')) Cache.TryRemove(k, out _);
    }

    /// <summary>
    /// Sizes in bytes of the folders directly inside <paramref name="folder"/>, each reported to <paramref name="progress"/>
    /// as soon as it is known. Folders that can't be read are left out; links (symlinks, junctions) are neither listed nor
    /// followed. Online-only cloud files count with their full size and are never downloaded. Pass
    /// <paramref name="useEverything"/> false to always add up.
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, long>> GetSizesAsync(string folder, IProgress<(string Folder, long Size)>? progress,
        CancellationToken ct, bool useEverything = true)
    {
        var result = new ConcurrentDictionary<string, long>(PathComparer);
        var subfolders = await Task.Run(() => Subfolders(folder), ct).ConfigureAwait(false);

        void Found(string f, long size)
        {
            Cache[f] = size;
            result[f] = size;
            progress?.Report((f, size));
        }

        // 1. Everything: one query for the whole folder. Folders it reports as 0 aren't indexed (the client leaves them out).
        if (useEverything && OperatingSystem.IsWindows() && subfolders.Count > 0 && Everything() is { } everything)
        {
            try
            {
                var sizes = await everything.FolderSizesAsync(folder, ct).ConfigureAwait(false);
                foreach (var f in subfolders)
                    if (sizes.TryGetValue(f, out var s)) Found(f, s);
            }
            catch (OperationCanceledException) { throw; }
            catch { /* Everything went away: add up instead */ }
        }

        // 2. Add up the rest, a few folders at a time so a disk isn't swamped.
        var todo = subfolders.Where(f => !result.ContainsKey(f)).ToList();
        await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, (f, token) =>
        {
            var size = AddUp(f, token);
            if (size >= 0) Found(f, size);
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        return new Dictionary<string, long>(result, PathComparer);
    }

    private static string Trim(string path) => path.Length > 1 ? path.TrimEnd(Separators) : path;

    private static readonly EnumerationOptions OneLevel = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = 0, // hidden and system files take space too
        ReturnSpecialDirectories = false,
    };

    private static List<string> Subfolders(string folder)
    {
        try
        {
            return new FileSystemEnumerable<string?>(folder, (ref FileSystemEntry e) => e.IsDirectory && !IsLink(ref e) ? e.ToFullPath() : null, OneLevel)
                .OfType<string>().ToList();
        }
        catch { return []; }
    }

    /// <summary>Total size of the files in a folder and below it, or -1 when the folder itself can't be read.</summary>
    private static long AddUp(string folder, CancellationToken ct)
    {
        long total = 0;
        var stack = new Stack<string>();
        stack.Push(folder);
        var first = true;
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            try
            {
                var entries = new FileSystemEnumerable<(string? Dir, long Length)>(dir, (ref FileSystemEntry e) =>
                    IsLink(ref e) ? (null, 0) : e.IsDirectory ? (e.ToFullPath(), 0) : (null, e.Length), OneLevel);
                foreach (var (sub, length) in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    if (sub != null) stack.Push(sub);
                    else total += length;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch when (!first) { /* a folder below that vanished or can't be read: skip it */ }
            catch { return -1; }
            first = false;
        }
        return total;
    }

    /// <summary>
    /// Symlinks and junctions. Only those: OneDrive's online-only files and folders are reparse points too, and they
    /// count (their size comes from metadata, nothing is downloaded).
    /// </summary>
    private static bool IsLink(ref FileSystemEntry e)
    {
        if ((e.Attributes & FileAttributes.ReparsePoint) == 0) return false;
        try { return new FileInfo(e.ToFullPath()).LinkTarget != null; }
        catch { return true; } // can't tell: don't follow
    }

    private static EverythingClient? _everything;
    private static readonly Lock EverythingLock = new();

    /// <summary>The Everything connection when Everything is running (never starts it: sizes aren't worth a new process).</summary>
    [SupportedOSPlatform("windows")]
    private static EverythingClient? Everything()
    {
        if (!EverythingClient.IsRunning) return null;
        lock (EverythingLock) return _everything ??= new EverythingClient();
    }
}
