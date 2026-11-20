using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Hedges.Core.Domain;

/// <summary>
/// Logical desktop item tracked by Shell PIDL / parsing name so real files (including OneDrive KFM)
/// and virtual Shell objects (Recycle Bin, This PC) remain non-destructive (FR-012).
/// </summary>
public sealed record DesktopItemRef
{
    public required string ShellPidlOrParsingName { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public bool IsVirtualShellObject { get; set; }
    public bool IsFolder { get; set; }
    public PointDip NativeCoord { get; set; }
    public int ManualSlotIndex { get; set; }
    public bool ExcludeFromRules { get; set; }
    public bool ExcludeFromQuickHide { get; set; }
}

/// <summary>
/// Abstract polymorphic container base (Container -> LeafContainer -> HedgeGroup / FolderPortal; Container -> TabStack).
/// Enforces FR-014 (no nested TabStack-in-TabStack) and preserves NFR-030 future widget extensibility.
/// </summary>
public abstract class Container
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public MonitorRectDip BoundsDip { get; set; } = new("primary", 40, 40, 320, 260);
    public bool IsLocked { get; set; }
    public bool IsRolledUp { get; set; }
    public bool ExcludeFromQuickHide { get; set; }
    public bool IncludeInPeek { get; set; } = true;
    public HeaderPlacement HeaderPlacement { get; set; } = HeaderPlacement.Top;
    public PrivacyOverride PrivacyOverride { get; set; } = PrivacyOverride.FollowGlobal;
    public StyleOverride? StyleOverride { get; set; }

    public abstract string TypeDiscriminator { get; }
}

public abstract class LeafContainer : Container
{
    public int ScrollOffsetDip { get; set; }
}

public sealed class HedgeGroup : LeafContainer
{
    public override string TypeDiscriminator => "hedge";
    public SortOrder SortOrder { get; set; } = SortOrder.Manual;
    public bool FoldersFirst { get; set; } = true;
    public List<DesktopItemRef> Items { get; set; } = [];
}

public sealed class FolderPortal : LeafContainer
{
    public override string TypeDiscriminator => "portal";
    public required string RootPath { get; set; }
    public string CurrentPath { get; set; } = string.Empty;
    public List<string> NavBackStack { get; set; } = [];
    public List<string> NavForwardStack { get; set; } = [];
    public string LiveFilterQuery { get; set; } = string.Empty;
    public bool RecursiveFilter { get; set; }
    public PortalViewMode ViewMode { get; set; } = PortalViewMode.IconGrid;
    public SortOrder SortOrder { get; set; } = SortOrder.NameAsc;
    public bool FoldersFirst { get; set; } = true;
    public bool InheritParentViewState { get; set; } = true;
    public bool OpenSubfoldersInExplorer { get; set; }
    public bool ShowHiddenFiles { get; set; }
    public bool ShowSystemFiles { get; set; }
    public PortalHealthState HealthState { get; set; } = PortalHealthState.Online;

    public string EffectivePath => string.IsNullOrWhiteSpace(CurrentPath) ? RootPath : CurrentPath;

    public void NavigateTo(string subfolderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subfolderPath);
        if (!string.Equals(EffectivePath, subfolderPath, StringComparison.OrdinalIgnoreCase))
        {
            NavBackStack.Add(EffectivePath);
            NavForwardStack.Clear();
            CurrentPath = subfolderPath;
        }
    }

    public bool NavigateBack()
    {
        if (NavBackStack.Count == 0) return false;
        NavForwardStack.Add(EffectivePath);
        CurrentPath = NavBackStack[^1];
        NavBackStack.RemoveAt(NavBackStack.Count - 1);
        return true;
    }

    public bool NavigateForward()
    {
        if (NavForwardStack.Count == 0) return false;
        NavBackStack.Add(EffectivePath);
        CurrentPath = NavForwardStack[^1];
        NavForwardStack.RemoveAt(NavForwardStack.Count - 1);
        return true;
    }

    /// <summary>FR-029: Portal "Home" button returns immediately to RootPath.</summary>
    public void ReturnHome()
    {
        if (!string.Equals(EffectivePath, RootPath, StringComparison.OrdinalIgnoreCase))
        {
            NavBackStack.Add(EffectivePath);
            NavForwardStack.Clear();
            CurrentPath = RootPath;
        }
    }
}

public sealed class TabEntry
{
    public Guid TabId { get; init; } = Guid.NewGuid();
    public string? CustomTitle { get; set; }
    public ColorRgba? AccentColor { get; set; }
    public PrivacyOverride PrivacyOverride { get; set; } = PrivacyOverride.FollowGlobal;
    public required LeafContainer Content { get; set; }

    public string EffectiveTitle => string.IsNullOrWhiteSpace(CustomTitle) ? Content.Title : CustomTitle;
}

/// <summary>
/// TabStack hosts 2..* LeafContainers (Hedges & Portals), making nested TabStack-in-TabStack impossible (FR-014, FR-019).
/// </summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "TabStack is the canonical Hedges domain term for a tabbed container.")]
public sealed class TabStack : Container
{
    public override string TypeDiscriminator => "tabStack";
    public TabStyle TabStyle { get; set; } = TabStyle.Rounded;
    public int ActiveTabIndex { get; set; }
    public List<TabEntry> Tabs { get; set; } = [];

    public TabEntry? ActiveTab =>
        ActiveTabIndex >= 0 && ActiveTabIndex < Tabs.Count ? Tabs[ActiveTabIndex] : Tabs.FirstOrDefault();

    public void MergeLeaf(LeafContainer leaf, ColorRgba? accentColor = null)
    {
        ArgumentNullException.ThrowIfNull(leaf);
        Tabs.Add(new TabEntry { Content = leaf, AccentColor = accentColor });
    }

    public void MergeTabStackFlat(TabStack other)
    {
        ArgumentNullException.ThrowIfNull(other);
        Tabs.AddRange(other.Tabs);
        other.Tabs.Clear();
    }

    public Container? DetachTab(Guid tabId, out LeafContainer? detached)
    {
        var idx = Tabs.FindIndex(t => t.TabId == tabId);
        if (idx < 0)
        {
            detached = null;
            return this;
        }

        detached = Tabs[idx].Content;
        Tabs.RemoveAt(idx);
        if (ActiveTabIndex >= Tabs.Count)
        {
            ActiveTabIndex = Math.Max(0, Tabs.Count - 1);
        }

        // UC-04 E1: Unwrap back to standalone leaf when only 1 tab remains.
        return Tabs.Count == 1 ? Tabs[0].Content : this;
    }
}

/// <summary>
/// Preserves unknown future v2+ container types (e.g. "$type": "widget") cleanly without crashing (NFR-030, Arch 04 §1.2).
/// </summary>
public sealed class UnknownContainerPlaceholder : LeafContainer
{
    public string OriginalTypeDiscriminator { get; set; } = "unknown";
    public override string TypeDiscriminator => OriginalTypeDiscriminator;
    public JsonElement RawPayload { get; set; }
}
