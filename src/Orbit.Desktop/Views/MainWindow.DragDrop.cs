using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Orbit.Desktop.Services.Archives;
using Orbit.Desktop.Services.Shell;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views;

/// <summary>
/// Dragging items: within Orbit onto folders (move, or copy with Ctrl/Option or across drives), onto a value in the
/// sidebar (gives it to them), out to other apps, and files dropped in from other apps. Also the icons view's thumbnails
/// and the address box.
/// </summary>
public partial class MainWindow
{
    /// <summary>The paths Orbit itself is dragging (other apps see the files).</summary>
    internal static readonly DataFormat<string> OrbitPaths = DataFormat.CreateInProcessFormat<string>("orbit-paths");

    private PointerPressedEventArgs? _pressed;
    private Point _pressedAt;
    private bool _dragging;
    private readonly Dictionary<Control, CancellationTokenSource> _thumbnailLoads = [];

    private void SetUpDragDrop()
    {
        foreach (var list in new[] { List, IconList })
        {
            list.AddHandler(PointerPressedEvent, OnListPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
            list.AddHandler(PointerMovedEvent, OnListPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
            list.AddHandler(PointerReleasedEvent, (_, _) => _pressed = null, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        IconList.ContainerPrepared += (_, e) => LoadThumbnail(e.Container);
        IconList.ContainerClearing += (_, e) =>
        {
            if (_thumbnailLoads.Remove(e.Container, out var cts)) cts.Cancel();
        };
    }

    // ---------- dragging out ----------

    private void OnListPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressed = null;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if ((e.Source as Control)?.DataContext is not ItemRow { Trashed: null }) return;
        _pressed = e;
        _pressedAt = e.GetPosition(this);
    }

    private async void OnListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is not { } pressed || _dragging) return;
        var d = e.GetPosition(this) - _pressedAt;
        if (Math.Abs(d.X) < 6 && Math.Abs(d.Y) < 6) return;
        _pressed = null;
        var rows = SelectedRows;
        if (rows.Count == 0 || rows.Any(r => r.Trashed != null)) return;
        _dragging = true;
        try
        {
            var data = new DataTransfer();
            var paths = rows.Select(r => r.Path).ToList();
            if (rows[0].InArchive is { } archive)
            {
                // Out of an archive: the files are extracted first, so other apps get real files.
                var folder = await Services.ArchiveOps.ExtractToTempAsync(archive, paths.Select(p => ArchiveService.InnerOf(archive, p)).ToList(), CancellationToken.None);
                paths = rows.Select(r => Path.Combine(folder, r.Name)).ToList();
            }
            var item = new DataTransferItem();
            item.Set(OrbitPaths, string.Join('\n', paths));
            data.Add(item);
            foreach (var p in paths)
            {
                IStorageItem? s = Directory.Exists(p) ? await StorageProvider.TryGetFolderFromPathAsync(p) : await StorageProvider.TryGetFileFromPathAsync(p);
                if (s != null) data.Add(DataTransferItem.CreateFile(s));
            }
            await DragDrop.DoDragDropAsync(pressed, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        }
        catch (Exception ex) when (ex is ArchiveException or IOException) { await Dialogs.ShowErrorAsync(this, ex.Message); }
        finally { _dragging = false; }
    }

    // ---------- dropping ----------

    private enum DropKind { None, Folder, Value }

    /// <summary>What's under the pointer: a folder to move or copy into, or a value to give.</summary>
    private (DropKind Kind, string? Folder, long? Value) DropTarget(DragEventArgs e)
    {
        var c = e.Source as Control;
        switch (c?.DataContext)
        {
            case ItemRow { IsDirectory: true, InArchive: null, Trashed: null } row: return (DropKind.Folder, row.Path, null);
            case ItemRow: break; // a file: the folder shown
            case SidebarEntry { ValueId: { } v }: return (DropKind.Value, null, v);
            case SidebarEntry { Target: FolderNav f }: return (DropKind.Folder, f.Path, null);
            case SidebarEntry: return (DropKind.None, null, null);
        }
        var inList = c?.FindAncestorOfType<ListBox>(includeSelf: true) is { } lb && (lb == List || lb == IconList);
        return inList && CurrentFolder is { } here ? (DropKind.Folder, here, null) : (DropKind.None, null, null);
    }

    private static IReadOnlyList<string> DraggedPaths(DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(OrbitPaths) is { Length: > 0 } ours) return ours.Split('\n');
        return e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];
    }

    /// <summary>Move on the same drive, copy to another (as Explorer and Finder do); Ctrl/Option copies, Shift moves.</summary>
    private static DragDropEffects FolderEffect(DragEventArgs e, IReadOnlyList<string> paths, string folder)
    {
        var copyKey = OperatingSystem.IsMacOS() ? KeyModifiers.Alt : KeyModifiers.Control;
        if (e.KeyModifiers.HasFlag(copyKey)) return DragDropEffects.Copy;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) return DragDropEffects.Move;
        var sameDrive = paths.Count > 0 && string.Equals(Path.GetPathRoot(paths[0]), Path.GetPathRoot(folder), StringComparison.OrdinalIgnoreCase);
        return sameDrive ? DragDropEffects.Move : DragDropEffects.Copy;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var paths = DraggedPaths(e);
        var (kind, folder, _) = DropTarget(e);
        e.DragEffects = paths.Count == 0 ? DragDropEffects.None : kind switch
        {
            DropKind.Value => DragDropEffects.Link,
            // Not into itself, nor into the folder it's already in.
            DropKind.Folder when paths.Any(p => string.Equals(p, folder, StringComparison.OrdinalIgnoreCase)
                                               || folder!.StartsWith(p.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) => DragDropEffects.None,
            DropKind.Folder when paths.All(p => string.Equals(Path.GetDirectoryName(p), folder?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)) => DragDropEffects.None,
            DropKind.Folder => FolderEffect(e, paths, folder!),
            _ => DragDropEffects.None,
        };
        e.Handled = true;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        var paths = DraggedPaths(e);
        var (kind, folder, value) = DropTarget(e);
        if (paths.Count == 0 || _vm is not { } vm) return;
        e.Handled = true;
        if (kind == DropKind.Value && value is { } v)
        {
            Services.Store.AddTag(paths, v);
            OnValuesChanged(new MainViewModel.TagChange(paths, v, true));
            Services.RaiseTagsChanged();
            return;
        }
        if (kind != DropKind.Folder || folder == null) return;
        var effect = FolderEffect(e, paths, folder);
        await TryAsync(async () =>
        {
            var made = effect == DragDropEffects.Move ? await Services.FileOps.MoveAsync(paths, folder) : await Services.FileOps.CopyAsync(paths, folder);
            Services.RaiseFoldersChanged([folder, .. paths.Select(Path.GetDirectoryName)]);
            if (string.Equals(folder, CurrentFolder, StringComparison.OrdinalIgnoreCase)) await ShowAndSelectAsync(made);
        });
    }

    // ---------- thumbnails in the icons view ----------

    private void LoadThumbnail(Control container)
    {
        if (container.DataContext is not ItemRow row || _tab is not { IsIcons: true } tab || row.InArchive != null || row.Trashed != null) return;
        var size = tab.IconSize;
        if (row.Thumbnail != null && row.ThumbnailSize >= size) return;
        if (Thumbnails.TryGetCachedThumbnail(row.Path, size, out var cached) && cached != null) { Show(cached); return; }
        if (_thumbnailLoads.Remove(container, out var old)) old.Cancel();
        var cts = new CancellationTokenSource();
        _thumbnailLoads[container] = cts;
        _ = LoadAsync();

        async Task LoadAsync()
        {
            try
            {
                var bitmap = await Thumbnails.GetThumbnailAsync(row.Path, size, cts.Token) ?? await Thumbnails.GetIconAsync(row.Path, row.IsDirectory, size, cts.Token);
                if (bitmap != null && !cts.IsCancellationRequested) Avalonia.Threading.Dispatcher.UIThread.Post(() => Show(bitmap));
            }
            catch (OperationCanceledException) { }
        }

        void Show(Avalonia.Media.Imaging.Bitmap b)
        {
            row.Thumbnail = b;
            row.ThumbnailSize = size;
        }
    }

    /// <summary>Bigger icons: load the thumbnails shown again at the new size.</summary>
    private void ReloadThumbnails()
    {
        foreach (var c in IconList.GetRealizedContainers()) LoadThumbnail(c);
    }

    // ---------- the address box ----------

    private void OnTitlePressed(object? sender, PointerPressedEventArgs e) => EditAddress();

    /// <summary>Click the title or Ctrl+L: type a folder, an archive path, or tags:, orbit: or search:.</summary>
    public void EditAddress()
    {
        if (_tab == null) return;
        AddressBox.Text = _tab.Current switch
        {
            FolderNav f => f.Path,
            ArchiveNav a => ArchiveService.ItemPath(a.Archive, a.Inner),
            HomeNav or WelcomeNav => "",
            var other => other.Serialize(),
        };
        TitleBlock.IsVisible = false;
        AddressBox.IsVisible = true;
        AddressBox.Focus();
        AddressBox.SelectAll();
    }

    private void CloseAddress()
    {
        AddressBox.IsVisible = false;
        TitleBlock.IsVisible = true;
    }

    private void OnAddressLostFocus(object? sender, RoutedEventArgs e) => CloseAddress();

    private void OnAddressKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { CloseAddress(); ActiveList.Focus(); e.Handled = true; return; }
        if (e.Key != Key.Enter || _tab == null) return;
        e.Handled = true;
        var text = Environment.ExpandEnvironmentVariables((AddressBox.Text ?? "").Trim().Trim('"'));
        if (text.StartsWith('~')) text = Orbit.Desktop.Services.Places.Home + text[1..];
        NavLocation? target = text.Length == 0 ? new HomeNav()
            : Directory.Exists(text) ? new FolderNav(Path.GetFullPath(text))
            : ArchiveService.Locate(text) is { } a ? new ArchiveNav(a.Archive, a.Inner)
            : NavLocation.FromStored(text, Services.Store) is { } stored and not FolderNav ? stored
            : null;
        if (target == null)
        {
            _ = Dialogs.ShowErrorAsync(this, $"Orbit can't find \"{text}\".");
            return;
        }
        CloseAddress();
        _tab.Navigate(target);
        ActiveList.Focus();
    }
}
