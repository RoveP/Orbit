using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaEdit.TextMate;
using Markdig.Syntax;
using Orbit.Desktop.Services;
using Orbit.Desktop.Services.Preview;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views.Preview;

/// <summary>
/// Shows the selected item: a header with its name, values and facts, then its content: an image, code and text with
/// highlighting, Markdown formatted, the pages of a PDF, a folder's photos or contents, or (for anything else) the system's
/// thumbnail or a big icon. Everything is read off the UI thread; a new <see cref="Path"/> cancels the load before it.
/// </summary>
public partial class PreviewPane : UserControl
{
    public static readonly StyledProperty<string?> PathProperty = AvaloniaProperty.Register<PreviewPane, string?>(nameof(Path));
    public static readonly StyledProperty<IReadOnlyList<TagChip>?> ChipsProperty = AvaloniaProperty.Register<PreviewPane, IReadOnlyList<TagChip>?>(nameof(Chips));

    /// <summary>The file or folder to preview; null or empty shows "Select a file to preview".</summary>
    public string? Path { get => GetValue(PathProperty); set => SetValue(PathProperty, value); }

    /// <summary>The item's values, shown under its name.</summary>
    public IReadOnlyList<TagChip>? Chips { get => GetValue(ChipsProperty); set => SetValue(ChipsProperty, value); }

    /// <summary>
    /// The system's thumbnail or icon for a path at about a size in pixels, for files with no preview of their own (and
    /// the icons in a folder's list). Null: a generic file or folder icon is shown instead.
    /// </summary>
    public Func<string, int, CancellationToken, Task<Bitmap?>>? ThumbnailProvider { get; set; }

    /// <summary>True while the item is being read; false once its content (or a message) shows.</summary>
    public bool IsLoading { get; private set; }

    /// <summary>The kind of content showing, or null when it's a message (nothing selected, missing, can't be read).</summary>
    public PreviewKind? Shown { get; private set; }

    private CancellationTokenSource? _cts;
    private PreviewItem? _item;
    private readonly List<string> _extraFacts = [];
    // Bitmaps this pane decoded (never the thumbnail provider's, which may cache them): freed when the item changes.
    private readonly List<Bitmap> _owned = [];
    private TextMate.Installation? _textMate;
    private string? _textScope;
    private (MarkdownDocument Doc, string? Folder)? _markdown;
    // Formatted or source, remembered for the next Markdown file as the WPF app does.
    private static bool _showMarkdownSource;

    public PreviewPane()
    {
        InitializeComponent();
        ChipList.ItemTemplate = new FuncDataTemplate<TagChip>((chip, _) => ChipView(chip));
        Editor.Options.EnableHyperlinks = false;
        Editor.Options.EnableEmailHyperlinks = false;
        SourceToggle.IsCheckedChanged += (_, _) =>
        {
            if (_markdown == null) return;
            _showMarkdownSource = SourceToggle.IsChecked == true;
            ShowMarkdownSource(_showMarkdownSource);
        };
        ActualThemeVariantChanged += (_, _) => ThemeChanged();
        Scroller.SizeChanged += (_, _) => UpdatePhotoColumns();
        ShowMessage(null, "Select a file to preview");
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PathProperty) Load();
        else if (change.Property == ChipsProperty) UpdateChips();
    }

    /// <summary>Reads the item again (after it changed on disk).</summary>
    public void Refresh() => Load();

    private bool IsDark => ActualThemeVariant == ThemeVariant.Dark;

    // ---------- loading ----------

    private async void Load()
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        Reset();
        var path = Path;
        if (string.IsNullOrEmpty(path))
        {
            ShowMessage(null, "Select a file to preview");
            return;
        }

        IsLoading = true;
        // Only a slow load gets the busy bar: a flash of it on every click would be noise.
        DispatcherTimer.RunOnce(() => { if (_cts == cts && IsLoading) Busy.IsVisible = true; }, TimeSpan.FromMilliseconds(300));
        try
        {
            var item = await Task.Run(() => PreviewFiles.Describe(path), ct);
            if (ct.IsCancellationRequested) return;
            if (item == null)
            {
                ShowHeader(System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } n ? n : path, []);
                ShowMessage("question", "This item can't be found. It may have been moved or deleted, or it's on a drive that isn't connected.");
                return;
            }
            _item = item;
            ShowHeader(item.Name, item.Facts());
            switch (item.Kind)
            {
                case PreviewKind.Folder: await ShowFolder(item, ct); break;
                case PreviewKind.Image: await ShowImage(item, ct); break;
                case PreviewKind.Text or PreviewKind.Markdown: await ShowText(item, ct); break;
                case PreviewKind.Pdf: await ShowPdf(item, ct); break;
                default: await ShowIcon(item, ct); break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            ClearContent();
            ShowMessage("file", ex switch
            {
                UnauthorizedAccessException => "Orbit isn't allowed to read this.",
                FileNotFoundException or DirectoryNotFoundException => "This item can't be found. It may have been moved or deleted.",
                IOException => "This file can't be read right now. Another app may be using it.",
                _ => "Can't preview this file.",
            });
        }
        finally
        {
            if (_cts == cts)
            {
                IsLoading = false;
                Busy.IsVisible = false;
            }
        }
    }

    /// <summary>Back to nothing shown, freeing what the last item held.</summary>
    private void Reset()
    {
        _item = null;
        _extraFacts.Clear();
        Header.IsVisible = HeaderRule.IsVisible = false;
        ClearContent();
    }

    private void ClearContent()
    {
        Shown = null;
        _markdown = null;
        _pdf = null;
        _photoGrid = null;
        SourceToggle.IsVisible = false;
        MessagePanel.IsVisible = false;
        ImageView.IsVisible = false;
        ImageView.Source = null;
        ImageView.StretchDirection = StretchDirection.DownOnly;
        ImageView.MaxWidth = ImageView.MaxHeight = double.PositiveInfinity;
        Editor.IsVisible = false;
        Editor.Text = "";
        Scroller.IsVisible = false;
        ScrollContent.Content = null;
        Scroller.Offset = default;
        Busy.IsVisible = false;
        foreach (var b in _owned) b.Dispose();
        _owned.Clear();
    }

    /// <summary>A quiet message in the middle, with an icon (none for "Select a file to preview").</summary>
    private void ShowMessage(string? icon, string text)
    {
        Shown = null;
        MessageGlyph.Icon = icon != null ? TagIcons.Find(icon) : null;
        MessageGlyph.IsVisible = icon != null;
        MessageText.Text = text;
        MessageText.IsVisible = text.Length > 0;
        MessagePanel.IsVisible = true;
    }

    private Bitmap Own(Bitmap b)
    {
        _owned.Add(b);
        return b;
    }

    // ---------- header ----------

    private void ShowHeader(string name, List<string> facts)
    {
        NameText.Text = name;
        _baseFacts = facts;
        UpdateFacts();
        UpdateChips();
        Header.IsVisible = HeaderRule.IsVisible = true;
    }

    private List<string> _baseFacts = [];

    /// <summary>Adds what's learned from reading the item (dimensions, pages, lines) to the header.</summary>
    private void AddFact(string fact)
    {
        _extraFacts.Add(fact);
        UpdateFacts();
    }

    private void UpdateFacts()
    {
        // Kind and size first, then what the content adds, then the date.
        var facts = _baseFacts.Where(f => !f.StartsWith("Modified ")).Concat(_extraFacts).Concat(_baseFacts.Where(f => f.StartsWith("Modified ")));
        FactsText.Text = string.Join("  ·  ", facts);
        FactsText.IsVisible = FactsText.Text.Length > 0;
    }

    private void UpdateChips()
    {
        var chips = Chips;
        ChipList.ItemsSource = chips;
        ChipList.IsVisible = chips is { Count: > 0 };
    }

    /// <summary>A value as the file list shows it: its name in its color on a tint of it, with its attribute's icon.</summary>
    private static Control ChipView(TagChip chip)
    {
        var border = new Border
        {
            Background = chip.Background, CornerRadius = new CornerRadius(9), Padding = new Thickness(6, 2, 8, 2),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 4,
                Children =
                {
                    new TagGlyph { Icon = chip.Icon, Brush = chip.Brush, Width = 11, Height = 11, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = chip.Name, Foreground = chip.Brush, FontSize = 12, FontWeight = FontWeight.Medium, VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        ToolTip.SetTip(border, chip.FullName);
        return border;
    }

    // ---------- images ----------

    /// <summary>About the pixels the image is shown at (so a 40-megapixel photo isn't decoded in full), within reason.</summary>
    private int ImageTargetSize()
    {
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var side = Math.Max(ContentArea.Bounds.Width, ContentArea.Bounds.Height) * scale;
        return (int)Math.Clamp(side, 800, 2400);
    }

    private async Task ShowImage(PreviewItem item, CancellationToken ct)
    {
        var target = ImageTargetSize();
        var img = await Task.Run(() => PreviewImages.Decode(item.Path, target), ct);
        if (ct.IsCancellationRequested) { img?.Bitmap.Dispose(); return; }
        if (img == null)
        {
            // Skia can't read it (TIFF and HEIC on most systems): the system may.
            await ShowIcon(item, ct, "Can't show this image.");
            return;
        }
        ImageView.Source = Own(img.Bitmap);
        ImageView.IsVisible = true;
        AddFact($"{img.Width:N0} × {img.Height:N0}");
        Shown = PreviewKind.Image;
    }

    /// <summary>The system's thumbnail when there is one, else a big generic icon (and a line saying why, if given).</summary>
    private async Task ShowIcon(PreviewItem item, CancellationToken ct, string? why = null)
    {
        if (ThumbnailProvider is { } provider)
        {
            Bitmap? bmp = null;
            try { bmp = await provider(item.Path, 256, ct); }
            catch (Exception) when (!ct.IsCancellationRequested) { /* no thumbnail: the icon below */ }
            ct.ThrowIfCancellationRequested();
            if (bmp != null)
            {
                ImageView.StretchDirection = StretchDirection.Both;
                ImageView.MaxWidth = ImageView.MaxHeight = Math.Max(bmp.PixelSize.Width, 128);
                ImageView.Source = bmp;
                ImageView.IsVisible = true;
                Shown = item.Kind;
                return;
            }
        }
        var icon = item.Kind switch { PreviewKind.Folder => "folder", PreviewKind.Audio => "music", _ => "file" };
        var text = why ?? (item.Kind is PreviewKind.Audio or PreviewKind.Video or PreviewKind.Folder ? "" : "No preview for this kind of file");
        ShowMessage(icon, text);
        MessageGlyph.Width = MessageGlyph.Height = 96;
        MessageGlyph.Classes.Set("folder", item.Kind == PreviewKind.Folder);
        MessageGlyph.Classes.Set("file", item.Kind != PreviewKind.Folder);
        if (why == null) Shown = item.Kind;
    }

    // ---------- text, code and Markdown ----------

    private async Task ShowText(PreviewItem item, CancellationToken ct)
    {
        var markdown = item.Kind == PreviewKind.Markdown;
        var dark = IsDark;
        var (content, doc, highlighted) = await Task.Run(() =>
        {
            var text = PreviewFiles.ReadText(item.Path);
            if (!markdown) return (text, null, null);
            ct.ThrowIfCancellationRequested();
            MarkdownDocument? md = null;
            Dictionary<CodeBlock, List<List<CodeSpan>>>? colored = null;
            try
            {
                md = MarkdownView.Parse(text.Text);
                colored = MarkdownView.CodeBlocks(md).Take(200).ToDictionary(b => b.Block, b => CodeHighlighter.Highlight(b.Code, b.Scope, dark));
            }
            catch { md = null; } // shown as source instead
            return (text, md, colored);
        }, ct);
        if (ct.IsCancellationRequested) return;

        var ext = System.IO.Path.GetExtension(item.Path);
        _textScope = CodeHighlighter.ScopeForExtension(ext);
        Editor.WordWrap = ext.ToLowerInvariant() is ".txt" or ".md" or ".markdown" || ext.Length == 0;
        Editor.Text = content.Truncated ? content.Text + "\n\n… (the preview shows the start of this file)" : content.Text;
        ApplyEditorTheme();
        Editor.ScrollToHome();
        AddFact((content.Truncated ? "more than " : "") + $"{content.Lines:N0} line{(content.Lines == 1 ? "" : "s")}");

        if (markdown && doc != null)
        {
            _markdown = (doc, System.IO.Path.GetDirectoryName(item.Path));
            RenderMarkdown(highlighted ?? []);
            SourceToggle.IsVisible = true;
            SourceToggle.IsChecked = _showMarkdownSource;
            ShowMarkdownSource(_showMarkdownSource);
            Shown = PreviewKind.Markdown;
        }
        else
        {
            Editor.IsVisible = true;
            Shown = PreviewKind.Text;
        }
    }

    private void ShowMarkdownSource(bool source)
    {
        Editor.IsVisible = source;
        Scroller.IsVisible = !source;
        ToolTip.SetTip(SourceToggle, source ? "Show the Markdown formatted" : "Show the Markdown source");
    }

    private void RenderMarkdown(IReadOnlyDictionary<CodeBlock, List<List<CodeSpan>>> highlighted)
    {
        if (_markdown is not { } md) return;
        var link = this.TryFindResource(IsDark ? "SystemAccentColorLight2" : "SystemAccentColorDark1", ActualThemeVariant, out var c) && c is Color color
            ? new ImmutableSolidColorBrush(color)
            : new ImmutableSolidColorBrush(IsDark ? Color.Parse("#8AB4F8") : Color.Parse("#1A5FB4"));
        var view = new MarkdownView(md.Folder, IsDark, highlighted, LoadMarkdownImage, url => Open(MarkdownView.Resolve(url, md.Folder)), link);
        ScrollContent.Content = view.Render(md.Doc);
    }

    private async void LoadMarkdownImage(Image image, string path)
    {
        var ct = _cts?.Token ?? default;
        var img = await Task.Run(() => PreviewImages.Decode(path, 1200), ct);
        if (img == null) return;
        if (ct.IsCancellationRequested) { img.Bitmap.Dispose(); return; }
        image.Source = Own(img.Bitmap);
    }

    /// <summary>The editor's colors follow the theme: VS Code's Light+ or Dark+.</summary>
    private void ApplyEditorTheme()
    {
        try
        {
            var options = CodeHighlighter.Options(false);
            _textMate ??= Editor.InstallTextMate(options);
            _textMate.SetTheme(options.LoadTheme(CodeHighlighter.ThemeFor(IsDark)));
            _textMate.SetGrammar(_textScope);
        }
        catch { /* plain text, uncolored */ }
    }

    private void ThemeChanged()
    {
        if (_textMate != null) ApplyEditorTheme();
        if (_markdown != null)
        {
            var offset = Scroller.Offset;
            RenderMarkdown(new Dictionary<CodeBlock, List<List<CodeSpan>>>());
            Dispatcher.UIThread.Post(() => Scroller.Offset = offset, DispatcherPriority.Loaded);
        }
    }

    // ---------- PDF ----------

    private const int MaxPdfPages = 200;
    private const long MaxPdfBytes = 300L * 1024 * 1024;
    private byte[]? _pdf;

    private async Task ShowPdf(PreviewItem item, CancellationToken ct)
    {
        if (!PreviewImages.CanRenderPdf || item.Size > MaxPdfBytes) { await ShowIcon(item, ct); return; }
        var bytes = await Task.Run(() => File.ReadAllBytes(item.Path), ct);
        IReadOnlyList<Size> sizes;
        try { sizes = await PreviewImages.PdfPageSizes(bytes, ct); }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Damaged or locked with a password.
            await ShowIcon(item, ct, "Can't show this PDF. It may be damaged or need a password.");
            return;
        }
        if (ct.IsCancellationRequested) return;
        _pdf = bytes;
        AddFact($"{sizes.Count:N0} page{(sizes.Count == 1 ? "" : "s")}");
        var pages = new StackPanel();
        for (var i = 0; i < Math.Min(sizes.Count, MaxPdfPages); i++)
        {
            var image = new Image { Stretch = Stretch.Uniform };
            var page = new AspectBox
            {
                Ratio = sizes[i].Width > 0 ? sizes[i].Height / sizes[i].Width : 1.414,
                Child = new Border { Classes = { "page" }, Child = image },
            };
            var index = i;
            WhenNearlyVisible(page, () => _ = RenderPdfPage(bytes, index, image, ct));
            pages.Children.Add(page);
        }
        if (sizes.Count > MaxPdfPages)
            pages.Children.Add(new TextBlock { Classes = { "subtle" }, Text = $"The preview shows the first {MaxPdfPages} pages.", Margin = new Thickness(0, 4, 0, 0) });
        ScrollContent.Content = pages;
        Scroller.IsVisible = true;
        Shown = PreviewKind.Pdf;
    }

    /// <summary>Renders a page at the width it's shown at, in device pixels.</summary>
    private async Task RenderPdfPage(byte[] pdf, int index, Image image, CancellationToken ct)
    {
        try
        {
            var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var width = (int)Math.Clamp(Math.Max(image.Bounds.Width, Scroller.Bounds.Width - 32) * scale, 300, 2000);
            var bmp = await PreviewImages.RenderPdfPage(pdf, index, width, ct);
            if (ct.IsCancellationRequested || _pdf != pdf) { bmp.Dispose(); return; }
            image.Source = Own(bmp);
        }
        catch { /* that page stays blank */ }
    }

    // ---------- folders ----------

    private UniformGrid? _photoGrid;
    private static readonly SemaphoreSlim DecodeGate = new(2, 2);

    private async Task ShowFolder(PreviewItem item, CancellationToken ct)
    {
        var content = await Task.Run(() => PreviewFiles.ReadFolder(item.Path, ct), ct);
        if (ct.IsCancellationRequested) return;
        AddFact(PreviewFiles.CountText(content));
        if (content.Entries.Count == 0)
        {
            ShowMessage("folder", "This folder is empty.");
            MessageGlyph.Classes.Set("folder", true);
            MessageGlyph.Classes.Set("file", false);
            Shown = PreviewKind.Folder;
            return;
        }

        var panel = new StackPanel();
        if (content.IsPhotos)
        {
            // Tiles show straight away; each decodes small when it scrolls into view.
            _photoGrid = new UniformGrid();
            foreach (var (path, _) in content.Entries) _photoGrid.Children.Add(PhotoTile(path, ct));
            panel.Children.Add(_photoGrid);
            var left = content.Files + content.Folders - content.Entries.Count;
            if (left > 0) panel.Children.Add(MoreText(left, content.More));
            UpdatePhotoColumns();
        }
        else
        {
            foreach (var (path, isDir) in content.Entries) panel.Children.Add(EntryRow(path, isDir, ct));
            var left = content.Files + content.Folders - content.Entries.Count;
            if (left > 0) panel.Children.Add(MoreText(left, content.More));
        }
        ScrollContent.Content = panel;
        Scroller.IsVisible = true;
        Shown = PreviewKind.Folder;
    }

    private static TextBlock MoreText(int left, bool more) =>
        new() { Classes = { "subtle" }, FontSize = 12, Margin = new Thickness(6, 8, 0, 2), Text = $"+ {left:N0}{(more ? "+" : "")} more" };

    /// <summary>About 110 pixels a photo, at least two across.</summary>
    private void UpdatePhotoColumns()
    {
        if (_photoGrid != null) _photoGrid.Columns = Math.Max(2, (int)(Math.Max(Scroller.Bounds.Width - 32, 0) / 110));
    }

    private Control PhotoTile(string path, CancellationToken ct)
    {
        var image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var tile = new AspectBox { Ratio = 1, Margin = new Thickness(2), Child = new Border { Classes = { "tile" }, Child = image } };
        ToolTip.SetTip(tile, System.IO.Path.GetFileName(path));
        tile.DoubleTapped += (_, _) => Open(path);
        WhenNearlyVisible(tile, async () =>
        {
            await DecodeGate.WaitAsync(ct);
            try
            {
                var img = await Task.Run(() => PreviewImages.Decode(path, 256), ct);
                if (img == null) return;
                if (ct.IsCancellationRequested) { img.Bitmap.Dispose(); return; }
                image.Source = Own(img.Bitmap);
            }
            catch (OperationCanceledException) { }
            finally { DecodeGate.Release(); }
        });
        return tile;
    }

    private Control EntryRow(string path, bool isDir, CancellationToken ct)
    {
        var glyph = new TagGlyph { Icon = TagIcons.Find(isDir ? "folder" : "file"), Classes = { isDir ? "folder" : "file" } };
        var icon = new Panel { Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0), Children = { glyph } };
        DockPanel.SetDock(icon, Dock.Left);
        var row = new Border
        {
            Classes = { "entry" },
            Child = new DockPanel
            {
                Children =
                {
                    icon,
                    new TextBlock
                    {
                        Text = System.IO.Path.GetFileName(path), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                        FontWeight = isDir ? FontWeight.SemiBold : FontWeight.Normal,
                    },
                },
            },
        };
        ToolTip.SetTip(row, "Double-click to open");
        row.DoubleTapped += (_, _) => Open(path);
        if (ThumbnailProvider is { } provider)
            WhenNearlyVisible(row, async () =>
            {
                try
                {
                    // The system's icon for it, when it has one.
                    var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
                    if (await provider(path, (int)(18 * scale), ct) is not { } bmp || ct.IsCancellationRequested) return;
                    icon.Children.Clear();
                    icon.Children.Add(new Image { Source = bmp, Stretch = Stretch.Uniform });
                }
                catch { /* keeps the generic icon */ }
            });
        return row;
    }

    // ---------- helpers ----------

    /// <summary>
    /// Runs <paramref name="action"/> once, the first time <paramref name="control"/> is within a screen's height of being
    /// scrolled into view: how photo tiles and PDF pages load lazily.
    /// </summary>
    private static void WhenNearlyVisible(Control control, Action action)
    {
        var done = false;
        void Check(object? sender, EffectiveViewportChangedEventArgs e)
        {
            var viewport = e.EffectiveViewport;
            if (done || viewport.Width <= 0 && viewport.Height <= 0) return;
            var near = viewport.Inflate(new Thickness(0, Math.Max(viewport.Height, 200)));
            if (!near.Intersects(new Rect(control.Bounds.Size))) return;
            done = true;
            control.EffectiveViewportChanged -= Check;
            action();
        }
        control.EffectiveViewportChanged += Check;
    }

    /// <summary>Opens a web address, file or folder in its app.</summary>
    private async void Open(string? target)
    {
        if (target == null || TopLevel.GetTopLevel(this)?.Launcher is not { } launcher) return;
        try
        {
            if (Directory.Exists(target)) await launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(target));
            else if (File.Exists(target)) await launcher.LaunchFileInfoAsync(new FileInfo(target));
            else if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto") await launcher.LaunchUriAsync(uri);
        }
        catch { /* nothing to open it with */ }
    }
}

/// <summary>Takes the width it's given and a height in proportion to it: square photo tiles, PDF pages before they render.</summary>
internal sealed class AspectBox : Decorator
{
    /// <summary>Height divided by width.</summary>
    public double Ratio { get; set; } = 1;

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = double.IsInfinity(availableSize.Width) ? 200 : availableSize.Width;
        var size = new Size(w, w * Ratio);
        Child?.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Child?.Arrange(new Rect(finalSize));
        return finalSize;
    }
}
