using System.IO;
using System.Windows;
using System.Windows.Threading;
using Orbit.Core;

namespace Orbit.Services;

/// <summary>
/// Keeps the counts in the sidebar true when files are deleted outside Orbit (in Explorer, by another program).
/// A check finds where every tagged item is now: items in the Recycle Bin stop counting (their values stay, for when
/// they're restored), and items that are gone for good are forgotten, but only once they've been missing on two checks
/// a few seconds apart, so a file an editor saves by deleting and renaming never loses its values. Runs when Orbit
/// starts and when its window is activated (at most every 20 seconds).
/// </summary>
public static class Tidy
{
    private static readonly HashSet<long> MissingBefore = [];
    private static DateTime _lastRun;
    private static bool _running;
    private static DispatcherTimer? _confirm;

    public static void Soon()
    {
        if (_running || DateTime.UtcNow - _lastRun < TimeSpan.FromSeconds(20)) return;
        _lastRun = DateTime.UtcNow;
        _ = RunAsync();
    }

    private static Task<bool> _current = Task.FromResult(false);

    /// <summary>Runs a check now (after the one in progress, if any). Returns whether any count changed.</summary>
    public static Task<bool> RunAsync()
    {
        var previous = _current;
        return _current = Next();
        async Task<bool> Next()
        {
            await previous;
            return await RunOnceAsync();
        }
    }

    private static async Task<bool> RunOnceAsync()
    {
        _running = true;
        _lastRun = DateTime.UtcNow;
        try
        {
            var before = Counts();
            var missingNow = await Task.Run(() => App.Tags.Query([], TagMatch.Any)
                .Where(i => i.Missing && Path.GetPathRoot(i.LastKnownPath) is { } root && Directory.Exists(root)) // drive offline: keep
                .Select(i => i.ItemId).ToHashSet());
            var gone = missingNow.Where(MissingBefore.Contains).ToList();
            if (gone.Count > 0) App.Tags.ForgetItems(gone);
            MissingBefore.Clear();
            MissingBefore.UnionWith(missingNow.Except(gone));
            if (MissingBefore.Count > 0)
            {
                // Look again shortly to confirm they're really gone.
                _confirm ??= new DispatcherTimer(TimeSpan.FromSeconds(8), DispatcherPriority.Background, (_, _) => { _confirm!.Stop(); _lastRun = default; Soon(); }, Application.Current.Dispatcher);
                _confirm.Stop();
                _confirm.Start();
            }
            var changed = !before.SequenceEqual(Counts());
            if (changed) AppEvents.RaiseTagsChanged();
            return changed;
        }
        catch { return false; }
        finally { _running = false; }
    }

    private static List<(long, int)> Counts() => App.Tags.GetTags().Select(t => (t.Id, t.Count)).OrderBy(c => c.Id).ToList();
}
