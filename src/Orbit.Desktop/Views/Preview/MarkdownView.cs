using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Orbit.Desktop.Services.Preview;
using MdBlock = Markdig.Syntax.Block;
using MdInline = Markdig.Syntax.Inlines.Inline;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableRow = Markdig.Extensions.Tables.TableRow;
using MdTableCell = Markdig.Extensions.Tables.TableCell;

namespace Orbit.Desktop.Views.Preview;

/// <summary>
/// Markdown shown formatted: Markdig parses it (with tables, task lists and the other common extensions) and this turns
/// the result into Avalonia controls styled by the preview pane's classes. Each paragraph, heading, cell and code block is
/// selectable text. Code blocks are colored by the language their fence names and scroll sideways instead of wrapping.
/// Local images are shown; links open in their app.
/// </summary>
public sealed class MarkdownView
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();
    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Menlo, Courier New");

    /// <summary>Parses off the UI thread; building the controls is <see cref="Render"/>.</summary>
    public static MarkdownDocument Parse(string markdown) => Markdown.Parse(IndentFencedCode(markdown), Pipeline);

    /// <summary>The scope each code block's fence names, for highlighting them ahead of time.</summary>
    public static IEnumerable<(CodeBlock Block, string Code, string? Scope)> CodeBlocks(MarkdownDocument doc) =>
        doc.Descendants<CodeBlock>().Select(b => (b, CodeOf(b), CodeHighlighter.ScopeForFence((b as FencedCodeBlock)?.Info)));

    private readonly string? _folder;
    private readonly bool _dark;
    private readonly IReadOnlyDictionary<CodeBlock, List<List<CodeSpan>>> _highlighted;
    private readonly Action<Image, string> _loadImage;
    private readonly Action<string> _openLink;
    private readonly IBrush _link;

    /// <param name="folder">The Markdown file's folder: relative images and links are found from it.</param>
    /// <param name="dark">Code is colored for a dark background.</param>
    /// <param name="highlighted">Code blocks already colored off the UI thread; others are colored as they're built.</param>
    /// <param name="loadImage">Fills an image from a local file (the pane decodes it off the UI thread).</param>
    /// <param name="openLink">Opens a web address or a full path.</param>
    /// <param name="link">The color of links.</param>
    public MarkdownView(string? folder, bool dark, IReadOnlyDictionary<CodeBlock, List<List<CodeSpan>>> highlighted,
        Action<Image, string> loadImage, Action<string> openLink, IBrush link)
    {
        _folder = folder;
        _dark = dark;
        _highlighted = highlighted;
        _loadImage = loadImage;
        _openLink = openLink;
        _link = link;
    }

    public Control Render(MarkdownDocument doc)
    {
        var panel = new StackPanel();
        foreach (var b in doc) if (BlockOf(b) is { } c) panel.Children.Add(c);
        return panel;
    }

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
        var changed = false;
        for (var i = 0; i < lines.Length; i++)
        {
            if (FenceOf(lines[i]) is not { Indent: > 0 } open) continue;
            // Its closing fence: same character, at least as long, nothing after it, same indent.
            var close = -1;
            for (var j = i + 1; j < lines.Length; j++)
                if (FenceOf(lines[j]) is { } f && f.Fence[0] == open.Fence[0] && f.Fence.Length >= open.Fence.Length
                    && lines[j].Trim().All(c => c == open.Fence[0]))
                {
                    if (f.Indent == open.Indent) close = j;
                    break;
                }
            if (close < 0) continue;
            for (var j = i + 1; j < close; j++)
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

    // ---------- blocks ----------

    private Control? BlockOf(MdBlock b)
    {
        switch (b)
        {
            case HeadingBlock h:
            {
                var text = Text(h.Inline);
                text.FontWeight = FontWeight.SemiBold;
                text.FontSize = h.Level switch { 1 => 22, 2 => 18, 3 => 15.5, _ => 13.5 };
                text.Margin = new Thickness(0, h.Level <= 2 ? 14 : 10, 0, h.Level <= 2 ? 4 : 6);
                if (h.Level > 2) return text;
                // A line under big headings, as GitHub does.
                var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
                heading.Children.Add(text);
                heading.Children.Add(new Border { Classes = { "rule" } });
                return heading;
            }
            case ParagraphBlock p:
            {
                // A paragraph that's only an image shows the image on its own.
                if (p.Inline?.FirstChild is LinkInline { IsImage: true } only && only.NextSibling == null && ImageOf(only) is { } image)
                {
                    image.Margin = new Thickness(0, 0, 0, 10);
                    return image;
                }
                var text = Text(p.Inline);
                text.Margin = new Thickness(0, 0, 0, 10);
                return text;
            }
            case ListBlock list:
                return ListOf(list);
            case QuoteBlock q:
            {
                var inner = new StackPanel();
                foreach (var child in q) if (BlockOf(child) is { } c) inner.Children.Add(c);
                TrimLastMargin(inner);
                return new Border { Classes = { "quote" }, Margin = new Thickness(0, 0, 0, 10), Child = inner };
            }
            case CodeBlock code:
                return CodeBlockOf(code);
            case ThematicBreakBlock:
                return new Border { Classes = { "rule" }, Margin = new Thickness(0, 6, 0, 12) };
            case MdTable t:
                return TableOf(t);
            case HtmlBlock html:
                return new SelectableTextBlock
                {
                    Text = html.Lines.ToString().TrimEnd(), FontFamily = Mono, FontSize = 11.5, TextWrapping = TextWrapping.Wrap,
                    Classes = { "subtle" }, Margin = new Thickness(0, 0, 0, 10),
                };
            case ContainerBlock container:
            {
                var panel = new StackPanel();
                foreach (var child in container) if (BlockOf(child) is { } c) panel.Children.Add(c);
                return panel.Children.Count > 0 ? panel : null;
            }
            default:
                return null;
        }
    }

    private static void TrimLastMargin(StackPanel panel)
    {
        if (panel.Children.LastOrDefault() is { } last) last.Margin = new Thickness(last.Margin.Left, last.Margin.Top, last.Margin.Right, 0);
    }

    private Control ListOf(ListBlock list)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var n = list.IsOrdered && int.TryParse(list.OrderedStart, out var start) ? start : 1;
        foreach (var item in list.OfType<ListItemBlock>())
        {
            var task = (item.FirstOrDefault() as ParagraphBlock)?.Inline?.FirstChild as TaskList;
            var marker = task != null ? (task.Checked ? "☑" : "☐") : list.IsOrdered ? $"{n}." : "•";
            n++;
            var content = new StackPanel();
            foreach (var child in item)
                if (BlockOf(child) is { } c)
                {
                    c.Margin = new Thickness(c.Margin.Left, c.Margin.Top, c.Margin.Right, 3);
                    content.Children.Add(c);
                }
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
            row.Children.Add(new TextBlock
            {
                Text = marker, MinWidth = list.IsOrdered ? 22 : 16, Margin = new Thickness(4, 0, 4, 0),
                TextAlignment = list.IsOrdered ? TextAlignment.Right : TextAlignment.Left,
                Classes = { "subtle" }, VerticalAlignment = VerticalAlignment.Top,
            });
            Grid.SetColumn(content, 1);
            row.Children.Add(content);
            panel.Children.Add(row);
        }
        return panel;
    }

    private static string CodeOf(CodeBlock code)
    {
        var lines = Enumerable.Range(0, code.Lines.Count).Select(i => code.Lines.Lines[i].Slice.ToString()).ToList();
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        return string.Join("\n", lines);
    }

    /// <summary>A shaded box of selectable code that scrolls sideways; colored when the fence names a language.</summary>
    private Control CodeBlockOf(CodeBlock code)
    {
        if (!_highlighted.TryGetValue(code, out var lines))
            lines = CodeHighlighter.Highlight(CodeOf(code), CodeHighlighter.ScopeForFence((code as FencedCodeBlock)?.Info), _dark);
        // Room below the last line for the sideways scroll bar, which shows over the content.
        var text = new SelectableTextBlock { FontFamily = Mono, FontSize = 12, LineHeight = 17, TextWrapping = TextWrapping.NoWrap, Padding = new Thickness(12, 8, 12, 14) };
        var inlines = new InlineCollection();
        for (var i = 0; i < lines.Count; i++)
        {
            if (i > 0) inlines.Add(new Run("\n"));
            foreach (var span in lines[i])
            {
                var run = new Run(span.Text);
                if (span.Color is { } c) run.Foreground = new ImmutableSolidColorBrush(c);
                if (span.Bold) run.FontWeight = FontWeight.SemiBold;
                if (span.Italic) run.FontStyle = FontStyle.Italic;
                inlines.Add(run);
            }
        }
        text.Inlines = inlines;
        return new Border
        {
            Classes = { "code" }, Margin = new Thickness(0, 0, 0, 12),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = text,
            },
        };
    }

    private Control TableOf(MdTable t)
    {
        var rows = t.OfType<MdTableRow>().ToList();
        var columns = rows.Select(r => r.Count).DefaultIfEmpty(0).Max();
        var grid = new Grid();
        for (var i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        for (var r = 0; r < rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var row = rows[r];
            for (var c = 0; c < columns; c++)
            {
                var content = new StackPanel();
                if (c < row.Count && row[c] is MdTableCell cell)
                    foreach (var child in cell)
                        if (BlockOf(child) is { } b)
                        {
                            b.Margin = default;
                            if (b is TextBlock tb)
                            {
                                tb.MaxWidth = 320;
                                if (row.IsHeader) tb.FontWeight = FontWeight.SemiBold;
                                tb.TextAlignment = c < t.ColumnDefinitions.Count ? t.ColumnDefinitions[c].Alignment switch
                                {
                                    TableColumnAlign.Center => TextAlignment.Center,
                                    TableColumnAlign.Right => TextAlignment.Right,
                                    _ => TextAlignment.Left,
                                } : TextAlignment.Left;
                            }
                            content.Children.Add(b);
                        }
                var border = new Border { Classes = { "cell" }, Child = content };
                if (row.IsHeader) border.Classes.Add("header");
                Grid.SetRow(border, r);
                Grid.SetColumn(border, c);
                grid.Children.Add(border);
            }
        }
        // Wide tables scroll sideways rather than squeezing every column.
        return new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, 0, 12),
            Content = new Border { Classes = { "table" }, HorizontalAlignment = HorizontalAlignment.Left, Child = grid },
        };
    }

    // ---------- inlines ----------

    /// <summary>Where each link is in a text block's characters, for opening the one that's clicked.</summary>
    private sealed record LinkRange(int Start, int End, string Url);

    /// <summary>A selectable, wrapping text block of Markdown inlines; clicking a link (without selecting) opens it.</summary>
    private SelectableTextBlock Text(ContainerInline? container)
    {
        var text = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
        var inlines = new InlineCollection();
        var links = new List<LinkRange>();
        var offset = 0;
        AddInlines(inlines, container, links, ref offset);
        text.Inlines = inlines;
        if (links.Count > 0)
        {
            string? LinkAt(PointerEventArgs e)
            {
                var p = e.GetPosition(text) - new Point(text.Padding.Left, text.Padding.Top);
                var hit = text.TextLayout.HitTestPoint(p);
                if (!hit.IsInside) return null;
                var pos = hit.TextPosition;
                return links.FirstOrDefault(l => pos >= l.Start && pos < l.End)?.Url;
            }
            text.PointerMoved += (_, e) => text.Cursor = LinkAt(e) != null ? new Cursor(StandardCursorType.Hand) : null;
            text.AddHandler(InputElement.PointerReleasedEvent, (_, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left || text.SelectionStart != text.SelectionEnd) return;
                if (LinkAt(e) is { } url) _openLink(url);
            }, handledEventsToo: true);
        }
        return text;
    }

    private void AddInlines(InlineCollection target, ContainerInline? container, List<LinkRange> links, ref int offset)
    {
        if (container == null) return;
        foreach (var inline in container) AddInline(target, inline, links, ref offset);
    }

    private void AddInline(InlineCollection target, MdInline inline, List<LinkRange> links, ref int offset)
    {
        switch (inline)
        {
            case LiteralInline lit:
                AddRun(target, lit.Content.ToString(), ref offset);
                break;
            case TaskList:
                break; // shown as the list item's marker
            case EmphasisInline em:
            {
                var span = new Span();
                if (em.DelimiterChar == '~') span.TextDecorations = TextDecorations.Strikethrough;
                else if (em.DelimiterCount >= 2) span.FontWeight = FontWeight.SemiBold;
                else span.FontStyle = FontStyle.Italic;
                AddInlines(span.Inlines, em, links, ref offset);
                target.Add(span);
                break;
            }
            case CodeInline code:
            {
                var run = new Run(code.Content) { FontFamily = Mono, FontSize = 12, Background = CodeBackground };
                target.Add(run);
                offset += code.Content.Length;
                break;
            }
            case LinkInline { IsImage: true } img:
                if (ImageOf(img) is { } image)
                {
                    target.Add(new InlineUIContainer(image));
                    offset += 1;
                }
                else AddRun(target, $"[{(AltOf(img) is { Length: > 0 } alt ? alt : "image")}]", ref offset);
                break;
            case LinkInline link:
            {
                var start = offset;
                var span = new Span { Foreground = _link, TextDecorations = TextDecorations.Underline };
                AddInlines(span.Inlines, link, links, ref offset);
                if (offset == start) AddRun(span.Inlines, link.Url ?? "", ref offset);
                target.Add(span);
                if (link.Url is { Length: > 0 } url) links.Add(new LinkRange(start, offset, url));
                break;
            }
            case AutolinkInline auto:
            {
                var start = offset;
                var span = new Span { Foreground = _link, TextDecorations = TextDecorations.Underline };
                AddRun(span.Inlines, auto.Url, ref offset);
                target.Add(span);
                links.Add(new LinkRange(start, offset, auto.IsEmail ? "mailto:" + auto.Url : auto.Url));
                break;
            }
            case LineBreakInline br:
                AddRun(target, br.IsHard ? "\n" : " ", ref offset);
                break;
            case HtmlInline html:
                if (html.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase)) AddRun(target, "\n", ref offset);
                break;
            case HtmlEntityInline entity:
                AddRun(target, entity.Transcoded.ToString(), ref offset);
                break;
            case ContainerInline c:
            {
                var span = new Span();
                AddInlines(span.Inlines, c, links, ref offset);
                target.Add(span);
                break;
            }
        }
    }

    // A light tint over whatever's behind, so it works on both themes without a rebuild.
    private static readonly IBrush CodeBackground = new ImmutableSolidColorBrush(Color.FromArgb(0x22, 0x80, 0x80, 0x80));

    private static void AddRun(InlineCollection target, string text, ref int offset)
    {
        if (text.Length == 0) return;
        target.Add(new Run(text));
        offset += text.Length;
    }

    private static string AltOf(LinkInline img) => string.Concat(img.Descendants<LiteralInline>().Select(l => l.Content.ToString()));

    /// <summary>A local image (relative to the file, or a full path), filled in once decoded; null for web images.</summary>
    private Image? ImageOf(LinkInline img)
    {
        if (img.Url is not { Length: > 0 } url || url.Contains("://") || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || _folder == null) return null;
        try
        {
            var path = Path.GetFullPath(Path.Combine(_folder, Uri.UnescapeDataString(url.Split('#', '?')[0]).Replace('/', Path.DirectorySeparatorChar)));
            if (!File.Exists(path)) return null;
            var image = new Image { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, MaxWidth = 600, HorizontalAlignment = HorizontalAlignment.Left };
            if (AltOf(img) is { Length: > 0 } alt) ToolTip.SetTip(image, alt);
            _loadImage(image, path);
            return image;
        }
        catch { return null; } // a path that isn't one: show the alt text
    }

    /// <summary>A link's target as something to open: web and mail links as they are, a relative path as a full path.</summary>
    public static string? Resolve(string url, string? folder)
    {
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith('#')) return null;
        if (url.Contains("://") || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) || folder == null) return url;
        try { return Path.GetFullPath(Path.Combine(folder, Uri.UnescapeDataString(url.Split('#')[0]).Replace('/', Path.DirectorySeparatorChar))); }
        catch { return null; }
    }
}
