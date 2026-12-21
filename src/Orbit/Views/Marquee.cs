using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Orbit.Views;

/// <summary>
/// Box selection: drag from empty space in a list to select everything the rectangle touches.
/// Ctrl keeps the existing selection and toggles what the box covers. Scrolls when dragged past the top or bottom edge.
/// </summary>
public sealed class Marquee
{
    private readonly ListView _list;
    private readonly ScrollViewer? _scroll;
    private readonly Point _startContent;
    private readonly HashSet<object> _base;
    private readonly bool _toggle;
    private readonly RectAdorner _adorner;
    private readonly DispatcherTimer _autoScroll;
    private Point _last;

    public bool Moved { get; private set; }

    public Marquee(ListView list, Point start, bool toggle)
    {
        _list = list;
        _scroll = FindChild<ScrollViewer>(list);
        _startContent = ToContent(start);
        _last = start;
        _toggle = toggle;
        _base = toggle ? list.SelectedItems.Cast<object>().ToHashSet() : [];
        _adorner = new RectAdorner(list);
        AdornerLayer.GetAdornerLayer(list)?.Add(_adorner);
        _autoScroll = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Input, (_, _) => AutoScroll(), list.Dispatcher);
        _autoScroll.Start();
    }

    private Point ToContent(Point p) => new(p.X + (_scroll?.HorizontalOffset ?? 0), p.Y + (_scroll?.VerticalOffset ?? 0));

    public void Update(Point p)
    {
        _last = p;
        var now = ToContent(p);
        if (!Moved && Math.Abs(now.X - _startContent.X) < 4 && Math.Abs(now.Y - _startContent.Y) < 4) return;
        if (!Moved && !_toggle) _list.SelectedItems.Clear();
        Moved = true;

        var off = new Vector(_scroll?.HorizontalOffset ?? 0, _scroll?.VerticalOffset ?? 0);
        var rect = new Rect(_startContent - off, now - off);
        _adorner.Rect = rect;

        if (ItemsHost(_list) is not Panel host) return;
        foreach (var child in host.Children.OfType<ListViewItem>())
        {
            if (!child.IsVisible) continue;
            var bounds = child.TransformToAncestor(_list).TransformBounds(new Rect(child.RenderSize));
            var hit = bounds.IntersectsWith(rect);
            var item = _list.ItemContainerGenerator.ItemFromContainer(child);
            var want = _toggle ? _base.Contains(item) ^ hit : hit;
            if (child.IsSelected != want) child.IsSelected = want;
        }
    }

    private void AutoScroll()
    {
        if (_scroll == null || !Moved) return;
        const double edge = 24, step = 28;
        if (_last.Y < edge) _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset - step);
        else if (_last.Y > _list.ActualHeight - edge) _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset + step);
        else return;
        _list.Dispatcher.BeginInvoke(() => Update(_last), DispatcherPriority.Background);
    }

    public void End()
    {
        _autoScroll.Stop();
        AdornerLayer.GetAdornerLayer(_list)?.Remove(_adorner);
    }

    private static Panel? ItemsHost(DependencyObject d)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is Panel { IsItemsHost: true } p) return p;
            if (ItemsHost(c) is { } r) return r;
        }
        return null;
    }

    private static T? FindChild<T>(DependencyObject d) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if (c is T t) return t;
            if (FindChild<T>(c) is { } r) return r;
        }
        return null;
    }

    private sealed class RectAdorner(UIElement el) : Adorner(el)
    {
        private Rect _rect = Rect.Empty;
        public Rect Rect { get => _rect; set { _rect = value; InvalidateVisual(); } }

        protected override void OnRender(DrawingContext dc)
        {
            if (_rect.IsEmpty) return;
            var accent = (TryFindResource("AccentFillColorDefaultBrush") as SolidColorBrush)?.Color ?? Colors.DodgerBlue;
            var fill = new SolidColorBrush(Color.FromArgb(48, accent.R, accent.G, accent.B));
            dc.PushClip(new RectangleGeometry(new Rect(RenderSize)));
            dc.DrawRectangle(fill, new Pen(new SolidColorBrush(accent), 1), _rect);
            dc.Pop();
        }

        private object? TryFindResource(string key) => (AdornedElement as FrameworkElement)?.TryFindResource(key);
    }
}
