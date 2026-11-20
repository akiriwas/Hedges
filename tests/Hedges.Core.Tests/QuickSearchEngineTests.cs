using System.Diagnostics;
using Hedges.Core.Search;
using Xunit;

namespace Hedges.Core.Tests;

public sealed class QuickSearchEngineTests
{
    [Fact]
    public void PortalLiveFilter_SupportsMultiTokenQuotedPhraseAndExtensions()
    {
        var parsed = QuickSearchEngine.ParseFilterQuery("\"Q4 report\" 2026 .pdf".AsSpan());

        Assert.Equal(["Q4 report", "2026"], parsed.RequiredSubstrings);
        Assert.Equal([".pdf"], parsed.RequiredExtensions);

        Assert.True(QuickSearchEngine.MatchesPortalFilter("2026_Q4 report_final.pdf", ".pdf", parsed));
        Assert.False(QuickSearchEngine.MatchesPortalFilter("2026_Q4 report_final.docx", ".docx", parsed));
        Assert.False(QuickSearchEngine.MatchesPortalFilter("2025_Q4 report_final.pdf", ".pdf", parsed));
    }

    [Fact]
    public void GlobalQuickSearch_SuppressesPrivacyMaskedEntriesAndBoostsMru()
    {
        var engine = new QuickSearchEngine();
        var publicId = Guid.NewGuid();
        var privateId = Guid.NewGuid();

        engine.ReplaceIndex([
            new("1", "budget_2026.xlsx", @"C:\Docs\budget_2026.xlsx", ".xlsx", null, publicId, null, "Docs", false, IsPrivacyMasked: false),
            new("2", "budget_personal.xlsx", @"C:\Docs\budget_personal.xlsx", ".xlsx", null, publicId, null, "Docs", false, IsPrivacyMasked: false),
            new("3", "budget_secret_salary.xlsx", @"C:\Fin\budget_secret_salary.xlsx", ".xlsx", null, privateId, null, "Finance", false, IsPrivacyMasked: true)
        ]);

        engine.RecordLaunch("2");
        engine.RecordLaunch("2");
        engine.RecordLaunch("3");

        var hits = engine.SearchGlobal("budget", suppressPrivacyMasked: true);
        Assert.Equal(2, hits.Count);
        Assert.DoesNotContain(hits, h => h.Entry.ItemId == "3");
        Assert.Equal("2", hits[0].Entry.ItemId); // MRU boosted
    }

    [Fact]
    public void GlobalQuickSearch_Enforces10kPortalCapAndMeets100msLatencyBudget()
    {
        var engine = new QuickSearchEngine();
        var hugePortalId = Guid.NewGuid();

        var items = Enumerable.Range(0, 12_000).Select(i =>
            new SearchIndexEntry(
                $"id-{i}",
                i == 9500 ? "quarterly_budget_summary.pdf" : $"document_file_{i:D5}.txt",
                $@"D:\Big\{i}.txt",
                i == 9500 ? ".pdf" : ".txt",
                null,
                hugePortalId,
                null,
                "Big Portal",
                false,
                false));

        engine.ReplaceIndex(items);
        Assert.Equal(QuickSearchEngine.MaxEntriesPerPortal, engine.IndexedCount);

        var sw = Stopwatch.StartNew();
        var hits = engine.SearchGlobal("budget .pdf");
        sw.Stop();

        Assert.Single(hits);
        Assert.Equal("id-9500", hits[0].Entry.ItemId);
        Assert.True(sw.ElapsedMilliseconds < 100, $"Search took {sw.ElapsedMilliseconds}ms (> 100ms NFR-007 budget)");
    }
}
