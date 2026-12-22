using Orbit.Core;

namespace Orbit.Desktop.Services.Files;

/// <summary>
/// Copy, move, rename, delete and new folder/file, done by Orbit itself on Windows and macOS. Each one records an undo
/// step on <see cref="UndoStack"/>, tells every window which folders changed (<see cref="AppServices.FoldersChanged"/>)
/// and keeps tags right: copies get the tags of their sources, moves to another volume carry them over.
/// Call from the UI thread; the disk work runs on the thread pool. Failures throw <see cref="FileOperationException"/>
/// with a message for the user (after recording and reporting whatever part did get done).
/// </summary>
public sealed class FileOperations(AppServices app, UndoStack undo)
{
    /// <summary>
    /// Asked, on the calling thread, when a copied or moved item's name is taken in another folder (the name is passed).
    /// Not set: keep both ("name (2).ext"). Copies into the same folder never ask: they're "name - Copy.ext".
    /// </summary>
    public Func<string, Task<ConflictChoice>>? ResolveConflict { get; set; }

    /// <summary>Whether two paths are on the same volume (a move there is a rename). Tests replace it.</summary>
    internal Func<string, string, bool> SameVolume { get; set; } = OnSameVolume;

    private TagStore Store => app.Store;

    // ---------- copy and move ----------

    /// <summary>One item to copy or move, decided before any work starts.</summary>
    private sealed record Step(string Source, string Dest, bool ReplaceExisting);

    /// <summary>What a copy or move did: where each item went, and what was replaced (sent to the trash).</summary>
    private sealed class Outcome
    {
        public List<(string Source, string Dest)> Done { get; } = [];
        public List<TrashResult> Replaced { get; } = [];
        public bool TagsChanged { get; set; }
        public Exception? Error { get; set; }
    }

    /// <summary>
    /// Copies items into a folder. Returns the new paths (skipped items have none). Copies get the same tags as their
    /// sources, also the tagged items inside copied folders.
    /// </summary>
    public async Task<IReadOnlyList<string>> CopyAsync(IReadOnlyList<string> sources, string destFolder, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var steps = await PlanAsync(sources, destFolder, move: false);
        var outcome = await Task.Run(() => Execute(steps, move: false, progress, ct), CancellationToken.None);
        if (outcome.Done.Count > 0 || outcome.Replaced.Count > 0) undo.Push(CopyEntry(outcome, destFolder));
        Report(outcome, steps.Select(s => FileNames.Parent(s.Dest)));
        Rethrow(outcome, move: false);
        return outcome.Done.Select(d => d.Dest).ToList();
    }

    /// <summary>
    /// Moves items into a folder. Returns the new paths. On the same volume it's a rename and tags follow by themselves;
    /// to another volume it's a copy and delete, with the tags carried over.
    /// </summary>
    public async Task<IReadOnlyList<string>> MoveAsync(IReadOnlyList<string> sources, string destFolder, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var steps = await PlanAsync(sources, destFolder, move: true);
        var outcome = await Task.Run(() => Execute(steps, move: true, progress, ct), CancellationToken.None);
        if (outcome.Done.Count > 0 || outcome.Replaced.Count > 0) undo.Push(MoveEntry(outcome));
        Report(outcome, steps.SelectMany(s => new[] { FileNames.Parent(s.Source), FileNames.Parent(s.Dest) }));
        Rethrow(outcome, move: true);
        return outcome.Done.Select(d => d.Dest).ToList();
    }

    /// <summary>Decides where each item goes, asking about name clashes. Runs on the calling thread (it may ask the user).</summary>
    private async Task<List<Step>> PlanAsync(IReadOnlyList<string> sources, string destFolder, bool move)
    {
        destFolder = FileNames.Trim(Path.GetFullPath(destFolder));
        if (!Directory.Exists(destFolder)) throw new FileOperationException($"The folder \"{destFolder}\" isn't there any more.");
        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var steps = new List<Step>();
        foreach (var raw in sources)
        {
            var src = FileNames.Trim(Path.GetFullPath(raw));
            var name = Path.GetFileName(src);
            if (!Path.Exists(src) && new FileInfo(src).LinkTarget == null) throw new FileOperationException($"\"{name}\" isn't there any more.");
            var isDir = Directory.Exists(src);
            var sameFolder = FileNames.Same(FileNames.Parent(src) ?? "", destFolder);
            if (move && sameFolder) continue; // already there
            if (isDir && FileNames.IsInside(destFolder, src))
                throw new FileOperationException($"\"{name}\" can't be {(move ? "moved" : "copied")} into itself.");

            string dest;
            var replace = false;
            if (sameFolder) dest = FileNames.CopyName(destFolder, name, isDir, planned);
            else
            {
                dest = Path.Combine(destFolder, name);
                if (planned.Contains(dest)) dest = FileNames.Unique(destFolder, name, isDir, planned); // two sources with one name
                else if (Path.Exists(dest))
                {
                    var choice = ResolveConflict != null ? await ResolveConflict(name) : ConflictChoice.KeepBoth;
                    if (choice == ConflictChoice.Skip) continue;
                    if (choice == ConflictChoice.KeepBoth) dest = FileNames.Unique(destFolder, name, isDir, planned);
                    else if (FileNames.IsInside(src, dest))
                        throw new FileOperationException($"\"{name}\" can't replace the folder it's in.");
                    else replace = true;
                }
            }
            planned.Add(dest);
            steps.Add(new Step(src, dest, replace));
        }
        return steps;
    }

    /// <summary>Does the copy or move. Stops at the first failure or cancel, keeping what was done (it can be undone).</summary>
    private Outcome Execute(IReadOnlyList<Step> steps, bool move, IProgress<double>? progress, CancellationToken ct)
    {
        var outcome = new Outcome();
        try
        {
            var replace = steps.Where(s => s.ReplaceExisting && Path.Exists(s.Dest)).Select(s => s.Dest).ToList();
            if (replace.Count > 0)
            {
                outcome.Replaced.AddRange(Trash.MoveToTrash(replace).Where(r => r.Trashed));
                if (outcome.Replaced.Count < replace.Count)
                    throw new FileOperationException($"Couldn't replace what's there: it couldn't be moved to the {Trash.Name}.");
            }

            // Only what's really copied counts towards progress: a move on the same volume is instant.
            var copying = steps.Where(s => !move || !SameVolume(s.Source, FileNames.Parent(s.Dest)!)).ToList();
            var meter = new Meter(copying.Sum(s => Trash.SizeOf(s.Source)), progress);
            foreach (var step in steps)
            {
                ct.ThrowIfCancellationRequested();
                if (move && !copying.Contains(step)) Rename(step.Source, step.Dest);
                else
                {
                    var tags = Store.TagsUnder(step.Source); // a copy is a new file: it gets these afterwards
                    try { CopyEntry(step.Source, step.Dest, meter, ct); }
                    catch { TryDelete(step.Dest); throw; } // don't leave half a copy behind
                    if (move)
                    {
                        Delete.Permanently(step.Source);
                        if (Store.ForgetGone([step.Source]) > 0) outcome.TagsChanged = true;
                    }
                    if (tags.Count > 0 && Store.AddTags(tags.Select(t => (t.RelativePath.Length == 0 ? step.Dest : Path.Combine(step.Dest, t.RelativePath), (IEnumerable<long>)t.TagIds))) > 0)
                        outcome.TagsChanged = true;
                }
                outcome.Done.Add((step.Source, step.Dest));
            }
            progress?.Report(1);
        }
        catch (Exception ex)
        {
            outcome.Error = ex;
        }
        return outcome;
    }

    /// <summary>Counts copied bytes for the progress callback (0 to 1).</summary>
    private sealed class Meter(long total, IProgress<double>? progress)
    {
        private long _done;
        public void Add(long bytes)
        {
            _done += bytes;
            if (total > 0) progress?.Report(Math.Min(1, (double)_done / total));
        }
    }

    private static void CopyEntry(string src, string dest, Meter meter, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var info = new FileInfo(src);
        var isDir = info.Attributes.HasFlag(FileAttributes.Directory);
        if (info.LinkTarget is { } target)
        {
            // A link stays a link: copying what it points to could be huge, or loop.
            if (isDir) Directory.CreateSymbolicLink(dest, target);
            else File.CreateSymbolicLink(dest, target);
        }
        else if (isDir)
        {
            Directory.CreateDirectory(dest);
            foreach (var entry in Directory.EnumerateFileSystemEntries(src))
                CopyEntry(entry, Path.Combine(dest, Path.GetFileName(entry)), meter, ct);
            try { Directory.SetLastWriteTimeUtc(dest, Directory.GetLastWriteTimeUtc(src)); } catch { /* cosmetic */ }
        }
        else
        {
            File.Copy(src, dest, overwrite: false); // keeps the modified date, like Explorer and Finder
            meter.Add(info.Length);
        }
    }

    /// <summary>A move on one volume: a rename, so the item keeps its file id (and tags).</summary>
    private static void Rename(string from, string to)
    {
        if (Directory.Exists(from) && new FileInfo(from).LinkTarget == null) Directory.Move(from, to);
        else File.Move(from, to);
    }

    /// <summary>Moves one item back for undo: a rename on one volume, otherwise copy, delete and carry the tags.</summary>
    private bool MoveBack(string from, string to)
    {
        if (SameVolume(from, FileNames.Parent(to)!)) { Rename(from, to); return false; }
        var tags = Store.TagsUnder(from);
        CopyEntry(from, to, new Meter(0, null), CancellationToken.None);
        Delete.Permanently(from);
        var changed = Store.ForgetGone([from]) > 0;
        if (tags.Count > 0) changed |= Store.AddTags(tags.Select(t => (t.RelativePath.Length == 0 ? to : Path.Combine(to, t.RelativePath), (IEnumerable<long>)t.TagIds))) > 0;
        return changed;
    }

    private static bool OnSameVolume(string a, string b)
    {
        var ka = FileIdentity.GetKey(a);
        var kb = FileIdentity.GetKey(b);
        if (ka.IsValid && kb.IsValid) return ka.Volume == kb.Volume;
        return string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);
    }

    private UndoEntry CopyEntry(Outcome first, string destFolder)
    {
        var current = first;
        return new UndoEntry("copy of " + FileNames.Count(first.Done.Select(d => d.Source).ToList()),
            Undo: async () =>
            {
                var copies = current.Done.Select(d => d.Dest).ToList();
                var replaced = current.Replaced;
                var tagsChanged = await Task.Run(() =>
                {
                    var existing = copies.Where(Path.Exists).ToList();
                    if (existing.Count > 0) ThrowIfFailed(Trash.MoveToTrash(existing));
                    return RestoreReplaced(replaced);
                });
                app.RaiseFoldersChanged(copies.Select(FileNames.Parent).Append(destFolder));
                if (tagsChanged) app.RaiseTagsChanged();
            },
            Redo: async () =>
            {
                var steps = RedoSteps(current, destFolder);
                current = await Task.Run(() => Execute(steps, move: false, null, CancellationToken.None));
                Report(current, [destFolder]);
                Rethrow(current, move: false);
            });
    }

    private UndoEntry MoveEntry(Outcome first)
    {
        var current = first;
        return new UndoEntry("move of " + FileNames.Count(first.Done.Select(d => d.Source).ToList()),
            Undo: async () =>
            {
                var done = current.Done.ToList();
                var replaced = current.Replaced;
                var tagsChanged = await Task.Run(() =>
                {
                    var changed = false;
                    var back = new List<(string, string)>();
                    foreach (var (source, dest) in Enumerable.Reverse(done))
                    {
                        if (!Path.Exists(dest)) continue; // deleted since: nothing to move back
                        var to = Path.Exists(source) ? FileNames.Unique(FileNames.Parent(source)!, Path.GetFileName(source), Directory.Exists(dest)) : source;
                        Directory.CreateDirectory(FileNames.Parent(to)!);
                        changed |= Wrap("move back", dest, () => MoveBack(dest, to));
                        back.Add((to, dest)); // redo moves it from where it is now
                    }
                    back.Reverse();
                    current = new Outcome();
                    current.Done.AddRange(back);
                    current.Replaced.AddRange(replaced);
                    return RestoreReplaced(replaced) | changed;
                });
                app.RaiseFoldersChanged(done.SelectMany(d => new[] { FileNames.Parent(d.Source), FileNames.Parent(d.Dest) }));
                if (tagsChanged) app.RaiseTagsChanged();
            },
            Redo: async () =>
            {
                var steps = RedoSteps(current, null);
                current = await Task.Run(() => Execute(steps, move: true, null, CancellationToken.None));
                Report(current, steps.SelectMany(s => new[] { FileNames.Parent(s.Source), FileNames.Parent(s.Dest) }));
                Rethrow(current, move: true);
            });
    }

    /// <summary>
    /// The same copy or move again, to the same names: what was replaced last time (and put back by undo) is replaced
    /// again; anything else now in the way is kept ("name (2)").
    /// </summary>
    private static List<Step> RedoSteps(Outcome last, string? sameFolderCopy)
    {
        var replaced = last.Replaced.Select(r => r.OriginalPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var steps = new List<Step>();
        foreach (var (source, dest) in last.Done)
        {
            if (!Path.Exists(source)) continue;
            var folder = FileNames.Parent(dest)!;
            var target = dest;
            var replace = replaced.Contains(dest) && Path.Exists(dest);
            if (!replace && FileNames.Taken(dest, planned))
                target = sameFolderCopy != null && FileNames.Same(FileNames.Parent(source)!, folder)
                    ? FileNames.CopyName(folder, Path.GetFileName(source), Directory.Exists(source), planned)
                    : FileNames.Unique(folder, Path.GetFileName(dest), Directory.Exists(source), planned);
            planned.Add(target);
            steps.Add(new Step(source, target, replace));
        }
        return steps;
    }

    /// <summary>Puts back what a copy or move replaced. Returns whether tag counts may have changed.</summary>
    private static bool RestoreReplaced(IReadOnlyList<TrashResult> replaced)
    {
        foreach (var r in replaced)
            if (r.TrashPath != null && Path.Exists(r.TrashPath)) Trash.Restore(Trash.At(r.TrashPath, r.OriginalPath));
        return replaced.Count > 0;
    }

    private void Report(Outcome outcome, IEnumerable<string?> folders)
    {
        app.RaiseFoldersChanged(folders.Concat(outcome.Replaced.Select(r => FileNames.Parent(r.OriginalPath))));
        if (outcome.TagsChanged || outcome.Replaced.Count > 0) app.RaiseTagsChanged();
    }

    /// <summary>Throws what stopped a copy or move (after what was done has been recorded and reported).</summary>
    private static void Rethrow(Outcome outcome, bool move)
    {
        if (outcome.Error is null) return;
        if (outcome.Error is IOException or UnauthorizedAccessException)
            throw new FileOperationException($"Couldn't {(move ? "move" : "copy")} everything: {outcome.Error.Message}", outcome.Error);
        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(outcome.Error); // cancelled, or already a message for the user
    }

    // ---------- rename ----------

    private (UndoEntry Entry, string[] Path)? _lastNew;

    /// <summary>
    /// Renames an item. Returns the new path. A case-only change ("a.txt" to "A.txt") works on file systems that ignore
    /// case. Renaming a new folder or file right after making it stays one undo step, like Explorer.
    /// </summary>
    public async Task<string> RenameAsync(string path, string newName)
    {
        path = FileNames.Trim(Path.GetFullPath(path));
        var name = FileNames.Validate(newName);
        var oldName = Path.GetFileName(path);
        if (name == oldName) return path;
        var folder = FileNames.Parent(path)!;
        var dest = Path.Combine(folder, name);
        await Task.Run(() =>
        {
            if (!Path.Exists(path)) throw new FileOperationException($"\"{oldName}\" isn't there any more.");
            // On a file system that ignores case, "A.txt" exists already: it's this same item.
            if (Path.Exists(dest) && !IsSameItem(path, dest))
                throw new FileOperationException($"There's already an item named \"{name}\" here.");
            Wrap("rename", path, () => { RenameTo(path, dest); return true; });
        });

        if (_lastNew is { } n && ReferenceEquals(undo.Peek(), n.Entry) && FileNames.Same(n.Path[0], path)) n.Path[0] = dest;
        else
            undo.Push(new UndoEntry($"rename to \"{name}\"",
                Undo: () => RenameStep(dest, path),
                Redo: () => RenameStep(path, dest)));
        app.RaiseFoldersChanged([folder]);
        return dest;
    }

    private async Task RenameStep(string from, string to)
    {
        await Task.Run(() =>
        {
            if (!Path.Exists(from)) throw new FileOperationException($"\"{Path.GetFileName(from)}\" isn't there any more.");
            if (Path.Exists(to) && !IsSameItem(from, to)) throw new FileOperationException($"There's already an item named \"{Path.GetFileName(to)}\" here.");
            Wrap("rename", from, () => { RenameTo(from, to); return true; });
        });
        app.RaiseFoldersChanged([FileNames.Parent(from)]);
    }

    private static bool IsSameItem(string a, string b)
    {
        var ka = FileIdentity.GetKey(a);
        return ka.IsValid ? ka == FileIdentity.GetKey(b) : string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static void RenameTo(string from, string to)
    {
        if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            // Case only: through a temporary name, which every file system accepts.
            var temp = from + ".orbit-" + Guid.NewGuid().ToString("N")[..6];
            Rename(from, temp);
            Rename(temp, to);
        }
        else Rename(from, to);
    }

    // ---------- delete ----------

    /// <summary>
    /// Sends items to the Recycle Bin / Trash (undo puts them back), or deletes them for good (no undo; ask the user
    /// first). Items that couldn't be deleted are named in the exception, after the others are done.
    /// </summary>
    public async Task DeleteAsync(IReadOnlyList<string> paths, bool permanently)
    {
        var list = paths.Select(p => FileNames.Trim(Path.GetFullPath(p))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (list.Count == 0) return;
        var folders = list.Select(FileNames.Parent).ToList();
        if (permanently)
        {
            var (errors, tagsChanged) = await Task.Run(() =>
            {
                var errors = new List<string>();
                foreach (var p in list)
                {
                    try { Delete.Permanently(p); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { errors.Add($"\"{Path.GetFileName(p)}\": {ex.Message}"); }
                }
                return (errors, Store.ForgetGone(list) > 0);
            });
            app.RaiseFoldersChanged(folders);
            if (tagsChanged) app.RaiseTagsChanged();
            if (errors.Count > 0) throw new FileOperationException("Couldn't delete " + string.Join("\n", errors));
            return;
        }

        var (results, tagged) = await Task.Run(() =>
        {
            var tagged = list.Any(p => Store.TagsUnder(p).Count > 0); // tag counts leave out what's in the trash
            return (Trash.MoveToTrash(list), tagged);
        });
        var trashed = results.Where(r => r.Trashed).ToList();
        if (trashed.Count > 0) undo.Push(DeleteEntry(trashed, tagged));
        app.RaiseFoldersChanged(folders);
        if (tagged && trashed.Count > 0) app.RaiseTagsChanged();
        ThrowIfFailed(results);
    }

    private UndoEntry DeleteEntry(List<TrashResult> first, bool tagged)
    {
        var current = first;
        return new UndoEntry("delete of " + FileNames.Count(first.Select(r => r.OriginalPath).ToList()),
            Undo: async () =>
            {
                var items = current;
                var (back, missing) = await Task.Run(() =>
                {
                    var back = new List<string>();
                    var missing = 0;
                    foreach (var r in items)
                    {
                        var item = FindInTrash(r);
                        if (item == null) { missing++; continue; }
                        back.Add(Trash.Restore(item));
                    }
                    return (back, missing);
                });
                // Redo deletes them where they are now (a restored item gets "name (2)" if its name was taken meanwhile).
                current = back.Select(p => new TrashResult(p, true, null, null)).ToList();
                app.RaiseFoldersChanged(back.Select(FileNames.Parent));
                if (tagged) app.RaiseTagsChanged();
                if (missing > 0)
                    throw new FileOperationException(missing == 1 && items.Count == 1
                        ? $"\"{Path.GetFileName(items[0].OriginalPath)}\" isn't in the {Trash.Name} any more (emptied, or deleted for good)."
                        : $"{missing} of the items aren't in the {Trash.Name} any more (emptied, or deleted for good).");
            },
            Redo: async () =>
            {
                var paths = current.Select(r => r.OriginalPath).Where(Path.Exists).ToList();
                var results = await Task.Run(() => Trash.MoveToTrash(paths));
                current = results.Where(r => r.Trashed).ToList();
                app.RaiseFoldersChanged(paths.Select(FileNames.Parent));
                if (tagged) app.RaiseTagsChanged();
                ThrowIfFailed(results);
            });
    }

    /// <summary>Where a trashed item is now: where the system said it went, or (Windows) the newest one deleted from there.</summary>
    private static TrashItem? FindInTrash(TrashResult r)
    {
        if (r.TrashPath != null && Path.Exists(r.TrashPath)) return Trash.At(r.TrashPath, r.OriginalPath);
        if (!OperatingSystem.IsWindows()) return null;
        return WindowsRecycleBin.List(Path.GetPathRoot(r.OriginalPath))
            .Where(t => FileNames.Same(t.OriginalPath!, r.OriginalPath)).MaxBy(t => t.Deleted);
    }

    private static void ThrowIfFailed(IEnumerable<TrashResult> results)
    {
        var errors = results.Where(r => r.Error != null).Select(r => r.Error!).ToList();
        if (errors.Count > 0) throw new FileOperationException(string.Join("\n", errors));
    }

    // ---------- Recycle Bin / Trash view ----------

    /// <summary>Puts items from the Recycle Bin / Trash back and refreshes the folders and counts. Returns where each went.</summary>
    public async Task<IReadOnlyList<string>> RestoreAsync(IReadOnlyList<TrashItem> items)
    {
        var restored = await Trash.RestoreAsync(items);
        app.RaiseFoldersChanged(restored.Select(FileNames.Parent));
        app.RaiseTagsChanged(); // restored items count again
        return restored;
    }

    /// <summary>Deletes items in the Recycle Bin / Trash for good (ask the user first) and forgets their tags.</summary>
    public async Task DeleteFromTrashAsync(IReadOnlyList<TrashItem> items)
    {
        await Trash.DeletePermanentlyAsync(items);
        await ForgetAsync(items);
    }

    /// <summary>Empties the Recycle Bin / Trash (ask the user first) and forgets the tags of what was in it.</summary>
    public async Task EmptyTrashAsync()
    {
        var items = await Task.Run(Trash.List);
        await Trash.EmptyAsync();
        await ForgetAsync(items);
    }

    // The database may still hold a trashed item under its original path (it learns the trash path only when a query
    // finds it there), so look under both. ForgetGone only drops items whose file is really gone.
    private async Task ForgetAsync(IReadOnlyList<TrashItem> items)
    {
        var paths = items.Select(i => i.Path).Concat(items.Select(i => i.OriginalPath).OfType<string>()).ToList();
        if (await Task.Run(() => Store.ForgetGone(paths)) > 0) app.RaiseTagsChanged();
    }

    // ---------- new folder and file ----------

    /// <summary>Makes a folder: "New folder", or "New folder (2)" when taken. Returns its path.</summary>
    public Task<string> NewFolderAsync(string parent, string? name = null) => NewItemAsync(parent, name ?? "New folder", isFile: false);

    /// <summary>Makes an empty file: the name, or "name (2).ext" when taken. Returns its path.</summary>
    public Task<string> NewFileAsync(string parent, string name) => NewItemAsync(parent, name, isFile: true);

    private async Task<string> NewItemAsync(string parent, string name, bool isFile)
    {
        name = FileNames.Validate(name);
        parent = FileNames.Trim(Path.GetFullPath(parent));
        var path = await Task.Run(() =>
        {
            var p = FileNames.Unique(parent, name, !isFile);
            Wrap("create", p, () => { Create(p, isFile); return true; });
            return p;
        });
        // The path box follows a rename right after (see RenameAsync).
        var current = new[] { path };
        var entry = new UndoEntry(isFile ? "new file" : "new folder",
            Undo: async () =>
            {
                var p = current[0];
                await Task.Run(() =>
                {
                    if (!(isFile ? File.Exists(p) : Directory.Exists(p))) return;
                    if (isFile ? new FileInfo(p).Length > 0 : Directory.EnumerateFileSystemEntries(p).Any())
                        throw new FileOperationException($"\"{Path.GetFileName(p)}\" isn't empty any more, so it was left alone.");
                    Wrap("delete", p, () => { Delete.Permanently(p); return true; }); // empty: nothing to keep in the trash
                });
                app.RaiseFoldersChanged([FileNames.Parent(p)]);
            },
            Redo: async () =>
            {
                var p = current[0];
                await Task.Run(() => { if (!Path.Exists(p)) Wrap("create", p, () => { Create(p, isFile); return true; }); });
                app.RaiseFoldersChanged([FileNames.Parent(p)]);
            });
        undo.Push(entry);
        _lastNew = (entry, current);
        app.RaiseFoldersChanged([parent]);
        return path;
    }

    private static void Create(string path, bool isFile)
    {
        if (isFile) new FileStream(path, FileMode.CreateNew).Dispose();
        else Directory.CreateDirectory(path);
    }

    // ---------- helpers ----------

    private static void TryDelete(string path)
    {
        try { Delete.Permanently(path); } catch { /* best effort: it's our own half-made copy */ }
    }

    /// <summary>Runs disk work, turning IO errors into a message for the user: "Couldn't rename "a.txt": …".</summary>
    private static T Wrap<T>(string verb, string path, Func<T> work)
    {
        try { return work(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FileOperationException($"Couldn't {verb} \"{Path.GetFileName(path)}\": {ex.Message}", ex);
        }
    }
}
