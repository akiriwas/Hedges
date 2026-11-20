using System.Text.RegularExpressions;
using Hedges.Core.Domain;

namespace Hedges.Core.Rules;

public sealed record RuleEvaluationItem(
    string ShellPidlOrParsingName,
    string FileName,
    bool IsFolder,
    bool IsVirtualShellObject,
    bool ExcludeFromRules,
    DateTimeOffset LastModifiedUtc,
    Guid? CurrentHedgeId);

public sealed record RuleMatchDecision(
    RuleEvaluationItem Item,
    SortRule MatchedRule,
    Guid? TargetHedgeId,
    string TargetHedgeName,
    bool RequiresAutoCreate);

/// <summary>
/// Priority-ordered Auto-Organization Rule Engine (FR-094..FR-101) plus lightweight T1 Onboarding classifier (FR-111).
/// Enforces RegexOptions.NonBacktracking + 50ms timeout for guaranteed ReDoS immunity (Arch 01 ADR-001).
/// </summary>
public static class AutoOrganizeEngine
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(50);

    private static readonly HashSet<string> AppExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".lnk", ".exe", ".msi", ".msix", ".appref-ms", ".bat", ".cmd" };
    private static readonly HashSet<string> DocExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".md", ".rtf", ".odt", ".csv" };
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".svg", ".ico", ".tiff", ".heic", ".avif", ".jxr" };
    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".mov", ".avi", ".webm", ".mp3", ".wav", ".flac", ".ogg", ".m4a" };
    private static readonly HashSet<string> ArchiveExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".zip", ".7z", ".rar", ".tar", ".gz", ".xz", ".iso" };
    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".cs", ".cpp", ".c", ".h", ".rs", ".py", ".js", ".ts", ".tsx", ".json", ".yaml", ".yml", ".xml", ".ps1", ".sh", ".sql" };
    private static readonly HashSet<string> WebLinkExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".url", ".webloc", ".website" };

    public static FileCategory ClassifyItem(string fileName, bool isFolder)
    {
        if (isFolder) return FileCategory.Folder;
        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext)) return FileCategory.Other;
        if (AppExtensions.Contains(ext)) return FileCategory.Application;
        if (DocExtensions.Contains(ext)) return FileCategory.Document;
        if (ImageExtensions.Contains(ext)) return FileCategory.Image;
        if (MediaExtensions.Contains(ext)) return FileCategory.AudioVideo;
        if (ArchiveExtensions.Contains(ext)) return FileCategory.Archive;
        if (CodeExtensions.Contains(ext)) return FileCategory.CodeScript;
        if (WebLinkExtensions.Contains(ext)) return FileCategory.WebLink;
        return FileCategory.Other;
    }

    /// <summary>FR-111: Lightweight Tier 1 Onboarding starter classifier (decoupled from T2 Rules Engine).</summary>
    public static string ClassifyForTier1Onboarding(string fileName, bool isFolder)
    {
        if (isFolder) return "Folders";
        return ClassifyItem(fileName, false) switch
        {
            FileCategory.Application or FileCategory.WebLink => "Applications",
            _ => "Files & Documents"
        };
    }

    public static bool TryValidateRegex(string pattern, out string? error)
    {
        try
        {
            _ = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, RegexTimeout);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Evaluates enabled rules sequentially top-to-bottom (first-match-wins) and produces a dry-run preview list (FR-098, FR-101).
    /// </summary>
    public static List<RuleMatchDecision> PreviewRules(
        IEnumerable<RuleEvaluationItem> items,
        IEnumerable<SortRule> rules,
        IReadOnlyList<string> globalExclusionPatterns,
        IReadOnlyDictionary<string, Guid> existingHedgesByName,
        DateTimeOffset nowUtc,
        bool includeAlreadyGrouped = false)
    {
        var orderedRules = rules
            .Where(r => r.Enabled)
            .OrderBy(r => r.IsCatchAll ? 1 : 0)
            .ThenBy(r => r.PriorityOrder)
            .ToList();

        var decisions = new List<RuleMatchDecision>();

        foreach (var item in items)
        {
            if (item.ExcludeFromRules || item.IsVirtualShellObject)
                continue;

            if (!includeAlreadyGrouped && item.CurrentHedgeId.HasValue)
                continue;

            if (MatchesAnyWildcard(item.FileName, globalExclusionPatterns))
                continue;

            foreach (var rule in orderedRules)
            {
                if (!MatchesRule(item, rule, nowUtc))
                    continue;

                Guid? targetId = rule.TargetHedgeId;
                bool exists = targetId.HasValue;

                if (!exists && !string.IsNullOrWhiteSpace(rule.TargetHedgeName) &&
                    existingHedgesByName.TryGetValue(rule.TargetHedgeName, out var foundId))
                {
                    targetId = foundId;
                    exists = true;
                }

                if (!exists && !rule.AutoCreateTarget)
                    break;

                if (item.CurrentHedgeId.HasValue && targetId == item.CurrentHedgeId)
                    break;

                decisions.Add(new RuleMatchDecision(
                    item,
                    rule,
                    targetId,
                    rule.TargetHedgeName,
                    RequiresAutoCreate: !exists));
                break; // First-match-wins (FR-098)
            }
        }

        return decisions;
    }

    public static bool MatchesRule(RuleEvaluationItem item, SortRule rule, DateTimeOffset nowUtc)
    {
        if (rule.IsCatchAll)
            return true;

        var c = rule.Criteria;
        bool hasAnyFilter = c.Extensions.Count > 0 || c.Categories.Count > 0 ||
                            c.WildcardPatterns.Count > 0 || !string.IsNullOrWhiteSpace(c.RegexPattern);

        bool contentMatched = !hasAnyFilter;

        if (!contentMatched && c.Extensions.Count > 0 && !item.IsFolder)
        {
            var ext = Path.GetExtension(item.FileName);
            foreach (var candidate in c.Extensions)
            {
                var normalized = candidate.StartsWith('.') ? candidate : "." + candidate;
                if (string.Equals(ext, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    contentMatched = true;
                    break;
                }
            }
        }

        if (!contentMatched && c.Categories.Count > 0)
        {
            var category = ClassifyItem(item.FileName, item.IsFolder);
            if (c.Categories.Contains(category))
                contentMatched = true;
        }

        if (!contentMatched && c.WildcardPatterns.Count > 0)
        {
            if (MatchesAnyWildcard(item.FileName, c.WildcardPatterns))
                contentMatched = true;
        }

        if (!contentMatched && !string.IsNullOrWhiteSpace(c.RegexPattern))
        {
            try
            {
                var regex = new Regex(c.RegexPattern, RegexOptions.IgnoreCase | RegexOptions.NonBacktracking, RegexTimeout);
                if (regex.IsMatch(item.FileName))
                    contentMatched = true;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or RegexMatchTimeoutException)
            {
                return false;
            }
        }

        if (!contentMatched)
            return false;

        // Optional age/date constraints (FR-096) apply as AND predicates.
        double ageDays = (nowUtc - item.LastModifiedUtc).TotalDays;
        if (c.OlderThanDays.HasValue && ageDays < c.OlderThanDays.Value)
            return false;
        if (c.NewerThanDays.HasValue && ageDays > c.NewerThanDays.Value)
            return false;

        return true;
    }

    public static bool MatchesAnyWildcard(string fileName, IReadOnlyList<string> patterns)
    {
        for (int i = 0; i < patterns.Count; i++)
        {
            if (WildcardMatch(fileName.AsSpan(), patterns[i].AsSpan()))
                return true;
        }
        return false;
    }

    /// <summary>Zero-allocation case-insensitive glob matcher (* and ?).</summary>
    public static bool WildcardMatch(ReadOnlySpan<char> text, ReadOnlySpan<char> pattern)
    {
        int ti = 0, pi = 0, starIdx = -1, matchIdx = 0;
        while (ti < text.Length)
        {
            if (pi < pattern.Length && (pattern[pi] == '?' || char.ToUpperInvariant(pattern[pi]) == char.ToUpperInvariant(text[ti])))
            {
                ti++;
                pi++;
            }
            else if (pi < pattern.Length && pattern[pi] == '*')
            {
                starIdx = pi++;
                matchIdx = ti;
            }
            else if (starIdx != -1)
            {
                pi = starIdx + 1;
                ti = ++matchIdx;
            }
            else
            {
                return false;
            }
        }

        while (pi < pattern.Length && pattern[pi] == '*') pi++;
        return pi == pattern.Length;
    }
}
