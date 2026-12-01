using Hedges.Core.Domain;
using Hedges.Core.Input;
using Xunit;

namespace Hedges.Core.Tests;

public sealed class WorkspaceOperationsAndHotkeysTests
{
    [Theory]
    [InlineData("Ctrl+Alt+H", HotkeyModifiers.Control | HotkeyModifiers.Alt, (uint)'H')]
    [InlineData("Ctrl+Alt+Space", HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x20u)]
    [InlineData("Ctrl+Alt+Left", HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x25u)]
    [InlineData("Ctrl+Shift+F2", HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x71u)]
    [InlineData("Win+Shift+P", HotkeyModifiers.Win | HotkeyModifiers.Shift, (uint)'P')]
    public void HotkeyChord_ParsesValidBindingsDeterministically(string chordText, HotkeyModifiers expectedMods, uint expectedVk)
    {
        Assert.True(HotkeyChord.TryParse(chordText, out var chord));
        Assert.Equal(expectedMods, chord.Modifiers);
        Assert.Equal(expectedVk, chord.VirtualKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+UnknownKey")]
    public void HotkeyChord_RejectsInvalidBindings(string invalid)
    {
        Assert.False(HotkeyChord.TryParse(invalid, out _));
    }

    [Fact]
    public void StackContainers_MergesMixedHedgeAndPortalFlatlyAndUnwrapsOnDetach()
    {
        var ws = Workspace.CreateDefault();
        var layout = ws.Layouts[0];
        var hedge = new HedgeGroup { Title = "Apps" };
        var portal = new FolderPortal { Title = "Downloads", RootPath = @"D:\Downloads" };
        var third = new HedgeGroup { Title = "Docs" };
        layout.ActivePage.Containers.AddRange([hedge, portal, third]);

        // Stack portal onto hedge -> creates 2-tab mixed TabStack
        var stack = WorkspaceOperations.StackContainers(layout, portal.Id, hedge.Id, TabStyle.Segmented);
        Assert.NotNull(stack);
        Assert.Equal(2, stack.Tabs.Count);
        Assert.Equal(TabStyle.Segmented, stack.TabStyle);
        Assert.Equal(2, layout.ActivePage.Containers.Count); // stack + third

        // Stack third onto stack -> 3 tabs, no nested TabStack
        var merged = WorkspaceOperations.StackContainers(layout, third.Id, stack.Id);
        Assert.Same(stack, merged);
        Assert.Equal(3, stack.Tabs.Count);
        Assert.Single(layout.ActivePage.Containers);

        // Detach active tab (third) -> 2 tabs remain in stack + 1 standalone
        var detached1 = WorkspaceOperations.DetachActiveTab(layout, stack.Id);
        Assert.Same(third, detached1);
        Assert.Equal(2, stack.Tabs.Count);
        Assert.Equal(2, layout.ActivePage.Containers.Count);

        // Detach another tab -> remaining 1-tab stack unwraps back to leaf container (UC-04 E1)
        var detached2 = WorkspaceOperations.DetachActiveTab(layout, stack.Id);
        Assert.NotNull(detached2);
        Assert.DoesNotContain(layout.ActivePage.Containers, c => c is TabStack);
        Assert.Equal(3, layout.ActivePage.Containers.Count);
    }

    [Fact]
    public void StackContainers_FlatMergesTwoTabStacksWithoutNesting()
    {
        var ws = Workspace.CreateDefault();
        var layout = ws.Layouts[0];
        var h1 = new HedgeGroup { Title = "H1" };
        var h2 = new HedgeGroup { Title = "H2" };
        var h3 = new HedgeGroup { Title = "H3" };
        var h4 = new HedgeGroup { Title = "H4" };
        layout.ActivePage.Containers.AddRange([h1, h2, h3, h4]);

        var s1 = WorkspaceOperations.StackContainers(layout, h2.Id, h1.Id)!;
        var s2 = WorkspaceOperations.StackContainers(layout, h4.Id, h3.Id)!;

        var combined = WorkspaceOperations.StackContainers(layout, s2.Id, s1.Id)!;
        Assert.Equal(4, combined.Tabs.Count);
        Assert.Single(layout.ActivePage.Containers);
        Assert.Equal(4, WorkspaceOperations.EnumerateAllLeafContainers(layout).Count());
    }

    [Fact]
    public void DesktopPages_AddSwitchWrapAroundAndPinContainerWorkCleanly()
    {
        var ws = Workspace.CreateDefault();
        var layout = ws.Layouts[0];
        var pinnedHedge = new HedgeGroup { Title = "Quick Tools" };
        layout.ActivePage.Containers.Add(pinnedHedge);

        Assert.True(WorkspaceOperations.TogglePinContainer(layout, pinnedHedge.Id));
        Assert.Single(layout.PinnedContainers);
        Assert.Empty(layout.ActivePage.Containers);

        var p2 = WorkspaceOperations.AddDesktopPage(layout, "Work");
        Assert.Equal(p2.Id, layout.ActivePageId);
        Assert.Equal(2, layout.Pages.Count);

        // Wrap around forward from Page 2 -> Page 1
        Assert.True(WorkspaceOperations.SwitchPageRelative(layout, 1));
        Assert.Equal(layout.Pages[0].Id, layout.ActivePageId);

        // Wrap around backward from Page 1 -> Page 2
        Assert.True(WorkspaceOperations.SwitchPageRelative(layout, -1));
        Assert.Equal(p2.Id, layout.ActivePageId);

        // Unpin drops container onto currently active page
        Assert.False(WorkspaceOperations.TogglePinContainer(layout, pinnedHedge.Id));
        Assert.Empty(layout.PinnedContainers);
        Assert.Contains(pinnedHedge, p2.Containers);
    }

    [Fact]
    public void EvaluateAndApplyRules_DryRunDoesNotMutateAndLiveRunAutoCreatesHedge()
    {
        var ws = Workspace.CreateDefault();
        var layout = ws.Layouts[0];
        layout.UngroupedItems.Add(new DesktopItemRef
        {
            ShellPidlOrParsingName = @"C:\Users\Test\Desktop\report.pdf",
            DisplayName = "report.pdf"
        });
        ws.SortRules.Add(new SortRule
        {
            Name = "PDFs to Docs",
            PriorityOrder = 1,
            TargetHedgeName = "Documents",
            AutoCreateTarget = true,
            Criteria = new RuleCriteria { Extensions = [".pdf"] }
        });

        var now = DateTimeOffset.UtcNow;

        var dry = WorkspaceOperations.EvaluateAndApplyRules(layout, ws, now, dryRun: true);
        Assert.Single(dry);
        Assert.Single(layout.UngroupedItems);
        Assert.Empty(layout.ActivePage.Containers);

        var applied = WorkspaceOperations.EvaluateAndApplyRules(layout, ws, now, dryRun: false);
        Assert.Single(applied);
        Assert.Empty(layout.UngroupedItems);
        var createdHedge = Assert.Single(layout.ActivePage.Containers.OfType<HedgeGroup>());
        Assert.Equal("Documents", createdHedge.Title);
        Assert.Single(createdHedge.Items);
    }

    [Fact]
    public void DeepCloneLayout_IsolatesSnapshotFromSubsequentEdits()
    {
        var ws = Workspace.CreateDefault();
        var layout = ws.Layouts[0];
        layout.ActivePage.Containers.Add(new HedgeGroup { Title = "Original" });

        var clone = WorkspaceOperations.DeepCloneLayout(layout);
        layout.ActivePage.Containers[0].Title = "Mutated";

        Assert.Equal("Original", clone.ActivePage.Containers[0].Title);
    }
}
