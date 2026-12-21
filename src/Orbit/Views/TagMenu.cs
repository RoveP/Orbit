using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Orbit.Services;
using Orbit.ViewModels;

namespace Orbit.Views;

/// <summary>
/// Builds the "Tags" menu for a selection: every existing tag with a check (on all), a dash (on some) or nothing,
/// plus "New tag…". Clicking toggles the tag on the whole selection and the menu stays open for more.
/// </summary>
public static class TagMenu
{
    public static MenuItem Build(Window owner, IReadOnlyList<ItemViewModel> items)
    {
        var root = new MenuItem { Header = "_Tags", Icon = Glyph("\uE8EC"), InputGestureText = "Ctrl+G" };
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

        foreach (var tag in tags)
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
                catch (Exception ex) { MessageBox.Show(owner, ex.Message, "Tags"); }
                Refresh();
            };
            root.Items.Add(mi);
        }

        if (tags.Count > 0) root.Items.Add(new Separator());

        var create = new MenuItem { Header = "_New tag…", Icon = Glyph("\uE710") };
        create.Click += (_, _) =>
        {
            var tag = TagDialog.CreateNew(owner);
            if (tag == null) return;
            Undo.ChangeTag(paths, tag.Id, add: true);
        };
        root.Items.Add(create);

        if (items.Any(i => i.Tags.Count > 0))
        {
            var clear = new MenuItem { Header = "Remove all tags", Icon = Glyph("\uE894") };
            clear.Click += (_, _) =>
            {
                var ids = items.SelectMany(i => i.Tags.Select(t => t.Id)).Distinct().ToList();
                Undo.Batch("removing all tags from " + Undo.Count(paths), () => { foreach (var id in ids) Undo.ChangeTag(paths, id, add: false); });
            };
            root.Items.Add(clear);
        }
        root.IsEnabled = paths.Count > 0;
    }

    private static string Escape(string s) => s.Replace("_", "__");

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
