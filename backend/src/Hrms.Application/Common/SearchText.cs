namespace Hrms.Application.Common;

/// <summary>
/// Shared rules for every search box: the text is split into words, and each word must appear
/// somewhere in the searchable fields, in any order and any letter case.
/// </summary>
public static class SearchText
{
    /// <summary>Escape character to pass to EF.Functions.Like together with <see cref="Contains"/>.</summary>
    public const string Escape = "\\";

    public static IReadOnlyList<string> Words(string? search) =>
        string.IsNullOrWhiteSpace(search)
            ? Array.Empty<string>()
            : search.Replace('\u200b', ' ').Replace('\ufeff', ' ')
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    /// <summary>A LIKE pattern for "contains this word", with the word's own wildcards taken literally.</summary>
    public static string Contains(string word) =>
        "%" + word.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[") + "%";

    /// <summary>Keeps the items that match the search, or all of them when there is nothing to search for.</summary>
    public static IReadOnlyList<T> Matching<T>(this IReadOnlyList<T> items, string? search, params Func<T, string?>[] fields)
    {
        var words = Words(search);
        return words.Count == 0
            ? items
            : items.Where(item => words.All(word =>
                fields.Any(field => field(item)?.Contains(word, StringComparison.OrdinalIgnoreCase) == true))).ToList();
    }
}
