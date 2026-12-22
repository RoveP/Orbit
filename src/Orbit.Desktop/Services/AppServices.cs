using Avalonia.Threading;
using Orbit.Core;

namespace Orbit.Desktop.Services;

/// <summary>
/// What the whole app shares: the tag database, the settings, and change notifications that every window and tab listens
/// to, so a change made in one shows in all. Tags changed outside the app (orbitx, an AI agent) are noticed by polling
/// the database; files changed outside the app by each tab's file system watcher.
/// </summary>
public sealed class AppServices : IDisposable
{
    public AppServices(TagStore store, AppSettings settings)
    {
        Store = store;
        Settings = settings;
        Order = new TagOrder(settings);
        Store.CheckExternalChange(); // baseline
    }

    /// <summary>The running app's services (set at start; tests make their own).</summary>
    public static AppServices Current { get; set; } = null!;

    public TagStore Store { get; }
    public AppSettings Settings { get; }
    public TagOrder Order { get; }

    /// <summary>Values or which items have them changed. Raised on the UI thread.</summary>
    public event Action? TagsChanged;

    /// <summary>The contents of these folders changed through the app (copy, move, rename, delete, new folder). UI thread.</summary>
    public event Action<IReadOnlyCollection<string>>? FoldersChanged;

    /// <summary>Quick-access pins changed.</summary>
    public event Action? PinnedChanged;

    /// <summary>Orbits were created, edited, reordered or deleted.</summary>
    public event Action? OrbitsChanged;

    /// <summary>Rules were created, edited or deleted.</summary>
    public event Action? RulesChanged;

    private DispatcherTimer? _poll;
    private Files.FileOperations? _fileOps;
    private Archives.ArchiveService? _archiveOps;

    /// <summary>Undo and redo, shared by every window, like Explorer's.</summary>
    public Files.UndoStack Undo { get; } = new();

    /// <summary>Copy, move, rename, delete and new items, each with an undo step.</summary>
    public Files.FileOperations FileOps => _fileOps ??= new Files.FileOperations(this, Undo);

    /// <summary>Browsing, extracting and making archives.</summary>
    public Archives.ArchiveService ArchiveOps => _archiveOps ??= new Archives.ArchiveService(this);

    /// <summary>The folder rules engine (null until the app starts it; tests may leave it off).</summary>
    public Rules.RulesEngine? Rules { get; set; }
    private IFileSearch? _search;
    private readonly object _searchLock = new();

    /// <summary>
    /// This computer's search engine (Everything or Spotlight), opened the first time it's needed. Blocks while
    /// Everything starts: call it off the UI thread. Throws <see cref="InvalidOperationException"/> with a message for
    /// the user when there's none. Tests replace it with <see cref="SetSearch"/>.
    /// </summary>
    public IFileSearch Search()
    {
        lock (_searchLock) return _search ??= FileSearch.Open(TimeSpan.FromSeconds(5));
    }

    public void SetSearch(IFileSearch search) { lock (_searchLock) _search = search; }

    /// <summary>Starts noticing changes made by other programs. Call once, on the UI thread.</summary>
    public void StartWatching()
    {
        _poll = new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) =>
        {
            if (Store.CheckExternalChange()) TagsChanged?.Invoke();
        });
        _poll.Start();
    }

    public void RaiseTagsChanged()
    {
        Store.CheckExternalChange(); // our own write: don't report it twice
        OnUi(() => TagsChanged?.Invoke());
    }

    public void RaiseFoldersChanged(IEnumerable<string?> folders)
    {
        var set = folders.Where(f => !string.IsNullOrEmpty(f)).Select(f => f!.Length > 1 ? f.TrimEnd('\\', '/') : f)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (set.Count > 0) OnUi(() => FoldersChanged?.Invoke(set));
    }

    public void RaisePinnedChanged() { Settings.Save(); OnUi(() => PinnedChanged?.Invoke()); }
    public void RaiseOrbitsChanged() { Store.CheckExternalChange(); OnUi(() => OrbitsChanged?.Invoke()); }
    public void RaiseRulesChanged() { Store.CheckExternalChange(); OnUi(() => RulesChanged?.Invoke()); }

    private static void OnUi(Action a)
    {
        if (Dispatcher.UIThread.CheckAccess()) a();
        else Dispatcher.UIThread.Post(a);
    }

    public void Dispose()
    {
        Rules?.Dispose();
        _search?.Dispose();
        _poll?.Stop();
        Store.Dispose();
    }
}
