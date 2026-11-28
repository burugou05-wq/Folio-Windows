namespace Folio.Core.Helpers;

/// <summary>
/// Filters and ranks tag, character, artist, and series suggestions across the full library.
/// </summary>
public static class SuggestionHelper
{
    private static readonly char[] Delimiters = [',', '、'];

    /// <summary>
    /// Returns the trailing token being typed after the last comma/ideographic comma.
    /// </summary>
    public static string ExtractActiveQuery(string? rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput)) return string.Empty;
        int lastDelim = rawInput.LastIndexOfAny(Delimiters);
        string segment = lastDelim >= 0 ? rawInput[(lastDelim + 1)..] : rawInput;
        return segment.Trim();
    }

    /// <summary>
    /// Removes the trailing search query after picking a suggestion, preserving earlier comma-delimited entries if present.
    /// </summary>
    public static string StripActiveQuery(string? rawInput)
    {
        if (string.IsNullOrEmpty(rawInput)) return string.Empty;
        int lastDelim = rawInput.LastIndexOfAny(Delimiters);
        if (lastDelim < 0) return string.Empty;

        string prefix = rawInput[..lastDelim].Trim();
        return string.IsNullOrEmpty(prefix) ? string.Empty : $"{prefix}, ";
    }

    /// <summary>
    /// Filters candidates against <paramref name="query"/> (if non-empty), excluding items in <paramref name="exclude"/>,
    /// prioritizing prefix matches over substring matches while preserving existing frequency order within each tier.
    /// </summary>
    public static IReadOnlyList<string> FilterSuggestions(
        IEnumerable<string> candidates,
        string? query,
        IEnumerable<string>? exclude = null,
        int maxCount = 8)
    {
        if (maxCount <= 0) return [];

        var excluded = exclude?.ToHashSet(StringComparer.Ordinal) ?? [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string trimmedQuery = query?.Trim() ?? string.Empty;

        if (trimmedQuery.Length == 0)
        {
            var top = new List<string>(maxCount);
            foreach (var raw in candidates)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                if (!excluded.Contains(raw) && seen.Add(raw))
                {
                    top.Add(raw);
                    if (top.Count >= maxCount) break;
                }
            }
            return top;
        }

        var prefixMatches = new List<string>();
        var containsMatches = new List<string>();

        foreach (var raw in candidates)
        {
            if (string.IsNullOrWhiteSpace(raw) || excluded.Contains(raw) || !seen.Add(raw)) continue;

            if (raw.StartsWith(trimmedQuery, StringComparison.OrdinalIgnoreCase))
            {
                prefixMatches.Add(raw);
                if (prefixMatches.Count >= maxCount) break;
            }
            else if (raw.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase))
            {
                containsMatches.Add(raw);
            }
        }

        if (prefixMatches.Count >= maxCount)
        {
            return prefixMatches.GetRange(0, maxCount);
        }

        int remaining = maxCount - prefixMatches.Count;
        foreach (var item in containsMatches.Take(remaining))
        {
            prefixMatches.Add(item);
        }
        return prefixMatches;
    }
}
