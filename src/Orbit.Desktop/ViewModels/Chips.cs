using Avalonia.Media;
using Avalonia.Media.Immutable;
using Orbit.Core;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.ViewModels;

/// <summary>Turns value ids into the chips rows show, in the sidebar's order, and the colors of values.</summary>
public static class Chips
{
    public static IReadOnlyList<TagChip> For(long[] tagIds, TagStore store, TagOrder order)
    {
        if (tagIds.Length == 0) return [];
        var tags = tagIds.Select(store.GetTag).OfType<Tag>();
        return order.Sort(tags).Select(t =>
        {
            var color = ParseColor(t.Color);
            var icon = t.AttributeId is { } a && store.GetAttribute(a) is { } attr ? TagIcons.Find(attr.Icon) : TagIcons.Find(t.Icon);
            return new TagChip(t.Id, t.Name, t.FullName, icon, TextBrush(color), new ImmutableSolidColorBrush(color, 0.16), new ImmutableSolidColorBrush(color, 0.35), t.AttributeId);
        }).ToList();
    }

    public static Color ParseColor(string? hex) => hex != null && Color.TryParse(hex, out var c) ? c : Colors.Gray;

    /// <summary>A value's color for text: very dark and very light colors (black, white) would vanish on one of the themes.</summary>
    public static IBrush TextBrush(Color c)
    {
        var lum = (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255;
        return lum < 0.18 || lum > 0.92 ? new ImmutableSolidColorBrush(Color.FromRgb(0xA0, 0xA0, 0xA8)) : new ImmutableSolidColorBrush(c);
    }
}
