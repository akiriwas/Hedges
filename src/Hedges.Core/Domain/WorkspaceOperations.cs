using System.Text.Json;
using Hedges.Core.Persistence;
using Hedges.Core.Rules;

namespace Hedges.Core.Domain;

/// <summary>
/// Pure, deterministic domain operations for Tab Stacks (FR-014..FR-019), Desktop Pages (FR-085..FR-088),
/// Auto-Organization rule execution (FR-094..FR-101), and Snapshot cloning (FR-103).
/// </summary>
public static class WorkspaceOperations
{
    /// <summary>
    /// Stacks sourceContainer onto targetContainer, creating a TabStack or merging flatly without ever nesting TabStacks (FR-014).
    /// </summary>
    public static TabStack? StackContainers(Layout layout, Guid sourceId, Guid targetId, TabStyle defaultTabStyle = TabStyle.Rounded)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (sourceId == targetId) return null;

        var (sourceList, sourceIdx) = FindContainerLocation(layout, sourceId);
        var (targetList, targetIdx) = FindContainerLocation(layout, targetId);
        if (sourceList is null || targetList is null || sourceIdx < 0 || targetIdx < 0)
            return null;

        var source = sourceList[sourceIdx];
        var target = targetList[targetIdx];

        if (source is UnknownContainerPlaceholder || target is UnknownContainerPlaceholder)
            return null;

        TabStack stack;
        if (target is TabStack existingTarget)
        {
            stack = existingTarget;
        }
        else if (target is LeafContainer targetLeaf)
        {
            stack = new TabStack
            {
                Title = targetLeaf.Title,
                BoundsDip = targetLeaf.BoundsDip,
                IsLocked = targetLeaf.IsLocked,
                IsRolledUp = targetLeaf.IsRolledUp,
                ExcludeFromQuickHide = targetLeaf.ExcludeFromQuickHide,
                IncludeInPeek = targetLeaf.IncludeInPeek,
                HeaderPlacement = targetLeaf.HeaderPlacement,
                PrivacyOverride = targetLeaf.PrivacyOverride,
                StyleOverride = targetLeaf.StyleOverride?.Copy(),
                TabStyle = defaultTabStyle,
                ActiveTabIndex = 0
            };
            stack.MergeLeaf(targetLeaf);
            targetList[targetIdx] = stack;
        }
        else
        {
            return null;
        }

        if (source is TabStack sourceStack)
        {
            stack.MergeTabStackFlat(sourceStack);
        }
        else if (source is LeafContainer sourceLeaf)
        {
            stack.MergeLeaf(sourceLeaf);
        }

        // Select the newly merged tab.
        stack.ActiveTabIndex = Math.Max(0, stack.Tabs.Count - 1);

        // Remove source container from its previous list.
        sourceList.Remove(source);
        return stack;
    }

    /// <summary>
    /// Detaches the active tab of a TabStack back onto the active page as a standalone container,
    /// automatically unwrapping the remaining 1-tab stack into a leaf container (UC-04 E1).
    /// </summary>
    public static LeafContainer? DetachActiveTab(Layout layout, Guid tabStackId)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var (list, idx) = FindContainerLocation(layout, tabStackId);
        if (list is null || idx < 0 || list[idx] is not TabStack stack || stack.ActiveTab is null)
            return null;

        var tabId = stack.ActiveTab.TabId;
        var baseBounds = stack.BoundsDip;
        var replacement = stack.DetachTab(tabId, out var detached);
        if (detached is null)
            return null;

        if (replacement is null)
        {
            list.RemoveAt(idx);
        }
        else if (!ReferenceEquals(replacement, stack))
        {
            replacement.BoundsDip = baseBounds;
            list[idx] = replacement;
        }

        detached.BoundsDip = baseBounds with
        {
            OffsetX = baseBounds.OffsetX + 28,
            OffsetY = baseBounds.OffsetY + 28
        };
        layout.ActivePage.Containers.Add(detached);
        return detached;
    }

    public static DesktopPage AddDesktopPage(Layout layout, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        int nextOrder = layout.Pages.Count;
        var page = new DesktopPage
        {
            Name = string.IsNullOrWhiteSpace(name) ? $"Page {nextOrder + 1}" : name.Trim(),
            OrderIndex = nextOrder
        };
        layout.Pages.Add(page);
        layout.ActivePageId = page.Id;
        return page;
    }

    public static bool SwitchPageRelative(Layout layout, int delta)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (layout.Pages.Count <= 1) return false;

        int currentIndex = layout.Pages.FindIndex(p => p.Id == layout.ActivePageId);
        if (currentIndex < 0) currentIndex = 0;

        int nextIndex = ((currentIndex + delta) % layout.Pages.Count + layout.Pages.Count) % layout.Pages.Count;
        if (nextIndex == currentIndex) return false;

        layout.ActivePageId = layout.Pages[nextIndex].Id;
        return true;
    }

    public static bool SwitchPageByIndex(Layout layout, int index)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (index < 0 || index >= layout.Pages.Count) return false;
        if (layout.ActivePageId == layout.Pages[index].Id) return false;
        layout.ActivePageId = layout.Pages[index].Id;
        return true;
    }

    public static bool TogglePinContainer(Layout layout, Guid containerId)
    {
        ArgumentNullException.ThrowIfNull(layout);

        int pinnedIdx = layout.PinnedContainers.FindIndex(c => c.Id == containerId);
        if (pinnedIdx >= 0)
        {
            var container = layout.PinnedContainers[pinnedIdx];
            layout.PinnedContainers.RemoveAt(pinnedIdx);
            layout.ActivePage.Containers.Add(container);
            return false; // Now unpinned
        }

        foreach (var page in layout.Pages)
        {
            int idx = page.Containers.FindIndex(c => c.Id == containerId);
            if (idx >= 0)
            {
                var container = page.Containers[idx];
                page.Containers.RemoveAt(idx);
                layout.PinnedContainers.Add(container);
                return true; // Now pinned
            }
        }

        return false;
    }

    /// <summary>
    /// Enumerates all leaf containers including those hosted inside TabStacks.
    /// </summary>
    public static IEnumerable<LeafContainer> EnumerateAllLeafContainers(Layout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        foreach (var c in layout.EnumerateAllContainers())
        {
            if (c is LeafContainer leaf)
            {
                yield return leaf;
            }
            else if (c is TabStack stack)
            {
                foreach (var tab in stack.Tabs)
                    yield return tab.Content;
            }
        }
    }

    /// <summary>
    /// Evaluates sort rules against ungrouped desktop items and applies moves when dryRun is false (FR-098, FR-101).
    /// </summary>
    public static List<RuleMatchDecision> EvaluateAndApplyRules(
        Layout layout,
        Workspace workspace,
        DateTimeOffset nowUtc,
        bool dryRun,
        string defaultMonitorKey = "primary")
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(workspace);

        var hedgesById = new Dictionary<Guid, HedgeGroup>();
        var hedgesByName = new Dictionary<string, HedgeGroup>(StringComparer.OrdinalIgnoreCase);
        var existingByNameIds = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);

        foreach (var hedge in EnumerateAllLeafContainers(layout).OfType<HedgeGroup>())
        {
            hedgesById[hedge.Id] = hedge;
            if (!hedgesByName.ContainsKey(hedge.Title))
            {
                hedgesByName[hedge.Title] = hedge;
                existingByNameIds[hedge.Title] = hedge.Id;
            }
        }

        var evalItems = layout.UngroupedItems.Select(i => new RuleEvaluationItem(
            i.ShellPidlOrParsingName,
            Path.GetFileName(i.ShellPidlOrParsingName),
            i.IsFolder,
            i.IsVirtualShellObject,
            i.ExcludeFromRules,
            nowUtc,
            null)).ToList();

        var decisions = AutoOrganizeEngine.PreviewRules(
            evalItems,
            workspace.SortRules,
            workspace.GlobalRuleExclusionPatterns,
            existingByNameIds,
            nowUtc);

        if (dryRun || decisions.Count == 0)
            return decisions;

        var movedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var decision in decisions)
        {
            HedgeGroup? target = null;
            if (decision.TargetHedgeId.HasValue && hedgesById.TryGetValue(decision.TargetHedgeId.Value, out var byId))
            {
                target = byId;
            }
            else if (!string.IsNullOrWhiteSpace(decision.TargetHedgeName) &&
                     hedgesByName.TryGetValue(decision.TargetHedgeName, out var byName))
            {
                target = byName;
            }
            else if (decision.RequiresAutoCreate && !string.IsNullOrWhiteSpace(decision.TargetHedgeName))
            {
                int count = layout.ActivePage.Containers.Count;
                target = new HedgeGroup
                {
                    Title = decision.TargetHedgeName,
                    BoundsDip = new MonitorRectDip(defaultMonitorKey, 56 + (count % 5) * 32, 56 + (count % 4) * 28, 360, 280)
                };
                layout.ActivePage.Containers.Add(target);
                hedgesById[target.Id] = target;
                hedgesByName[target.Title] = target;
            }

            if (target is null) continue;

            var item = layout.UngroupedItems.FirstOrDefault(i =>
                string.Equals(i.ShellPidlOrParsingName, decision.Item.ShellPidlOrParsingName, StringComparison.OrdinalIgnoreCase));
            if (item is null) continue;

            if (!target.Items.Any(i => string.Equals(i.ShellPidlOrParsingName, item.ShellPidlOrParsingName, StringComparison.OrdinalIgnoreCase)))
                target.Items.Add(item);

            movedKeys.Add(item.ShellPidlOrParsingName);
        }

        if (movedKeys.Count > 0)
            layout.UngroupedItems.RemoveAll(i => movedKeys.Contains(i.ShellPidlOrParsingName));

        return decisions;
    }

    public static Layout DeepCloneLayout(Layout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(layout, HedgesJsonContext.Default.Layout);
        return JsonSerializer.Deserialize(bytes, HedgesJsonContext.Default.Layout)
               ?? throw new InvalidOperationException("Failed to clone layout.");
    }

    private static (List<Container>? List, int Index) FindContainerLocation(Layout layout, Guid id)
    {
        int pinnedIdx = layout.PinnedContainers.FindIndex(c => c.Id == id);
        if (pinnedIdx >= 0) return (layout.PinnedContainers, pinnedIdx);

        foreach (var page in layout.Pages)
        {
            int idx = page.Containers.FindIndex(c => c.Id == id);
            if (idx >= 0) return (page.Containers, idx);
        }

        return (null, -1);
    }
}
