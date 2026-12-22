using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Orbit.Desktop.Views;

/// <summary>Something the palette can do. <paramref name="IconKey"/>: an icon from Styles.axaml; <paramref name="Keys"/>: its shortcut.</summary>
public sealed record PaletteCommand(string Name, string IconKey, Action Run, string? Keys, string Group, bool Enabled = true)
{
    public Geometry? Icon => Application.Current!.Styles.TryGetResource(IconKey, null, out var g) ? g as Geometry : null;
}

/// <summary>Cmd/Ctrl+Shift+P: find any command, view, value or place by typing parts of its name. A layer over the window.</summary>
public partial class CommandPalette : UserControl
{
    /// <summary>Commands used most recently come first among equal matches.</summary>
    private static readonly List<string> Recent = [];
    private List<PaletteCommand> _all = [];

    /// <summary>The palette closed: the list should have the keyboard again.</summary>
    public event Action? Closed;

    public CommandPalette()
    {
        InitializeComponent();
        Query.TextChanged += (_, _) => Filter();
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        Backdrop.PointerPressed += (_, e) =>
        {
            if (e.Source is Visual v && (v == Card || Card.IsVisualAncestorOf(v))) return;
            Close();
            e.Handled = true;
        };
        Results.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(true)?.DataContext is not PaletteCommand c) return;
            e.Handled = true;
            Run(c);
        }, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
    }

    public bool IsOpen => IsVisible;
    public IReadOnlyList<PaletteCommand> Matches { get; private set; } = [];

    public void Open(IEnumerable<PaletteCommand> commands)
    {
        _all = commands.Where(c => c.Enabled).ToList();
        IsVisible = true;
        Query.Text = "";
        Filter();
        Query.Focus();
        // Shown just now: not laid out yet, so the first Focus may not take.
        Dispatcher.UIThread.Post(() => Query.Focus(), DispatcherPriority.Loaded);
    }

    public void Close()
    {
        if (!IsVisible) return;
        IsVisible = false;
        _all = [];
        Results.ItemsSource = null;
        Closed?.Invoke();
    }

    private void Filter()
    {
        var words = (Query.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Matches = _all.Select(c => (c, score: Score(c, words))).Where(x => x.score >= 0)
            .OrderByDescending(x => x.score)
            .ThenBy(x => Recent.IndexOf(x.c.Name) is var i && i >= 0 ? i : int.MaxValue)
            .Select(x => x.c).ToList();
        Results.ItemsSource = Matches;
        Select(0);
        Empty.IsVisible = Matches.Count == 0;
    }

    /// <summary>-1 = no match. Every word must appear in the name or group; word starts and name starts score higher.</summary>
    private static int Score(PaletteCommand c, string[] words)
    {
        var hay = c.Name + " " + c.Group;
        var score = 0;
        foreach (var w in words)
        {
            var i = hay.IndexOf(w, StringComparison.CurrentCultureIgnoreCase);
            if (i < 0) return -1;
            score += i == 0 ? 6 : hay[i - 1] is ' ' or ':' ? 4 : 1;
        }
        return score;
    }

    private void Select(int index)
    {
        if (Matches.Count == 0) return;
        Results.SelectedIndex = index;
        Results.ScrollIntoView(index);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        var n = Matches.Count;
        var i = Results.SelectedIndex;
        switch (e.Key)
        {
            case Key.Escape: Close(); break;
            case Key.Down when n > 0: Select((i + 1) % n); break;
            case Key.Up when n > 0: Select((i - 1 + n) % n); break;
            case Key.PageDown when n > 0: Select(Math.Min(n - 1, i + 8)); break;
            case Key.PageUp when n > 0: Select(Math.Max(0, i - 8)); break;
            case Key.Enter: if (Results.SelectedItem is PaletteCommand c) Run(c); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Run(PaletteCommand c)
    {
        if (!IsVisible) return;
        Recent.Remove(c.Name);
        Recent.Insert(0, c.Name);
        Close();
        // After the palette is gone, so focus and dialogs land on the window.
        Dispatcher.UIThread.Post(c.Run, DispatcherPriority.Input);
    }
}
