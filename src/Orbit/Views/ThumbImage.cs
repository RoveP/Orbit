using System.Windows;
using System.Windows.Controls;
using Orbit.Services;
using Orbit.ViewModels;

namespace Orbit.Views;

/// <summary>Shows an item's icon at once, then swaps in Windows' thumbnail when it's ready. Safe with recycled containers.</summary>
public sealed class ThumbImage : Image
{
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(ItemViewModel), typeof(ThumbImage), new PropertyMetadata(null, (d, _) => ((ThumbImage)d).Load()));

    public static readonly DependencyProperty DecodeSizeProperty = DependencyProperty.Register(
        nameof(DecodeSize), typeof(double), typeof(ThumbImage), new PropertyMetadata(96.0, (d, _) => ((ThumbImage)d).Load()));

    private CancellationTokenSource? _cts;

    public ThumbImage()
    {
        Stretch = System.Windows.Media.Stretch.Uniform;
        StretchDirection = StretchDirection.DownOnly;
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(this, System.Windows.Media.BitmapScalingMode.HighQuality);
        Unloaded += (_, _) => _cts?.Cancel();
        Loaded += (_, _) => { if (Source == null || _cts?.IsCancellationRequested == true) Load(); };
    }

    public ItemViewModel? Item { get => (ItemViewModel?)GetValue(ItemProperty); set => SetValue(ItemProperty, value); }
    public double DecodeSize { get => (double)GetValue(DecodeSizeProperty); set => SetValue(DecodeSizeProperty, value); }

    private async void Load()
    {
        _cts?.Cancel();
        var item = Item;
        Source = item?.Icon;
        if (item == null || item.IsMissing || item is DriveItem) return;
        var cts = _cts = new CancellationTokenSource();
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX;
        var px = (int)Math.Ceiling(DecodeSize * dpi);
        var bmp = await Thumbnails.GetAsync(item.FullPath, px, ct: cts.Token);
        if (cts.IsCancellationRequested || Item != item || bmp == null) return;
        Source = bmp;
    }
}
