namespace Hedges.Core.Search;

public sealed record SearchIndexEntry(
    string ItemId,
    string Name,
    string FullPath,
    string Extension,
    Guid? PageId,
    Guid? ContainerId,
    Guid? TabId,
    string ContainerTitle,
    bool IsCloudPlaceholder,
    bool IsPrivacyMasked);

public sealed record SearchHit(SearchIndexEntry Entry, int Score);

public sealed record ParsedFilterQuery(
    IReadOnlyList<string> RequiredSubstrings,
    IReadOnlyList<string> RequiredExtensions)
{
    public bool IsEmpty => RequiredSubstrings.Count == 0 && RequiredExtensions.Count == 0;
}

/// <summary>
/// Implements FR-032 (multi-token AND + quoted phrases + .ext Portal live filtering)
/// and FR-038..FR-041 (bounded cross-container Quick Search with prefix/fuzzy + MRU ranking and Privacy suppression).
/// </summary>
public sealed class QuickSearchEngine
{
    public const int MaxEntriesPerPortal = 10_000;
    public const int MaxMruEntries = 200;

    private static readonly HashSet<string> DefaultExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
        { ".git", "node_modules", "obj", "bin", "$RECYCLE.BIN" };

    private readonly List<SearchIndexEntry> _entries = [];
    private readonly Dictionary<string, int> _mruScores = new(StringComparer.OrdinalIgnoreCase);

    public int IndexedCount => _entries.Count;

    public static bool ShouldSkipDirectory(string directoryName) =>
        DefaultExcludedDirectories.Contains(directoryName);

    public void ReplaceIndex(IEnumerable<SearchIndexEntry> entries)
    {
        _entries.Clear();
        var perPortalCounts = new Dictionary<Guid, int>();

        foreach (var entry in entries)
        {
            if (entry.ContainerId.HasValue)
            {
                perPortalCounts.TryGetValue(entry.ContainerId.Value, out var count);
                if (count >= MaxEntriesPerPortal)
                    continue;
                perPortalCounts[entry.ContainerId.Value] = count + 1;
            }
            _entries.Add(entry);
        }
    }

    public void RecordLaunch(string itemId)
    {
        if (string.IsNullOrWhiteSpace(itemId)) return;
        _mruScores.TryGetValue(itemId, out var current);
        _mruScores[itemId] = current + 1;

        if (_mruScores.Count > MaxMruEntries)
        {
            var lowest = _mruScores.MinBy(kv => kv.Value).Key;
            _mruScores.Remove(lowest);
        }
    }

    /// <summary>FR-032: Parses space-separated multi-token AND queries with "quoted phrases" and .ext/*.ext filters.</summary>
    public static ParsedFilterQuery ParseFilterQuery(ReadOnlySpan<char> query)
    {
        var substrings = new List<string>();
        var extensions = new List<string>();

        int i = 0;
        while (i < query.Length)
        {
            while (i < query.Length && char.IsWhiteSpace(query[i])) i++;
            if (i >= query.Length) break;

            if (query[i] == '"')
            {
                i++;
                int start = i;
                while (i < query.Length && query[i] != '"') i++;
                var phrase = query[start..i].ToString();
                if (phrase.Length > 0) substrings.Add(phrase);
                if (i < query.Length && query[i] == '"') i++;
            }
            else
            {
                int start = i;
                while (i < query.Length && !char.IsWhiteSpace(query[i])) i++;
                var token = query[start..i];
                if (token.StartsWith("*.", StringComparison.Ordinal) && token.Length > 2)
                {
                    extensions.Add(token[1..].ToString());
                }
                else if (token.Length > 1 && token[0] == '.' && !token[1..].Contains('.'))
                {
                    extensions.Add(token.ToString());
                }
                else if (token.Length > 0)
                {
                    substrings.Add(token.ToString());
                }
            }
        }

        return new ParsedFilterQuery(substrings, extensions);
    }

    public static bool MatchesPortalFilter(ReadOnlySpan<char> fileName, ReadOnlySpan<char> extension, ParsedFilterQuery parsed)
    {
        if (parsed.IsEmpty) return true;

        for (int i = 0; i < parsed.RequiredExtensions.Count; i++)
        {
            if (!extension.Equals(parsed.RequiredExtensions[i].AsSpan(), StringComparison.OrdinalIgnoreCase))
                return false;
        }

        for (int i = 0; i < parsed.RequiredSubstrings.Count; i++)
        {
            if (fileName.IndexOf(parsed.RequiredSubstrings[i].AsSpan(), StringComparison.OrdinalIgnoreCase) < 0)
                return false;
        }

        return true;
    }

    public List<SearchHit> SearchGlobal(string query, bool suppressPrivacyMasked = true, int maxResults = 50)
    {
        var trimmed = query?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
            return [];

        var parsed = ParseFilterQuery(trimmed.AsSpan());
        var hits = new List<SearchHit>(Math.Min(maxResults, 64));

        for (int i = 0; i < _entries.Count; i++)
        {
            var entry = _entries[i];

            // FR-041 / NFR-016: Suppress entries and MRU hints from privacy-masked containers.
            if (suppressPrivacyMasked && entry.IsPrivacyMasked)
                continue;

            int score = ScoreEntry(entry, trimmed.AsSpan(), parsed);
            if (score <= 0)
                continue;

            if (_mruScores.TryGetValue(entry.ItemId, out var launches))
                score += Math.Min(launches * 20, 120);

            hits.Add(new SearchHit(entry, score));
        }

        hits.Sort(static (a, b) =>
        {
            int cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : string.Compare(a.Entry.Name, b.Entry.Name, StringComparison.OrdinalIgnoreCase);
        });

        if (hits.Count > maxResults)
            hits.RemoveRange(maxResults, hits.Count - maxResults);

        return hits;
    }

    private static int ScoreEntry(SearchIndexEntry entry, ReadOnlySpan<char> rawQuery, ParsedFilterQuery parsed)
    {
        var name = entry.Name.AsSpan();
        var ext = entry.Extension.AsSpan();

        // Extension filter tokens must always match.
        for (int i = 0; i < parsed.RequiredExtensions.Count; i++)
        {
            if (!ext.Equals(parsed.RequiredExtensions[i].AsSpan(), StringComparison.OrdinalIgnoreCase))
                return 0;
        }

        if (parsed.RequiredSubstrings.Count == 0)
            return 200; // Extension-only match

        // Multi-token AND match first (highest precision).
        bool allTokensMatched = true;
        int tokenScore = 0;
        for (int i = 0; i < parsed.RequiredSubstrings.Count; i++)
        {
            var tok = parsed.RequiredSubstrings[i].AsSpan();
            int idx = name.IndexOf(tok, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                allTokensMatched = false;
                break;
            }
            tokenScore += idx == 0 ? 300 : 180 - Math.Min(idx * 2, 100);
        }

        if (allTokensMatched)
            return tokenScore;

        // Fallback: subsequence fuzzy match for single-token queries (FR-038).
        if (parsed.RequiredSubstrings.Count == 1)
            return FuzzySubsequenceScore(name, rawQuery);

        return 0;
    }

    private static int FuzzySubsequenceScore(ReadOnlySpan<char> text, ReadOnlySpan<char> query)
    {
        int qi = 0;
        int consecutive = 0;
        int score = 0;

        for (int ti = 0; ti < text.Length && qi < query.Length; ti++)
        {
            if (char.ToUpperInvariant(text[ti]) == char.ToUpperInvariant(query[qi]))
            {
                score += 15 + consecutive * 10 + (ti == 0 ? 30 : 0);
                consecutive++;
                qi++;
            }
            else
            {
                consecutive = 0;
            }
        }

        return qi == query.Length ? score : 0;
    }
}
