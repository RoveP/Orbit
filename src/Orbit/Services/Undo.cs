using System.Windows;

namespace Orbit.Services;

/// <summary>
/// App-wide undo/redo (Ctrl+Z / Ctrl+Y) for renames, moves, copies, deletes to the Recycle Bin, new folders and tag changes.
/// Shared by all windows, like Explorer's.
/// </summary>
public static class Undo
{
    private static readonly Stack<UndoAction> UndoStack = new();
    private static readonly Stack<UndoAction> RedoStack = new();
    private static bool _busy;

    public static event Action? Changed;

    public static string? UndoText => UndoStack.TryPeek(out var a) ? "Undo " + a.Description : null;
    public static string? RedoText => RedoStack.TryPeek(out var a) ? "Redo " + a.Description : null;

    public static void Push(UndoAction action)
    {
        UndoStack.Push(action);
        RedoStack.Clear();
        while (UndoStack.Count > 100) TrimOldest();
        Changed?.Invoke();
    }

    private static void TrimOldest()
    {
        var items = UndoStack.ToArray();
        UndoStack.Clear();
        foreach (var a in items.Take(items.Length - 1).Reverse()) UndoStack.Push(a);
    }

    public static Task UndoAsync(Window owner) => Step(owner, UndoStack, RedoStack, undo: true);
    public static Task RedoAsync(Window owner) => Step(owner, RedoStack, UndoStack, undo: false);

    private static async Task Step(Window owner, Stack<UndoAction> from, Stack<UndoAction> to, bool undo)
    {
        if (_busy || !from.TryPop(out var action)) return;
        _busy = true;
        try
        {
            var ok = undo ? await action.UndoAsync(owner) : await action.RedoAsync(owner);
            if (ok) to.Push(action);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, $"Couldn't {(undo ? "undo" : "redo")} {action.Description}.\n\n{ex.Message}", "Orbit");
        }
        finally
        {
            _busy = false;
            Changed?.Invoke();
        }
    }

    // ---------- operations that record themselves ----------

    /// <summary>Copies or moves with Windows' dialog, then records what actually happened (renamed copies, skipped files).</summary>
    public static async Task<bool> CopyOrMoveAsync(IReadOnlyList<string> files, string destDir, bool move, Window owner)
    {
        var before = Snapshot(destDir);
        var tags = TagCarry.Capture(files); // copies are new files: they get these tags afterwards
        var ok = move ? await Shell.MoveAsync(files, destDir, owner) : await Shell.CopyAsync(files, destDir, owner);
        var created = Snapshot(destDir).Except(before, StringComparer.OrdinalIgnoreCase).ToList();
        if (move)
        {
            var moved = files
                .Select(f => (From: f.TrimEnd('\\'), To: Path.Combine(destDir, Path.GetFileName(f.TrimEnd('\\')))))
                .Where(p => !Path.Exists(p.From) && Path.Exists(p.To))
                .ToList();
            // Same drive: the tags already followed (same file id). Another drive: Windows copied and deleted, so carry them.
            TagCarry.Apply(tags, moved.Select(m => (m.From, m.To)));
            if (!tags.IsEmpty && App.Tags.ForgetGone(moved.Select(m => m.From)) > 0) AppEvents.RaiseTagsChanged();
            if (moved.Count > 0) Push(new MoveAction(moved));
        }
        else
        {
            TagCarry.Apply(tags, TagCarry.MatchCopies(files, created));
            if (created.Count > 0) Push(new CopyAction(files.ToList(), destDir, created, tags));
        }
        AppEvents.RaiseFoldersChanged(files.Select(Path.GetDirectoryName).Append(destDir));
        return ok;
    }

    public static async Task<bool> RecycleAsync(IReadOnlyList<string> paths, Window owner)
    {
        var ok = await Shell.DeleteAsync(paths, permanent: false, owner);
        var gone = paths.Where(p => !Path.Exists(p)).ToList();
        if (gone.Count > 0) Push(new DeleteAction(gone));
        AppEvents.RaiseFoldersChanged(paths.Select(Path.GetDirectoryName));
        return ok;
    }

    private static HashSet<string> Snapshot(string dir)
    {
        try { return new HashSet<string>(Directory.EnumerateFileSystemEntries(dir), StringComparer.OrdinalIgnoreCase); }
        catch { return new HashSet<string>(StringComparer.OrdinalIgnoreCase); }
    }

    /// <summary>Adds or removes a tag on the paths that don't already have that state, and records exactly those.</summary>
    public static void ChangeTag(IReadOnlyList<string> paths, long tagId, bool add)
    {
        var affected = paths.Where(p => App.Tags.GetTagIds(p).Contains(tagId) != add).ToList();
        if (affected.Count == 0) return;
        if (add) App.Tags.AddTag(affected, tagId); else App.Tags.RemoveTag(affected, tagId);
        AppEvents.RaiseTagsChanged();
        var name = App.Tags.GetTag(tagId)?.FullName ?? "value";
        Push(new TagAction(affected, tagId, add, $"{(add ? "add" : "remove")} \"{name}\" on {Count(affected)}"));
    }

    /// <summary>Runs several recorded changes and folds them into one undo step.</summary>
    public static void Batch(string description, Action work)
    {
        var mark = UndoStack.Count;
        work();
        var parts = new List<UndoAction>();
        while (UndoStack.Count > mark) parts.Insert(0, UndoStack.Pop());
        if (parts.Count > 0) Push(new GroupAction(description, parts));
    }

    /// <summary>"New folder" then renaming it is one step to undo, like Explorer.</summary>
    public static bool FollowNewFolderRename(string from, string to)
    {
        if (UndoStack.TryPeek(out var a) && a is NewFolderAction nf && nf.Path.Equals(from, StringComparison.OrdinalIgnoreCase))
        {
            nf.Renamed(to);
            return true;
        }
        return false;
    }

    internal static string Count(IReadOnlyCollection<string> paths) =>
        paths.Count == 1 ? $"\"{Path.GetFileName(paths.First().TrimEnd('\\'))}\"" : $"{paths.Count} items";
}

public abstract class UndoAction(string description)
{
    public string Description { get; } = description;
    public abstract Task<bool> UndoAsync(Window owner);
    public abstract Task<bool> RedoAsync(Window owner);
}

public sealed class RenameAction(string from, string to) : UndoAction($"rename to \"{Path.GetFileName(to)}\"")
{
    public override Task<bool> UndoAsync(Window owner) => Task.FromResult(Move(to, from));
    public override Task<bool> RedoAsync(Window owner) => Task.FromResult(Move(from, to));

    private static bool Move(string a, string b)
    {
        if (Directory.Exists(a))
        {
            if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) { Directory.Move(a, b + ".~rename"); Directory.Move(b + ".~rename", b); }
            else Directory.Move(a, b);
        }
        else File.Move(a, b);
        AppEvents.RaiseFoldersChanged([Path.GetDirectoryName(a)]);
        return true;
    }
}

public sealed class MoveAction(List<(string From, string To)> moves) : UndoAction("move of " + Undo.Count(moves.Select(m => m.From).ToList()))
{
    public override Task<bool> UndoAsync(Window owner) => MoveAll(moves.Select(m => (m.To, m.From)).ToList(), owner);
    public override Task<bool> RedoAsync(Window owner) => MoveAll(moves, owner);

    private static async Task<bool> MoveAll(List<(string From, string To)> list, Window owner)
    {
        var tags = TagCarry.Capture(list.Select(m => m.From).Where(Path.Exists)); // for moves between drives
        foreach (var g in list.GroupBy(m => Path.GetDirectoryName(m.To)!, StringComparer.OrdinalIgnoreCase))
            await Shell.MoveAsync(g.Select(m => m.From).Where(Path.Exists).ToList(), g.Key, owner);
        TagCarry.Apply(tags, list.Where(m => Path.Exists(m.To)));
        if (!tags.IsEmpty && App.Tags.ForgetGone(list.Select(m => m.From)) > 0) AppEvents.RaiseTagsChanged();
        AppEvents.RaiseFoldersChanged(list.SelectMany(m => new[] { Path.GetDirectoryName(m.From), Path.GetDirectoryName(m.To) }));
        return true;
    }
}

public sealed class CopyAction(List<string> sources, string destDir, List<string> created, TagCarry.Snapshot tags) : UndoAction("copy of " + Undo.Count(sources))
{
    private List<string> _created = created;

    public override async Task<bool> UndoAsync(Window owner)
    {
        var existing = _created.Where(Path.Exists).ToList();
        if (existing.Count > 0) await Shell.DeleteAsync(existing, permanent: false, owner);
        AppEvents.RaiseFoldersChanged([destDir]);
        return true;
    }

    public override async Task<bool> RedoAsync(Window owner)
    {
        var before = new HashSet<string>(Directory.EnumerateFileSystemEntries(destDir), StringComparer.OrdinalIgnoreCase);
        await Shell.CopyAsync(sources.Where(Path.Exists).ToList(), destDir, owner);
        _created = Directory.EnumerateFileSystemEntries(destDir).Where(p => !before.Contains(p)).ToList();
        TagCarry.Apply(tags, TagCarry.MatchCopies(sources, _created));
        AppEvents.RaiseFoldersChanged([destDir]);
        return true;
    }
}

public sealed class DeleteAction(List<string> paths) : UndoAction("delete of " + Undo.Count(paths))
{
    public override Task<bool> UndoAsync(Window owner)
    {
        var missing = RecycleBin.Restore(paths);
        AppEvents.RaiseFoldersChanged(paths.Select(Path.GetDirectoryName));
        if (missing.Count > 0)
            MessageBox.Show(owner, $"{missing.Count} item{(missing.Count == 1 ? "" : "s")} couldn't be found in the Recycle Bin (emptied, or deleted permanently).", "Undo delete");
        return Task.FromResult(missing.Count < paths.Count);
    }

    public override async Task<bool> RedoAsync(Window owner)
    {
        await Shell.DeleteAsync(paths.Where(Path.Exists).ToList(), permanent: false, owner);
        AppEvents.RaiseFoldersChanged(paths.Select(Path.GetDirectoryName));
        return true;
    }
}

/// <summary>A new, empty folder or file. Undo only removes it while it's still empty.</summary>
public sealed class NewFolderAction(string path, bool isFile = false) : UndoAction(isFile ? "new file" : "new folder")
{
    private string _path = path;
    public string Path => _path;

    /// <summary>The new item was renamed right after it was made (the usual case): follow it.</summary>
    public void Renamed(string newPath) => _path = newPath;

    public override async Task<bool> UndoAsync(Window owner)
    {
        if (!(isFile ? File.Exists(_path) : Directory.Exists(_path))) return true;
        if (isFile ? new FileInfo(_path).Length > 0 : Directory.EnumerateFileSystemEntries(_path).Any())
        {
            MessageBox.Show(owner, $"\"{System.IO.Path.GetFileName(_path)}\" isn't empty any more, so it was left alone.", isFile ? "Undo new file" : "Undo new folder");
            return false;
        }
        await Shell.DeleteAsync([_path], permanent: false, owner);
        AppEvents.RaiseFoldersChanged([System.IO.Path.GetDirectoryName(_path)]);
        return true;
    }

    public override Task<bool> RedoAsync(Window owner)
    {
        if (isFile) { if (!File.Exists(_path)) File.Create(_path).Dispose(); }
        else Directory.CreateDirectory(_path);
        AppEvents.RaiseFoldersChanged([System.IO.Path.GetDirectoryName(_path)]);
        return Task.FromResult(true);
    }
}

public sealed class TagAction(List<string> paths, long tagId, bool added, string description) : UndoAction(description)
{
    public override Task<bool> UndoAsync(Window owner) => Apply(!added);
    public override Task<bool> RedoAsync(Window owner) => Apply(added);

    private Task<bool> Apply(bool add)
    {
        if (App.Tags.GetTag(tagId) == null) throw new InvalidOperationException("That value has been deleted.");
        var existing = paths.Where(Path.Exists).ToList();
        if (add) App.Tags.AddTag(existing, tagId); else App.Tags.RemoveTag(existing, tagId);
        AppEvents.RaiseTagsChanged();
        return Task.FromResult(true);
    }
}

/// <summary>Something that made new files or folders (extracting, compressing): undo recycles them, redo makes them again.</summary>
public sealed class CreatedAction(string description, List<string> created, Func<List<string>> redo) : UndoAction(description)
{
    private List<string> _created = created;

    public override async Task<bool> UndoAsync(Window owner)
    {
        var existing = _created.Where(Path.Exists).ToList();
        if (existing.Count > 0) await Shell.DeleteAsync(existing, permanent: false, owner);
        AppEvents.RaiseFoldersChanged(_created.Select(Path.GetDirectoryName));
        return true;
    }

    public override async Task<bool> RedoAsync(Window owner)
    {
        _created = await Task.Run(redo);
        AppEvents.RaiseFoldersChanged(_created.Select(Path.GetDirectoryName));
        return true;
    }
}

/// <summary>Several actions undone and redone as one (e.g. "Remove all tags").</summary>
public sealed class GroupAction(string description, List<UndoAction> parts) : UndoAction(description)
{
    public override async Task<bool> UndoAsync(Window owner)
    {
        foreach (var p in Enumerable.Reverse(parts)) await p.UndoAsync(owner);
        return true;
    }

    public override async Task<bool> RedoAsync(Window owner)
    {
        foreach (var p in parts) await p.RedoAsync(owner);
        return true;
    }
}

/// <summary>Puts items back from the Recycle Bin using the shell's own "undelete" (same as Restore in Explorer).</summary>
public static class RecycleBin
{
    /// <summary>Restores the most recently recycled item for each path. Returns the paths it couldn't find.</summary>
    public static List<string> Restore(IReadOnlyCollection<string> originalPaths)
    {
        var want = originalPaths.Select(p => p.TrimEnd('\\')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var best = new Dictionary<string, (dynamic Item, DateTime When)>(StringComparer.OrdinalIgnoreCase);
        var type = Type.GetTypeFromProgID("Shell.Application") ?? throw new InvalidOperationException("The Windows shell isn't available.");
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic bin = shell.NameSpace(10);
        foreach (dynamic item in bin.Items())
        {
            string? from = item.ExtendedProperty("System.Recycle.DeletedFrom") as string;
            if (from == null) continue;
            string name = item.Name;
            // The shown name may hide the extension: try it with and without.
            var full = Path.Combine(from, name);
            var match = want.Contains(full) ? full
                : want.FirstOrDefault(w => string.Equals(Path.GetDirectoryName(w), from.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                                           && Path.GetFileNameWithoutExtension(w).Equals(name, StringComparison.OrdinalIgnoreCase));
            if (match == null) continue;
            var when = item.ExtendedProperty("System.Recycle.DateDeleted") is DateTime d ? d : DateTime.MinValue;
            if (!best.TryGetValue(match, out var cur) || when > cur.When) best[match] = (item, when);
        }
        foreach (var (_, (item, _)) in best) item.InvokeVerb("undelete");
        return want.Where(w => !best.ContainsKey(w)).ToList();
    }
}
