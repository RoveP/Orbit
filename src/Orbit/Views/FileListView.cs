using System.Collections.Concurrent;
using System.Reflection;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Orbit.Views;

/// <summary>
/// The pane's file list (details and icons). When anything on the PC listens to UI Automation (screen readers, but also
/// voice and text tools, meeting and password apps), WPF walks the window's automation tree after every layout. A
/// stock row is about 20 automation elements (its cells, tag chips and texts), so opening a view took seconds and got
/// slower the longer Orbit ran. Here a row is one element, named after its file.
/// </summary>
public sealed class FileListView : ListView
{
    // A subclass doesn't pick up the implicit ListView style (the Fluent theme's): ask for it by type.
    public FileListView() => SetResourceReference(StyleProperty, typeof(ListView));

    protected override AutomationPeer OnCreateAutomationPeer() => new ListPeer(this);

    private sealed class ListPeer(FileListView owner) : ListViewAutomationPeer(owner)
    {
        protected override ItemAutomationPeer CreateItemAutomationPeer(object item) => new LeanRowPeer(item, this);

        // The grid and table patterns read cells from the row peers, which no longer have any.
        public override object? GetPattern(PatternInterface pattern) =>
            pattern is PatternInterface.Grid or PatternInterface.Table ? null : base.GetPattern(pattern);
    }
}

/// <summary>A sidebar list whose rows are one automation element each, for the same reason as <see cref="FileListView"/>.</summary>
public sealed class LeanListBox : ListBox
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ListPeer(this);

    private sealed class ListPeer(LeanListBox owner) : ListBoxAutomationPeer(owner)
    {
        protected override ItemAutomationPeer CreateItemAutomationPeer(object item) => new LeanRowPeer(item, this);
    }
}

/// <summary>A list row as one automation element without children, named by its item's Name property.</summary>
internal sealed class LeanRowPeer(object item, SelectorAutomationPeer owner) : ListBoxItemAutomationPeer(item, owner)
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo?> NameProperties = new();

    protected override List<AutomationPeer>? GetChildrenCore() => null;

    protected override string GetNameCore() =>
        Item is { } i && NameProperties.GetOrAdd(i.GetType(), t => t.GetProperty("Name", typeof(string)))?.GetValue(i) is string { Length: > 0 } name
            ? name
            : base.GetNameCore();
}
