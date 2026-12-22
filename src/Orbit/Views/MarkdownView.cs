using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdBlock = Markdig.Syntax.Block;
using MdInline = Markdig.Syntax.Inlines.Inline;
using WpfBlock = System.Windows.Documents.Block;
using WpfInline = System.Windows.Documents.Inline;
using WpfTable = System.Windows.Documents.Table;
using WpfTableRow = System.Windows.Documents.TableRow;
using WpfTableCell = System.Windows.Documents.TableCell;

namespace Orbit.Views;

/// <summary>
/// Markdown shown formatted: Markdig parses it (with tables, task lists and the other common extensions) and this turns the
/// result into a FlowDocument in the app's theme colors. Local images are shown; links open in their app.
/// </summary>
public static class MarkdownView
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().Build();
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas"); // the Code variant turns => into arrows

    public static FlowDocument Render(string markdown, string? folder)
    {
        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13,
            PagePadding = new Thickness(4, 2, 4, 8),
            TextAlignment = TextAlignment.Left,
        };
        Theme(doc, TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        foreach (var b in Markdown.Parse(IndentFencedCode(markdown), Pipeline))
            if (BlockOf(b, folder) is { } block) doc.Blocks.Add(block);
        return doc;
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

    private static void Theme(DependencyObject o, DependencyProperty p, string key)
    {
        if (o is FrameworkContentElement fce) fce.SetResourceReference(p, key);
        else if (o is FrameworkElement fe) fe.SetResourceReference(p, key);
    }

    private static WpfBlock? BlockOf(MdBlock b, string? folder)
    {
        switch (b)
        {
            case HeadingBlock h:
            {
                var p = new Paragraph { FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, h.Level <= 2 ? 14 : 10, 0, 6) };
                p.FontSize = h.Level switch { 1 => 22, 2 => 18, 3 => 15.5, _ => 13.5 };
                AddInlines(p.Inlines, h.Inline, folder);
                if (h.Level <= 2)
                {
                    // A line under big headings, as GitHub does.
                    var section = new Section { Margin = new Thickness(0) };
                    section.Blocks.Add(p);
                    p.Margin = new Thickness(0, 14, 0, 4);
                    var rule = new Paragraph { Margin = new Thickness(0, 0, 0, 8), FontSize = 1, LineHeight = 1 };
                    rule.Inlines.Add(new InlineUIContainer(Divider()));
                    section.Blocks.Add(rule);
                    return section;
                }
                return p;
            }
            case ParagraphBlock pb:
            {
                var p = new Paragraph { Margin = new Thickness(0, 0, 0, 10), LineHeight = 20 };
                AddInlines(p.Inlines, pb.Inline, folder);
                return p;
            }
            case ListBlock list:
            {
                var l = new List
                {
                    MarkerStyle = list.IsOrdered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
                    Margin = new Thickness(0, 0, 0, 10),
                    Padding = new Thickness(22, 0, 0, 0),
                };
                if (list.IsOrdered && int.TryParse(list.OrderedStart, out var start)) l.StartIndex = start;
                foreach (var item in list.OfType<ListItemBlock>())
                {
                    var li = new ListItem();
                    foreach (var child in item)
                        if (BlockOf(child, folder) is { } cb)
                        {
                            if (cb is Paragraph cp) cp.Margin = new Thickness(0, 0, 0, 3);
                            li.Blocks.Add(cb);
                        }
                    l.ListItems.Add(li);
                }
                // Task lists: no bullet, the checkbox is in the text (only when every item is a task).
                if (list.OfType<ListItemBlock>().All(i => i.FirstOrDefault() is ParagraphBlock { Inline.FirstChild: TaskList })) l.MarkerStyle = TextMarkerStyle.None;
                return l;
            }
            case QuoteBlock q:
            {
                var s = new Section { Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(12, 2, 0, 2), BorderThickness = new Thickness(3, 0, 0, 0) };
                Theme(s, WpfBlock.BorderBrushProperty, "ControlStrongStrokeColorDefaultBrush");
                Theme(s, TextElement.ForegroundProperty, "TextFillColorSecondaryBrush");
                foreach (var child in q) if (BlockOf(child, folder) is { } cb) s.Blocks.Add(cb);
                return s;
            }
            case CodeBlock code:
                return CodeOf(code);
            case ThematicBreakBlock:
            {
                var p = new Paragraph { Margin = new Thickness(0, 6, 0, 12), FontSize = 1, LineHeight = 1 };
                p.Inlines.Add(new InlineUIContainer(Divider()));
                return p;
            }
            case Markdig.Extensions.Tables.Table t:
                return TableOf(t, folder);
            case HtmlBlock html:
            {
                var p = new Paragraph(new Run(html.Lines.ToString())) { FontFamily = Mono, FontSize = 11.5, Margin = new Thickness(0, 0, 0, 10) };
                Theme(p, TextElement.ForegroundProperty, "TextFillColorTertiaryBrush");
                return p;
            }
            case ContainerBlock container:
            {
                var s = new Section();
                foreach (var child in container) if (BlockOf(child, folder) is { } cb) s.Blocks.Add(cb);
                return s.Blocks.Count > 0 ? s : null;
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// A code block: its own rounded box, lines kept as they are (scrolls sideways instead of wrapping), colored by the
    /// language a fenced block names (```powershell), as the preview colors code files.
    /// </summary>
    private static WpfBlock CodeOf(CodeBlock code)
    {
        var lines = Enumerable.Range(0, code.Lines.Count).Select(i => code.Lines.Lines[i].Slice.ToString()).ToList();
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        // Bottom margin: room for the sideways scrollbar, which Fluent draws over the content. Ligatures off: code as typed.
        var text = new TextBlock { FontFamily = Mono, FontSize = 12, LineHeight = 17, TextWrapping = TextWrapping.NoWrap, Margin = new Thickness(0, 0, 0, 9) };
        Typography.SetStandardLigatures(text, false);
        Theme(text, TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        var lang = (code as FencedCodeBlock)?.Info?.Trim().ToLowerInvariant();
        var def = lang is { Length: > 0 } ? PreviewPane.HighlightingFor(ExtensionOf(lang)) : null;
        var dark = Application.Current.TryFindResource("TextFillColorPrimaryBrush") is SolidColorBrush { Color: var fc } && fc.R + fc.G + fc.B > 384;
        if (def != null)
        {
            var doc = new ICSharpCode.AvalonEdit.Document.TextDocument(string.Join("\n", lines));
            var highlighter = new ICSharpCode.AvalonEdit.Highlighting.DocumentHighlighter(doc, def);
            for (var n = 1; n <= doc.LineCount; n++)
            {
                if (n > 1) text.Inlines.Add(new LineBreak());
                var line = doc.GetLineByNumber(n);
                var hl = highlighter.HighlightLine(n);
                foreach (var run in hl.ToRichText().GetHighlightedSections(0, line.Length))
                {
                    var r = new Run(doc.GetText(line.Offset + run.Offset, run.Length));
                    if (run.Color.Foreground?.GetColor(null) is { } c) r.Foreground = new SolidColorBrush(dark ? PreviewPane.ThemedColorizer.Brighten(c) : c);
                    if (run.Color.FontWeight is { } w) r.FontWeight = w;
                    if (run.Color.FontStyle is { } s) r.FontStyle = s;
                    text.Inlines.Add(r);
                }
            }
        }
        else text.Text = string.Join("\n", lines);
        var box = new Border
        {
            CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(12, 9, 12, 2),
            Child = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = text, Focusable = false },
        };
        Theme(box, Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        Theme(box, Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return new BlockUIContainer(box) { Margin = new Thickness(0, 0, 0, 12) };
    }

    /// <summary>A fenced block's language as a file extension the highlighter knows.</summary>
    private static string ExtensionOf(string lang) => lang switch
    {
        "csharp" or "c#" or "cs" => ".cs",
        "powershell" or "pwsh" or "ps" or "ps1" => ".ps1",
        "javascript" or "js" => ".js",
        "typescript" or "ts" => ".ts",
        "python" or "py" => ".py",
        "json" or "jsonc" => ".json",
        "xml" or "xaml" or "html" => "." + lang,
        "css" or "scss" => "." + lang,
        "sql" => ".sql",
        "cpp" or "c++" => ".cpp",
        "java" => ".java",
        "php" => ".php",
        "bash" or "sh" or "shell" or "batch" or "cmd" => ".bat",
        "diff" or "patch" => ".diff",
        "markdown" or "md" => ".md",
        _ => "." + lang,
    };

    private static FrameworkElement Divider()
    {
        var r = new System.Windows.Shapes.Rectangle { Height = 1, Width = 4000, SnapsToDevicePixels = true };
        Theme(r, System.Windows.Shapes.Shape.FillProperty, "DividerStrokeColorDefaultBrush");
        return r;
    }

    private static WpfTable TableOf(Markdig.Extensions.Tables.Table t, string? folder)
    {
        var table = new WpfTable { CellSpacing = 0, Margin = new Thickness(0, 0, 0, 12), BorderThickness = new Thickness(1, 1, 0, 0) };
        Theme(table, WpfTable.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        var columns = t.OfType<Markdig.Extensions.Tables.TableRow>().Select(r => r.Count).DefaultIfEmpty(0).Max();
        for (var i = 0; i < columns; i++) table.Columns.Add(new TableColumn());
        var group = new TableRowGroup();
        foreach (var row in t.OfType<Markdig.Extensions.Tables.TableRow>())
        {
            var tr = new WpfTableRow();
            if (row.IsHeader) { tr.FontWeight = FontWeights.SemiBold; Theme(tr, TextElement.BackgroundProperty, "SubtleFillColorSecondaryBrush"); }
            foreach (var cell in row.OfType<Markdig.Extensions.Tables.TableCell>())
            {
                var tc = new WpfTableCell { Padding = new Thickness(8, 4, 8, 4), BorderThickness = new Thickness(0, 0, 1, 1) };
                Theme(tc, WpfTableCell.BorderBrushProperty, "CardStrokeColorDefaultBrush");
                foreach (var child in cell)
                    if (BlockOf(child, folder) is { } cb) { if (cb is Paragraph cp) cp.Margin = new Thickness(0); tc.Blocks.Add(cb); }
                tr.Cells.Add(tc);
            }
            group.Rows.Add(tr);
        }
        table.RowGroups.Add(group);
        return table;
    }

    private static void AddInlines(InlineCollection target, ContainerInline? container, string? folder)
    {
        if (container == null) return;
        foreach (var inline in container) if (InlineOf(inline, folder) is { } i) target.Add(i);
    }

    private static WpfInline? InlineOf(MdInline inline, string? folder)
    {
        switch (inline)
        {
            case LiteralInline lit:
                return new Run(lit.Content.ToString());
            case TaskList task:
                return new Run(task.Checked ? "☑ " : "☐ ") { FontFamily = new FontFamily("Segoe UI Symbol") };
            case EmphasisInline em:
            {
                var span = new Span();
                if (em.DelimiterChar == '~') span.TextDecorations = TextDecorations.Strikethrough;
                else if (em.DelimiterCount >= 2) span.FontWeight = FontWeights.SemiBold;
                else span.FontStyle = FontStyles.Italic;
                AddInlines(span.Inlines, em, folder);
                return span;
            }
            case CodeInline code:
            {
                var run = new Run(code.Content) { FontFamily = Mono, FontSize = 12 };
                Theme(run, TextElement.BackgroundProperty, "SubtleFillColorSecondaryBrush");
                return run;
            }
            case LinkInline { IsImage: true } img:
                return ImageOf(img, folder);
            case LinkInline link:
            {
                var h = new Hyperlink { ToolTip = link.Url };
                Theme(h, TextElement.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
                AddInlines(h.Inlines, link, folder);
                if (h.Inlines.Count == 0) h.Inlines.Add(new Run(link.Url));
                var url = link.Url;
                h.Click += (_, _) => Open(url, folder);
                return h;
            }
            case AutolinkInline auto:
            {
                var h = new Hyperlink(new Run(auto.Url)) { ToolTip = auto.Url };
                Theme(h, TextElement.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
                var url = auto.IsEmail ? "mailto:" + auto.Url : auto.Url;
                h.Click += (_, _) => Open(url, folder);
                return h;
            }
            case LineBreakInline br:
                return br.IsHard ? new LineBreak() : new Run(" ");
            case HtmlInline html:
                return html.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase) ? new LineBreak() : null;
            case HtmlEntityInline entity:
                return new Run(entity.Transcoded.ToString());
            case ContainerInline c:
            {
                var span = new Span();
                AddInlines(span.Inlines, c, folder);
                return span;
            }
            default:
                return null;
        }
    }

    /// <summary>A local image (relative to the file, or a full path); others show their alt text.</summary>
    private static WpfInline ImageOf(LinkInline img, string? folder)
    {
        var alt = string.Concat(img.Descendants<LiteralInline>().Select(l => l.Content.ToString()));
        try
        {
            if (img.Url is { Length: > 0 } url && !url.Contains("://") && folder != null)
            {
                var path = Path.GetFullPath(Path.Combine(folder, Uri.UnescapeDataString(url.Split('#', '?')[0]).Replace('/', '\\')));
                if (File.Exists(path))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(path);
                    bmp.DecodePixelWidth = 800;
                    bmp.EndInit();
                    bmp.Freeze();
                    return new InlineUIContainer(new Image { Source = bmp, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, MaxWidth = 600, ToolTip = alt });
                }
            }
        }
        catch { /* show the alt text */ }
        var run = new Run($"[{(alt.Length > 0 ? alt : "image")}]");
        Theme(run, TextElement.ForegroundProperty, "TextFillColorTertiaryBrush");
        return run;
    }

    /// <summary>Opens a link: web and mail links in their app, a relative path next to the file.</summary>
    private static void Open(string? url, string? folder)
    {
        if (string.IsNullOrWhiteSpace(url) || url.StartsWith('#')) return;
        try
        {
            var target = url.Contains(':') || folder == null ? url : Path.GetFullPath(Path.Combine(folder, Uri.UnescapeDataString(url).Replace('/', '\\')));
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch { /* nothing to open it with */ }
    }
}
