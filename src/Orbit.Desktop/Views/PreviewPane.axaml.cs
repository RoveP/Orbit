using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using AvaloniaEdit.Document;
using AvaloniaEdit.TextMate;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;
using TextMateSharp.Grammars;

namespace Orbit.Desktop.Views;

/// <summary>
/// The preview at the window's right edge: pictures, PDF pages, formatted Markdown, code and text with colors, what's in a folder, a still of videos,
/// and the system's own thumbnail or icon for the rest; the item's values and facts below. Videos and sound play in Quick Look
/// (Avalonia has no player). Nothing online-only is downloaded for a preview.
/// </summary>
public partial class PreviewPane : UserControl
{
    private static HashSet<string> Set(string s) => new(s.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ImageExt = Set(".jpg .jpeg .jfif .png .gif .bmp .tif .tiff .ico .webp .heic .heif .avif .dng .cr2 .cr3 .nef .arw .orf .rw2 .raf .psd");
    private static readonly HashSet<string> VideoExt = Set(".mp4 .m4v .mov .wmv .avi .mkv .webm .mpg .mpeg .3gp .mts .m2ts");
    private static readonly HashSet<string> AudioExt = Set(".mp3 .wav .wma .m4a .aac .flac .ogg .opus .mid .midi .aif .aiff");
    private const int MaxTextChars = 400_000;
    private const long MaxFromArchive = 200L * 1024 * 1024;

    private CancellationTokenSource? _cts;
    private IReadOnlyList<ItemViewModel> _shown = [];
    private TabViewModel? _tab;
    private string _shownKey = "";
    private string? _path; // the real file shown: a temporary copy for items in archives
    private PdfPages? _pdf;
    private int _pdfRendered;
    private bool _pdfBusy;
    private int _factRow;
    private TextMate.Installation? _textMate;
    private RegistryOptions? _grammars;
    private ThemeName _theme;
    /// <summary>Markdown as its source rather than formatted: remembered until Orbit quits.</summary>
    private static bool _markdownSource;
    private string _markdownText = "";
    private (string? Path, Vector Offset) _formattedAt;

    public event Action? CloseRequested;

    public PreviewPane()
    {
        InitializeComponent();
        CloseButton.Click += (_, _) => CloseRequested?.Invoke();
        OpenButton.Click += (_, _) => { if (_shown.Count == 1) _tab?.Open(_shown[0]); };
        PlayButton.Click += (_, _) => Play();
        SourceButton.Click += (_, _) => { _markdownSource = SourceButton.IsChecked == true; ShowMarkdownOrSource(); };
        PlayBadge.PointerPressed += (_, e) => { Play(); e.Handled = true; };
        PdfScroll.ScrollChanged += (_, _) => _ = RenderMorePages(_cts?.Token ?? default);
        Code.Options.EnableHyperlinks = false;
        Code.Options.EnableEmailHyperlinks = false;
        ActualThemeVariantChanged += (_, _) => ApplyCodeTheme();
        ShowMessage("Select a file to preview it.");
    }

    /// <summary>Plays the video or sound shown, in Quick Look (or the default app where there's no Quick Look).</summary>
    public void Play()
    {
        if (_path == null) return;
        if (App.Shell.SupportsQuickLook) App.Shell.QuickLook([_path], toggle: false);
        else App.Shell.Open(_path);
    }

    /// <summary>Forgets what's shown and lets go of files (the pane is hidden, or the window closes).</summary>
    public void Clear()
    {
        _cts?.Cancel();
        _shownKey = "";
        _shown = [];
        Reset();
    }

    // ---------- showing a selection ----------

    public async Task Show(TabViewModel? tab, IReadOnlyList<ItemViewModel> selection)
    {
        // A refresh of the list brings new item objects for the same files: only the details can have changed.
        var key = string.Join("\n", selection.Select(i => $"{i.FullPath}|{i.Entry.Modified.Ticks}|{i.Entry.Size}"));
        _tab = tab;
        _shown = selection;
        if (key == _shownKey && key.Length > 0) { Chips.ItemsSource = selection.Count == 1 ? selection[0].Tags : null; return; }
        _shownKey = key;
        _cts?.Cancel();
        var ct = (_cts = new CancellationTokenSource()).Token;
        Reset();

        if (selection.Count == 0) { ShowMessage("Select a file to preview it."); return; }
        if (selection.Count > 1) { await ShowMany(selection, ct); return; }

        var item = selection[0];
        ShowDetails(item);
        OpenButton.IsVisible = tab is { IsTrash: false };
        Loading.IsVisible = true;
        try
        {
            if (item.IsDirectory) { await ShowFolder(tab, item, ct); return; }
            var path = item.FullPath;
            if (item.IsInArchive)
            {
                if (item.Size > MaxFromArchive) { await ShowIcon(item, "Too big to preview from inside an archive.", ct); return; }
                path = tab == null ? null : (await tab.ExtractToTemp([item], "Opening…")).FirstOrDefault();
                ct.ThrowIfCancellationRequested();
                if (path == null) { await ShowIcon(item, "Can't preview this file.", ct); return; }
            }
            else if (await Task.Run(() => FileText.IsOnlineOnly(path, item.Entry.Attributes), ct))
            {
                await ShowIcon(item, "Online only: open it to download it.", ct);
                return;
            }
            _path = path;
            var ext = Path.GetExtension(path);
            if (ImageExt.Contains(ext)) await ShowPicture(item, path, ct);
            else if (VideoExt.Contains(ext) || AudioExt.Contains(ext)) await ShowMedia(item, path, ct);
            else if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) && PdfPages.IsSupported) await ShowPdf(item, path, ct);
            else if (item.Size > 0 && await Task.Run(() => FileText.LooksLikeText(path), ct)) await ShowText(path, ct);
            else await ShowThumbnail(item, path, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested) ShowMessage("Can't preview this file.\n" + ex.Message); }
        finally { if (!ct.IsCancellationRequested) Loading.IsVisible = false; }
    }

    private void Reset()
    {
        if (FormattedScroll.IsVisible) _formattedAt = (_path, FormattedScroll.Offset); // the file may have been saved: stay at the same place
        Formatted.Clear();
        _markdownText = "";
        foreach (var c in new Control[] { MessagePanel, PicturePanel, PlayBadge, PdfScroll, FolderScroll, FolderMore, Code, FormattedScroll, SourceButton, Loading, Details, OpenButton, PlayButton, MessageIcon })
            c.IsVisible = false;
        Heading.Text = "Preview";
        Picture.Source = null;
        MessageIcon.Source = null;
        PdfList.Children.Clear();
        PhotoGrid.Children.Clear();
        FolderList.Children.Clear();
        Facts.Children.Clear();
        Facts.RowDefinitions.Clear();
        _factRow = 0;
        _path = null;
        // Freed in the background: a page may still be drawing.
        if (_pdf is { } pdf) _ = Task.Run(pdf.Dispose);
        _pdf = null;
        _pdfRendered = 0;
        _pdfBusy = false;
        if (Code.Document is { TextLength: > 0 }) Code.Document = new TextDocument();
    }

    private void ShowMessage(string text, Bitmap? icon = null)
    {
        PicturePanel.IsVisible = Code.IsVisible = FormattedScroll.IsVisible = PdfScroll.IsVisible = FolderScroll.IsVisible = false;
        MessageText.Text = text;
        MessageIcon.Source = icon;
        MessageIcon.IsVisible = icon != null;
        MessageGlyph.IsVisible = icon == null;
        MessagePanel.IsVisible = true;
    }

    // ---------- details ----------

    private void ShowDetails(ItemViewModel item)
    {
        Details.IsVisible = true;
        NameText.Text = item.Name;
        Chips.ItemsSource = item.Tags;
        Chips.IsVisible = item.Tags.Count > 0;
        AddFact("Type", item.Kind);
        if (item.SizeText.Length > 0) AddFact("Size", item.IsDirectory ? item.SizeText : $"{item.SizeText}  ({item.Size:N0} bytes)");
        if (item.ModifiedText.Length > 0) AddFact(item.Trashed != null ? "Deleted" : "Modified", item.Modified.ToString("f"));
        if (!item.IsInArchive && item.Entry.Created is { Year: > 1970 } created) AddFact("Created", created.ToString("f"));
        AddFact(item.Trashed != null ? "From" : "Location", item.Location);
    }

    private void AddFact(string label, string value)
    {
        Facts.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var l = new TextBlock { Text = label, FontSize = 12, Classes = { "secondary" }, Margin = new Thickness(0, 3, 14, 0) };
        var v = new SelectableTextBlock { Text = value, FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxLines = 3, Margin = new Thickness(0, 3, 0, 0) };
        Grid.SetRow(l, _factRow);
        Grid.SetRow(v, _factRow++);
        Grid.SetColumn(v, 1);
        Facts.Children.Add(l);
        Facts.Children.Add(v);
    }

    private async Task ShowMany(IReadOnlyList<ItemViewModel> items, CancellationToken ct)
    {
        Details.IsVisible = true;
        NameText.Text = $"{items.Count:N0} items selected";
        Chips.ItemsSource = null;
        var folders = items.Count(i => i.IsDirectory);
        if (folders > 0) AddFact("Folders", folders.ToString("N0"));
        if (folders < items.Count) AddFact("Files", (items.Count - folders).ToString("N0"));
        var known = items.Where(i => i.Size >= 0).Sum(i => i.Size);
        if (known > 0) AddFact("Size", ItemViewModel.FormatSize(known) + (items.Any(i => i.Size < 0) ? " (without folders)" : ""));
        await ShowEntries(items.Select(i => (i.Entry, i.IsInArchive)).ToList(), ct);
    }

    // ---------- kinds of content ----------

    /// <summary>Pixels to render for the pane's width, for sharp pictures on Retina screens.</summary>
    private int PixelWidth => (int)Math.Clamp((Bounds.Width > 50 ? Bounds.Width : 340) * (TopLevel.GetTopLevel(this)?.RenderScaling ?? 1), 400, 2000);

    private async Task ShowPicture(ItemViewModel item, string path, CancellationToken ct)
    {
        var facts = MediaFacts.GetAsync(path, ct);
        var bmp = await Thumbnails.LargeAsync(path, PixelWidth, ct);
        ct.ThrowIfCancellationRequested();
        if (bmp == null) { await ShowIcon(item, "Can't preview this picture.", ct); return; }
        Picture.Source = bmp;
        PicturePanel.IsVisible = true;
        if (await facts is { Width: > 0 } f && !ct.IsCancellationRequested) AddFact("Dimensions", $"{f.Width:N0} × {f.Height:N0}");
    }

    private async Task ShowMedia(ItemViewModel item, string path, CancellationToken ct)
    {
        PlayButton.IsVisible = true;
        var facts = MediaFacts.GetAsync(path, ct);
        var bmp = await Thumbnails.LargeAsync(path, PixelWidth, ct) ?? await Thumbnails.IconAsync(item.Entry, 256, exists: !item.IsInArchive);
        ct.ThrowIfCancellationRequested();
        Picture.Source = bmp;
        PicturePanel.IsVisible = PlayBadge.IsVisible = true;
        if (await facts is not { } f || ct.IsCancellationRequested) return;
        if (f.Duration is { } d) AddFact("Length", d.TotalHours >= 1 ? d.ToString(@"h\:mm\:ss") : d.ToString(@"m\:ss"));
        if (f.Width > 0) AddFact("Dimensions", $"{f.Width:N0} × {f.Height:N0}");
    }

    private async Task ShowThumbnail(ItemViewModel item, string path, CancellationToken ct)
    {
        var bmp = await Thumbnails.LargeAsync(path, PixelWidth, ct);
        ct.ThrowIfCancellationRequested();
        if (bmp == null) { await ShowIcon(item, "", ct); return; }
        Picture.Source = bmp;
        PicturePanel.IsVisible = true;
    }

    private async Task ShowIcon(ItemViewModel item, string text, CancellationToken ct)
    {
        var icon = await Thumbnails.IconAsync(item.Entry, 192, exists: !item.IsInArchive);
        ct.ThrowIfCancellationRequested();
        ShowMessage(text.Length == 0 && icon == null ? "No preview for this kind of file." : text, icon);
    }

    private async Task ShowPdf(ItemViewModel item, string path, CancellationToken ct)
    {
        var pdf = await Task.Run(() => PdfPages.Open(path), CancellationToken.None);
        if (ct.IsCancellationRequested) { pdf?.Dispose(); return; }
        if (pdf == null) { await ShowIcon(item, "Can't read this PDF. It may be protected with a password.", ct); return; }
        _pdf = pdf;
        AddFact("Pages", pdf.Count.ToString("N0"));
        PdfScroll.Offset = default;
        PdfScroll.IsVisible = true;
        await RenderMorePages(ct, atLeast: 2);
    }

    /// <summary>Draws the next pages when the end of the drawn ones comes into view.</summary>
    private async Task RenderMorePages(CancellationToken ct, int atLeast = 0)
    {
        if (_pdfBusy || _pdf is not { } pdf) return;
        _pdfBusy = true;
        try
        {
            while (_pdf == pdf && !ct.IsCancellationRequested && _pdfRendered < pdf.Count
                && (_pdfRendered < atLeast || PdfScroll.Offset.Y + PdfScroll.Viewport.Height * 2 > PdfScroll.Extent.Height))
            {
                var (n, width) = (_pdfRendered + 1, PixelWidth);
                var bmp = await Task.Run(() => pdf.Render(n, width), CancellationToken.None);
                if (_pdf != pdf || ct.IsCancellationRequested) return;
                _pdfRendered = n;
                if (bmp == null) continue;
                PdfList.Children.Add(new Border { Child = new Image { Source = bmp, Stretch = Stretch.Uniform }, BoxShadow = BoxShadows.Parse("0 1 4 0 #40000000") });
                PdfList.UpdateLayout();
            }
        }
        finally { if (_pdf == pdf) _pdfBusy = false; }
    }

    // ---------- folders ----------

    private async Task ShowFolder(TabViewModel? tab, ItemViewModel item, CancellationToken ct)
    {
        List<(FileEntry, bool)> entries;
        try
        {
            entries = await Task.Run(() => item.IsInArchive && tab != null
                ? Archives.Children(tab.Current.Archive, tab.Current.InnerOf(item.FullPath)).Select(e => (e.ToFileEntry(tab.Current.Archive), true)).ToList()
                : FileIdentity.ListDirectory(item.FullPath).Where(e => !e.Name.StartsWith('.') && !e.Attributes.HasFlag(FileAttributes.Hidden)).Select(e => (e, false)).ToList(), ct);
        }
        catch (UnauthorizedAccessException) { ShowMessage("Orbit isn't allowed to read this folder."); return; }
        ct.ThrowIfCancellationRequested();
        AddFact("Contains", entries.Count == 1 ? "1 item" : $"{entries.Count:N0} items");
        if (entries.Count == 0) { ShowMessage("This folder is empty."); return; }
        await ShowEntries(entries, ct);
    }

    /// <summary>Photos as a grid when that's what's there, otherwise a list with icons.</summary>
    private async Task ShowEntries(IReadOnlyList<(FileEntry Entry, bool InArchive)> entries, CancellationToken ct)
    {
        const int maxPhotos = 30, maxRows = 40;
        FolderScroll.Offset = default;
        FolderScroll.IsVisible = true;
        var photos = entries.Where(e => !e.InArchive && !e.Entry.IsDirectory && ImageExt.Contains(Path.GetExtension(e.Entry.Name))).ToList();
        var shown = 0;
        if (photos.Count > 0 && photos.Count >= entries.Count / 2)
        {
            foreach (var (e, _) in photos.Take(maxPhotos))
            {
                if (await Task.Run(() => FileText.IsOnlineOnly(e.FullPath, e.Attributes), ct)) continue;
                var image = new Image { Stretch = Stretch.UniformToFill, Width = 94, Height = 94 };
                var tile = new Border { Child = image, Width = 94, Height = 94, Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(5), ClipToBounds = true };
                ToolTip.SetTip(tile, e.Name);
                PhotoGrid.Children.Add(tile);
                shown++;
                _ = LoadInto(image, Thumbnails.ThumbnailAsync(e, 220), ct);
            }
        }
        else
            foreach (var (e, inArchive) in entries.OrderByDescending(e => e.Entry.IsDirectory).ThenBy(e => e.Entry.Name, StringComparer.CurrentCultureIgnoreCase).Take(maxRows))
            {
                var image = new Image { Width = 16, Height = 16 };
                var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { image, new TextBlock { Text = e.Name, TextTrimming = TextTrimming.CharacterEllipsis } } };
                FolderList.Children.Add(row);
                shown++;
                _ = LoadInto(image, Thumbnails.IconAsync(e, 32, exists: !inArchive), ct);
            }
        ct.ThrowIfCancellationRequested();
        if (entries.Count <= shown) return;
        FolderMore.Text = $"+ {entries.Count - shown:N0} more";
        FolderMore.IsVisible = true;
    }

    private static async Task LoadInto(Image image, Task<Bitmap?> bitmap, CancellationToken ct)
    {
        var b = await bitmap;
        if (!ct.IsCancellationRequested) image.Source = b;
    }

    // ---------- code and text ----------

    private async Task ShowText(string path, CancellationToken ct)
    {
        var (text, truncated, lines, longest) = await Task.Run(() =>
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs, detectEncodingFromByteOrderMarks: true);
            var buf = new char[MaxTextChars];
            var n = r.ReadBlock(buf, 0, buf.Length);
            var t = new string(buf, 0, n);
            return (t, !r.EndOfStream, t.Count(c => c == '\n') + (t.EndsWith('\n') ? 0 : 1), t.Split('\n').Max(l => l.Length));
        }, ct);
        ct.ThrowIfCancellationRequested();
        if (truncated) text += "\n\n… (the preview shows the start of this file)";
        SetGrammar(null);
        Code.Document = new TextDocument(text);
        // Coloring a file with enormous lines (minified code) would take forever.
        if (longest < 5000) SetGrammar(Path.GetFileName(path));
        Code.ScrollToHome();
        Code.IsVisible = true;
        if (Path.GetExtension(path).ToLowerInvariant() is ".md" or ".markdown")
        {
            _markdownText = text;
            SourceButton.IsVisible = true;
            SourceButton.IsChecked = _markdownSource;
            ShowMarkdownOrSource();
        }
        AddFact("Lines", (truncated ? "more than " : "") + lines.ToString("N0"));
    }

    /// <summary>Formatted, or (the { } button) as it's written.</summary>
    private void ShowMarkdownOrSource()
    {
        if (!_markdownSource)
            try
            {
                Formatted.Show(_markdownText, Path.GetDirectoryName(_path));
                FormattedScroll.UpdateLayout();
                FormattedScroll.Offset = _formattedAt.Path == _path ? _formattedAt.Offset : default;
            }
            catch { Code.IsVisible = true; FormattedScroll.IsVisible = false; return; } // the source is still something
        FormattedScroll.IsVisible = !_markdownSource;
        Code.IsVisible = _markdownSource;
    }

    private static ThemeName ThemeFor(ThemeVariant v) => v == ThemeVariant.Dark ? ThemeName.DarkPlus : ThemeName.LightPlus;

    private void ApplyCodeTheme()
    {
        if (_grammars == null || _textMate == null || _theme == ThemeFor(ActualThemeVariant)) return;
        _theme = ThemeFor(ActualThemeVariant);
        _textMate.SetTheme(_grammars.LoadTheme(_theme));
    }

    /// <summary>Colors by the file's type; null (or a type nobody knows) shows plain text.</summary>
    private void SetGrammar(string? fileName)
    {
        try
        {
            if (_textMate == null)
            {
                if (fileName == null) return;
                _theme = ThemeFor(ActualThemeVariant);
                _grammars = new RegistryOptions(_theme);
                _textMate = Code.InstallTextMate(_grammars);
            }
            _textMate.SetGrammar(fileName != null && LanguageOf(fileName) is { } id ? _grammars!.GetScopeByLanguageId(id) : null);
        }
        catch { /* no colors is fine */ }
    }

    private string? LanguageOf(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var alias = fileName.ToLowerInvariant() switch
        {
            "dockerfile" => "dockerfile",
            "makefile" => "makefile",
            _ => ext switch
            {
                ".xaml" or ".axaml" or ".csproj" or ".props" or ".targets" or ".resx" or ".slnx" or ".plist" or ".config" or ".svg" or ".nuspec" => "xml",
                ".zsh" or ".bash" or ".command" => "shellscript",
                ".mjs" or ".cjs" => "javascript",
                ".kts" => "kotlin",
                _ => null,
            },
        };
        return alias ?? (ext.Length > 1 ? _grammars!.GetLanguageByExtension(ext)?.Id : null);
    }
}
