using Hedges.Core.Domain;
using Hedges.Core.Rules;
using Xunit;

namespace Hedges.Core.Tests;

public sealed class AutoOrganizeAndSafeSaveTests
{
    [Fact]
    public void RulesEngine_AppliesPriorityOrderExclusionsAgeAndNonBacktrackingRegex()
    {
        var now = new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);
        var screenshotsId = Guid.NewGuid();
        var docsId = Guid.NewGuid();

        var rules = new List<SortRule>
        {
            new()
            {
                Name = "Screenshots",
                PriorityOrder = 1,
                TargetHedgeId = screenshotsId,
                TargetHedgeName = "Screenshots",
                Criteria = new RuleCriteria { WildcardPatterns = ["Screenshot*"], Extensions = [".png"] }
            },
            new()
            {
                Name = "Old Invoices",
                PriorityOrder = 2,
                TargetHedgeId = docsId,
                TargetHedgeName = "Archive Docs",
                Criteria = new RuleCriteria { RegexPattern = @"^invoice_\d{4}\.pdf$", OlderThanDays = 10 }
            }
        };

        var items = new List<RuleEvaluationItem>
        {
            new("pidl:1", "Screenshot_2026.png", false, false, false, now, null),
            new("pidl:2", "invoice_2026.pdf", false, false, false, now.AddDays(-15), null),
            new("pidl:3", "invoice_2026.pdf", false, false, false, now.AddDays(-2), null), // Too new
            new("pidl:recycle", "Recycle Bin", false, true, false, now, null),             // Virtual shell obj skipped
            new("pidl:readme", "README.txt", false, false, false, now, null),              // Excluded pattern
            new("pidl:grouped", "Screenshot_existing.png", false, false, false, now, docsId) // Already in Hedge
        };

        var preview = AutoOrganizeEngine.PreviewRules(
            items,
            rules,
            globalExclusionPatterns: ["README*"],
            existingHedgesByName: new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase),
            nowUtc: now);

        Assert.Equal(2, preview.Count);
        Assert.Equal("Screenshots", preview[0].TargetHedgeName);
        Assert.Equal("Archive Docs", preview[1].TargetHedgeName);
    }

    [Fact]
    public void NonBacktrackingRegex_PreventsCatastrophicReDoS()
    {
        // Classic ReDoS pattern (a+)+$ completes in microseconds under RegexOptions.NonBacktracking.
        var rule = new SortRule
        {
            Name = "ReDoS Test",
            TargetHedgeName = "Test",
            Criteria = new RuleCriteria { RegexPattern = "^(a+)+$" }
        };
        var item = new RuleEvaluationItem("p", new string('a', 40) + "!", false, false, false, DateTimeOffset.UtcNow, null);
        Assert.False(AutoOrganizeEngine.MatchesRule(item, rule, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void SafeSaveCorrelator_ProtectsOfficeAtomicSafeSaveAndF2Renames()
    {
        var correlator = new SafeSaveCorrelator(TimeSpan.FromMilliseconds(500));
        var workHedgeId = Guid.NewGuid();
        var t0 = new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

        // 1. Office writes temp file -> ignored
        Assert.Equal(FileEventAction.IgnoreTransient, correlator.OnFileCreated("~WRL0001.tmp", null, t0).Action);

        // 2. Office removes report.docx (was in workHedgeId), then renames ~WRL0001.tmp -> report.docx 150ms later
        correlator.RecordRemoval("report.docx", workHedgeId, t0.AddMilliseconds(50));
        var decision = correlator.OnFileRenamed("~WRL0001.tmp", "report.docx", null, t0.AddMilliseconds(200));

        Assert.Equal(FileEventAction.KeepInExistingHedge, decision.Action);
        Assert.Equal(workHedgeId, decision.PreservedHedgeId);

        // 3. F2 rename of a file already inside a Hedge preserves its Hedge membership
        var f2 = correlator.OnFileRenamed("notes.txt", "Screenshot_notes.txt", workHedgeId, t0.AddSeconds(2));
        Assert.Equal(FileEventAction.KeepInExistingHedge, f2.Action);
        Assert.Equal(workHedgeId, f2.PreservedHedgeId);

        // 4. Browser .crdownload -> final.pdf triggers normal Auto-Organize evaluation
        var download = correlator.OnFileRenamed("final.pdf.crdownload", "final.pdf", null, t0.AddSeconds(3));
        Assert.Equal(FileEventAction.EvaluateAutoOrganizeRules, download.Action);
    }

    [Fact]
    public void SafeSaveCorrelator_ArmsNewItemInsideHedgeForFR123()
    {
        var correlator = new SafeSaveCorrelator();
        var targetHedge = Guid.NewGuid();
        var t0 = DateTimeOffset.UtcNow;

        correlator.ArmNewItemInsideHedge(targetHedge, t0);
        var created = correlator.OnFileCreated("Nouveau document texte.txt", null, t0.AddSeconds(1));

        Assert.Equal(FileEventAction.KeepInExistingHedge, created.Action);
        Assert.Equal(targetHedge, created.PreservedHedgeId);
    }
}
