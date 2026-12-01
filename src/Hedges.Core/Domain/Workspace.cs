namespace Hedges.Core.Domain;

public sealed class DesktopPage
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; set; } = "Page 1";
    public int OrderIndex { get; set; }
    public List<Container> Containers { get; set; } = [];
}

public sealed class Layout
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; set; } = "Default";
    public Guid? LinkedStyleProfileId { get; set; }
    public Guid ActivePageId { get; set; }
    public int AutoReturnPageIdleSec { get; set; }
    public List<DesktopPage> Pages { get; set; } = [];
    public List<Container> PinnedContainers { get; set; } = [];
    public List<DesktopItemRef> UngroupedItems { get; set; } = [];

    public DesktopPage ActivePage =>
        Pages.FirstOrDefault(p => p.Id == ActivePageId) ?? Pages.First();

    public IEnumerable<Container> EnumerateAllContainers()
    {
        foreach (var pinned in PinnedContainers)
            yield return pinned;
        foreach (var page in Pages)
        {
            foreach (var c in page.Containers)
                yield return c;
        }
    }
}

public sealed class LayoutSnapshot
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Label { get; set; } = string.Empty;
    public DateTimeOffset CapturedAtUtc { get; init; } = DateTimeOffset.UtcNow;
    public SnapshotSource Source { get; init; } = SnapshotSource.Manual;
    public string TopologyHash { get; set; } = string.Empty;
    public required Layout LayoutCopy { get; init; }
    public List<NativeIconCoord> NativeDesktopCoords { get; set; } = [];
    public List<MonitorDpiSnapshot> CaptureMonitorDpis { get; set; } = [];
}

public sealed class DisplaySetup
{
    public required string TopologyHash { get; init; }
    public string Name { get; set; } = string.Empty;
    public Guid? MappedLayoutId { get; set; }
    public TopologyAction OnConnectAction { get; set; } = TopologyAction.AutoSwitch;
    public ResolutionScalingMode ScalingStrategy { get; set; } = ResolutionScalingMode.PreserveDipAnchor;
    public int DebounceMs { get; set; } = 1750;
}

public sealed class VirtualDesktopBinding
{
    public Guid WindowsVirtualDesktopId { get; init; }
    public BindingTargetType TargetType { get; set; } = BindingTargetType.Layout;
    public Guid TargetLayoutOrPageId { get; set; }
}

public sealed class PrivacyPolicy
{
    public bool Enabled { get; set; }
    public bool MaskFileNames { get; set; } = true;
    public bool MaskIconImages { get; set; } = true;
    public bool MaskContainerTitles { get; set; } = true;
    public MaskVisualStyle MaskStyle { get; set; } = MaskVisualStyle.GaussianBlur;
    public RevealTrigger RevealTrigger { get; set; } = RevealTrigger.DesktopActive;
    public bool StrictLockActive { get; set; }
    /// <summary>Safe-by-default: Peek keeps containers masked under Auto-Privacy unless opted in (FR-049).</summary>
    public bool UnmaskDuringPeek { get; set; }
}

public sealed class RuleCriteria
{
    public List<string> Extensions { get; set; } = [];
    public List<FileCategory> Categories { get; set; } = [];
    public List<string> WildcardPatterns { get; set; } = [];
    public string? RegexPattern { get; set; }
    public int? OlderThanDays { get; set; }
    public int? NewerThanDays { get; set; }
}

public sealed class SortRule
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public int PriorityOrder { get; set; }
    public bool Enabled { get; set; } = true;
    public RuleCriteria Criteria { get; set; } = new();
    public Guid? TargetHedgeId { get; set; }
    public string TargetHedgeName { get; set; } = string.Empty;
    public bool AutoCreateTarget { get; set; } = true;
    public bool IsCatchAll { get; set; }
}

public sealed class HotkeyBindings
{
    public string QuickHide { get; set; } = "Ctrl+Alt+H";
    public string Peek { get; set; } = "Ctrl+Alt+Space";
    public bool AllowOptInWinSpacePeek { get; set; }
    public string PrivacyToggle { get; set; } = "Ctrl+Alt+P";
    public string GlobalQuickSearch { get; set; } = "Ctrl+Shift+Space";
    public string? GlobalPagePrevious { get; set; } = "Ctrl+Alt+Left";
    public string? GlobalPageNext { get; set; } = "Ctrl+Alt+Right";
}

public sealed class Workspace
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid ActiveLayoutId { get; set; }
    public Guid ActiveStyleProfileId { get; set; }
    public bool IsPaused { get; set; }
    public bool IsQuickHidden { get; set; }
    public bool LaunchAtSignIn { get; set; } = true;
    public bool OnboardingCompleted { get; set; }
    public ClickOpenMode ClickOpenMode { get; set; } = ClickOpenMode.FollowWindows;
    public int RollUpHoverDelayMs { get; set; } = 250;
    public bool RollUpExpandOnClickOnly { get; set; }
    public int AutoSnapshotMaxCount { get; set; } = 20;
    public int AutoSnapshotMaxAgeDays { get; set; } = 30;
    public ExplorerDesktopFlags? SavedExplorerFlags { get; set; }
    public PrivacyPolicy PrivacyPolicy { get; set; } = new();
    public HotkeyBindings Hotkeys { get; set; } = new();
    public List<string> GlobalRuleExclusionPatterns { get; set; } = [];
    public List<Layout> Layouts { get; set; } = [];
    public List<StyleProfile> StyleProfiles { get; set; } = [];
    public List<DisplaySetup> DisplaySetups { get; set; } = [];
    public List<SortRule> SortRules { get; set; } = [];
    public List<VirtualDesktopBinding> VirtualDesktopBindings { get; set; } = [];

    public static Workspace CreateDefault()
    {
        var defaultProfile = new StyleProfile { Name = "Default" };
        var page1 = new DesktopPage { Name = "Page 1", OrderIndex = 0 };
        var defaultLayout = new Layout
        {
            Name = "Default",
            ActivePageId = page1.Id,
            LinkedStyleProfileId = defaultProfile.Id,
            Pages = [page1]
        };

        return new Workspace
        {
            ActiveLayoutId = defaultLayout.Id,
            ActiveStyleProfileId = defaultProfile.Id,
            Layouts = [defaultLayout],
            StyleProfiles = [defaultProfile]
        };
    }

    public Layout? FindLayoutByName(string name) =>
        Layouts.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));

    public StyleProfile? FindProfileByName(string name) =>
        StyleProfiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public bool TryAddUniqueLayout(Layout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (string.IsNullOrWhiteSpace(layout.Name) || FindLayoutByName(layout.Name) is not null)
            return false;
        Layouts.Add(layout);
        return true;
    }

    public bool TryAddUniqueProfile(StyleProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (string.IsNullOrWhiteSpace(profile.Name) || FindProfileByName(profile.Name) is not null)
            return false;
        StyleProfiles.Add(profile);
        return true;
    }
}
