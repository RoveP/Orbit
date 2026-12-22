using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.Services.Platform;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views.Properties;

/// <summary>What is in some files and folders, all the way down: total size, and how many files and folders (the given ones included).</summary>
public readonly record struct FolderTotals(long Bytes, int Files, int Folders);

/// <summary>
/// Orbit's properties for one or several items: name, kind, location, size (folders added up in the background), what they
/// contain, dates and their values. "System properties…" opens Explorer's or Finder's own.
/// </summary>
public sealed class PropertiesWindow : Window
{
    private readonly IReadOnlyList<string> _paths;
    private readonly CancellationTokenSource _cts = new();
    private readonly TextBlock _size = Value("");
    private readonly TextBlock? _contains;

    public PropertiesWindow(IReadOnlyList<string> paths, AppServices services)
    {
        _paths = paths.Where(Path.Exists).ToList();
        var single = _paths.Count == 1 ? _paths[0] : null;
        var folders = _paths.Count(Directory.Exists);
        var files = _paths.Count - folders;

        Title = single != null ? $"{DisplayName(single)} properties" : "Properties";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // Follows light and dark mode, like the text does.
        this.Bind(BackgroundProperty, this.GetResourceObservable("OrbitContentBrush"));

        var panel = new StackPanel { Spacing = 14 };

        // Heading: the icon, the name (or how many) and the kind.
        var isFolderIcon = single != null ? Directory.Exists(single) : files == 0;
        var glyph = new TagGlyph { Icon = TagIcons.Find(isFolderIcon ? "folder" : "file"), Width = 34, Height = 34, VerticalAlignment = VerticalAlignment.Top };
        glyph.Bind(TagGlyph.BrushProperty, this.GetResourceObservable(isFolderIcon ? "OrbitFolderBrush" : "OrbitFileBrush"));
        var title = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new SelectableTextBlock
        {
            Text = single != null ? DisplayName(single) : $"{_paths.Count} items",
            FontSize = 17, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
        });
        title.Children.Add(Subtle(single != null ? Kind(single) : Counts(files, folders)));
        var heading = new DockPanel();
        DockPanel.SetDock(glyph, Dock.Left);
        glyph.Margin = new Thickness(0, 2, 12, 0);
        heading.Children.Add(glyph);
        heading.Children.Add(title);
        panel.Children.Add(heading);
        if (single == null && _paths.Count > 0)
            panel.Children.Add(new TextBlock
            {
                Text = string.Join(", ", _paths.Take(6).Select(DisplayName)) + (_paths.Count > 6 ? $" and {_paths.Count - 6} more" : ""),
                TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.75,
            });
        panel.Children.Add(Divider());

        // The facts.
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowSpacing = 8, ColumnSpacing = 16 };
        void Row(string label, Control value)
        {
            var r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var l = Subtle(label);
            Grid.SetRow(l, r);
            Grid.SetRow(value, r);
            Grid.SetColumn(value, 1);
            grid.Children.Add(l);
            grid.Children.Add(value);
        }

        Row("Location", PathText(Location(_paths)));
        Row("Size", _size);
        if (folders > 0) Row("Contains", _contains = Value(""));
        if (single != null)
        {
            var info = Directory.Exists(single) ? (FileSystemInfo)new DirectoryInfo(single) : new FileInfo(single);
            Row("Created", Value(Date(info.CreationTime)));
            Row("Modified", Value(Date(info.LastWriteTime)));
        }
        else if (_paths.Count > 0)
            Row("Modified", Value(Date(_paths.Max(p => Directory.Exists(p) ? Directory.GetLastWriteTime(p) : File.GetLastWriteTime(p))) + " (newest)"));
        var chips = Chips(services);
        if (chips.Children.Count > 0) Row("Values", chips);
        panel.Children.Add(grid);

        // Buttons: the system's own properties on the left, Close on the right.
        var system = new Button { Content = OperatingSystem.IsMacOS() ? "Get Info in Finder…" : "System properties…" };
        system.Click += (_, _) => SystemShell.ShowSystemProperties(_paths, this);
        var close = new Button { Content = "Close", MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Classes.Add("accent");
        close.Click += (_, _) => Close();
        var buttons = new DockPanel { Margin = new Thickness(0, 6, 0, 0), LastChildFill = false };
        DockPanel.SetDock(system, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(system);
        buttons.Children.Add(close);
        panel.Children.Add(buttons);

        Content = new Border { Padding = new Thickness(22, 18), Child = panel };
        KeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.Enter) { Close(); e.Handled = true; }
        };
        Closed += (_, _) => _cts.Cancel();

        Counting = StartCounting(single != null && File.Exists(single));
    }

    /// <summary>The background count of sizes and contents; done when the numbers shown are final (or the window closed).</summary>
    public Task Counting { get; }

    private Task StartCounting(bool oneFile)
    {
        var givenFolders = _paths.Count(Directory.Exists);
        var oneFolder = _paths.Count == 1 && givenFolders == 1;
        void Show(FolderTotals t, bool done)
        {
            _size.Text = oneFile || done ? $"{ItemRow.FormatSize(t.Bytes)} ({t.Bytes.ToString("N0", CultureInfo.CurrentCulture)} bytes)"
                : $"{ItemRow.FormatSize(t.Bytes)} so far…";
            // One folder: what's inside it. Several items: everything, the chosen ones included (as Explorer counts).
            if (_contains != null) _contains.Text = Counts(t.Files, oneFolder ? t.Folders - 1 : t.Folders) + (done ? "" : "…");
        }

        if (oneFile)
        {
            Show(new FolderTotals(new FileInfo(_paths[0]).Length, 1, 0), true);
            return Task.CompletedTask;
        }
        Show(default, false);
        var ct = _cts.Token;
        return Task.Run(() =>
        {
            var last = DateTime.UtcNow;
            var totals = Count(_paths, ct, t =>
            {
                // A few updates a second while a big folder is counted, not one per file.
                if ((DateTime.UtcNow - last).TotalMilliseconds < 150) return;
                last = DateTime.UtcNow;
                Dispatcher.UIThread.Post(() => Show(t, false));
            });
            if (!ct.IsCancellationRequested) Dispatcher.UIThread.Post(() => Show(totals, true));
        }, ct).ContinueWith(_ => { }, TaskScheduler.Default); // cancelled when closed: nothing to report
    }

    /// <summary>
    /// Adds up files and folders, all the way down, counting the given ones too. Links to folders (symbolic links, junctions)
    /// are counted but not followed, so nothing is counted twice or forever. Cloud files count their size without downloading.
    /// </summary>
    public static FolderTotals Count(IEnumerable<string> paths, CancellationToken ct, Action<FolderTotals>? progress = null)
    {
        long bytes = 0;
        int files = 0, folders = 0;
        var todo = new Stack<DirectoryInfo>();
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
            {
                folders++;
                var d = new DirectoryInfo(p);
                if (!d.Attributes.HasFlag(FileAttributes.ReparsePoint)) todo.Push(d);
            }
            else if (File.Exists(p)) { files++; bytes += new FileInfo(p).Length; }
        }
        while (todo.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var info in todo.Pop().EnumerateFileSystemInfos("*", options))
                {
                    if (info is DirectoryInfo d)
                    {
                        folders++;
                        if (!d.Attributes.HasFlag(FileAttributes.ReparsePoint)) todo.Push(d);
                    }
                    else if (info is FileInfo f) { files++; bytes += f.Length; }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* gone or locked: skip it */ }
            progress?.Invoke(new FolderTotals(bytes, files, folders));
        }
        return new FolderTotals(bytes, files, folders);
    }

    // ---------- values ----------

    /// <summary>The items' values as chips, in the sidebar's order. A value only some of several items have is fainter.</summary>
    private WrapPanel Chips(AppServices services)
    {
        var panel = new WrapPanel();
        var perItem = _paths.Select(p => services.Store.GetTagIds(p)).ToList();
        var counts = perItem.SelectMany(ids => ids.Distinct()).GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
        var tags = services.Order.Sort(counts.Keys.Select(services.Store.GetTag).OfType<Tag>());
        foreach (var t in tags)
        {
            var color = Color.TryParse(t.Color, out var c) ? c : Colors.Gray;
            var text = ChipText(color);
            var icon = t.AttributeId is { } a && services.Store.GetAttribute(a) is { } attr ? TagIcons.Find(attr.Icon) : TagIcons.Find(t.Icon);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            row.Children.Add(new TagGlyph { Icon = icon, Brush = text, Width = 11, Height = 11, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = t.Name, Foreground = text, FontSize = 12, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center });
            var some = counts[t.Id] < _paths.Count;
            var chip = new Border
            {
                Background = new ImmutableSolidColorBrush(color, 0.16), CornerRadius = new CornerRadius(9), Padding = new Thickness(6, 2, 8, 2),
                Margin = new Thickness(0, 0, 4, 4), Child = row, Opacity = some ? 0.55 : 1,
            };
            ToolTip.SetTip(chip, some ? $"{t.FullName} ({counts[t.Id]} of {_paths.Count})" : t.FullName);
            panel.Children.Add(chip);
        }
        return panel;
    }

    /// <summary>A value's color for text: very dark and very light colors would vanish on one of the themes (as in the list).</summary>
    private static IBrush ChipText(Color c)
    {
        var lum = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        return lum < 0.18 || lum > 0.92 ? new ImmutableSolidColorBrush(Color.FromRgb(0xA0, 0xA0, 0xA8)) : new ImmutableSolidColorBrush(c);
    }

    // ---------- text ----------

    private static string DisplayName(string path) =>
        Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } n ? n : path; // a drive's root has no name of its own

    private static string Kind(string path)
    {
        if (Directory.Exists(path)) return Path.GetPathRoot(path) == path ? "Drive" : "Folder";
        return Path.GetExtension(path) is { Length: > 1 } ext ? ext[1..].ToUpperInvariant() + " file" : "File";
    }

    private static string Location(IReadOnlyList<string> paths)
    {
        var parents = paths.Select(p => Path.GetDirectoryName(p.TrimEnd('\\', '/')) ?? p).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return parents.Count switch { 0 => "", 1 => parents[0], _ => "Several folders" };
    }

    private const char BreakHere = '\u200B'; // zero-width space

    /// <summary>
    /// A path that wraps after its separators instead of anywhere the line breaker likes (it broke "C:" off on its own).
    /// The marks that allow that are left out when the text is copied.
    /// </summary>
    private static SelectableTextBlock PathText(string path)
    {
        var t = new SelectableTextBlock
        {
            Text = path.Replace("\\", "\\" + BreakHere).Replace("/", "/" + BreakHere),
            TextWrapping = TextWrapping.Wrap,
        };
        t.CopyingToClipboard += async (_, e) =>
        {
            e.Handled = true;
            if (TopLevel.GetTopLevel(t)?.Clipboard is { } clipboard && t.SelectedText is { Length: > 0 } text)
                await clipboard.SetTextAsync(text.Replace(BreakHere.ToString(), ""));
        };
        return t;
    }

    private static string Date(DateTime d) => d.ToString("D", CultureInfo.CurrentCulture) + ", " + d.ToString("t", CultureInfo.CurrentCulture);

    /// <summary>"3 files, 1 folder", leaving out what there are none of.</summary>
    private static string Counts(int files, int folders)
    {
        string Count(int n, string noun) => $"{n.ToString("N0", CultureInfo.CurrentCulture)} {noun}{(n == 1 ? "" : "s")}";
        var parts = new List<string>();
        if (files > 0) parts.Add(Count(files, "file"));
        if (folders > 0) parts.Add(Count(folders, "folder"));
        return parts.Count == 0 ? "Nothing" : string.Join(", ", parts);
    }

    private static TextBlock Value(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Subtle(string text)
    {
        var t = new TextBlock { Text = text };
        t.Classes.Add("subtle");
        return t;
    }

    private static Border Divider()
    {
        var b = new Border { Height = 1 };
        b.Bind(Border.BackgroundProperty, b.GetResourceObservable("OrbitDividerBrush"));
        return b;
    }
}
