using Avalonia.Media;
using Orbit.Desktop.Services;

namespace Orbit.Desktop.Views.Palette;

/// <summary>
/// One thing the command palette can run. <see cref="Subtitle"/> shows on the right, dimmed: a command's keys
/// ("Ctrl+T") or a count. <see cref="Keywords"/> are found by the search but not shown ("tag" for values).
/// </summary>
public sealed record PaletteItem(string Title, string? Subtitle, string? Group, TagIcon? Icon, IBrush? IconBrush, Func<Task> Run,
    string[]? Keywords = null);

/// <summary>The palette's group labels.</summary>
public static class PaletteGroups
{
    /// <summary>With nothing typed: the last few items run, listed first.</summary>
    public const string Recent = "Recent";
    public const string Commands = "Commands";
    public const string Views = "Views";
    public const string Values = "Values";
    public const string Folders = "Folders";
}

/// <summary>
/// The palette's search, ported from the WPF palette: every typed word must be found in the title, group or keywords.
/// A word found whole scores by where (start of the title, start of a word, inside a word); an abbreviation ("tm" for
/// "Team", "nt" for "New tab") still matches, below every whole find.
/// </summary>
public static class PaletteMatcher
{
    /// <summary>-1: no match. 0 for every item when nothing is typed.</summary>
    public static int Score(PaletteItem item, IReadOnlyList<string> words)
    {
        if (words.Count == 0) return 0;
        var hay = item.Title + " " + item.Group + (item.Keywords is { Length: > 0 } k ? " " + string.Join(" ", k) : "");
        var score = 0;
        foreach (var w in words)
        {
            var i = hay.IndexOf(w, StringComparison.CurrentCultureIgnoreCase);
            if (i >= 0)
            {
                score += i == 0 ? 8 : IsBoundary(hay[i - 1]) ? 6 : 3;
                if (i < item.Title.Length) score++; // the title is what the user reads: prefer finds there
            }
            else if (Abbreviation(hay, w) is var a and >= 0) score += a;
            else return -1;
        }
        return score;
    }

    private static bool IsBoundary(char c) => c is ' ' or ':' or '/' or '\\' or '-' or '_' or '.' or '(';

    /// <summary>
    /// Whether <paramref name="w"/> abbreviates a word: its letters in order within one word, starting with that word's
    /// first letter ("tm" in "Team", "dwn" in "Downloads": 2), or the first letters of words in a row ("nt" for "New tab":
    /// 1). -1 when neither. Letters scattered across words don't count: in a long path almost anything would match.
    /// </summary>
    private static int Abbreviation(string hay, string w)
    {
        var words = hay.Split([' ', ':', '/', '\\', '-', '_', '.', '('], StringSplitOptions.RemoveEmptyEntries);
        foreach (var word in words)
            if (char.ToLowerInvariant(word[0]) == char.ToLowerInvariant(w[0]) && InOrder(word, w)) return 2;
        for (var start = 0; start + w.Length <= words.Length; start++)
        {
            var j = 0;
            while (j < w.Length && char.ToLowerInvariant(words[start + j][0]) == char.ToLowerInvariant(w[j])) j++;
            if (j == w.Length) return 1;
        }
        return -1;
    }

    private static bool InOrder(string word, string w)
    {
        var j = 0;
        foreach (var c in word)
            if (j < w.Length && char.ToLowerInvariant(c) == char.ToLowerInvariant(w[j])) j++;
        return j == w.Length;
    }

    /// <summary>
    /// The matching items, best first; ties go to the most recently run (<paramref name="recent"/>, newest first), then
    /// to the order given.
    /// </summary>
    public static List<PaletteItem> Rank(IEnumerable<PaletteItem> items, string query, IReadOnlyList<string> recent)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return items
            .Select((item, index) => (item, index, score: Score(item, words)))
            .Where(x => x.score >= 0)
            .OrderByDescending(x => x.score)
            .ThenBy(x => recent.IndexOf(x.item.Title) is var r and >= 0 ? r : int.MaxValue)
            .ThenBy(x => x.index)
            .Select(x => x.item)
            .ToList();
    }

    private static int IndexOf(this IReadOnlyList<string> list, string s)
    {
        for (var i = 0; i < list.Count; i++) if (list[i] == s) return i;
        return -1;
    }
}
