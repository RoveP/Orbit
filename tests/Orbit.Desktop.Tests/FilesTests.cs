using Avalonia.Headless.XUnit;
using Orbit.Desktop.Services.Files;

namespace Orbit.Desktop.Tests;

/// <summary>Copy, move, rename, delete, new folder and file; their undo and redo; tags travelling with copies; the Recycle Bin.</summary>
public sealed class FilesTests : IDisposable
{
    private readonly World _w = new();
    private readonly UndoStack _undo = new();
    private readonly FileOperations _ops;
    private readonly List<string> _changed = [];

    public FilesTests()
    {
        _ops = new FileOperations(_w.Services, _undo);
        _w.Services.FoldersChanged += f => _changed.AddRange(f);
    }

    public void Dispose()
    {
        // Whatever the tests sent to the Recycle Bin goes for good: only items deleted from this test's temp folder.
        if (OperatingSystem.IsWindows())
        {
            var ours = Trash.List().Where(t => t.OriginalPath?.StartsWith(_w.Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) == true).ToList();
            Trash.DeletePermanentlyAsync(ours).GetAwaiter().GetResult();
        }
        _w.Dispose();
    }

    private static string Read(string path) => File.ReadAllText(path);
    private bool InTrash(string original) => Trash.List().Any(t => string.Equals(t.OriginalPath, original, StringComparison.OrdinalIgnoreCase));

    // ---------- copy ----------

    [AvaloniaFact]
    public async Task Copy_into_another_folder_carries_tags_also_inside_folders()
    {
        var a = _w.File("src/a.txt", "hello");
        var docs = _w.Folder("src/Docs");
        var inner = _w.File("src/Docs/sub/note.md", "n");
        _w.Folder("dest");
        _w.Tag("Urgent", a);
        _w.Tag("Team: Red", docs, inner);

        var copies = await _ops.CopyAsync([a, docs], _w.P("dest"));

        Assert.Equal([_w.P("dest/a.txt"), _w.P("dest/Docs")], copies);
        Assert.Equal("hello", Read(_w.P("dest/a.txt")));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(_w.P("dest/a.txt")));
        Assert.Equal(["Team: Red"], _w.TagsOf(_w.P("dest/Docs")));
        Assert.Equal(["Team: Red"], _w.TagsOf(_w.P("dest/Docs/sub/note.md")));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(a)); // the originals keep theirs
        Assert.Contains(_w.P("dest"), _changed);
        Assert.Equal("Undo copy of 2 items", _undo.UndoLabel);
    }

    [AvaloniaFact]
    public async Task Copy_into_the_same_folder_names_copies_like_Explorer()
    {
        var a = _w.File("f/a.txt");
        var docs = _w.Folder("f/v1.2");

        Assert.Equal([_w.P("f/a - Copy.txt"), _w.P("f/v1.2 - Copy")], await _ops.CopyAsync([a, docs], _w.P("f")));
        Assert.Equal([_w.P("f/a - Copy (2).txt")], await _ops.CopyAsync([a], _w.P("f")));
        Assert.True(Directory.Exists(_w.P("f/v1.2 - Copy")));
    }

    [AvaloniaFact]
    public async Task Copy_name_clash_in_another_folder_keeps_both_by_default_or_skips()
    {
        var a = _w.File("src/a.txt", "new");
        _w.File("dest/a.txt", "old");

        Assert.Equal([_w.P("dest/a (2).txt")], await _ops.CopyAsync([a], _w.P("dest")));

        var asked = new List<string>();
        _ops.ResolveConflict = name => { asked.Add(name); return Task.FromResult(ConflictChoice.Skip); };
        Assert.Empty(await _ops.CopyAsync([a], _w.P("dest")));
        Assert.Equal(["a.txt"], asked);
        Assert.Equal("old", Read(_w.P("dest/a.txt")));
    }

    [AvaloniaFact]
    public async Task Copy_two_sources_with_one_name_do_not_collide()
    {
        var a1 = _w.File("x/a.txt", "1");
        var a2 = _w.File("y/a.txt", "2");
        _w.Folder("dest");

        var copies = await _ops.CopyAsync([a1, a2], _w.P("dest"));

        Assert.Equal([_w.P("dest/a.txt"), _w.P("dest/a (2).txt")], copies);
        Assert.Equal("2", Read(_w.P("dest/a (2).txt")));
    }

    [AvaloniaFact]
    public async Task Copy_replace_trashes_what_was_there_and_undo_brings_it_back()
    {
        var a = _w.File("src/a.txt", "new");
        var old = _w.File("dest/a.txt", "old");
        _w.Tag("Keep", old);
        _ops.ResolveConflict = _ => Task.FromResult(ConflictChoice.Replace);

        await _ops.CopyAsync([a], _w.P("dest"));
        Assert.Equal("new", Read(old));
        Assert.True(InTrash(old));

        await _undo.UndoAsync();
        Assert.Equal("old", Read(old));
        Assert.Equal(["Tags: Keep"], _w.TagsOf(old)); // same file again: its tags are back

        await _undo.RedoAsync();
        Assert.Equal("new", Read(old));
    }

    [AvaloniaFact]
    public async Task Copy_undo_removes_the_copies_and_redo_makes_them_again_with_tags()
    {
        var a = _w.File("src/a.txt");
        _w.Folder("dest");
        _w.Tag("Urgent", a);
        await _ops.CopyAsync([a], _w.P("dest"));

        await _undo.UndoAsync();
        Assert.False(File.Exists(_w.P("dest/a.txt")));
        Assert.True(File.Exists(a));
        Assert.Equal("Redo copy of \"a.txt\"", _undo.RedoLabel);

        await _undo.RedoAsync();
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(_w.P("dest/a.txt")));
        Assert.Equal("Undo copy of \"a.txt\"", _undo.UndoLabel);
    }

    [AvaloniaFact]
    public async Task Copy_reports_progress_and_stops_when_cancelled()
    {
        var files = Enumerable.Range(0, 5).Select(i => _w.File($"src/f{i}.bin", new string('x', 1000))).ToList();
        _w.Folder("dest");
        var reports = new List<double>();
        var progress = new SyncProgress(reports.Add);
        await _ops.CopyAsync(files, _w.P("dest"), progress);
        Assert.Equal(1, reports.Last());
        Assert.True(reports.Count >= 5);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        _w.Folder("dest2");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _ops.CopyAsync(files, _w.P("dest2"), null, cts.Token));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_w.P("dest2")));
    }

    /// <summary>Reports straight away (Progress&lt;T&gt; posts to the UI thread, too late for the assert).</summary>
    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) { lock (this) report(value); }
    }

    // ---------- move ----------

    [AvaloniaFact]
    public async Task Move_on_one_volume_keeps_tags_and_undo_redo_move_it_back_and_forth()
    {
        var a = _w.File("src/a.txt");
        var docs = _w.Folder("src/Docs");
        var inner = _w.File("src/Docs/in.txt");
        _w.Folder("dest");
        _w.Tag("Urgent", a, inner);

        var moved = await _ops.MoveAsync([a, docs], _w.P("dest"));

        Assert.Equal([_w.P("dest/a.txt"), _w.P("dest/Docs")], moved);
        Assert.False(File.Exists(a));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(_w.P("dest/a.txt")));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(_w.P("dest/Docs/in.txt")));
        Assert.Contains(_w.P("src"), _changed);
        Assert.Contains(_w.P("dest"), _changed);
        Assert.Equal("Undo move of 2 items", _undo.UndoLabel);

        await _undo.UndoAsync();
        Assert.True(File.Exists(a));
        Assert.True(File.Exists(inner));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(a));

        await _undo.RedoAsync();
        Assert.True(File.Exists(_w.P("dest/Docs/in.txt")));
        Assert.False(Directory.Exists(docs));
    }

    [AvaloniaFact]
    public async Task Move_to_another_volume_copies_carries_tags_and_forgets_the_old_items()
    {
        _ops.SameVolume = (_, _) => false; // as if dest were another drive
        var docs = _w.Folder("src/Docs");
        var inner = _w.File("src/Docs/in.txt", "i");
        _w.Folder("dest");
        _w.Tag("Urgent", docs, inner);
        var urgent = _w.Store.FindTag("Urgent")!;
        Assert.Equal(2, _w.Store.GetTag(urgent.Id)!.Count);

        await _ops.MoveAsync([docs], _w.P("dest"));

        Assert.False(Directory.Exists(docs));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(_w.P("dest/Docs")));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(_w.P("dest/Docs/in.txt")));
        Assert.Equal(2, _w.Store.GetTag(urgent.Id)!.Count); // the old items were forgotten, not counted twice

        await _undo.UndoAsync();
        Assert.Equal("i", Read(inner));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(inner));
        Assert.Equal(2, _w.Store.GetTag(urgent.Id)!.Count);
    }

    [AvaloniaFact]
    public async Task Move_skips_items_already_there_and_refuses_a_folder_into_itself()
    {
        var a = _w.File("f/a.txt");
        var sub = _w.Folder("f/sub");
        Assert.Empty(await _ops.MoveAsync([a], _w.P("f")));
        Assert.False(_undo.CanUndo);

        var ex = await Assert.ThrowsAsync<FileOperationException>(() => _ops.MoveAsync([_w.P("f")], sub));
        Assert.Contains("into itself", ex.Message);
    }

    // ---------- rename ----------

    [AvaloniaFact]
    public async Task Rename_validates_the_name()
    {
        var a = _w.File("f/a.txt");
        _w.File("f/b.txt");

        Assert.Equal("Type a name.", (await Assert.ThrowsAsync<FileOperationException>(() => _ops.RenameAsync(a, "  "))).Message);
        Assert.Contains("can't contain", (await Assert.ThrowsAsync<FileOperationException>(() => _ops.RenameAsync(a, "x/y.txt"))).Message);
        Assert.Contains("already an item named \"b.txt\"", (await Assert.ThrowsAsync<FileOperationException>(() => _ops.RenameAsync(a, "b.txt"))).Message);
        if (OperatingSystem.IsWindows())
        {
            await Assert.ThrowsAsync<FileOperationException>(() => _ops.RenameAsync(a, "a?.txt"));
            await Assert.ThrowsAsync<FileOperationException>(() => _ops.RenameAsync(a, "CON.txt"));
        }
        Assert.False(_undo.CanUndo);
    }

    [AvaloniaFact]
    public async Task Rename_keeps_tags_changes_case_and_undoes_and_redoes()
    {
        var a = _w.File("f/a.txt");
        var folder = _w.Folder("f/Docs");
        _w.Tag("Urgent", a);

        var b = await _ops.RenameAsync(a, "b.txt");
        Assert.Equal(_w.P("f/b.txt"), b);
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(b));
        Assert.Equal("Undo rename to \"b.txt\"", _undo.UndoLabel);
        Assert.Contains(_w.P("f"), _changed);

        await _undo.UndoAsync();
        Assert.True(File.Exists(a));
        await _undo.RedoAsync();
        Assert.True(File.Exists(b));

        // Case only, on a file and a folder: the listing must show the new case.
        await _ops.RenameAsync(b, "B.txt");
        await _ops.RenameAsync(folder, "DOCS");
        var names = Directory.EnumerateFileSystemEntries(_w.P("f")).Select(Path.GetFileName).ToList();
        Assert.Contains("B.txt", names);
        Assert.Contains("DOCS", names);
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(_w.P("f/B.txt")));

        await _undo.UndoAsync();
        Assert.Contains("Docs", Directory.EnumerateFileSystemEntries(_w.P("f")).Select(Path.GetFileName));
    }

    // ---------- delete ----------

    [AvaloniaFact]
    public async Task Delete_to_the_Recycle_Bin_and_undo_restores_with_tags()
    {
        if (!OperatingSystem.IsWindows()) return; // the real Trash isn't touched by tests on macOS
        var a = _w.File("f/a.txt", "keep me");
        var docs = _w.Folder("f/Docs");
        _w.File("f/Docs/in.txt");
        _w.Tag("Urgent", a, docs);
        var urgent = _w.Store.FindTag("Urgent")!.Id;

        await _ops.DeleteAsync([a, docs], permanently: false);
        Assert.False(File.Exists(a));
        Assert.True(InTrash(a));
        Assert.True(InTrash(docs));
        Assert.Equal("Undo delete of 2 items", _undo.UndoLabel);
        Assert.Contains(_w.P("f"), _changed);
        _w.Store.Query([urgent], Orbit.Core.TagMatch.Any); // lets the store notice they're in the Recycle Bin
        Assert.Equal(0, _w.Store.GetTag(urgent)!.Count);

        await _undo.UndoAsync();
        Assert.Equal("keep me", Read(a));
        Assert.True(File.Exists(_w.P("f/Docs/in.txt")));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(a));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(docs));
        Assert.False(InTrash(a));

        await _undo.RedoAsync();
        Assert.False(File.Exists(a));
        await _undo.UndoAsync();
        Assert.True(File.Exists(a));
    }

    [AvaloniaFact]
    public async Task Delete_permanently_forgets_tags_and_has_no_undo()
    {
        var a = _w.File("f/a.txt");
        var docs = _w.Folder("f/Docs");
        var ro = _w.File("f/Docs/readonly.txt");
        File.SetAttributes(ro, FileAttributes.ReadOnly);
        _w.Tag("Urgent", a);

        await _ops.DeleteAsync([a, docs], permanently: true);

        Assert.False(File.Exists(a));
        Assert.False(Directory.Exists(docs));
        Assert.Equal(0, _w.Store.FindTag("Urgent")!.Count);
        Assert.False(_undo.CanUndo);
        Assert.Contains(_w.P("f"), _changed);
    }

    [AvaloniaFact]
    public async Task Undo_delete_says_so_when_the_item_left_the_Recycle_Bin()
    {
        if (!OperatingSystem.IsWindows()) return;
        var a = _w.File("f/a.txt");
        await _ops.DeleteAsync([a], permanently: false);
        await Trash.DeletePermanentlyAsync(Trash.List().Where(t => string.Equals(t.OriginalPath, a, StringComparison.OrdinalIgnoreCase)).ToList());

        var ex = await Assert.ThrowsAsync<FileOperationException>(_undo.UndoAsync);
        Assert.Contains("isn't in the Recycle Bin any more", ex.Message);
        Assert.False(_undo.CanUndo);
        Assert.False(_undo.CanRedo);
    }

    // ---------- Recycle Bin / Trash ----------

    [AvaloniaFact]
    public async Task Trash_round_trip_lists_restores_and_keeps_tags()
    {
        if (!OperatingSystem.IsWindows()) return;
        var a = _w.File("f/a.txt", "abc");
        _w.Tag("Urgent", a);

        var result = Assert.Single(Trash.MoveToTrash([a]));
        Assert.True(result.Trashed);
        Assert.NotNull(result.TrashPath);
        Assert.True(File.Exists(result.TrashPath));

        var item = Assert.Single(Trash.List(), t => string.Equals(t.OriginalPath, a, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("a.txt", item.Name);
        Assert.Equal(result.TrashPath, item.Path, ignoreCase: true);
        Assert.Equal(3, item.Size);
        Assert.True(item.CanRestore);
        Assert.False(item.IsDirectory);
        Assert.True(item.Deleted > DateTime.Now.AddMinutes(-5));

        // Something new took its name meanwhile: it comes back beside it.
        _w.File("f/a.txt", "new");
        var back = Assert.Single(await _ops.RestoreAsync([item]));
        Assert.Equal(_w.P("f/a (2).txt"), back);
        Assert.Equal("abc", Read(back));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(back));
        Assert.DoesNotContain(Trash.List(), t => t.Path == item.Path);
    }

    [AvaloniaFact]
    public async Task Trash_delete_permanently_removes_the_item()
    {
        if (!OperatingSystem.IsWindows()) return;
        var a = _w.File("f/a.txt");
        _w.Tag("Urgent", a);
        Trash.MoveToTrash([a]);
        var item = Trash.List().Single(t => string.Equals(t.OriginalPath, a, StringComparison.OrdinalIgnoreCase));

        await _ops.DeleteFromTrashAsync([item]);

        Assert.False(Path.Exists(item.Path));
        Assert.False(InTrash(a));
        Assert.Equal(0, _w.Store.FindTag("Urgent")!.Count);
    }

    // ---------- new folder and file ----------

    [AvaloniaFact]
    public async Task New_folder_gets_a_free_name_and_undo_removes_it_while_empty()
    {
        var f = _w.Folder("f");
        Assert.Equal(_w.P("f/New folder"), await _ops.NewFolderAsync(f));
        var second = await _ops.NewFolderAsync(f);
        Assert.Equal(_w.P("f/New folder (2)"), second);
        Assert.Equal("Undo new folder", _undo.UndoLabel);
        Assert.Contains(f, _changed);

        await _undo.UndoAsync();
        Assert.False(Directory.Exists(second));
        await _undo.RedoAsync();
        Assert.True(Directory.Exists(second));

        _w.File("f/New folder (2)/x.txt");
        var ex = await Assert.ThrowsAsync<FileOperationException>(_undo.UndoAsync);
        Assert.Contains("isn't empty any more", ex.Message);
        Assert.True(Directory.Exists(second));
    }

    [AvaloniaFact]
    public async Task New_folder_then_rename_is_one_undo_step()
    {
        var f = _w.Folder("f");
        var made = await _ops.NewFolderAsync(f);
        var renamed = await _ops.RenameAsync(made, "Photos");

        Assert.Equal("Undo new folder", _undo.UndoLabel);
        await _undo.UndoAsync();
        Assert.False(Directory.Exists(renamed));
        Assert.False(_undo.CanUndo);
        await _undo.RedoAsync();
        Assert.True(Directory.Exists(renamed));
    }

    [AvaloniaFact]
    public async Task New_file_is_empty_and_undo_keeps_it_once_written()
    {
        var f = _w.Folder("f");
        var path = await _ops.NewFileAsync(f, "notes.md");
        Assert.Equal(_w.P("f/notes.md"), path);
        Assert.Equal(0, new FileInfo(path).Length);
        Assert.Equal(_w.P("f/notes (2).md"), await _ops.NewFileAsync(f, "notes.md"));
        Assert.Equal("Undo new file", _undo.UndoLabel);

        await _undo.UndoAsync();
        Assert.False(File.Exists(_w.P("f/notes (2).md")));

        File.WriteAllText(path, "written");
        await Assert.ThrowsAsync<FileOperationException>(_undo.UndoAsync);
        Assert.Equal("written", Read(path));
        await Assert.ThrowsAsync<FileOperationException>(() => _ops.NewFileAsync(f, ""));
    }

    // ---------- undo stack ----------

    [Fact]
    public async Task Undo_stack_labels_order_and_custom_entries()
    {
        var stack = new UndoStack();
        var changes = 0;
        stack.Changed += () => changes++;
        var log = new List<string>();
        UndoEntry Entry(string name) => new(name, () => { log.Add("undo " + name); return Task.CompletedTask; }, () => { log.Add("redo " + name); return Task.CompletedTask; });

        Assert.False(stack.CanUndo);
        Assert.Null(stack.UndoLabel);
        stack.Push(Entry("add \"Urgent\" on 3 items"));
        stack.Push(Entry("move of 3 items"));
        Assert.Equal("Undo move of 3 items", stack.UndoLabel);
        Assert.Equal(2, changes);

        await stack.UndoAsync();
        await stack.UndoAsync();
        Assert.Equal(["undo move of 3 items", "undo add \"Urgent\" on 3 items"], log);
        Assert.Equal("Redo add \"Urgent\" on 3 items", stack.RedoLabel);
        Assert.False(stack.CanUndo);

        await stack.RedoAsync();
        Assert.Equal("redo add \"Urgent\" on 3 items", log[^1]);
        stack.Push(Entry("rename to \"b\""));
        Assert.False(stack.CanRedo); // a new step clears redo
        Assert.Equal("Undo rename to \"b\"", stack.UndoLabel);
    }
}
