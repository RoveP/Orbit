using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.Views;

/// <summary>The preview pane at the window's right edge: showing, hiding, resizing, and following the active pane's selection.</summary>
public partial class MainWindow
{
    private const double MinPreviewWidth = 220, MinListWidth = 300;
    private PreviewPane? _preview; // made on first use
    private DispatcherTimer _previewDebounce = null!;
    private double _dragFrom;

    public PreviewPane? Preview => _preview;
    public bool IsPreviewVisible => PreviewHost.IsVisible;

    private void InitPreview()
    {
        // Arrowing through a list shouldn't load every file on the way.
        _previewDebounce = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) => { _previewDebounce.Stop(); ShowPreviewNow(); });
        _previewDebounce.Stop();
        TagCatalog.Changed += PreviewTagsChanged;
        SizeChanged += (_, _) => LayoutPreview();
        PreviewGrip.PointerPressed += (_, e) => { e.Pointer.Capture(PreviewGrip); _dragFrom = e.GetPosition(this).X + PreviewHost.Width; e.Handled = true; };
        PreviewGrip.PointerMoved += (_, e) =>
        {
            if (e.Pointer.Captured != PreviewGrip) return;
            App.Settings.PreviewWidth = Math.Clamp(_dragFrom - e.GetPosition(this).X, MinPreviewWidth, Math.Max(MinPreviewWidth, MaxPreviewWidth));
            LayoutPreview();
        };
        PreviewGrip.PointerReleased += (_, e) => { e.Pointer.Capture(null); App.Settings.Save(); };
        LayoutPreview();
    }

    private double MaxPreviewWidth => (ClientSize.Width > 0 ? ClientSize.Width : Width) - SidebarWidth - MinListWidth * Vm.Panes.Count;

    /// <summary>Shows or hides the preview (the setting, and room for it, permitting) and keeps the panes' lists clear of it and the sidebar.</summary>
    private void LayoutPreview()
    {
        var width = Math.Min(Math.Max(MinPreviewWidth, App.Settings.PreviewWidth), MaxPreviewWidth);
        var show = App.Settings.ShowPreview && width >= MinPreviewWidth;
        if (show)
        {
            if (_preview == null)
            {
                PreviewSlot.Child = _preview = new PreviewPane();
                _preview.CloseRequested += TogglePreview;
            }
            PreviewHost.Width = width;
        }
        var changed = show != PreviewHost.IsVisible;
        PreviewHost.IsVisible = show;
        if (PanesHost.ColumnDefinitions.Count > 0) PanesHost.ColumnDefinitions[^1].Width = new GridLength(show ? width : 0);
        if (PanesHost.ColumnDefinitions.Count > 0) PanesHost.ColumnDefinitions[0].Width = new GridLength(SidebarWidth);
        for (var i = 0; i < Vm.Panes.Count; i++)
        {
            if (_views.GetValueOrDefault(Vm.Panes[i]) is not { } view) continue;
            view.SetInset(i == 0 ? SidebarWidth : 0, i < Vm.Panes.Count - 1 ? 0 : show ? width : 8);
            view.ShowPreviewState(App.Settings.ShowPreview);
        }
        // The sidebar and the preview start below the panes' header.
        var top = _views.GetValueOrDefault(Vm.Panes[0])?.HeaderHeight ?? 121;
        Sidebar.Width = App.Settings.SidebarWidth;
        Sidebar.Margin = new Thickness(0, top, 0, 0);
        SidebarGrip.Margin = new Thickness(App.Settings.SidebarWidth, top, 0, 0);
        PreviewHost.Margin = new Thickness(0, top, 0, 0);
        if (!changed) return;
        if (show) ShowPreviewNow();
        else _preview?.Clear();
    }

    /// <summary>Option+P (Alt+P on Windows), in every window.</summary>
    public void TogglePreview()
    {
        App.Settings.ShowPreview = !App.Settings.ShowPreview;
        App.Settings.Save();
        foreach (var w in App.Windows) w.LayoutPreview();
        if (!App.Windows.Contains(this)) LayoutPreview();
    }

    /// <summary>The selection of a pane changed.</summary>
    public void PreviewSelection(PaneView view)
    {
        if (_previewDebounce == null || !IsPreviewVisible || view != ActivePaneView) return;
        _previewDebounce.Stop();
        _previewDebounce.Start();
    }

    private void ShowPreviewNow()
    {
        if (IsPreviewVisible && _preview is { } p) _ = p.Show(Vm.ActiveTab, ActivePaneView?.Tab?.IsPage == true ? [] : ActivePaneView?.SelectedItems() ?? []);
    }

    private void PreviewTagsChanged()
    {
        if (ActivePaneView is { } v) PreviewSelection(v);
    }

    private void ClosePreview()
    {
        _previewDebounce.Stop();
        TagCatalog.Changed -= PreviewTagsChanged;
        _preview?.Clear();
    }
}
