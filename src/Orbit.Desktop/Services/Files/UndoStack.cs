namespace Orbit.Desktop.Services.Files;

/// <summary>
/// One step that can be undone and redone: a file operation, or a tagging change pushed by the view model.
/// The delegates throw <see cref="FileOperationException"/> when they can't do it (the message is for the user).
/// </summary>
/// <param name="Label">What it was, to follow "Undo " or "Redo ": "move of 3 items", "rename to \"b.txt\"".</param>
public sealed record UndoEntry(string Label, Func<Task> Undo, Func<Task> Redo);

/// <summary>
/// App-wide undo and redo (Ctrl+Z / Ctrl+Y), shared by all windows like Explorer's. Use it from the UI thread.
/// </summary>
public sealed class UndoStack
{
    private const int Limit = 100;
    private readonly LinkedList<UndoEntry> _undo = new(); // last = newest
    private readonly Stack<UndoEntry> _redo = new();
    private bool _busy;

    /// <summary>Something was pushed, undone or redone: menus and buttons should look again.</summary>
    public event Action? Changed;

    public bool CanUndo => _undo.Count > 0 && !_busy;
    public bool CanRedo => _redo.Count > 0 && !_busy;

    /// <summary>"Undo move of 3 items", or null when there's nothing to undo.</summary>
    public string? UndoLabel => _undo.Last is { } n ? "Undo " + n.Value.Label : null;

    /// <summary>"Redo move of 3 items", or null when there's nothing to redo.</summary>
    public string? RedoLabel => _redo.TryPeek(out var e) ? "Redo " + e.Label : null;

    /// <summary>Records a step that was just done. Clears what could be redone, like every editor.</summary>
    public void Push(UndoEntry entry)
    {
        _undo.AddLast(entry);
        _redo.Clear();
        while (_undo.Count > Limit) _undo.RemoveFirst();
        Changed?.Invoke();
    }

    /// <summary>The newest step, so "new folder then rename it" can stay one step.</summary>
    internal UndoEntry? Peek() => _undo.Last?.Value;

    /// <summary>
    /// Undoes the newest step. If it fails the step is dropped (it can't be undone any more) and the exception is
    /// rethrown for the caller to show. Does nothing while another undo or redo is running.
    /// </summary>
    public async Task UndoAsync()
    {
        if (_busy || _undo.Last is not { } node) return;
        _undo.RemoveLast();
        await Step(node.Value, node.Value.Undo, () => _redo.Push(node.Value));
    }

    /// <summary>Redoes the step undone last. Same rules as <see cref="UndoAsync"/>.</summary>
    public async Task RedoAsync()
    {
        if (_busy || !_redo.TryPop(out var entry)) return;
        await Step(entry, entry.Redo, () => _undo.AddLast(entry));
    }

    private async Task Step(UndoEntry entry, Func<Task> work, Action done)
    {
        _busy = true;
        Changed?.Invoke();
        try
        {
            await work();
            done();
        }
        finally
        {
            _busy = false;
            Changed?.Invoke();
        }
    }
}
