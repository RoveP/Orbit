using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using TextMateSharp.Grammars;
using MdBlock = Markdig.Syntax.Block;
using MdInline = Markdig.Syntax.Inlines.Inline;

namespace Orbit.Desktop.Views;

/// <summary>
/// Markdown shown formatted, as in the WPF app: Markdig parses it (with tables, task lists and the other common extensions) and
/// this turns the result into controls. Avalonia has no document control to select text across paragraphs in, so this does it:
/// every piece of text is a text block that shows its part of one selection. Local images are shown; links open in their app.
/// </summary>
public sealed class MarkdownView : Border
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();
    private static readonly FontFamily Mono = new("Menlo,Cascadia Mono,Consolas,monospace");
    private const double MaxImageWidth = 600;

    /// <summary>One text block: its plain text (what's copied), what separates it from the one before, and its links.</summary>
    private sealed class Piece
    {
        public required SelectableTextBlock Block;
        public string Text = "", Before = "\n\n", Marker = "";
        public readonly List<(int Start, int End, string Url)> Links = [];
    }

    /// <summary>How inline text looks where it is.</summary>
    private readonly record struct Look(bool Bold = false, bool Italic = false, bool Strike = false, string? Url = null);

    private readonly List<Piece> _pieces = [];
    private readonly List<Image> _images = [];
    private string? _folder;
    private string _markdown = "";

    public MarkdownView()
    {
        Focusable = true;
        FocusAdorner = null;
        Background = Brushes.Transparent;
        Padding = new Thickness(16, 4, 16, 16);
        SizeChanged += (_, _) => FitImages();
        ActualThemeVariantChanged += (_, _) => { if (_markdown.Length > 0) Show(_markdown, _folder); };
        ContextRequested += (_, e) =>
        {
            var menu = new ContextMenu { Placement = PlacementMode.Pointer };
            var copy = new MenuItem { Header = "Copy", IsEnabled = SelectedText.Length > 0 };
            copy.Click += (_, _) => Copy();
            var all = new MenuItem { Header = "Select all" };
            all.Click += (_, _) => SelectAll();
            menu.Items.Add(copy);
            menu.Items.Add(all);
            menu.Open(this);
            e.Handled = true;
        };
    }

    public void Clear()
    {
        Child = null;
        _pieces.Clear();
        _images.Clear();
        _markdown = "";
        _anchor = _end = default;
    }

    /// <summary>Shows a Markdown text; relative images and links start from <paramref name="folder"/>.</summary>
    public void Show(string markdown, string? folder)
    {
        Clear();
        _markdown = markdown;
        _folder = folder;
        var panel = new StackPanel();
        foreach (var b in Markdown.Parse(IndentFencedCode(markdown), Pipeline)) if (BlockOf(b) is { } c) panel.Children.Add(c);
        Child = panel;
        FitImages();
    }

    private IBrush Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var b) && b is IBrush brush ? brush
        : Application.Current!.TryGetResource(key, ActualThemeVariant, out b) && b is IBrush app ? app : Brushes.Gray;

    // ---------- blocks ----------

    /// <summary>
    /// Code blocks in list items are often written with their fences indented but the code itself not
    /// ("   ```" / "http://localhost" / "   ```"). Strict Markdown ends the list item at the unindented line and shows an
    /// empty block followed by loose text; Obsidian and most editors keep it together. So do we: inside an indented fence
    /// that's closed again at the same indent, lines with less indent get the fence's.
    /// </summary>
    internal static string IndentFencedCode(string markdown)
    {
        if (!markdown.Contains("```") && !markdown.Contains("~~~")) return markdown;
        var nl = markdown.Contains("\r\n") ? "\r\n" : "\n";
        var lines = markdown.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        static (int Indent, string Fence)? FenceOf(string line)
        {
            var indent = line.Length - line.TrimStart(' ').Length;
            var rest = line.TrimStart(' ');
            if (rest.Length < 3 || (rest[0] != '`' && rest[0] != '~')) return null;
            var n = rest.TakeWhile(c => c == rest[0]).Count();
            return n >= 3 ? (indent, new string(rest[0], n)) : null;
        }
        bool changed = false;
        for (int i = 0; i < lines.Length; i++)
        {
            if (FenceOf(lines[i]) is not { Indent: > 0 } open) continue;
            // Find its closing fence: same character, at least as long, nothing after it, same indent.
            int close = -1;
            for (int j = i + 1; j < lines.Length; j++)
                if (FenceOf(lines[j]) is { } f && f.Fence[0] == open.Fence[0] && f.Fence.Length >= open.Fence.Length
                    && lines[j].Trim().All(c => c == open.Fence[0]))
                {
                    if (f.Indent == open.Indent) close = j;
                    break;
                }
            if (close < 0) continue;
            for (int j = i + 1; j < close; j++)
            {
                var indent = lines[j].Length - lines[j].TrimStart(' ').Length;
                if (lines[j].Trim().Length > 0 && indent < open.Indent)
                {
                    lines[j] = new string(' ', open.Indent - indent) + lines[j];
                    changed = true;
                }
            }
            i = close;
        }
        return changed ? string.Join(nl, lines) : markdown;
    }

    private Piece NewPiece(string before = "\n\n")
    {
        var p = new Piece
        {
            Before = before,
            Block = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, IsHitTestVisible = false, Focusable = false, SelectionBrush = Brush("OrbitAccentSoftBrush") },
        };
        _pieces.Add(p);
        return p;
    }

    private Control TextOf(ContainerInline? inlines, double fontSize = 13, double lineHeight = 20, Look look = default, string before = "\n\n")
    {
        var p = NewPiece(before);
        p.Block.FontSize = fontSize;
        // Pictures need the line as high as they are.
        if (lineHeight > 0 && inlines?.Descendants<LinkInline>().Any(l => l.IsImage) != true) p.Block.LineHeight = lineHeight;
        AddInlines(p, inlines, look);
        return p.Block;
    }

    private Control? BlockOf(MdBlock b)
    {
        switch (b)
        {
            case HeadingBlock h:
            {
                var text = TextOf(h.Inline, h.Level switch { 1 => 22, 2 => 18, 3 => 15.5, _ => 13.5 }, 0, new Look(Bold: true));
                if (h.Level > 2) { text.Margin = new Thickness(0, 10, 0, 6); return text; }
                // A line under big headings, as GitHub does.
                return new StackPanel { Margin = new Thickness(0, 14, 0, 9), Spacing = 5, Children = { text, Divider() } };
            }
            case ParagraphBlock p:
            {
                var text = TextOf(p.Inline);
                text.Margin = new Thickness(0, 0, 0, 10);
                return text;
            }
            case ListBlock list: return ListOf(list);
            case QuoteBlock q:
            {
                var inside = Inside(q);
                inside.Opacity = 0.75;
                return new Border { BorderThickness = new Thickness(3, 0, 0, 0), BorderBrush = Brush("OrbitDividerBrush"), Padding = new Thickness(12, 2, 0, 2), Margin = new Thickness(0, 0, 0, 10), Child = inside };
            }
            case CodeBlock code: return CodeOf(code);
            case ThematicBreakBlock:
            {
                var line = Divider();
                line.Margin = new Thickness(0, 6, 0, 12);
                return line;
            }
            case Table t: return TableOf(t);
            case HtmlBlock html:
            {
                var p = NewPiece();
                p.Block.FontFamily = Mono;
                p.Block.FontSize = 11.5;
                p.Block.Opacity = 0.55;
                p.Block.Margin = new Thickness(0, 0, 0, 10);
                Add(p, html.Lines.ToString());
                return p.Block;
            }
            // What links and footnotes refer to: shown where it's used, not as text.
            case LinkReferenceDefinitionGroup: return null;
            case ContainerBlock container: return Inside(container) is { Children.Count: > 0 } s ? s : null;
            default: return null;
        }
    }

    private StackPanel Inside(ContainerBlock container)
    {
        var s = new StackPanel();
        foreach (var child in container) if (BlockOf(child) is { } c) s.Children.Add(c);
        return s;
    }

    private Control Divider() => new Border { Height = 1, Background = Brush("OrbitDividerBrush") };

    private Control ListOf(ListBlock list)
    {
        var items = list.OfType<ListItemBlock>().ToList();
        // Task lists: no bullet, the checkbox is in the text (only when every item is a task).
        var tasks = items.Count > 0 && items.All(i => i.FirstOrDefault() is ParagraphBlock { Inline.FirstChild: TaskList });
        var n = list.IsOrdered && int.TryParse(list.OrderedStart, out var start) ? start : 1;
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var item in items)
        {
            var marker = tasks ? "" : list.IsOrdered ? $"{n++}." : "•";
            var first = _pieces.Count;
            var inside = Inside(item);
            foreach (var c in inside.Children) if (c is SelectableTextBlock or StackPanel) c.Margin = new Thickness(0, 0, 0, 3);
            if (first < _pieces.Count)
            {
                _pieces[first].Before = "\n";
                _pieces[first].Marker = marker.Length > 0 ? marker + " " : "";
            }
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions(tasks ? "6,*" : "24,*") };
            row.Children.Add(new TextBlock { Text = marker, FontSize = 13, LineHeight = 20, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(-20, 0, 7, 0) });
            Grid.SetColumn(inside, 1);
            row.Children.Add(inside);
            panel.Children.Add(row);
        }
        return panel;
    }

    private Control TableOf(Table t)
    {
        var rows = t.OfType<TableRow>().ToList();
        var columns = rows.Select(r => r.Count).DefaultIfEmpty(0).Max();
        var line = Brush("OrbitDividerBrush");
        var grid = new Grid();
        for (var i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        foreach (var row in rows)
        {
            var r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var c = 0;
            foreach (var cell in row.OfType<TableCell>())
            {
                var before = c == 0 ? (r == 0 ? "\n\n" : "\n") : "\t";
                var content = new StackPanel();
                foreach (var child in cell)
                {
                    var made = child is ParagraphBlock p ? TextOf(p.Inline, look: new Look(Bold: row.IsHeader), before: before) : BlockOf(child);
                    before = "\n";
                    if (made != null) content.Children.Add(made);
                }
                var border = new Border { Padding = new Thickness(8, 4), BorderBrush = line, BorderThickness = new Thickness(0, 0, 1, 1), Child = content };
                if (row.IsHeader) border.Background = Brush("OrbitHoverBrush");
                Grid.SetRow(border, r);
                Grid.SetColumn(border, c++);
                grid.Children.Add(border);
            }
        }
        return new Border { BorderBrush = line, BorderThickness = new Thickness(1, 1, 0, 0), Margin = new Thickness(0, 0, 0, 12), Child = grid };
    }

    /// <summary>A code block: shaded, bordered, colored by the language a fenced block names (```csharp). Long lines wrap.</summary>
    private Control CodeOf(CodeBlock code)
    {
        var lines = Enumerable.Range(0, code.Lines.Count).Select(i => code.Lines.Lines[i].Slice.ToString()).ToList();
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        var p = NewPiece();
        p.Block.FontFamily = Mono;
        p.Block.FontSize = 12;
        p.Block.LineHeight = 17;
        var colors = CodeColors.For((code as FencedCodeBlock)?.Info?.Trim().ToLowerInvariant(), ActualThemeVariant == ThemeVariant.Dark);
        for (var n = 0; n < lines.Count; n++)
        {
            if (n > 0) Add(p, "\n");
            if (colors == null || lines[n].Length > 2000) { Add(p, lines[n]); continue; }
            foreach (var (text, brush) in colors.Line(lines[n]))
            {
                var run = Add(p, text);
                if (brush != null) run.Foreground = brush;
            }
        }
        return new Border
        {
            Background = Brush("OrbitContentBrush"), BorderBrush = Brush("OrbitDividerBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(12, 8), Margin = new Thickness(0, 0, 0, 12), Child = p.Block,
        };
    }

    // ---------- inline text ----------

    private static Run Add(Piece p, string text)
    {
        var run = new Run(text);
        p.Block.Inlines!.Add(run);
        p.Text += text;
        return run;
    }

    private Run Add(Piece p, string text, Look look)
    {
        var start = p.Text.Length;
        var run = Add(p, text);
        if (look.Bold) run.FontWeight = FontWeight.SemiBold;
        if (look.Italic) run.FontStyle = FontStyle.Italic;
        if (look.Strike) run.TextDecorations = TextDecorations.Strikethrough;
        if (look.Url is { } url)
        {
            run.Foreground = Brush("OrbitAccentBrush");
            run.TextDecorations = TextDecorations.Underline;
            p.Links.Add((start, p.Text.Length, url));
        }
        return run;
    }

    private void AddInlines(Piece p, ContainerInline? container, Look look)
    {
        foreach (var inline in container ?? Enumerable.Empty<MdInline>()) AddInline(p, inline, look);
    }

    private void AddInline(Piece p, MdInline inline, Look look)
    {
        switch (inline)
        {
            case LiteralInline lit: Add(p, lit.Content.ToString(), look); break;
            case TaskList task: Add(p, task.Checked ? "☑" : "☐", look); break;
            case EmphasisInline em:
                AddInlines(p, em, em.DelimiterChar == '~' ? look with { Strike = true } : em.DelimiterCount >= 2 ? look with { Bold = true } : look with { Italic = true });
                break;
            case CodeInline code:
            {
                var run = Add(p, code.Content, look);
                run.FontFamily = Mono;
                run.FontSize = Math.Max(12, p.Block.FontSize - 1);
                run.Background = Brush("OrbitHoverBrush");
                break;
            }
            case LinkInline { IsImage: true } img: AddImage(p, img, look); break;
            case LinkInline link:
                if (link.FirstChild == null) Add(p, link.Url ?? "", look with { Url = link.Url });
                else AddInlines(p, link, look with { Url = link.Url });
                break;
            case AutolinkInline auto: Add(p, auto.Url, look with { Url = auto.IsEmail ? "mailto:" + auto.Url : auto.Url }); break;
            case LineBreakInline br: Add(p, br.IsHard ? "\n" : " ", look); break;
            case HtmlInline html: if (html.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase)) Add(p, "\n", look); break;
            case HtmlEntityInline entity: Add(p, entity.Transcoded.ToString(), look); break;
            case ContainerInline c: AddInlines(p, c, look); break;
        }
    }

    /// <summary>A local image (relative to the file, or a full path); others show their alt text.</summary>
    private void AddImage(Piece p, LinkInline img, Look look)
    {
        var alt = string.Concat(img.Descendants<LiteralInline>().Select(l => l.Content.ToString()));
        try
        {
            if (img.Url is { Length: > 0 } url && !url.Contains("://") && _folder != null)
            {
                var path = Path.GetFullPath(Path.Combine(_folder, Uri.UnescapeDataString(url.Split('#', '?')[0])));
                if (File.Exists(path))
                {
                    var bitmap = new Bitmap(path);
                    if (bitmap.PixelSize.Width > MaxImageWidth * 2)
                    {
                        bitmap.Dispose();
                        using var stream = File.OpenRead(path);
                        bitmap = Bitmap.DecodeToWidth(stream, (int)MaxImageWidth * 2);
                    }
                    var image = new Image { Source = bitmap, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, MaxWidth = MaxImageWidth };
                    _images.Add(image);
                    p.Block.Inlines!.Add(new InlineUIContainer(image));
                    p.Text += '\uFFFC'; // takes one place in the text; left out when copied
                    return;
                }
            }
        }
        catch { /* not a picture we can read: show the alt text */ }
        Add(p, $"[{(alt.Length > 0 ? alt : "image")}]", look).Foreground = Brushes.Gray;
    }

    /// <summary>Pictures shrink to the pane's width.</summary>
    private void FitImages()
    {
        var width = Bounds.Width - Padding.Left - Padding.Right;
        if (width < 40) return;
        foreach (var i in _images)
        {
            var indent = (i.FindAncestorOfType<SelectableTextBlock>() as Visual)?.TranslatePoint(default, this)?.X - Padding.Left ?? 0;
            i.MaxWidth = Math.Max(40, Math.Min(MaxImageWidth, width - indent));
        }
    }

    /// <summary>Opens a link: web and mail links in their app, a relative path next to the file.</summary>
    private async void Open(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith('#')) return;
        try
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !uri.IsFile)
            {
                if (TopLevel.GetTopLevel(this)?.Launcher is { } launcher) await launcher.LaunchUriAsync(uri);
                return;
            }
            if (_folder == null) return;
            var path = uri?.LocalPath ?? Path.GetFullPath(Path.Combine(_folder, Uri.UnescapeDataString(url.Split('#')[0])));
            if (File.Exists(path) || Directory.Exists(path)) App.Shell.Open(path);
        }
        catch { /* nothing to open it with */ }
    }

    // ---------- selecting ----------

    private readonly record struct Spot(int Piece, int Index) : IComparable<Spot>
    {
        public int CompareTo(Spot o) => Piece != o.Piece ? Piece.CompareTo(o.Piece) : Index.CompareTo(o.Index);
    }

    private Spot _anchor, _end;
    private bool _selecting;
    private Point _pressedAt;

    /// <summary>The place in the text nearest to a point, and the link there if the point is on one.</summary>
    private (Spot Spot, string? Url) SpotAt(Point at)
    {
        var best = -1;
        var bestDistance = double.MaxValue;
        Rect bestRect = default;
        for (var i = 0; i < _pieces.Count; i++)
        {
            var b = _pieces[i].Block;
            if (b.TranslatePoint(default, this) is not { } origin) continue;
            var rect = new Rect(origin, b.Bounds.Size);
            // The row counts first: beside a line is that line.
            var dy = Math.Max(0, Math.Max(rect.Top - at.Y, at.Y - rect.Bottom));
            var dx = Math.Max(0, Math.Max(rect.Left - at.X, at.X - rect.Right));
            if (dy * 1000 + dx < bestDistance) (best, bestDistance, bestRect) = (i, dy * 1000 + dx, rect);
        }
        if (best < 0) return (default, null);
        var p = _pieces[best];
        if (at.Y < bestRect.Top) return (new Spot(best, 0), null);
        if (at.Y > bestRect.Bottom) return (new Spot(best, p.Text.Length), null);
        var hit = p.Block.TextLayout.HitTestPoint(at - bestRect.TopLeft);
        var on = hit.CharacterHit.FirstCharacterIndex;
        var url = hit.IsInside ? p.Links.Where(l => on >= l.Start && on < l.End).Select(l => l.Url).FirstOrDefault() : null;
        return (new Spot(best, Math.Clamp(hit.TextPosition, 0, p.Text.Length)), url);
    }

    private void Select(Spot anchor, Spot end)
    {
        (_anchor, _end) = (anchor, end);
        var (from, to) = anchor.CompareTo(end) <= 0 ? (anchor, end) : (end, anchor);
        for (var i = 0; i < _pieces.Count; i++)
        {
            var inside = i >= from.Piece && i <= to.Piece;
            _pieces[i].Block.SelectionStart = inside && i == from.Piece ? from.Index : 0;
            _pieces[i].Block.SelectionEnd = !inside ? 0 : i == to.Piece ? to.Index : _pieces[i].Text.Length;
        }
    }

    public void SelectAll()
    {
        if (_pieces.Count > 0) Select(default, new Spot(_pieces.Count - 1, _pieces[^1].Text.Length));
    }

    /// <summary>What's selected, as plain text: list markers and line ends between paragraphs, tabs between table cells.</summary>
    public string SelectedText
    {
        get
        {
            var (from, to) = _anchor.CompareTo(_end) <= 0 ? (_anchor, _end) : (_end, _anchor);
            var s = new System.Text.StringBuilder();
            if (from == to) return "";
            for (var i = from.Piece; i <= to.Piece && i < _pieces.Count; i++)
            {
                var p = _pieces[i];
                var start = i == from.Piece ? from.Index : 0;
                var end = i == to.Piece ? to.Index : p.Text.Length;
                if (i > from.Piece) s.Append(p.Before);
                if (start == 0 && from.Piece != to.Piece) s.Append(p.Marker);
                s.Append(p.Text, start, Math.Max(0, end - start));
            }
            return s.Replace("\uFFFC", "").ToString();
        }
    }

    private void Copy()
    {
        if (SelectedText is { Length: > 0 } text) _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _pieces.Count == 0) return;
        Focus();
        _pressedAt = e.GetPosition(this);
        var spot = SpotAt(_pressedAt).Spot;
        _selecting = e.ClickCount == 1;
        if (e.ClickCount == 2) SelectWord(spot);
        else if (e.ClickCount >= 3) Select(new Spot(spot.Piece, 0), new Spot(spot.Piece, _pieces[spot.Piece].Text.Length));
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Select(_anchor, spot);
        else Select(spot, spot);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void SelectWord(Spot at)
    {
        var text = _pieces[at.Piece].Text;
        var (from, to) = (at.Index, at.Index);
        static bool Word(char c) => char.IsLetterOrDigit(c) || c == '_';
        while (from > 0 && Word(text[from - 1])) from--;
        while (to < text.Length && Word(text[to])) to++;
        Select(new Spot(at.Piece, from), new Spot(at.Piece, to));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var at = e.GetPosition(this);
        if (e.Pointer.Captured != this)
        {
            var url = SpotAt(at).Url;
            Cursor = new Cursor(url != null ? StandardCursorType.Hand : StandardCursorType.Ibeam);
            if (ToolTip.GetTip(this) as string != url) ToolTip.SetTip(this, url);
            return;
        }
        if (!_selecting) return;
        // Dragging past the edge scrolls along.
        if (this.FindAncestorOfType<ScrollViewer>() is { } scroll)
        {
            var y = e.GetPosition(scroll).Y;
            if (y < 0) scroll.Offset -= new Vector(0, 16);
            else if (y > scroll.Viewport.Height) scroll.Offset += new Vector(0, 16);
        }
        Select(_anchor, SpotAt(at).Spot);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (e.Pointer.Captured != this) return;
        e.Pointer.Capture(null);
        var at = e.GetPosition(this);
        var clicked = _selecting && Math.Abs(at.X - _pressedAt.X) < 4 && Math.Abs(at.Y - _pressedAt.Y) < 4;
        _selecting = false;
        if (clicked && SpotAt(at).Url is { } url) Open(url);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.KeyModifiers.HasFlag(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) return;
        if (e.Key == Key.C) { Copy(); e.Handled = true; }
        else if (e.Key == Key.A) { SelectAll(); e.Handled = true; }
    }

    // ---------- code colors ----------

    /// <summary>Colors lines of code with the grammars and theme of the preview's code view.</summary>
    private sealed class CodeColors
    {
        private static readonly Dictionary<bool, (RegistryOptions Options, TextMateSharp.Registry.Registry Registry)> Registries = [];
        private static readonly Dictionary<string, IBrush> Brushes = [];
        private readonly IGrammar _grammar;
        private readonly TextMateSharp.Themes.Theme _colors;
        private IStateStack? _state;

        private CodeColors(IGrammar grammar, TextMateSharp.Themes.Theme colors) => (_grammar, _colors) = (grammar, colors);

        public static CodeColors? For(string? language, bool dark)
        {
            if (string.IsNullOrEmpty(language)) return null;
            try
            {
                if (!Registries.TryGetValue(dark, out var r))
                {
                    var options = new RegistryOptions(dark ? ThemeName.DarkPlus : ThemeName.LightPlus);
                    Registries[dark] = r = (options, new TextMateSharp.Registry.Registry(options));
                }
                var id = IdOf(language.Split(' ', ',', '{')[0]);
                var known = r.Options.GetAvailableLanguages().FirstOrDefault(l => l.Id == id || l.Aliases?.Contains(id, StringComparer.OrdinalIgnoreCase) == true)
                    ?? r.Options.GetLanguageByExtension("." + id);
                if (known == null || r.Options.GetScopeByLanguageId(known.Id) is not { Length: > 0 } scope || r.Registry.LoadGrammar(scope) is not { } grammar) return null;
                return new CodeColors(grammar, r.Registry.GetTheme());
            }
            catch { return null; } // no colors is fine
        }

        private static string IdOf(string language) => language switch
        {
            "cs" or "c#" => "csharp", "ps" or "ps1" or "pwsh" => "powershell", "js" => "javascript", "ts" => "typescript", "py" => "python",
            "sh" or "bash" or "zsh" or "shell" or "console" => "shellscript", "cmd" or "batch" => "bat", "c++" => "cpp", "patch" => "diff", "md" => "markdown",
            "xaml" or "axaml" or "csproj" or "svg" => "xml", "yml" => "yaml", _ => language,
        };

        public IEnumerable<(string Text, IBrush? Brush)> Line(string line)
        {
            if (line.Length == 0) yield break;
            var result = _grammar.TokenizeLine(line, _state, TimeSpan.FromMilliseconds(200));
            _state = result.RuleStack;
            var at = 0;
            foreach (var t in result.Tokens)
            {
                var end = Math.Min(t.EndIndex, line.Length);
                if (end <= at) continue;
                var color = _colors.Match(t.Scopes).Where(m => m.foreground > 0).Select(m => _colors.GetColor(m.foreground)).FirstOrDefault();
                yield return (line[at..end], color == null ? null : BrushOf(color));
                at = end;
            }
            if (at < line.Length) yield return (line[at..], null);
        }

        private static IBrush? BrushOf(string color)
        {
            if (Brushes.TryGetValue(color, out var b)) return b;
            return Color.TryParse(color, out var c) ? Brushes[color] = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(c) : null;
        }
    }
}
