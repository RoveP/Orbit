using Avalonia.Controls;
using Orbit.Desktop.Services;
using Orbit.Desktop.ViewModels;

namespace Orbit.Desktop.Views;

/// <summary>The toolbar's Sort, Group and View menus for a tab.</summary>
public static class ViewMenus
{
    public static List<Control> Sort(TabViewModel tab, MainViewModel vm)
    {
        var items = new List<Control>();
        foreach (var (column, title) in new[]
                 {
                     (SortColumn.Name, "Name"), (SortColumn.Modified, "Date modified"), (SortColumn.Type, "Type"),
                     (SortColumn.Size, "Size"), (SortColumn.Tags, "Attribute values"), (SortColumn.Location, "Location"),
                 })
            items.Add(Radio(title, tab.Sort == column, () => tab.SortBy(column)));
        var attributes = vm.AttributesWithValues();
        if (attributes.Count > 0)
        {
            items.Add(new Separator());
            foreach (var (a, _) in attributes)
                items.Add(Radio("By " + a.Name, tab.Sort == SortColumn.Attribute && tab.SortAttribute == a.Id, () => tab.SortBy(SortColumn.Attribute, a.Id)));
        }
        items.Add(new Separator());
        items.Add(Radio("Ascending", !tab.Descending, () => { if (tab.Descending) tab.SortBy(tab.Sort, tab.SortAttribute); }));
        items.Add(Radio("Descending", tab.Descending, () => { if (!tab.Descending) tab.SortBy(tab.Sort, tab.SortAttribute); }));
        return items;
    }

    public static List<Control> Group(TabViewModel tab, MainViewModel vm)
    {
        var items = new List<Control>();
        foreach (var g in new[] { GroupBy.None, GroupBy.Name, GroupBy.Modified, GroupBy.Type, GroupBy.Size, GroupBy.Tags, GroupBy.Location })
            items.Add(Radio(Grouping.Label(g), tab.Group == g, () => tab.GroupItemsBy(g)));
        var attributes = vm.AttributesWithValues();
        if (attributes.Count > 0)
        {
            items.Add(new Separator());
            foreach (var (a, _) in attributes)
                items.Add(Radio("By " + a.Name, tab.Group == GroupBy.Attribute && tab.GroupAttribute == a.Id, () => tab.GroupItemsBy(GroupBy.Attribute, a.Id)));
        }
        return items;
    }

    public static List<Control> Layout(TabViewModel tab) =>
    [
        Radio("Details", tab.IconSize == 0, () => tab.SetIconSize(0), $"{PlatformKeys.CommandName}+Shift+1"),
        Radio("Small icons", tab.IconSize is > 0 and <= 48, () => tab.SetIconSize(48)),
        Radio("Medium icons", tab.IconSize is > 48 and <= 96, () => tab.SetIconSize(96), $"{PlatformKeys.CommandName}+Shift+2"),
        Radio("Large icons", tab.IconSize is > 96 and <= 192, () => tab.SetIconSize(192)),
        Radio("Extra large icons", tab.IconSize > 192, () => tab.SetIconSize(256)),
    ];

    private static MenuItem Radio(string header, bool on, Action click, string? gesture = null)
    {
        var mi = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, IsChecked = on, InputGesture = null };
        if (gesture != null) mi.Tag = gesture;
        mi.Click += (_, _) => click();
        return mi;
    }
}
