using System.Collections.Concurrent;
using System.IO.Enumeration;
using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>
/// Folder sizes, on demand: adds up the files below each folder in the background (neither Spotlight nor Explorer keeps folder
/// sizes). Results are kept for the session, so refreshes and other tabs reuse them. On Windows, Everything's index isn't asked
/// yet (the WPF app does).
/// </summary>
public static class FolderSizes
{
    private static readonly ConcurrentDictionary<string, long> Cache = new(FileIdentity.PathComparer);

    private static string Key(string folder) => folder.Length > 1 ? Path.TrimEndingDirectorySeparator(folder) : folder;

    public static long? Cached(string folder) => Cache.TryGetValue(Key(folder), out var s) ? s : null;

    /// <summary>A change inside a folder changes its own size and that of every folder it's in.</summary>
    public static void Forget(string path)
    {
        if (Cache.IsEmpty) return;
        for (var p = Key(path); !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p)) Cache.TryRemove(p, out _);
    }

    /// <summary>Calculates sizes for <paramref name="folders"/>, reporting each as it's known (on a background thread).</summary>
    public static Task CalculateAsync(IReadOnlyList<string> folders, Action<string, long> found, CancellationToken ct) =>
        Parallel.ForEachAsync(folders.Distinct(FileIdentity.PathComparer), new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, (f, token) =>
        {
            var size = Walk(f, token);
            if (size < 0) return ValueTask.CompletedTask;
            Cache[Key(f)] = size;
            found(f, size);
            return ValueTask.CompletedTask;
        });

    private static long Walk(string folder, CancellationToken ct)
    {
        // The sizes come from the folder listings: cloud files are never downloaded.
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            var files = new FileSystemEnumerable<long>(folder, (ref FileSystemEntry e) => e.Length, opts)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory,
                ShouldRecursePredicate = (ref FileSystemEntry e) => !IsOtherVolume(folder, e.ToFullPath()),
            };
            long total = 0;
            foreach (var length in files) { ct.ThrowIfCancellationRequested(); total += length; }
            return total;
        }
        catch (OperationCanceledException) { throw; }
        catch { return -1; }
    }

    /// <summary>macOS: other volumes appear inside / (and the startup disk's own data a second time): don't count them there.</summary>
    private static bool IsOtherVolume(string root, string path) =>
        OperatingSystem.IsMacOS() && (path.StartsWith("/Volumes/", StringComparison.Ordinal) && !root.StartsWith("/Volumes/", StringComparison.Ordinal)
            || path.StartsWith("/System/Volumes/", StringComparison.Ordinal) && !root.StartsWith("/System/Volumes/", StringComparison.Ordinal));
}
