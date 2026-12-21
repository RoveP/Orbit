using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Orbit.Services;
using Orbit.ViewModels;

namespace Orbit.Views;

/// <summary>
/// Builds the "Attributes" menu for a selection: each attribute as a submenu of its values, each with a check (on all),
/// a dash (on some) or nothing, plus "New value…". Clicking toggles the value on the whole selection and the menu stays
/// open for more.
/// </summary>
public static class TagMenu
{
    public static MenuItem Build(Window owner, IReadOnlyList<ItemViewModel> items)
    {
        var root = new MenuItem { Header = "_Attributes", Icon = Glyph("\uE8EC"), InputGestureText = "Ctrl+G" };
        Fill(root, owner, items);
        return root;
    }

    public static ContextMenu BuildStandalone(Window owner, IReadOnlyList<ItemViewModel> items)
    {
        var menu = new ContextMenu();
        var holder = new MenuItem();
        Fill(holder, owner, items);
        foreach (var child in holder.Items.Cast<object>().ToList())
        {
            holder.Items.Remove(child);
            menu.Items.Add(child);
        }
        return menu;
    }

    private static void Fill(MenuItem root, Window owner, IReadOnlyList<ItemViewModel> items)
    {
        var paths = items.Where(i => !i.IsMissing).Select(i => i.FullPath).ToList();
        var tags = Services.TagSort.Sorted(App.Tags.GetTags(), t => t.Id, t => t.Name).ToList();

        MenuItem TagItem(Core.Tag tag, Action? changed = null)
        {
            var mi = new MenuItem { Header = Escape(tag.Name), StaysOpenOnClick = true };
            void Refresh()
            {
                var have = items.Count(i => i.Tags.Any(c => c.Id == tag.Id));
                mi.Icon = TagIcon(tag.Color, have == 0 ? null : have == items.Count);
                mi.Tag = have == items.Count;
            }
            Refresh();
            mi.Click += (_, _) =>
            {
                try
                {
                    Undo.ChangeTag(paths, tag.Id, add: mi.Tag is not true);
                }
                catch (Exception ex) { MessageBox.Show(owner, ex.Message, "Attributes"); }
                Refresh();
                changed?.Invoke();
            };
            return mi;
        }

        // Attributes: a submenu each, marked when the selection has any of its values.
        foreach (var attr in Services.TagSort.SortedAttributes(App.Tags.GetAttributes()))
        {
            var values = tags.Where(t => t.AttributeId == attr.Id).ToList();
            var sub = new MenuItem { Header = Escape(attr.Name) };
            void RefreshHeader()
            {
                var ids = values.Select(v => v.Id).ToHashSet();
                var have = items.Count(i => i.Tags.Any(c => ids.Contains(c.Id)));
                sub.Icon = AttributeIcon(attr, have == 0 ? null : have == items.Count);
            }
            foreach (var v in values) sub.Items.Add(TagItem(v, RefreshHeader));
            if (values.Count > 0) sub.Items.Add(new Separator());
            var id = attr.Id;
            var newValue = new MenuItem { Header = $"New {Escape(attr.Name)} value…", Icon = Glyph("\uE710") };
            newValue.Click += (_, _) =>
            {
                var tag = TagDialog.CreateNew(owner, attributeId: id);
                if (tag != null) Undo.ChangeTag(paths, tag.Id, add: true);
            };
            sub.Items.Add(newValue);
            RefreshHeader();
            root.Items.Add(sub);
        }

        if (root.Items.Count > 0) root.Items.Add(new Separator());

        var create = new MenuItem { Header = "_New value…", Icon = Glyph("\uE710") };
        create.Click += (_, _) =>
        {
            var tag = TagDialog.CreateNew(owner);
            if (tag == null) return;
            Undo.ChangeTag(paths, tag.Id, add: true);
        };
        root.Items.Add(create);

        if (items.Any(i => i.Tags.Count > 0))
        {
            var clear = new MenuItem { Header = "Remove all values", Icon = Glyph("\uE894") };
            clear.Click += (_, _) =>
            {
                var ids = items.SelectMany(i => i.Tags.Select(t => t.Id)).Distinct().ToList();
                Undo.Batch("removing all values from " + Undo.Count(paths), () => { foreach (var id in ids) Undo.ChangeTag(paths, id, add: false); });
            };
            root.Items.Add(clear);
        }
        root.IsEnabled = paths.Count > 0;
    }

    private static string Escape(string s) => s.Replace("_", "__");

    /// <summary>An attribute's icon; with a check when every item has one of its values, a dash when some do.</summary>
    private static UIElement AttributeIcon(Core.TagAttribute attr, bool? onAll)
    {
        var g = new Grid { Width = 16, Height = 16 };
        g.Children.Add(new TagGlyph { Icon = attr.Icon, Fill = TagBrushes.AttributeIcon, Width = 16, Height = 16 });
        if (onAll != null)
            g.Children.Add(new Border
            {
                Width = 9, Height = 9, CornerRadius = new CornerRadius(4.5), Background = TagBrushes.For("#3E63DD"),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -2),
                Child = new TextBlock
                {
                    Text = onAll == true ? "\uE73E" : "\uE738",
                    FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
                    FontSize = 6, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                },
            });
        return g;
    }

    /// <summary>Colored dot; with a check mark when on all items, a dash when on some.</summary>
    private static UIElement TagIcon(string color, bool? onAll)
    {
        var g = new Grid { Width = 16, Height = 16 };
        g.Children.Add(new Ellipse { Width = 12, Height = 12, Fill = TagBrushes.For(color), Stroke = TagBrushes.DotStroke, StrokeThickness = 1 });
        if (onAll != null)
            g.Children.Add(new TextBlock
            {
                Text = onAll == true ? "\uE73E" : "\uE738",
                FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
                FontSize = 9, FontWeight = FontWeights.Bold, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
        return g;
    }

    public static TextBlock Glyph(string glyph) => new()
    {
        Text = glyph,
        FontFamily = (FontFamily)Application.Current.FindResource("IconFont"),
        FontSize = 14,
    };
}
