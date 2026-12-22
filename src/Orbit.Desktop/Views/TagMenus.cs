using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Orbit.Core;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views;

/// <summary>
/// The menus for values: the Attributes menu for files and folders (right-click, the Attributes button, Ctrl/Cmd+G), and
/// the right-click menus of values, attributes and the Attributes heading in the sidebar.
/// </summary>
public static class TagMenus
{
    /// <summary>
    /// Each attribute with its values, checked when every item has it (marked "some" when only some do). Clicking one gives
    /// it to all the items, or takes it from all; the menu stays open so several can be picked.
    /// </summary>
    public static List<Control> ForItems(Window owner, MainViewModel vm, IReadOnlyList<ItemRow> rows)
    {
        var items = new List<Control>();
        if (rows.Count == 0)
        {
            items.Add(new MenuItem { Header = "Select files or folders to give them values", IsEnabled = false });
            return items;
        }
        foreach (var (attr, values) in vm.AttributesWithValues())
        {
            var icon = TagIcons.Find(attr.Icon);
            var sub = new MenuItem { Header = attr.Name, Icon = Glyph(icon, Subtle(owner)) };
            var subItems = new List<Control>();
            foreach (var v in values) subItems.Add(ValueToggle(vm, rows, v, icon));
            if (values.Count > 0) subItems.Add(new Separator());
            subItems.Add(Item("New value…", async () => await NewValue(owner, vm, rows, attr)));
            sub.ItemsSource = subItems;
            items.Add(sub);
        }
        if (items.Count > 0) items.Add(new Separator());
        items.Add(Item("New value…", async () => await NewValue(owner, vm, rows, null)));
        return items;
    }

    private static MenuItem ValueToggle(MainViewModel vm, IReadOnlyList<ItemRow> rows, Tag value, TagIcon? icon)
    {
        var state = vm.ValueState(rows, value.Id);
        var label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        var item = new MenuItem
        {
            ToggleType = MenuItemToggleType.CheckBox,
            StaysOpenOnClick = true,
            Header = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { Glyph(icon, Brush(value.Color)), label },
            },
        };
        void Show()
        {
            item.IsChecked = state == true;
            label.Text = state == null ? $"{value.Name}  (some)" : value.Name;
        }
        Show();
        item.Click += (_, _) =>
        {
            var on = state != true; // a value only some have: give it to all
            vm.SetValue(rows, value.Id, on);
            state = on;
            Show();
        };
        return item;
    }

    private static async Task NewValue(Window owner, MainViewModel vm, IReadOnlyList<ItemRow> rows, TagAttribute? attr)
    {
        var target = rows.Count == 1 ? $"'{rows[0].Name}'" : $"the {rows.Count} items";
        var r = await Dialogs.PromptAsync(owner,
            attr == null ? "New value" : $"New value of {attr.Name}",
            rows.Count > 0 ? $"Name (it's given to {target})" : "Name",
            okText: "Create", colors: true,
            hint: attr == null ? "“Team: Red” makes Red a value of Team (creating Team if needed). A name alone, like “Urgent”, goes in Tags." : null);
        if (r == null) return;
        await Try(owner, () => vm.NewValue(r.Text, r.Color, attr?.Id, rows));
    }

    /// <summary>A sidebar row's menu, or null when it has none (places, Orbits for now).</summary>
    public static List<Control>? ForSidebar(Window owner, MainViewModel vm, SidebarEntry entry)
    {
        if (entry.ValueId is { } valueId && vm.Store.GetTag(valueId) is { } value)
        {
            var colors = new MenuItem { Header = "Color" };
            colors.ItemsSource = TagPalette.Colors.Select(c =>
            {
                var mi = new MenuItem
                {
                    Header = c.Name,
                    Icon = new Border { Width = 12, Height = 12, CornerRadius = new Avalonia.CornerRadius(6), Background = Brush(c.Hex) },
                    ToggleType = MenuItemToggleType.Radio,
                    IsChecked = c.Hex.Equals(value.Color, StringComparison.OrdinalIgnoreCase),
                };
                mi.Click += async (_, _) => await Try(owner, () => vm.RecolorValue(valueId, c.Hex));
                return mi;
            }).ToList();
            return
            [
                Item("Rename…", async () =>
                {
                    var r = await Dialogs.PromptAsync(owner, $"Rename {value.FullName}", "New name", value.Name, "Rename");
                    if (r != null) await Try(owner, () => vm.RenameValue(valueId, r.Text));
                }),
                colors,
                new Separator(),
                Item("Delete value…", async () =>
                {
                    var n = vm.CountWith(valueId, null);
                    var msg = (n == 0 ? "No items have it." : $"It's taken off {n} item{(n == 1 ? "" : "s")}.") + " The files and folders themselves stay as they are.";
                    if (await Dialogs.ConfirmAsync(owner, $"Delete {value.FullName}?", msg, "Delete", destructive: true))
                        await Try(owner, () => vm.DeleteValue(valueId));
                }),
            ];
        }
        if (entry is AttributeEntry { AttributeId: { } attrId } && vm.Store.GetAttribute(attrId) is { } attr)
        {
            return
            [
                Item("New value…", async () => await NewValue(owner, vm, [], attr)),
                Item("Rename…", async () =>
                {
                    var r = await Dialogs.PromptAsync(owner, $"Rename {attr.Name}", "New name", attr.Name, "Rename");
                    if (r != null) await Try(owner, () => vm.RenameAttribute(attrId, r.Text));
                }),
                new Separator(),
                Item("Delete attribute…", async () =>
                {
                    var values = vm.Store.GetValues(attrId).Count;
                    var n = vm.CountWith(null, attrId);
                    var msg = $"Its {values} value{(values == 1 ? "" : "s")} {(values == 1 ? "goes" : "go")} too"
                              + (n == 0 ? "." : $", and they're taken off {n} item{(n == 1 ? "" : "s")}.") + " The files and folders themselves stay as they are.";
                    if (await Dialogs.ConfirmAsync(owner, $"Delete {attr.Name}?", msg, "Delete", destructive: true))
                        await Try(owner, () => vm.DeleteAttribute(attrId));
                }),
            ];
        }
        return null;
    }

    /// <summary>The Attributes heading's menu.</summary>
    public static List<Control> ForAttributesSection(Window owner, MainViewModel vm) =>
    [
        Item("New attribute…", async () =>
        {
            var r = await Dialogs.PromptAsync(owner, "New attribute", "Name, like Team, Client or Status", okText: "Create",
                hint: "An attribute groups values: Team has Red, Blue and Green. Add values from its right-click menu.");
            if (r != null) await Try(owner, () => vm.NewAttribute(r.Text));
        }),
        Item("New value…", async () => await NewValue(owner, vm, [], null)),
    ];

    private static MenuItem Item(string header, Func<Task> onClick)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += async (_, _) => await onClick();
        return mi;
    }

    /// <summary>Runs a change; what the tag store refuses (a name that exists, an empty one) is shown as a message.</summary>
    private static async Task Try(Window owner, Action change)
    {
        try { change(); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            await Dialogs.ShowErrorAsync(owner, ex.Message);
        }
    }

    private static TagGlyph Glyph(TagIcon? icon, IBrush brush) => new() { Icon = icon, Brush = brush, Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };

    private static IBrush Brush(string hex) => new SolidColorBrush(Color.TryParse(hex, out var c) ? c : Colors.Gray);

    private static IBrush Subtle(Window owner) => owner.FindResource(owner.ActualThemeVariant, "OrbitSubtleTextBrush") as IBrush ?? Brushes.Gray;
}
