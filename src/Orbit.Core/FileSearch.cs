namespace Orbit.Core;

/// <summary>What a whole-computer search found: the first items, and how many there were in all.</summary>
public sealed record FileSearchResult(int TotalCount, List<FileEntry> Items)
{
    /// <summary>Sizes as the search engine reported them, folders included (-1 when not indexed). Everything only.</summary>
    public List<long> RawSizes { get; init; } = [];
}

/// <summary>
/// Searches every file and folder on the computer by name: Everything (voidtools) on Windows, Spotlight on macOS.
/// Both take Everything's query syntax; Spotlight understands the common part of it (see <see cref="SpotlightSearch"/>).
/// </summary>
public interface IFileSearch : IDisposable
{
    /// <summary>The engine's name, for messages: "Everything" or "Spotlight".</summary>
    string Name { get; }

    Task<FileSearchResult> SearchAsync(string query, int maxResults = 5000, CancellationToken ct = default);
}

public static class FileSearch
{
    /// <summary>
    /// Opens this computer's search engine, starting Everything if it is installed but not running (waits up to
    /// <paramref name="wait"/>; blocks, so call it off the UI thread). Throws <see cref="InvalidOperationException"/>
    /// with a message for the user when there is none.
    /// </summary>
    public static IFileSearch Open(TimeSpan wait)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!EverythingClient.EnsureRunning(wait))
                throw new InvalidOperationException(EverythingClient.FindExe() == null
                    ? "Everything (voidtools.com) is not installed."
                    : "Everything is not running and didn't start.");
            return new EverythingClient();
        }
        if (OperatingSystem.IsMacOS()) return new SpotlightSearch();
        throw new PlatformNotSupportedException("Searching the whole computer needs Windows (Everything) or macOS (Spotlight).");
    }
}
