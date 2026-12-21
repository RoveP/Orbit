using System.Windows;
using System.Windows.Input;

namespace Orbit.Views;

/// <summary>One thing the palette can run.</summary>
public sealed record PaletteCommand(string Name, string Glyph, Action Run, string? Keys = null, string Group = "", bool Enabled = true);

/// <summary>Ctrl+Shift+P: type to find any command, tag or pinned folder; Enter runs it.</summary>
public partial class CommandPalette : Window
{
    private readonly List<PaletteCommand> _all;
    private bool _closing;

    // Most recently run first, across palettes in this session.
    private static readonly List<string> Recent = [];

    public CommandPalette(Window owner, IEnumerable<PaletteCommand> commands)
    {
        InitializeComponent();
        Owner = owner;
        _all = commands.Where(c => c.Enabled).ToList();
        Loaded += (_, _) =>
        {
            Left = owner.Left + (owner.ActualWidth - ActualWidth) / 2;
            Top = owner.Top + 70;
            if (owner.WindowState == WindowState.Maximized)
            {
                var wa = SystemParameters.WorkArea;
                Left = wa.Left + (wa.Width - ActualWidth) / 2;
                Top = wa.Top + 70;
            }
            Query.Focus();
        };
        Filter();
    }

    private void Filter()
    {
        var words = Query.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matches = _all
            .Select(c => (c, score: Score(c, words)))
            .Where(x => x.score >= 0)
            .OrderByDescending(x => x.score)
            .ThenBy(x => Recent.IndexOf(x.c.Name) is var i && i >= 0 ? i : int.MaxValue)
            .Select(x => x.c)
            .ToList();
        Results.ItemsSource = matches;
        Results.SelectedIndex = matches.Count > 0 ? 0 : -1;
        Empty.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>-1 = no match. Every word must appear in the name or group; word starts and name starts score higher.</summary>
    private static int Score(PaletteCommand c, string[] words)
    {
        if (words.Length == 0) return 0;
        var hay = c.Name + " " + c.Group;
        var score = 0;
        foreach (var w in words)
        {
            var i = hay.IndexOf(w, StringComparison.CurrentCultureIgnoreCase);
            if (i < 0) return -1;
            score += i == 0 ? 6 : hay[i - 1] == ' ' || hay[i - 1] == ':' ? 4 : 1;
        }
        return score;
    }

    private void Query_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => Filter();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var n = Results.Items.Count;
        switch (e.Key)
        {
            case Key.Escape: CloseOnce(); break;
            case Key.Down when n > 0: Results.SelectedIndex = (Results.SelectedIndex + 1) % n; Results.ScrollIntoView(Results.SelectedItem); break;
            case Key.Up when n > 0: Results.SelectedIndex = (Results.SelectedIndex - 1 + n) % n; Results.ScrollIntoView(Results.SelectedItem); break;
            case Key.PageDown when n > 0: Results.SelectedIndex = Math.Min(n - 1, Results.SelectedIndex + 8); Results.ScrollIntoView(Results.SelectedItem); break;
            case Key.PageUp when n > 0: Results.SelectedIndex = Math.Max(0, Results.SelectedIndex - 8); Results.ScrollIntoView(Results.SelectedItem); break;
            case Key.Enter: RunSelected(); break;
            default: return;
        }
        e.Handled = true;
    }

    private void Results_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && System.Windows.Controls.ItemsControl.ContainerFromElement(Results, d) is System.Windows.Controls.ListBoxItem item)
        {
            Results.SelectedItem = item.DataContext;
            RunSelected();
        }
    }

    private void RunSelected()
    {
        if (Results.SelectedItem is not PaletteCommand c) return;
        Recent.Remove(c.Name);
        Recent.Insert(0, c.Name);
        CloseOnce();
        // Run after the palette is gone so focus and dialogs land on the main window.
        Owner?.Dispatcher.BeginInvoke(c.Run, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void Window_Deactivated(object? sender, EventArgs e) => CloseOnce();

    // Closed from outside (its window closing, Orbit quitting, a test): losing focus during that close must not close it again.
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        base.OnClosing(e);
    }

    private void CloseOnce()
    {
        if (_closing) return;
        _closing = true;
        Owner?.Activate();
        Close();
    }

    /// <summary>For tests: the commands whose names match <paramref name="query"/>, best first.</summary>
    public IReadOnlyList<PaletteCommand> Match(string query)
    {
        Query.Text = query;
        return Results.Items.Cast<PaletteCommand>().ToList();
    }
}
