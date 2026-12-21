using System.Collections.Concurrent;

namespace Orbit.Services;

/// <summary>
/// Folder sizes, on demand. Asks Everything first (instant when its "index folder sizes" option is on),
/// then walks the rest in the background. Results are cached for the session so refreshes and other tabs reuse them.
/// </summary>
public static class FolderSizes
{
    private static readonly ConcurrentDictionary<string, long> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static long? Cached(string folder) => Cache.TryGetValue(folder.TrimEnd('\\'), out var s) ? s : null;

    public static void Forget(string folder)
    {
        // A change inside a folder changes every ancestor's size too.
        var f = folder.TrimEnd('\\');
        foreach (var k in Cache.Keys)
            if (f.StartsWith(k, StringComparison.OrdinalIgnoreCase) && (f.Length == k.Length || f[k.Length] == '\\')) Cache.TryRemove(k, out _);
    }

    /// <summary>Calculates sizes for <paramref name="folders"/>, reporting each as it's known.</summary>
    public static async Task CalculateAsync(IReadOnlyList<string> folders, Action<string, long> found, CancellationToken ct)
    {
        var todo = folders.Select(f => f.TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // 1. Everything, one query per parent folder.
        if (App.Everything != null && Orbit.Core.EverythingClient.IsRunning)
        {
            foreach (var parent in todo.GroupBy(f => Path.GetDirectoryName(f) ?? "", StringComparer.OrdinalIgnoreCase).Take(40))
            {
                if (parent.Key.Length == 0) continue;
                try
                {
                    var sizes = await App.Everything.FolderSizesAsync(parent.Key, ct);
                    foreach (var f in parent)
                        if (sizes.TryGetValue(f, out var s)) { Cache[f] = s; found(f, s); }
                }
                catch (OperationCanceledException) { throw; }
                catch { /* fall back to walking */ }
            }
            todo.RemoveAll(f => Cache.ContainsKey(f));
        }

        // 2. Walk what's left, a few folders at a time, never downloading cloud files (sizes come from metadata).
        await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (f, token) =>
        {
            var size = await Task.Run(() => Walk(f, token), token);
            if (size < 0) return;
            Cache[f] = size;
            found(f, size);
        });
    }

    private static long Walk(string folder, CancellationToken ct)
    {
        long total = 0;
        try
        {
            var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var fi in new DirectoryInfo(folder).EnumerateFiles("*", opts))
            {
                ct.ThrowIfCancellationRequested();
                total += fi.Length;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { return -1; }
        return total;
    }
}
