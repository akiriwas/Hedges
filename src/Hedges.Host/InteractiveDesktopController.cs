using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Hedges.Core.Domain;
using Hedges.Core.Geometry;
using Hedges.Core.Persistence;
using Hedges.Core.Rules;
using Hedges.Core.Search;
using Hedges.Core.StateMachine;
using Hedges.Ipc.Contracts;
using Hedges.Platform.Win32.Desktop;
using Hedges.Platform.Win32.Display;
using Hedges.Platform.Win32.Input;
using Hedges.Platform.Win32.Shell;
using Hedges.Platform.Win32.Watchers;
using Hedges.Rendering.DComp;

namespace Hedges.Host;

/// <summary>
/// Interactive Desktop Controller bridging Hedges.Core (Workspace, TabStacks, Desktop Pages, StateMachine,
/// GeometrySolver, Snapshots), DesktopHostWindow, GlobalHotkeyService, DesktopShellService,
/// DirectoryWatcherService (32KB SMB safe, zero cloud hydration), and DirectCompositionHost.
/// </summary>
internal sealed class InteractiveDesktopController : IDisposable
{
    private const int ResizeEdgeGripPx = 10;
    private const uint VkEscape = 0x1B;

    private enum DragMode { None, MoveContainer, ResizeContainer, DragItem, RightDragCreate, DragScrollbar }
    private enum PortalHeaderAction { None, Back, Home, CycleViewMode }

    private readonly record struct HitTestResult(
        Container Container,
        LeafContainer? ActiveLeaf,
        MonitorWorkArea Monitor,
        bool OnHeader,
        bool OnResizeCorner,
        PortalHeaderAction HeaderAction,
        int HitTabIndex,
        string? ItemPath,
        bool IsFolder,
        ScrollbarHitZone ScrollbarHit,
        float LocalY,
        ContainerScrollMetrics ScrollMetrics);

    private readonly Workspace _workspace;
    private readonly DesktopStateMachine _stateMachine;
    private readonly AtomicFileStore _store;
    private readonly DesktopHostWindow _window;
    private readonly DirectCompositionHost _dcomp;
    private readonly DisplayTopologyService _display;
    private readonly TrayIconService _tray;
    private readonly DirectoryWatcherService _watcher;
    private readonly WallpaperBackdropService _wallpaper;
    private readonly NativeTextInputOverlay _textInput = new();
    private readonly QuickSearchEngine _searchEngine = new();
    private readonly Action<string> _log;

    private readonly ConcurrentDictionary<string, ExtractedIconBgra?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, PortalEnumerationResult> _portalEntries = new();

    private DragMode _dragMode;
    private Guid? _activeContainerId;
    private string? _selectedItemKey;
    private string? _hoveredItemKey;
    private string? _draggedItemKey;
    private Guid? _dropTargetContainerId;
    private Guid? _hoveredScrollbarContainerId;
    private int _dragStartX, _dragStartY;
    private int _scrollDragStartOffset;
    private ContainerScrollMetrics _scrollDragMetrics;
    private double _dragGrabOffsetXDip, _dragGrabOffsetYDip;
    private MonitorRectDip _dragStartRect;
    private RubberBandRect? _rubberBand;
    private bool _isSystemLightTheme;
    private StyleOverride? _copiedStyleClipboard;
    private PageIndicatorModel? _lastPageIndicator;
    private bool _isQuickSearchOpen;
    private string _quickSearchQuery = string.Empty;
    private int _quickSearchSelectedIndex;
    private List<SearchHit> _quickSearchHits = [];
    private float _quickSearchHostLeft;
    private float _quickSearchHostTop;
    private float _quickSearchWidthPx;

    public InteractiveDesktopController(
        Workspace workspace,
        DesktopStateMachine stateMachine,
        AtomicFileStore store,
        DesktopHostWindow window,
        DirectCompositionHost dcomp,
        DisplayTopologyService display,
        TrayIconService tray,
        Action<string> log)
    {
        _workspace = workspace;
        _stateMachine = stateMachine;
        _store = store;
        _window = window;
        _dcomp = dcomp;
        _display = display;
        _tray = tray;
        _log = log;
        _isSystemLightTheme = DesktopShellService.IsSystemLightTheme();

        _watcher = new DirectoryWatcherService(
            onDirectoryChanged: (portalId, _) => RefreshPortalAsync(portalId),
            onDirectoryError: (portalId, _) => RefreshPortalAsync(portalId));

        _wallpaper = new WallpaperBackdropService(
            onWallpaperUpdated: () => _window.PostRenderRequest(),
            log: log);

        WireEvents();
    }

    public Layout ActiveLayout =>
        _workspace.Layouts.FirstOrDefault(l => l.Id == _workspace.ActiveLayoutId) ?? _workspace.Layouts[0];

    public StyleProfile ActiveProfile =>
        _workspace.StyleProfiles.FirstOrDefault(p => p.Id == _workspace.ActiveStyleProfileId) ?? _workspace.StyleProfiles[0];

    public void BootstrapDesktopItemsIfEmpty()
    {
        var layout = ActiveLayout;
        var page = layout.ActivePage;

        var liveItems = DesktopShellService.EnumerateDesktopItems();
        _log($"Enumerated {liveItems.Count} live desktop items.");

        if (page.Containers.Count == 0 && layout.PinnedContainers.Count == 0)
        {
            var monitors = _display.GetActiveMonitors();
            var primary = monitors.FirstOrDefault(m => m.IsPrimary);
            string monKey = string.IsNullOrEmpty(primary.MonitorKey) ? "primary" : primary.MonitorKey;

            var grouped = liveItems
                .GroupBy(i => AutoOrganizeEngine.ClassifyForTier1Onboarding(
                    Path.GetFileName(i.ShellPidlOrParsingName), i.IsFolder))
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .ToList();

            if (grouped.Count == 0)
            {
                page.Containers.Add(new HedgeGroup
                {
                    Title = "My First Hedge",
                    BoundsDip = new MonitorRectDip(monKey, 48, 48, 380, 280)
                });
            }
            else
            {
                double x = 40;
                double y = 40;
                const double w = 380;
                const double h = 300;
                foreach (var group in grouped)
                {
                    page.Containers.Add(new HedgeGroup
                    {
                        Title = group.Key,
                        BoundsDip = new MonitorRectDip(monKey, x, y, w, h),
                        Items = group.OrderBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase).ToList()
                    });
                    x += w + 20;
                    if (primary.WorkWidthDip > 0 && x + w > primary.WorkWidthDip - 20)
                    {
                        x = 40;
                        y += h + 20;
                    }
                }
            }

            _store.SaveWorkspace(_workspace);
            _log($"Created {page.Containers.Count} starter Hedges on monitor '{monKey}'.");
        }
        else
        {
            SyncLiveDesktopItemsIntoExistingHedges(liveItems);
        }

        PreloadIcons(liveItems.Select(i => (i.ShellPidlOrParsingName, i.IsFolder)));
        StartWatchingAllPortals();
        _wallpaper.StartWatchingAndLoad();
    }

    public void StartWatchingAllPortals()
    {
        foreach (var portal in WorkspaceOperations.EnumerateAllLeafContainers(ActiveLayout).OfType<FolderPortal>())
        {
            WatchAndRefreshPortal(portal);
        }
    }

    public void TogglePeek()
    {
        if (_stateMachine.IsPeeking)
        {
            _stateMachine.DismissPeek();
            _window.SetPeekElevated(false);
            RenderNow();
            return;
        }

        // FR-125 / NFR-022: Auto-suppress Peek elevation during full-screen games or presentations.
        if (_display.IsFullScreenGameOrPresentationActive())
        {
            _log("Peek suppressed: full-screen game or presentation active.");
            return;
        }

        if (_stateMachine.TriggerPeek())
        {
            _window.SetPeekElevated(true);
            RenderNow();
        }
    }

    public FolderPortal CreatePortalProgrammatically(
        string path,
        string? monitorKey,
        int? xDip,
        int? yDip,
        int? widthDip,
        int? heightDip,
        bool createDir)
    {
        if (createDir && !Directory.Exists(path))
            Directory.CreateDirectory(path);

        var monitors = _display.GetActiveMonitors();
        var primary = monitors.FirstOrDefault(m => m.IsPrimary);
        var targetMon = string.IsNullOrWhiteSpace(monitorKey) || monitorKey.Equals("primary", StringComparison.OrdinalIgnoreCase)
            ? primary
            : FindMonitorForKey(monitorKey, monitors, primary);

        string monKey = string.IsNullOrEmpty(targetMon.MonitorKey) ? "primary" : targetMon.MonitorKey;
        int count = ActiveLayout.ActivePage.Containers.Count;

        var rect = new MonitorRectDip(
            monKey,
            xDip ?? (60 + (count % 5) * 32),
            yDip ?? (360 + (count % 4) * 28),
            widthDip ?? 420,
            heightDip ?? 300).WithMinimumSize();

        var portal = new FolderPortal
        {
            Title = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
            RootPath = path,
            CurrentPath = path,
            ViewMode = PortalViewMode.CompactList,
            BoundsDip = LayoutGeometrySolver.ClampInsideMonitor(rect, targetMon)
        };
        if (string.IsNullOrWhiteSpace(portal.Title)) portal.Title = path;

        ActiveLayout.ActivePage.Containers.Add(portal);
        _store.SaveWorkspace(_workspace);
        WatchAndRefreshPortal(portal);
        _window.PostRenderRequest();
        return portal;
    }

    public bool ClosePortal(Guid? id, string? path)
    {
        var portal = ActiveLayout.EnumerateAllContainers().OfType<FolderPortal>().FirstOrDefault(p =>
            (id.HasValue && p.Id == id.Value) ||
            (!string.IsNullOrWhiteSpace(path) && string.Equals(p.RootPath, path, StringComparison.OrdinalIgnoreCase)));

        if (portal is null) return false;

        _watcher.Unwatch(portal.Id);
        _portalEntries.TryRemove(portal.Id, out _);
        ActiveLayout.ActivePage.Containers.Remove(portal);
        ActiveLayout.PinnedContainers.Remove(portal);
        _store.SaveWorkspace(_workspace);
        _window.PostRenderRequest();
        return true;
    }

    public void RenderNow()
    {
        if (!_dcomp.IsInitialized) return;

        var monitors = _display.GetActiveMonitors();
        var primary = monitors.FirstOrDefault(m => m.IsPrimary);
        bool highContrast = _display.IsHighContrastActive();
        var profile = ActiveProfile;
        bool isLight = profile.ThemeMode switch
        {
            ThemeMode.Light => true,
            ThemeMode.Dark => false,
            _ => _isSystemLightTheme
        };

        var env = new EnvironmentRenderContext(
            IsWindowsHighContrast: highContrast,
            IsDesktopFocused: true,
            IsAdaptiveFadeEnabled: profile.AdaptiveFade.Enabled,
            PrivacyPolicy: _workspace.PrivacyPolicy);

        var pinnedSet = new HashSet<Guid>(ActiveLayout.PinnedContainers.Select(c => c.Id));
        var rendered = new List<RenderedContainerModel>();

        foreach (var container in ActiveLayout.ActivePage.Containers.Concat(ActiveLayout.PinnedContainers))
        {
            var activeTab = container is TabStack ts ? ts.ActiveTab : null;
            var flags = new ContainerRuntimeFlags(
                IsRolledUp: container.IsRolledUp,
                IsAdaptiveFadeIdle: false,
                IsHovered: false,
                IsExcludedFromQuickHide: container.ExcludeFromQuickHide,
                IsIncludedInPeek: container.IncludeInPeek,
                ContainerPrivacyOverride: container.PrivacyOverride,
                TabPrivacyOverride: activeTab?.PrivacyOverride ?? PrivacyOverride.FollowGlobal);

            var eff = _stateMachine.ResolveContainer(flags, env);
            if (!eff.IsVisible) continue;

            var mon = FindMonitorForKey(container.BoundsDip.MonitorKey, monitors, primary);
            var effectiveRect = container.IsRolledUp
                ? LayoutGeometrySolver.ComputeRolledUpBounds(container.BoundsDip, mon, DirectCompositionHost.HeaderHeightPx)
                : container.BoundsDip;

            float scale = (float)(mon.DpiScale > 0 ? mon.DpiScale : 1.0);
            float hostX = (float)((mon.VirtualLeftDip + effectiveRect.OffsetX) * scale) - _window.VirtualLeftPx;
            float hostY = (float)((mon.VirtualTopDip + effectiveRect.OffsetY) * scale) - _window.VirtualTopPx;
            float widthPx = (float)(effectiveRect.Width * scale);
            float heightPx = (float)(effectiveRect.Height * scale);

            var items = new List<RenderedItemModel>();
            int scrollOffset = 0;
            bool isPortal = false;
            var viewMode = PortalViewMode.IconGrid;
            var health = PortalHealthState.Online;
            bool canGoBack = false;
            bool canReturnHome = false;
            string? activeFilterQuery = null;
            string title = container.Title;
            List<RenderedTabItem>? renderedTabs = null;
            var tabStyle = profile.DefaultTabStyle;

            LeafContainer? leafToRender = container as LeafContainer;
            if (container is TabStack stack)
            {
                tabStyle = stack.TabStyle;
                renderedTabs = [];
                for (int ti = 0; ti < stack.Tabs.Count; ti++)
                {
                    var t = stack.Tabs[ti];
                    renderedTabs.Add(new RenderedTabItem(
                        t.TabId,
                        t.EffectiveTitle,
                        IsActive: ti == stack.ActiveTabIndex,
                        IsPortal: t.Content is FolderPortal,
                        AccentColor: t.AccentColor));
                }
                leafToRender = stack.ActiveTab?.Content;
            }

            if (leafToRender is HedgeGroup hedge)
            {
                scrollOffset = hedge.ScrollOffsetDip;
                foreach (var item in hedge.Items)
                {
                    _iconCache.TryGetValue(item.ShellPidlOrParsingName, out var icon);
                    items.Add(new RenderedItemModel(
                        item.ShellPidlOrParsingName,
                        item.DisplayName,
                        item.ShellPidlOrParsingName,
                        item.IsFolder,
                        IsSelected: string.Equals(_selectedItemKey, item.ShellPidlOrParsingName, StringComparison.OrdinalIgnoreCase),
                        IsHovered: string.Equals(_hoveredItemKey, item.ShellPidlOrParsingName, StringComparison.OrdinalIgnoreCase),
                        Icon: icon));
                }
            }
            else if (leafToRender is FolderPortal portal)
            {
                isPortal = true;
                scrollOffset = portal.ScrollOffsetDip;
                viewMode = portal.ViewMode;
                canGoBack = portal.NavBackStack.Count > 0;
                canReturnHome = !string.Equals(portal.EffectivePath, portal.RootPath, StringComparison.OrdinalIgnoreCase);
                activeFilterQuery = string.IsNullOrWhiteSpace(portal.LiveFilterQuery) ? null : portal.LiveFilterQuery;

                if (canReturnHome && container is FolderPortal)
                {
                    var leafFolder = Path.GetFileName(portal.EffectivePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    title = string.IsNullOrWhiteSpace(leafFolder) ? portal.EffectivePath : $"{portal.Title} / {leafFolder}";
                }

                if (_portalEntries.TryGetValue(portal.Id, out var snap))
                {
                    health = snap.Health;
                    var parsedFilter = QuickSearchEngine.ParseFilterQuery(portal.LiveFilterQuery.AsSpan());
                    var sorted = SortPortalEntries(snap.Entries, portal.SortOrder, portal.FoldersFirst);

                    foreach (var entry in sorted)
                    {
                        if (!QuickSearchEngine.MatchesPortalFilter(entry.FileName.AsSpan(), entry.Extension.AsSpan(), parsedFilter))
                            continue;

                        _iconCache.TryGetValue(entry.FullPath, out var icon);
                        items.Add(new RenderedItemModel(
                            entry.FullPath,
                            entry.DisplayName,
                            entry.FullPath,
                            entry.IsFolder,
                            IsSelected: string.Equals(_selectedItemKey, entry.FullPath, StringComparison.OrdinalIgnoreCase),
                            IsHovered: string.Equals(_hoveredItemKey, entry.FullPath, StringComparison.OrdinalIgnoreCase),
                            Icon: icon,
                            FileSizeText: entry.IsFolder ? string.Empty : FormatByteSize(entry.FileSizeBytes),
                            ModifiedDateText: entry.LastModifiedUtc == DateTimeOffset.MinValue
                                ? string.Empty
                                : entry.LastModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
                    }
                }
                else
                {
                    health = portal.HealthState;
                }
            }

            var ov = container.StyleOverride;
            bool? forceLight = ov?.ThemeMode switch
            {
                ThemeMode.Light => true,
                ThemeMode.Dark => false,
                _ => null
            };

            float monW = (float)Math.Max(1.0, mon.WorkWidthDip);
            float monH = (float)Math.Max(1.0, mon.WorkHeightDip);
            float wu0 = Math.Clamp((float)(effectiveRect.OffsetX / monW), 0f, 1f);
            float wv0 = Math.Clamp((float)(effectiveRect.OffsetY / monH), 0f, 1f);
            float wu1 = Math.Clamp((float)((effectiveRect.OffsetX + effectiveRect.Width) / monW), 0f, 1f);
            float wv1 = Math.Clamp((float)((effectiveRect.OffsetY + effectiveRect.Height) / monH), 0f, 1f);

            if (!container.IsRolledUp && leafToRender is not null)
            {
                bool isListView = isPortal && viewMode != PortalViewMode.IconGrid;
                var sm = ContainerScrollCalculator.Compute(items.Count, isListView, widthPx, heightPx, scrollOffset);
                int clamped = ContainerScrollCalculator.ClampScrollOffset(scrollOffset, sm);
                if (clamped != leafToRender.ScrollOffsetDip)
                    leafToRender.ScrollOffsetDip = clamped;
                scrollOffset = clamped;
            }

            bool isScrollbarActive = _hoveredScrollbarContainerId == container.Id ||
                (_dragMode == DragMode.DragScrollbar && _activeContainerId == container.Id);

            rendered.Add(new RenderedContainerModel(
                container.Id,
                title,
                hostX,
                hostY,
                widthPx,
                heightPx,
                CornerRadius: ov?.CornerRadiusPx ?? profile.CornerRadiusPx,
                IsRolledUp: container.IsRolledUp,
                IsLocked: container.IsLocked,
                IsDropTarget: _dropTargetContainerId == container.Id,
                IsPrivacyMasked: eff.IsAnyPrivacyMaskActive,
                ScrollOffsetPx: scrollOffset,
                Items: items,
                IsPortal: isPortal,
                ViewMode: viewMode,
                PortalHealth: health,
                CanGoBack: canGoBack,
                CanReturnHome: canReturnHome,
                ActiveFilterQuery: activeFilterQuery,
                IsPinned: pinnedSet.Contains(container.Id),
                TabStyle: tabStyle,
                Tabs: renderedTabs,
                ForceLightTheme: forceLight,
                CustomOpacity: ov?.Opacity ?? profile.Opacity,
                Material: ov?.Material ?? profile.Material,
                MaterialStrength: ov?.MaterialStrength ?? profile.MaterialStrength,
                IsClassicTheme: (ov?.ThemeMode ?? profile.ThemeMode) == ThemeMode.Classic,
                WallpaperU0: wu0,
                WallpaperV0: wv0,
                WallpaperU1: wu1,
                WallpaperV1: wv1,
                IsScrollbarActive: isScrollbarActive));
        }

        // Desktop Page Indicator pill when multiple pages exist (FR-085)
        PageIndicatorModel? pageIndicator = null;
        if (ActiveLayout.Pages.Count > 1 && !_stateMachine.IsPaused && (!_stateMachine.IsUnderlyingQuickHidden || _stateMachine.IsPeeking))
        {
            float pScale = (float)(primary.DpiScale > 0 ? primary.DpiScale : 1.0);
            float centerX = (float)((primary.VirtualLeftDip + primary.WorkWidthDip * 0.5) * pScale) - _window.VirtualLeftPx;
            float bottomY = (float)((primary.VirtualTopDip + primary.WorkHeightDip) * pScale) - _window.VirtualTopPx;
            int activeIdx = Math.Max(0, ActiveLayout.Pages.FindIndex(p => p.Id == ActiveLayout.ActivePageId));
            pageIndicator = new PageIndicatorModel(activeIdx, ActiveLayout.Pages.Count, ActiveLayout.ActivePage.Name, centerX, bottomY);
        }
        _lastPageIndicator = pageIndicator;

        QuickSearchOverlayModel? quickSearchModel = null;
        if (_isQuickSearchOpen)
        {
            var hitModels = _quickSearchHits.Take(8).Select((h, idx) =>
            {
                _iconCache.TryGetValue(h.Entry.FullPath, out var ic);
                return new QuickSearchHitModel(h.Entry.Name, h.Entry.FullPath, h.Entry.ContainerTitle, idx == _quickSearchSelectedIndex, ic);
            }).ToList();
            quickSearchModel = new QuickSearchOverlayModel(_quickSearchQuery, hitModels, _quickSearchHostLeft, _quickSearchHostTop, _quickSearchWidthPx);
        }

        _dcomp.RenderScene(new SceneRenderModel(
            isLight,
            highContrast,
            rendered,
            _rubberBand,
            pageIndicator,
            quickSearchModel,
            _wallpaper.Current,
            Math.Max(1f, _window.VirtualWidthPx),
            Math.Max(1f, _window.VirtualHeightPx)));
    }

    private void WatchAndRefreshPortal(FolderPortal portal)
    {
        var path = portal.EffectivePath;
        _watcher.WatchDirectory(portal.Id, path, DirectoryWatcherService.IsUncOrNetworkPath(path));
        RefreshPortalAsync(portal.Id);
    }

    private void RefreshPortalAsync(Guid portalId)
    {
        var portal = WorkspaceOperations.EnumerateAllLeafContainers(ActiveLayout)
            .OfType<FolderPortal>()
            .FirstOrDefault(p => p.Id == portalId);
        if (portal is null) return;

        string targetPath = portal.EffectivePath;
        bool showHidden = portal.ShowHiddenFiles;
        bool showSystem = portal.ShowSystemFiles;
        bool hideBadges = ActiveProfile.HideCloudBadges;

        Task.Run(() =>
        {
            var result = DesktopShellService.EnumerateDirectoryEntries(targetPath, showHidden, showSystem);

            // Guard against stale async completion after user navigated to another subfolder.
            if (!string.Equals(portal.EffectivePath, targetPath, StringComparison.OrdinalIgnoreCase))
                return;

            portal.HealthState = result.Health;
            _portalEntries[portalId] = result;

            foreach (var entry in result.Entries)
            {
                if (_iconCache.Count > 512) break; // Bounded memory cap (NFR-002)
                if (!_iconCache.ContainsKey(entry.FullPath))
                {
                    _iconCache[entry.FullPath] = DesktopShellService.ExtractIconBgra(entry.FullPath, entry.IsFolder, hideBadges);
                }
            }

            _window.PostRenderRequest();
        });
    }

    private void WireEvents()
    {
        _window.LeftButtonDown += OnLeftDown;
        _window.LeftButtonUp += OnLeftUp;
        _window.LeftDoubleClick += OnLeftDoubleClick;
        _window.RightButtonDown += OnRightDown;
        _window.RightButtonUp += OnRightUp;
        _window.PointerMove += OnPointerMove;
        _window.MouseWheel += OnMouseWheel;
        _window.MouseHWheel += OnMouseHWheel;
        _window.HotkeyPressed += OnHotkeyPressed;
        _window.KeyDown += OnKeyDown;
        _window.CaptureLost += OnCaptureLost;
        _window.TrayRightClick += OnTrayMenu;
        _window.TrayLeftClick += OnTrayMenu;
        _window.ExplorerRestarted += () => { _tray.ReinstallAfterExplorerRestart(); _wallpaper.RefreshAsync(); RenderNow(); };
        _window.SystemThemeChanged += () => { _isSystemLightTheme = DesktopShellService.IsSystemLightTheme(); _wallpaper.RefreshAsync(); RenderNow(); };
    }

    private void OnHotkeyPressed(int hotkeyId)
    {
        switch ((GlobalHotkeyAction)hotkeyId)
        {
            case GlobalHotkeyAction.QuickHide:
                _stateMachine.ToggleQuickHide();
                _workspace.IsQuickHidden = _stateMachine.IsUnderlyingQuickHidden;
                _store.SaveWorkspace(_workspace);
                RenderNow();
                break;

            case GlobalHotkeyAction.Peek:
                TogglePeek();
                break;

            case GlobalHotkeyAction.PrivacyToggle:
                TogglePrivacyLock();
                break;

            case GlobalHotkeyAction.GlobalQuickSearch:
                OpenGlobalQuickSearch();
                break;

            case GlobalHotkeyAction.PagePrevious:
                if (WorkspaceOperations.SwitchPageRelative(ActiveLayout, -1))
                {
                    _store.SaveWorkspace(_workspace);
                    RenderNow();
                }
                break;

            case GlobalHotkeyAction.PageNext:
                if (WorkspaceOperations.SwitchPageRelative(ActiveLayout, 1))
                {
                    _store.SaveWorkspace(_workspace);
                    RenderNow();
                }
                break;
        }
    }

    private void OnCaptureLost()
    {
        if (_dragMode == DragMode.None && _rubberBand is null) return;
        _dragMode = DragMode.None;
        _activeContainerId = null;
        _draggedItemKey = null;
        _dropTargetContainerId = null;
        _rubberBand = null;
        RenderNow();
    }

    private void OnKeyDown(uint vk)
    {
        if (vk == VkEscape && _stateMachine.IsPeeking)
        {
            _stateMachine.DismissPeek();
            _window.SetPeekElevated(false);
            RenderNow();
        }
    }

    private void OnMouseHWheel(int x, int y, int delta)
    {
        if (ActiveLayout.Pages.Count <= 1 || delta == 0) return;
        if (HitTest(x, y) is not null) return; // Only switch desktop pages when scrolling on empty desktop (FR-085)

        int step = delta > 0 ? 1 : -1;
        if (WorkspaceOperations.SwitchPageRelative(ActiveLayout, step))
        {
            _store.SaveWorkspace(_workspace);
            RenderNow();
        }
    }

    private void OnLeftDown(DesktopPointerInfo e)
    {
        // Check Page Indicator dot clicks first.
        if (TryHitTestPageIndicator(e.X, e.Y, out int pageIdx))
        {
            if (WorkspaceOperations.SwitchPageByIndex(ActiveLayout, pageIdx))
            {
                _store.SaveWorkspace(_workspace);
                RenderNow();
            }
            return;
        }

        var hit = HitTest(e.X, e.Y);
        if (hit is null)
        {
            _selectedItemKey = null;
            if (_stateMachine.IsPeeking)
            {
                _stateMachine.DismissPeek();
                _window.SetPeekElevated(false);
            }
            RenderNow();
            return;
        }

        var h = hit.Value;
        var container = h.Container;
        var activeLeaf = h.ActiveLeaf;
        bool onHeader = h.OnHeader;
        bool onResizeCorner = h.OnResizeCorner;
        var headerAction = h.HeaderAction;
        int hitTabIndex = h.HitTabIndex;
        string? itemPath = h.ItemPath;

        // TabStack tab switching click (FR-015)
        if (container is TabStack stack && hitTabIndex >= 0 && hitTabIndex < stack.Tabs.Count)
        {
            if (stack.ActiveTabIndex != hitTabIndex)
            {
                stack.ActiveTabIndex = hitTabIndex;
                if (stack.ActiveTab?.Content is FolderPortal switchedPortal)
                    WatchAndRefreshPortal(switchedPortal);
                _store.SaveWorkspace(_workspace);
                RenderNow();
            }
            return;
        }

        // Portal header toolbar clicks (works for standalone Portal OR active Portal tab in a TabStack)
        if (activeLeaf is FolderPortal portal && headerAction != PortalHeaderAction.None)
        {
            switch (headerAction)
            {
                case PortalHeaderAction.Back when portal.NavigateBack():
                    portal.ScrollOffsetDip = 0;
                    WatchAndRefreshPortal(portal);
                    break;
                case PortalHeaderAction.Home:
                    portal.ReturnHome();
                    portal.ScrollOffsetDip = 0;
                    WatchAndRefreshPortal(portal);
                    break;
                case PortalHeaderAction.CycleViewMode:
                    portal.ViewMode = portal.ViewMode switch
                    {
                        PortalViewMode.IconGrid => PortalViewMode.CompactList,
                        PortalViewMode.CompactList => PortalViewMode.Details,
                        _ => PortalViewMode.IconGrid
                    };
                    portal.ScrollOffsetDip = 0;
                    _store.SaveWorkspace(_workspace);
                    break;
            }
            RenderNow();
            return;
        }

        // Interactive vertical scrollbar click / drag (works even when container is locked)
        if (h.ScrollbarHit != ScrollbarHitZone.None && activeLeaf is not null)
        {
            if (h.ScrollbarHit == ScrollbarHitZone.Track)
            {
                activeLeaf.ScrollOffsetDip = ContainerScrollCalculator.ComputeScrollOffsetFromTrackClick(h.LocalY, h.ScrollMetrics);
            }

            _dragMode = DragMode.DragScrollbar;
            _activeContainerId = container.Id;
            _dragStartX = e.X;
            _dragStartY = e.Y;
            _scrollDragStartOffset = activeLeaf.ScrollOffsetDip;
            _scrollDragMetrics = h.ScrollMetrics;
            _hoveredScrollbarContainerId = container.Id;
            _window.CapturePointer();
            RenderNow();
            return;
        }

        if (itemPath is not null)
        {
            _selectedItemKey = itemPath;
            if (activeLeaf is HedgeGroup)
            {
                _dragMode = DragMode.DragItem;
                _activeContainerId = container.Id;
                _draggedItemKey = itemPath;
                _dragStartX = e.X;
                _dragStartY = e.Y;
                _window.CapturePointer();
            }
            RenderNow();
            return;
        }

        if (container.IsLocked) return;

        if (onResizeCorner && !container.IsRolledUp)
        {
            _dragMode = DragMode.ResizeContainer;
            _activeContainerId = container.Id;
            _dragStartX = e.X;
            _dragStartY = e.Y;
            _dragStartRect = container.BoundsDip;
            _window.CapturePointer();
            return;
        }

        if (onHeader)
        {
            var monitors = _display.GetActiveMonitors();
            var primary = monitors.FirstOrDefault(m => m.IsPrimary);
            var startMon = FindMonitorForKey(container.BoundsDip.MonitorKey, monitors, primary);
            double startScale = startMon.DpiScale > 0 ? startMon.DpiScale : 1.0;

            _dragMode = DragMode.MoveContainer;
            _activeContainerId = container.Id;
            _dragStartX = e.X;
            _dragStartY = e.Y;
            _dragStartRect = container.BoundsDip;
            _dragGrabOffsetXDip = ((e.X + _window.VirtualLeftPx) / startScale - startMon.VirtualLeftDip) - container.BoundsDip.OffsetX;
            _dragGrabOffsetYDip = ((e.Y + _window.VirtualTopPx) / startScale - startMon.VirtualTopDip) - container.BoundsDip.OffsetY;
            _window.CapturePointer();
        }
    }

    private void OnPointerMove(DesktopPointerInfo e)
    {
        if (_dragMode == DragMode.None)
        {
            var hit = HitTest(e.X, e.Y);
            string? nextHover = hit?.ItemPath;
            Guid? nextScrollbarHover = hit is { ScrollbarHit: not ScrollbarHitZone.None } sbHit
                ? sbHit.Container.Id
                : null;
            if (!string.Equals(nextHover, _hoveredItemKey, StringComparison.OrdinalIgnoreCase) ||
                nextScrollbarHover != _hoveredScrollbarContainerId)
            {
                _hoveredItemKey = nextHover;
                _hoveredScrollbarContainerId = nextScrollbarHover;
                RenderNow();
            }
            return;
        }

        var monitors = _display.GetActiveMonitors();
        var primary = monitors.FirstOrDefault(m => m.IsPrimary);

        switch (_dragMode)
        {
            case DragMode.MoveContainer when _activeContainerId.HasValue:
            {
                var container = FindTopLevelContainer(_activeContainerId.Value);
                if (container is null) break;

                var startMon = FindMonitorForKey(_dragStartRect.MonitorKey, monitors, primary);
                double cursorVirtX = e.X + _window.VirtualLeftPx;
                double cursorVirtY = e.Y + _window.VirtualTopPx;
                var targetMon = LayoutGeometrySolver.FindMonitorAtVirtualPixel(cursorVirtX, cursorVirtY, monitors, startMon);
                double targetScale = targetMon.DpiScale > 0 ? targetMon.DpiScale : 1.0;

                double newOffsetX = ((cursorVirtX / targetScale) - targetMon.VirtualLeftDip) - _dragGrabOffsetXDip;
                double newOffsetY = ((cursorVirtY / targetScale) - targetMon.VirtualTopDip) - _dragGrabOffsetYDip;
                var candidate = _dragStartRect with
                {
                    MonitorKey = targetMon.MonitorKey,
                    OffsetX = newOffsetX,
                    OffsetY = newOffsetY
                };

                // Holding Shift while dragging a container over another container highlights it as a TabStack drop target (FR-014)!
                if (e.ShiftHeld)
                {
                    var target = HitTest(e.X, e.Y, excludeContainerId: container.Id);
                    _dropTargetContainerId = target?.Container.Id;
                    container.BoundsDip = LayoutGeometrySolver.ClampInsideMonitor(candidate, targetMon);
                }
                else
                {
                    _dropTargetContainerId = null;
                    var peers = ActiveLayout.ActivePage.Containers
                        .Concat(ActiveLayout.PinnedContainers)
                        .Where(c => c.Id != container.Id &&
                                    string.Equals(c.BoundsDip.MonitorKey, targetMon.MonitorKey, StringComparison.OrdinalIgnoreCase))
                        .Select(c => c.BoundsDip)
                        .ToArray();

                    container.BoundsDip = LayoutGeometrySolver.SnapContainer(candidate, targetMon, peers, new SnapOptions(), bypassSnap: e.AltHeld);
                }
                RenderNow();
                break;
            }
            case DragMode.ResizeContainer when _activeContainerId.HasValue:
            {
                var container = FindTopLevelContainer(_activeContainerId.Value);
                if (container is null) break;
                var mon = FindMonitorForKey(_dragStartRect.MonitorKey, monitors, primary);
                double scale = mon.DpiScale > 0 ? mon.DpiScale : 1.0;

                double dwDip = (e.X - _dragStartX) / scale;
                double dhDip = (e.Y - _dragStartY) / scale;
                var candidate = _dragStartRect with
                {
                    Width = _dragStartRect.Width + dwDip,
                    Height = _dragStartRect.Height + dhDip
                };
                container.BoundsDip = LayoutGeometrySolver.ClampInsideMonitor(candidate, mon);
                RenderNow();
                break;
            }
            case DragMode.DragItem:
            {
                var over = HitTest(e.X, e.Y);
                Guid? nextTarget = (over is not null && over.Value.Container.Id != _activeContainerId && over.Value.ActiveLeaf is HedgeGroup)
                    ? over.Value.Container.Id
                    : null;
                if (nextTarget != _dropTargetContainerId)
                {
                    _dropTargetContainerId = nextTarget;
                    RenderNow();
                }
                break;
            }
            case DragMode.DragScrollbar when _activeContainerId.HasValue:
            {
                var container = FindTopLevelContainer(_activeContainerId.Value);
                var leaf = container is not null ? ResolveActiveLeaf(container) : null;
                if (leaf is null) break;

                int nextOffset = ContainerScrollCalculator.ComputeScrollOffsetFromDrag(
                    _scrollDragStartOffset,
                    e.Y - _dragStartY,
                    _scrollDragMetrics);
                if (leaf.ScrollOffsetDip != nextOffset)
                {
                    leaf.ScrollOffsetDip = nextOffset;
                    RenderNow();
                }
                break;
            }
            case DragMode.RightDragCreate:
            {
                float x = Math.Min(_dragStartX, e.X);
                float y = Math.Min(_dragStartY, e.Y);
                float w = Math.Abs(e.X - _dragStartX);
                float h = Math.Abs(e.Y - _dragStartY);
                _rubberBand = new RubberBandRect(x, y, w, h);
                RenderNow();
                break;
            }
        }
    }

    private void OnLeftUp(DesktopPointerInfo e)
    {
        if (_dragMode == DragMode.None) return;
        DesktopHostWindow.ReleasePointer();

        if (_dragMode == DragMode.DragItem &&
            _activeContainerId.HasValue &&
            _dropTargetContainerId.HasValue &&
            !string.IsNullOrEmpty(_draggedItemKey))
        {
            MoveItemBetweenHedges(_activeContainerId.Value, _dropTargetContainerId.Value, _draggedItemKey);
            _store.SaveWorkspace(_workspace);
        }
        else if (_dragMode == DragMode.MoveContainer && _activeContainerId.HasValue && _dropTargetContainerId.HasValue)
        {
            // Complete Shift+drag TabStack merge!
            if (WorkspaceOperations.StackContainers(ActiveLayout, _activeContainerId.Value, _dropTargetContainerId.Value, ActiveProfile.DefaultTabStyle) is not null)
            {
                _store.SaveWorkspace(_workspace);
                StartWatchingAllPortals();
            }
        }
        else if (_dragMode is DragMode.MoveContainer or DragMode.ResizeContainer)
        {
            _store.SaveWorkspace(_workspace);
        }

        _dragMode = DragMode.None;
        _activeContainerId = null;
        _draggedItemKey = null;
        _dropTargetContainerId = null;
        RenderNow();
    }

    private void OnLeftDoubleClick(DesktopPointerInfo e)
    {
        var hit = HitTest(e.X, e.Y);
        if (hit is null)
        {
            _stateMachine.ToggleQuickHide();
            _workspace.IsQuickHidden = _stateMachine.IsUnderlyingQuickHidden;
            _store.SaveWorkspace(_workspace);
            RenderNow();
            return;
        }

        var h = hit.Value;
        var container = h.Container;
        var activeLeaf = h.ActiveLeaf;
        bool onHeader = h.OnHeader;
        var headerAction = h.HeaderAction;
        int hitTabIndex = h.HitTabIndex;
        string? itemPath = h.ItemPath;
        bool isFolder = h.IsFolder;
        if (headerAction != PortalHeaderAction.None || hitTabIndex >= 0 || h.ScrollbarHit != ScrollbarHitZone.None) return;

        if (itemPath is not null)
        {
            // FR-028: Double-clicking a subfolder inside a Folder Portal navigates IN PLACE!
            if (activeLeaf is FolderPortal portal && isFolder && !portal.OpenSubfoldersInExplorer)
            {
                portal.NavigateTo(itemPath);
                portal.ScrollOffsetDip = 0;
                WatchAndRefreshPortal(portal);
                RenderNow();
                return;
            }

            DesktopShellService.LaunchItem(itemPath);
            return;
        }

        if (onHeader)
        {
            container.IsRolledUp = !container.IsRolledUp;
            _store.SaveWorkspace(_workspace);
            RenderNow();
        }
    }

    private void OnRightDown(DesktopPointerInfo e)
    {
        var hit = HitTest(e.X, e.Y);
        if (hit is null)
        {
            _dragMode = DragMode.RightDragCreate;
            _dragStartX = e.X;
            _dragStartY = e.Y;
            _rubberBand = new RubberBandRect(e.X, e.Y, 0, 0);
            _window.CapturePointer();
            return;
        }

        var h = hit.Value;
        var container = h.Container;
        var activeLeaf = h.ActiveLeaf;
        string? itemPath = h.ItemPath;
        bool isFolder = h.IsFolder;
        if (itemPath is not null && activeLeaf is not null)
        {
            ShowItemContextMenu(activeLeaf, itemPath, isFolder);
        }
        else
        {
            ShowContainerContextMenu(container, activeLeaf);
        }
    }

    private void OnRightUp(DesktopPointerInfo e)
    {
        if (_dragMode != DragMode.RightDragCreate) return;
        DesktopHostWindow.ReleasePointer();

        var rb = _rubberBand;
        _rubberBand = null;
        _dragMode = DragMode.None;

        if (rb is { Width: >= 24, Height: >= 24 })
        {
            var choice = TrayIconService.ShowPopupMenuAtCursor(_window.Hwnd, [
                (1, "Create Hedge Here"),
                (2, "Create Folder Portal Here...")
            ]);
            _window.EnsureBottomZOrder();
            if (choice == 1)
            {
                CreateHedgeFromHostRect(rb.Value);
            }
            else if (choice == 2)
            {
                var picked = DesktopShellService.PickFolderDialog(_window.Hwnd);
                if (!string.IsNullOrWhiteSpace(picked))
                    CreatePortalFromHostRect(rb.Value, picked);
            }
        }
        else
        {
            ShowEmptyDesktopContextMenu(e.X, e.Y);
        }

        RenderNow();
    }

    private void ShowEmptyDesktopContextMenu(int clickHostX, int clickHostY)
    {
        var choice = DesktopShellService.ShowDesktopBackgroundContextMenu(_window.Hwnd, [
            (1, "Configure Hedges..."),
            (2, "Create New Hedge"),
            (3, "Create Folder Portal..."),
            (4, _stateMachine.IsUnderlyingQuickHidden ? "Restore Desktop (Quick-Hide Off)" : "Quick-Hide Desktop")
        ]);
        _window.EnsureBottomZOrder();

        switch (choice)
        {
            case 1:
                LaunchControlCenterProcess(onboarding: false);
                break;
            case 2:
                CreateEmptyHedgeAtHostPoint(clickHostX, clickHostY);
                break;
            case 3:
            {
                var picked = DesktopShellService.PickFolderDialog(_window.Hwnd);
                if (!string.IsNullOrWhiteSpace(picked))
                {
                    var monitors = _display.GetActiveMonitors();
                    var primary = monitors.FirstOrDefault(m => m.IsPrimary);
                    var rect = LayoutGeometrySolver.CreateRectAtVirtualPixel(
                        clickHostX + _window.VirtualLeftPx,
                        clickHostY + _window.VirtualTopPx,
                        420, 320, monitors, primary);
                    CreatePortalProgrammatically(picked, rect.MonitorKey, (int)rect.OffsetX, (int)rect.OffsetY, (int)rect.Width, (int)rect.Height, false);
                }
                break;
            }
            case 4:
                _stateMachine.ToggleQuickHide();
                _workspace.IsQuickHidden = _stateMachine.IsUnderlyingQuickHidden;
                _store.SaveWorkspace(_workspace);
                break;
            case 0:
            {
                // A native Windows Desktop Shell command (e.g., New -> Folder, Paste, Refresh) ran -> sync items!
                var live = DesktopShellService.EnumerateDesktopItems();
                SyncLiveDesktopItemsIntoExistingHedges(live);
                PreloadIcons(live.Select(i => (i.ShellPidlOrParsingName, i.IsFolder)));
                break;
            }
        }
    }

    private void OnMouseWheel(int x, int y, int delta)
    {
        var hit = HitTest(x, y);
        if (hit is { Container.IsRolledUp: false, ActiveLeaf: { } leaf } h && h.ScrollMetrics.HasScrollbar)
        {
            int step = delta > 0 ? -48 : 48;
            int next = ContainerScrollCalculator.ClampScrollOffset(leaf.ScrollOffsetDip + step, h.ScrollMetrics);
            if (next != leaf.ScrollOffsetDip)
            {
                leaf.ScrollOffsetDip = next;
                RenderNow();
            }
        }
    }

    private void OnTrayMenu()
    {
        int activePageNum = Math.Max(0, ActiveLayout.Pages.FindIndex(p => p.Id == ActiveLayout.ActivePageId)) + 1;
        var cmd = TrayIconService.ShowContextMenu(
            _window.Hwnd,
            _stateMachine.IsUnderlyingQuickHidden,
            _stateMachine.IsPaused,
            isPrivacyActive: _workspace.PrivacyPolicy.StrictLockActive,
            isPeeking: _stateMachine.IsPeeking,
            themeModeLabel: ActiveProfile.ThemeMode.ToString(),
            activePageNumber: activePageNum,
            pageCount: ActiveLayout.Pages.Count,
            launchAtSignIn: StartupRegistryService.IsEnabled());
        _window.EnsureBottomZOrder();
        if (cmd is null) return;

        switch (cmd.Value)
        {
            case TrayCommandId.OpenSettings:
                LaunchControlCenterProcess(onboarding: false);
                break;

            case TrayCommandId.ToggleQuickHide:
                _stateMachine.ToggleQuickHide();
                _workspace.IsQuickHidden = _stateMachine.IsUnderlyingQuickHidden;
                _store.SaveWorkspace(_workspace);
                RenderNow();
                break;

            case TrayCommandId.TogglePeek:
                TogglePeek();
                break;

            case TrayCommandId.TogglePrivacy:
                TogglePrivacyLock();
                break;

            case TrayCommandId.TogglePause:
                SetPaused(!_stateMachine.IsPaused);
                break;

            case TrayCommandId.QuickSearch:
                OpenGlobalQuickSearch();
                break;

            case TrayCommandId.CreateNewHedge:
                CreateEmptyHedgeOnPrimary();
                break;

            case TrayCommandId.CreateNewPortal:
            {
                var picked = DesktopShellService.PickFolderDialog(_window.Hwnd);
                if (!string.IsNullOrWhiteSpace(picked))
                    CreatePortalProgrammatically(picked, "primary", null, null, 420, 320, false);
                break;
            }

            case TrayCommandId.AddDesktopPage:
                WorkspaceOperations.AddDesktopPage(ActiveLayout);
                _store.SaveWorkspace(_workspace);
                RenderNow();
                break;

            case TrayCommandId.NextDesktopPage:
                if (WorkspaceOperations.SwitchPageRelative(ActiveLayout, 1))
                {
                    _store.SaveWorkspace(_workspace);
                    RenderNow();
                }
                break;

            case TrayCommandId.CycleThemeMode:
                ActiveProfile.ThemeMode = ActiveProfile.ThemeMode switch
                {
                    ThemeMode.Auto => ThemeMode.Dark,
                    ThemeMode.Dark => ThemeMode.Light,
                    _ => ThemeMode.Auto
                };
                _store.SaveWorkspace(_workspace);
                RenderNow();
                break;

            case TrayCommandId.SaveSnapshot:
                SaveManualSnapshot();
                break;

            case TrayCommandId.RestoreLatestSnapshot:
                RestoreLatestSnapshot();
                break;

            case TrayCommandId.ToggleLaunchAtSignIn:
            {
                bool next = !StartupRegistryService.IsEnabled();
                if (StartupRegistryService.SetEnabled(next))
                {
                    _workspace.LaunchAtSignIn = next;
                    _store.SaveWorkspace(_workspace);
                }
                break;
            }

            case TrayCommandId.GatherOffScreen:
                GatherAllOffScreen();
                break;

            case TrayCommandId.RefreshDesktopItems:
            {
                var live = DesktopShellService.EnumerateDesktopItems();
                SyncLiveDesktopItemsIntoExistingHedges(live);
                PreloadIcons(live.Select(i => (i.ShellPidlOrParsingName, i.IsFolder)));
                StartWatchingAllPortals();
                RenderNow();
                break;
            }

            case TrayCommandId.ExitHedges:
                _store.SaveWorkspace(_workspace);
                _window.SetNativeDesktopIconsHidden(false);
                DesktopHostWindow.RequestQuit();
                break;
        }
    }

    private void TogglePrivacyLock()
    {
        bool next = !_workspace.PrivacyPolicy.StrictLockActive;
        _workspace.PrivacyPolicy.Enabled = next || _workspace.PrivacyPolicy.Enabled;
        _workspace.PrivacyPolicy.StrictLockActive = next;
        _store.SaveWorkspace(_workspace);
        RenderNow();
    }

    private void SaveManualSnapshot() => CreateManualSnapshot(null);

    public static void LaunchControlCenterProcess(bool onboarding)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe)) return;
            var args = onboarding ? "--settings --onboarding" : "--settings";
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false });
        }
        catch { }
    }

    public void SetPaused(bool paused)
    {
        if (paused == _stateMachine.IsPaused) return;
        if (!paused)
        {
            _stateMachine.Resume();
            _window.SetNativeDesktopIconsHidden(true);
            _window.SetHostVisible(true);
        }
        else
        {
            _stateMachine.Pause();
            _window.SetPeekElevated(false);
            _window.SetHostVisible(false);
            _window.SetNativeDesktopIconsHidden(false);
        }
        _workspace.IsPaused = _stateMachine.IsPaused;
        _store.SaveWorkspace(_workspace);
        RenderNow();
    }

    public SnapshotSummaryDto CreateManualSnapshot(string? label)
    {
        var monitors = _display.GetActiveMonitors();
        var effectiveLabel = string.IsNullOrWhiteSpace(label) ? $"Manual {DateTime.Now:yyyy-MM-dd HH:mm}" : label.Trim();
        var snap = new LayoutSnapshot
        {
            Label = effectiveLabel,
            Source = SnapshotSource.Manual,
            TopologyHash = _display.ComputeTopologyHash(),
            LayoutCopy = WorkspaceOperations.DeepCloneLayout(ActiveLayout),
            CaptureMonitorDpis = monitors.Select(m => new MonitorDpiSnapshot(
                m.MonitorKey,
                (int)Math.Round(m.VirtualLeftDip * m.DpiScale),
                (int)Math.Round(m.VirtualTopDip * m.DpiScale),
                (int)Math.Round(m.WorkWidthDip * m.DpiScale),
                (int)Math.Round(m.WorkHeightDip * m.DpiScale),
                m.DpiScale)).ToList()
        };
        var savedPath = _store.SaveSnapshot(snap);
        _log($"Saved manual snapshot: {savedPath}");
        return new SnapshotSummaryDto(
            Path.GetFileName(savedPath),
            snap.Label,
            snap.Source.ToString(),
            snap.CapturedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
    }

    public List<SnapshotSummaryDto> ListSnapshots()
    {
        var results = new List<SnapshotSummaryDto>();
        if (!Directory.Exists(_store.SnapshotsDirectory)) return results;

        foreach (var file in Directory.EnumerateFiles(_store.SnapshotsDirectory, "*.json")
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .Take(25))
        {
            try
            {
                using var fs = File.OpenRead(file);
                var snap = JsonSerializer.Deserialize(fs, HedgesJsonContext.Default.LayoutSnapshot);
                if (snap is null) continue;
                results.Add(new SnapshotSummaryDto(
                    Path.GetFileName(file),
                    string.IsNullOrWhiteSpace(snap.Label) ? Path.GetFileNameWithoutExtension(file) : snap.Label,
                    snap.Source.ToString(),
                    snap.CapturedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));
            }
            catch { }
        }
        return results;
    }

    public bool RestoreSnapshotByFileName(string fileName)
    {
        var safeName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeName)) return false;
        var fullPath = Path.Combine(_store.SnapshotsDirectory, safeName);
        if (!File.Exists(fullPath)) return false;

        try
        {
            using var fs = File.OpenRead(fullPath);
            var snap = JsonSerializer.Deserialize(fs, HedgesJsonContext.Default.LayoutSnapshot);
            if (snap?.LayoutCopy is null) return false;

            int idx = _workspace.Layouts.FindIndex(l => l.Id == ActiveLayout.Id);
            if (idx >= 0)
            {
                _workspace.Layouts[idx] = snap.LayoutCopy;
                _workspace.ActiveLayoutId = snap.LayoutCopy.Id;
                _store.SaveWorkspace(_workspace);
                StartWatchingAllPortals();
                RenderNow();
                _log($"Restored snapshot: {fullPath}");
                return true;
            }
        }
        catch (Exception ex)
        {
            _log($"RestoreSnapshotByFileName failed: {ex.Message}");
        }
        return false;
    }

    public void ApplyOnboardingPreset(string preset)
    {
        var layout = ActiveLayout;
        if (preset.Equals("starter", StringComparison.OrdinalIgnoreCase))
        {
            layout.ActivePage.Containers.Clear();
            BootstrapDesktopItemsIfEmpty();
        }
        else if (preset.Equals("minimal", StringComparison.OrdinalIgnoreCase))
        {
            layout.ActivePage.Containers.Clear();
            var monitors = _display.GetActiveMonitors();
            var primary = monitors.FirstOrDefault(m => m.IsPrimary);
            string monKey = string.IsNullOrEmpty(primary.MonitorKey) ? "primary" : primary.MonitorKey;
            var liveItems = DesktopShellService.EnumerateDesktopItems();
            layout.ActivePage.Containers.Add(new HedgeGroup
            {
                Title = "Desktop",
                BoundsDip = new MonitorRectDip(monKey, 48, 48, 440, 320),
                Items = liveItems
            });
            PreloadIcons(liveItems.Select(i => (i.ShellPidlOrParsingName, i.IsFolder)));
        }

        _workspace.OnboardingCompleted = true;
        _store.SaveWorkspace(_workspace);
        RenderNow();
    }

    public void ReplaceWorkspaceContents(Workspace imported)
    {
        _workspace.ActiveLayoutId = imported.ActiveLayoutId;
        _workspace.ActiveStyleProfileId = imported.ActiveStyleProfileId;
        _workspace.Layouts = imported.Layouts;
        _workspace.StyleProfiles = imported.StyleProfiles;
        _workspace.SortRules = imported.SortRules;
        _workspace.PrivacyPolicy = imported.PrivacyPolicy;
        _workspace.Hotkeys = imported.Hotkeys;
        _workspace.GlobalRuleExclusionPatterns = imported.GlobalRuleExclusionPatterns;
        _store.SaveWorkspace(_workspace);
        StartWatchingAllPortals();
        RenderNow();
    }

    private void RestoreLatestSnapshot()
    {
        try
        {
            if (!Directory.Exists(_store.SnapshotsDirectory)) return;
            var latest = Directory.EnumerateFiles(_store.SnapshotsDirectory, "*.json")
                .Where(f => !Path.GetFileName(f).Equals("pre-install-native.json", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();

            if (latest is null) return;

            using var fs = File.OpenRead(latest);
            var snap = JsonSerializer.Deserialize(fs, HedgesJsonContext.Default.LayoutSnapshot);
            if (snap?.LayoutCopy is null) return;

            int idx = _workspace.Layouts.FindIndex(l => l.Id == ActiveLayout.Id);
            if (idx >= 0)
            {
                _workspace.Layouts[idx] = snap.LayoutCopy;
                _workspace.ActiveLayoutId = snap.LayoutCopy.Id;
                _store.SaveWorkspace(_workspace);
                StartWatchingAllPortals();
                RenderNow();
                _log($"Restored snapshot: {latest}");
            }
        }
        catch (Exception ex)
        {
            _log($"RestoreLatestSnapshot failed: {ex.Message}");
        }
    }

    private void ShowItemContextMenu(LeafContainer activeLeaf, string itemPath, bool isFolder)
    {
        var items = new List<(uint Id, string Label)>
        {
            (1, isFolder && activeLeaf is FolderPortal ? "Open Folder in Portal" : "Open"),
            (2, "Open in File Explorer"),
            (0, string.Empty),
            (3, "Send to Recycle Bin")
        };

        var choice = TrayIconService.ShowPopupMenuAtCursor(_window.Hwnd, items);
        _window.EnsureBottomZOrder();
        switch (choice)
        {
            case 1:
                if (isFolder && activeLeaf is FolderPortal p)
                {
                    p.NavigateTo(itemPath);
                    p.ScrollOffsetDip = 0;
                    WatchAndRefreshPortal(p);
                    RenderNow();
                }
                else
                {
                    DesktopShellService.LaunchItem(itemPath);
                }
                break;
            case 2:
                var dir = isFolder ? itemPath : Path.GetDirectoryName(itemPath);
                if (!string.IsNullOrWhiteSpace(dir)) DesktopShellService.OpenFolderInExplorer(dir);
                break;
            case 3:
                if (DesktopShellService.RecycleItem(itemPath))
                {
                    if (activeLeaf is FolderPortal portal)
                        RefreshPortalAsync(portal.Id);
                    else if (activeLeaf is HedgeGroup hedge)
                    {
                        hedge.Items.RemoveAll(i => string.Equals(i.ShellPidlOrParsingName, itemPath, StringComparison.OrdinalIgnoreCase));
                        _store.SaveWorkspace(_workspace);
                        RenderNow();
                    }
                }
                break;
        }
    }

    private void ShowContainerContextMenu(Container container, LeafContainer? activeLeaf)
    {
        bool isPinned = ActiveLayout.PinnedContainers.Any(c => c.Id == container.Id);
        var peers = ActiveLayout.ActivePage.Containers
            .Concat(ActiveLayout.PinnedContainers)
            .Where(c => c.Id != container.Id)
            .Take(4)
            .ToList();

        var menu = new List<(uint Id, string Label)>();

        if (activeLeaf is FolderPortal portal)
        {
            menu.Add((10, "Open in File Explorer"));
            menu.Add((11, "Return to Root Folder (Home)"));
            menu.Add((12, "Change Target Folder..."));
            menu.Add((25, string.IsNullOrWhiteSpace(portal.LiveFilterQuery) ? "Filter Files..." : $"Edit Filter (\"{portal.LiveFilterQuery}\")..."));
            if (!string.IsNullOrWhiteSpace(portal.LiveFilterQuery))
                menu.Add((26, "Clear File Filter"));
            menu.Add((0, string.Empty));
            menu.Add((13, portal.ViewMode == PortalViewMode.IconGrid ? "✓ View: Icon Grid" : "View: Icon Grid"));
            menu.Add((14, portal.ViewMode == PortalViewMode.CompactList ? "✓ View: Compact List" : "View: Compact List"));
            menu.Add((15, portal.ViewMode == PortalViewMode.Details ? "✓ View: Details" : "View: Details"));
            menu.Add((16, portal.ShowHiddenFiles ? "✓ Show Hidden Files" : "Show Hidden Files"));
            menu.Add((17, "Sort by Name (A-Z)"));
            menu.Add((18, "Sort by Date Modified (Newest)"));
            menu.Add((19, "Refresh / Retry"));
            menu.Add((0, string.Empty));
        }
        else if (activeLeaf is HedgeGroup)
        {
            menu.Add((3, "Sort Items by Name (A-Z)"));
            menu.Add((0, string.Empty));
        }

        if (container is TabStack stack)
        {
            menu.Add((30, "Detach Active Tab"));
            menu.Add((31, $"Tab Style: {stack.TabStyle} (Cycle)"));
            menu.Add((0, string.Empty));
        }

        // Quick TabStack merging with peer containers on the page (FR-014)
        for (int i = 0; i < peers.Count; i++)
        {
            string peerLabel = string.IsNullOrWhiteSpace(peers[i].Title) ? "Untitled" : peers[i].Title;
            menu.Add(((uint)(50 + i), $"Stack With \"{peerLabel}\""));
        }
        if (peers.Count > 0) menu.Add((0, string.Empty));

        menu.Add((1, container.IsRolledUp ? "Expand Container" : "Roll Up Container"));
        menu.Add((27, "Rename Container..."));
        menu.Add((2, container.IsLocked ? "Unlock Position & Size" : "Lock Position & Size"));
        menu.Add((20, isPinned ? "✓ Pinned Across All Pages" : "Pin Across All Pages"));
        menu.Add((21, $"Privacy: {container.PrivacyOverride} (Cycle)"));
        menu.Add((0, string.Empty));
        menu.Add((22, "Copy Style"));
        if (_copiedStyleClipboard is not null)
            menu.Add((23, "Paste Style"));
        if (container.StyleOverride is { HasAnyOverride: true })
            menu.Add((24, "Reset Custom Style"));
        menu.Add((0, string.Empty));
        menu.Add((4, container is FolderPortal ? "Remove Portal (Keep Folder Safe)" : "Delete Container (Keep Files Safe)"));

        var choice = TrayIconService.ShowPopupMenuAtCursor(_window.Hwnd, menu);
        _window.EnsureBottomZOrder();
        if (choice is null) return;

        if (choice.Value >= 50 && choice.Value < 50 + peers.Count)
        {
            var peer = peers[(int)(choice.Value - 50)];
            if (WorkspaceOperations.StackContainers(ActiveLayout, container.Id, peer.Id, ActiveProfile.DefaultTabStyle) is not null)
            {
                _store.SaveWorkspace(_workspace);
                StartWatchingAllPortals();
                RenderNow();
            }
            return;
        }

        switch (choice.Value)
        {
            case 10 when activeLeaf is FolderPortal p:
                DesktopShellService.OpenFolderInExplorer(p.EffectivePath);
                return;
            case 11 when activeLeaf is FolderPortal p:
                p.ReturnHome();
                p.ScrollOffsetDip = 0;
                WatchAndRefreshPortal(p);
                break;
            case 12 when activeLeaf is FolderPortal p:
                var picked = DesktopShellService.PickFolderDialog(_window.Hwnd);
                if (!string.IsNullOrWhiteSpace(picked))
                {
                    p.RootPath = picked;
                    p.CurrentPath = picked;
                    p.NavBackStack.Clear();
                    p.NavForwardStack.Clear();
                    p.Title = Path.GetFileName(picked.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } n ? n : picked;
                    WatchAndRefreshPortal(p);
                }
                break;
            case 13 when activeLeaf is FolderPortal p: p.ViewMode = PortalViewMode.IconGrid; break;
            case 14 when activeLeaf is FolderPortal p: p.ViewMode = PortalViewMode.CompactList; break;
            case 15 when activeLeaf is FolderPortal p: p.ViewMode = PortalViewMode.Details; break;
            case 16 when activeLeaf is FolderPortal p: p.ShowHiddenFiles = !p.ShowHiddenFiles; RefreshPortalAsync(p.Id); break;
            case 17 when activeLeaf is FolderPortal p: p.SortOrder = SortOrder.NameAsc; break;
            case 18 when activeLeaf is FolderPortal p: p.SortOrder = SortOrder.DateModifiedDesc; break;
            case 19 when activeLeaf is FolderPortal p: WatchAndRefreshPortal(p); break;
            case 25 when activeLeaf is FolderPortal p:
                OpenPortalFilterBar(container, p);
                return;
            case 26 when activeLeaf is FolderPortal p:
                p.LiveFilterQuery = string.Empty;
                p.ScrollOffsetDip = 0;
                break;
            case 27:
                OpenContainerRenameOverlay(container, activeLeaf);
                return;

            case 3 when activeLeaf is HedgeGroup h:
                h.SortOrder = SortOrder.NameAsc;
                h.Items = h.Items.OrderBy(i => !i.IsFolder).ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
                break;

            case 30 when container is TabStack ts:
                WorkspaceOperations.DetachActiveTab(ActiveLayout, ts.Id);
                StartWatchingAllPortals();
                break;
            case 31 when container is TabStack ts:
                ts.TabStyle = ts.TabStyle switch
                {
                    TabStyle.Rounded => TabStyle.Segmented,
                    TabStyle.Segmented => TabStyle.Flat,
                    TabStyle.Flat => TabStyle.MenuOnly,
                    _ => TabStyle.Rounded
                };
                break;

            case 1: container.IsRolledUp = !container.IsRolledUp; break;
            case 2: container.IsLocked = !container.IsLocked; break;
            case 20: WorkspaceOperations.TogglePinContainer(ActiveLayout, container.Id); break;
            case 21:
                container.PrivacyOverride = container.PrivacyOverride switch
                {
                    PrivacyOverride.FollowGlobal => PrivacyOverride.AlwaysMask,
                    PrivacyOverride.AlwaysMask => PrivacyOverride.NeverMask,
                    _ => PrivacyOverride.FollowGlobal
                };
                break;
            case 22:
                _copiedStyleClipboard = container.StyleOverride?.Copy() ?? new StyleOverride
                {
                    ThemeMode = ActiveProfile.ThemeMode,
                    CornerRadiusPx = ActiveProfile.CornerRadiusPx,
                    Opacity = ActiveProfile.Opacity
                };
                return;
            case 23 when _copiedStyleClipboard is not null:
                container.StyleOverride = _copiedStyleClipboard.Copy();
                break;
            case 24:
                container.StyleOverride = null;
                break;
            case 4:
                if (container is FolderPortal fp)
                {
                    _watcher.Unwatch(fp.Id);
                    _portalEntries.TryRemove(fp.Id, out _);
                }
                else if (container is TabStack deletedStack)
                {
                    foreach (var fpTab in deletedStack.Tabs.Select(t => t.Content).OfType<FolderPortal>())
                    {
                        _watcher.Unwatch(fpTab.Id);
                        _portalEntries.TryRemove(fpTab.Id, out _);
                    }
                }
                ActiveLayout.ActivePage.Containers.Remove(container);
                ActiveLayout.PinnedContainers.Remove(container);
                break;
            default: return;
        }

        _store.SaveWorkspace(_workspace);
        RenderNow();
    }

    private bool TryHitTestPageIndicator(int hostX, int hostY, out int pageIndex)
    {
        pageIndex = -1;
        if (_lastPageIndicator is not { PageCount: > 1 } pi) return false;

        float pillWidth = Math.Max(84f, pi.PageCount * DirectCompositionHost.PageIndicatorDotSpacingPx + 28f);
        float pillLeft = pi.CenterHostX - pillWidth * 0.5f;
        float pillTop = pi.BottomHostY - DirectCompositionHost.PageIndicatorHeightPx - 14f;

        if (hostX < pillLeft || hostX > pillLeft + pillWidth ||
            hostY < pillTop || hostY > pillTop + DirectCompositionHost.PageIndicatorHeightPx)
            return false;

        float totalDotsW = (pi.PageCount - 1) * DirectCompositionHost.PageIndicatorDotSpacingPx;
        float startX = pillLeft + (pillWidth - totalDotsW) * 0.5f;
        int nearest = (int)Math.Round((hostX - startX) / DirectCompositionHost.PageIndicatorDotSpacingPx);
        pageIndex = Math.Clamp(nearest, 0, pi.PageCount - 1);
        return true;
    }

    private (MonitorWorkArea Owner, MonitorRectDip Rect) ConvertHostRectToMonitorRect(RubberBandRect rb)
    {
        var monitors = _display.GetActiveMonitors();
        var primary = monitors.FirstOrDefault(m => m.IsPrimary);
        double virtualCenterX = rb.HostX + _window.VirtualLeftPx + rb.Width * 0.5;
        double virtualCenterY = rb.HostY + _window.VirtualTopPx + rb.Height * 0.5;

        var owner = monitors.FirstOrDefault(m =>
        {
            double s = m.DpiScale > 0 ? m.DpiScale : 1.0;
            double ml = m.VirtualLeftDip * s, mt = m.VirtualTopDip * s;
            return virtualCenterX >= ml && virtualCenterX < ml + m.WorkWidthDip * s &&
                   virtualCenterY >= mt && virtualCenterY < mt + m.WorkHeightDip * s;
        });
        if (string.IsNullOrEmpty(owner.MonitorKey)) owner = primary;

        double scale = owner.DpiScale > 0 ? owner.DpiScale : 1.0;
        var rect = new MonitorRectDip(
            owner.MonitorKey,
            ((rb.HostX + _window.VirtualLeftPx) / scale) - owner.VirtualLeftDip,
            ((rb.HostY + _window.VirtualTopPx) / scale) - owner.VirtualTopDip,
            rb.Width / scale,
            rb.Height / scale).WithMinimumSize();

        return (owner, LayoutGeometrySolver.ClampInsideMonitor(rect, owner));
    }

    private void CreateHedgeFromHostRect(RubberBandRect rb)
    {
        var (_, rect) = ConvertHostRectToMonitorRect(rb);
        ActiveLayout.ActivePage.Containers.Add(new HedgeGroup
        {
            Title = $"Hedge {ActiveLayout.ActivePage.Containers.Count + 1}",
            BoundsDip = rect
        });
        _store.SaveWorkspace(_workspace);
    }

    private void CreatePortalFromHostRect(RubberBandRect rb, string folderPath)
    {
        var (_, rect) = ConvertHostRectToMonitorRect(rb);
        var title = Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var portal = new FolderPortal
        {
            Title = string.IsNullOrWhiteSpace(title) ? folderPath : title,
            RootPath = folderPath,
            CurrentPath = folderPath,
            ViewMode = PortalViewMode.CompactList,
            BoundsDip = rect
        };
        ActiveLayout.ActivePage.Containers.Add(portal);
        _store.SaveWorkspace(_workspace);
        WatchAndRefreshPortal(portal);
    }

    private void CreateEmptyHedgeAtHostPoint(int hostX, int hostY)
    {
        var monitors = _display.GetActiveMonitors();
        var primary = monitors.FirstOrDefault(m => m.IsPrimary);
        var rect = LayoutGeometrySolver.CreateRectAtVirtualPixel(
            hostX + _window.VirtualLeftPx,
            hostY + _window.VirtualTopPx,
            340, 260, monitors, primary);

        int n = ActiveLayout.ActivePage.Containers.Count;
        ActiveLayout.ActivePage.Containers.Add(new HedgeGroup
        {
            Title = $"Hedge {n + 1}",
            BoundsDip = rect
        });
        _store.SaveWorkspace(_workspace);
        RenderNow();
    }

    private void CreateEmptyHedgeOnPrimary()
    {
        var monitors = _display.GetActiveMonitors();
        var primary = monitors.FirstOrDefault(m => m.IsPrimary);
        string monKey = string.IsNullOrEmpty(primary.MonitorKey) ? "primary" : primary.MonitorKey;
        int n = ActiveLayout.ActivePage.Containers.Count;

        ActiveLayout.ActivePage.Containers.Add(new HedgeGroup
        {
            Title = $"Hedge {n + 1}",
            BoundsDip = new MonitorRectDip(monKey, 60 + (n % 5) * 32, 60 + (n % 5) * 32, 340, 260)
        });
        _store.SaveWorkspace(_workspace);
        RenderNow();
    }

    private void GatherAllOffScreen()
    {
        var monitors = _display.GetActiveMonitors();
        foreach (var c in ActiveLayout.EnumerateAllContainers())
        {
            c.BoundsDip = LayoutGeometrySolver.RecoverOffScreenContainer(c.BoundsDip, monitors);
        }
        _store.SaveWorkspace(_workspace);
        RenderNow();
    }

    private void MoveItemBetweenHedges(Guid sourceId, Guid targetId, string itemKey)
    {
        var src = ResolveActiveLeaf(FindTopLevelContainer(sourceId)) as HedgeGroup;
        var dst = ResolveActiveLeaf(FindTopLevelContainer(targetId)) as HedgeGroup;
        if (src is null || dst is null) return;

        var idx = src.Items.FindIndex(i => string.Equals(i.ShellPidlOrParsingName, itemKey, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return;

        var item = src.Items[idx];
        src.Items.RemoveAt(idx);
        dst.Items.Add(item);
    }

    private void SyncLiveDesktopItemsIntoExistingHedges(List<DesktopItemRef> liveItems)
    {
        var liveSet = new HashSet<string>(liveItems.Select(i => i.ShellPidlOrParsingName), StringComparer.OrdinalIgnoreCase);
        var tracked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var h in WorkspaceOperations.EnumerateAllLeafContainers(ActiveLayout).OfType<HedgeGroup>())
        {
            h.Items.RemoveAll(i => !i.IsVirtualShellObject && !liveSet.Contains(i.ShellPidlOrParsingName));
            foreach (var item in h.Items) tracked.Add(item.ShellPidlOrParsingName);
        }

        var firstHedge = WorkspaceOperations.EnumerateAllLeafContainers(ActiveLayout).OfType<HedgeGroup>().FirstOrDefault();
        if (firstHedge is not null)
        {
            foreach (var item in liveItems)
            {
                if (tracked.Add(item.ShellPidlOrParsingName))
                    firstHedge.Items.Add(item);
            }
        }
    }

    private void PreloadIcons(IEnumerable<(string Path, bool IsFolder)> items)
    {
        foreach (var (path, isFolder) in items)
        {
            if (_iconCache.ContainsKey(path)) continue;
            _iconCache[path] = DesktopShellService.ExtractIconBgra(path, isFolder, ActiveProfile.HideCloudBadges);
        }
    }

    private static List<PortalDirectoryEntry> SortPortalEntries(List<PortalDirectoryEntry> entries, SortOrder order, bool foldersFirst)
    {
        IEnumerable<PortalDirectoryEntry> seq = entries;
        seq = order switch
        {
            SortOrder.NameDesc => foldersFirst
                ? seq.OrderBy(e => !e.IsFolder).ThenByDescending(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
                : seq.OrderByDescending(e => e.DisplayName, StringComparer.OrdinalIgnoreCase),
            SortOrder.DateModifiedDesc => foldersFirst
                ? seq.OrderBy(e => !e.IsFolder).ThenByDescending(e => e.LastModifiedUtc)
                : seq.OrderByDescending(e => e.LastModifiedUtc),
            SortOrder.DateModifiedAsc => foldersFirst
                ? seq.OrderBy(e => !e.IsFolder).ThenBy(e => e.LastModifiedUtc)
                : seq.OrderBy(e => e.LastModifiedUtc),
            SortOrder.FileSizeDesc => foldersFirst
                ? seq.OrderBy(e => !e.IsFolder).ThenByDescending(e => e.FileSizeBytes)
                : seq.OrderByDescending(e => e.FileSizeBytes),
            _ => foldersFirst
                ? seq.OrderBy(e => !e.IsFolder).ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
                : seq.OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
        };
        return seq.ToList();
    }

    private static string FormatByteSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):F2} GB"
    };

    private static LeafContainer? ResolveActiveLeaf(Container? container) => container switch
    {
        LeafContainer leaf => leaf,
        TabStack stack => stack.ActiveTab?.Content,
        _ => null
    };

    private Container? FindTopLevelContainer(Guid id) =>
        ActiveLayout.EnumerateAllContainers().FirstOrDefault(c => c.Id == id);

    private static MonitorWorkArea FindMonitorForKey(string key, IReadOnlyList<MonitorWorkArea> monitors, MonitorWorkArea primary)
    {
        var found = monitors.FirstOrDefault(m => string.Equals(m.MonitorKey, key, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(found.MonitorKey)) return found;
        return !string.IsNullOrEmpty(primary.MonitorKey) ? primary : (monitors.Count > 0 ? monitors[0] : new MonitorWorkArea("primary", 0, 0, 1920, 1040, 1.0, true));
    }

    private HitTestResult? HitTest(
        int hostX,
        int hostY,
        Guid? excludeContainerId = null)
    {
        var monitors = _display.GetActiveMonitors();
        var primary = monitors.FirstOrDefault(m => m.IsPrimary);

        var containers = ActiveLayout.ActivePage.Containers.Concat(ActiveLayout.PinnedContainers).Reverse();
        foreach (var c in containers)
        {
            if (excludeContainerId.HasValue && c.Id == excludeContainerId.Value)
                continue;

            if (_stateMachine.IsUnderlyingQuickHidden && !c.ExcludeFromQuickHide && !_stateMachine.IsPeeking)
                continue;

            var mon = FindMonitorForKey(c.BoundsDip.MonitorKey, monitors, primary);
            var rect = c.IsRolledUp
                ? LayoutGeometrySolver.ComputeRolledUpBounds(c.BoundsDip, mon, DirectCompositionHost.HeaderHeightPx)
                : c.BoundsDip;

            float scale = (float)(mon.DpiScale > 0 ? mon.DpiScale : 1.0);
            float cx = (float)((mon.VirtualLeftDip + rect.OffsetX) * scale) - _window.VirtualLeftPx;
            float cy = (float)((mon.VirtualTopDip + rect.OffsetY) * scale) - _window.VirtualTopPx;
            float cw = (float)(rect.Width * scale);
            float ch = (float)(rect.Height * scale);

            if (hostX < cx || hostX > cx + cw || hostY < cy || hostY > cy + ch)
                continue;

            float lx = hostX - cx;
            float ly = hostY - cy;
            bool onHeader = ly <= DirectCompositionHost.HeaderHeightPx;
            bool onResizeCorner = lx >= cw - ResizeEdgeGripPx && ly >= ch - ResizeEdgeGripPx;
            var headerAction = PortalHeaderAction.None;
            int hitTabIndex = -1;
            var activeLeaf = ResolveActiveLeaf(c);

            if (onHeader && activeLeaf is FolderPortal hp)
            {
                float btnX = 12f;
                if (hp.NavBackStack.Count > 0)
                {
                    if (lx >= btnX && lx <= btnX + DirectCompositionHost.PortalNavButtonSizePx)
                        headerAction = PortalHeaderAction.Back;
                    btnX += DirectCompositionHost.PortalNavButtonSizePx;
                }
                if (headerAction == PortalHeaderAction.None &&
                    !string.Equals(hp.EffectivePath, hp.RootPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (lx >= btnX && lx <= btnX + DirectCompositionHost.PortalNavButtonSizePx)
                        headerAction = PortalHeaderAction.Home;
                }
                if (headerAction == PortalHeaderAction.None && lx >= cw - 64f && lx <= cw - 38f)
                {
                    headerAction = PortalHeaderAction.CycleViewMode;
                }
            }

            if (onHeader && headerAction == PortalHeaderAction.None && c is TabStack ts && ts.Tabs.Count > 0)
            {
                bool activeIsPortal = activeLeaf is FolderPortal;
                bool canBack = activeLeaf is FolderPortal p1 && p1.NavBackStack.Count > 0;
                bool canHome = activeLeaf is FolderPortal p2 && !string.Equals(p2.EffectivePath, p2.RootPath, StringComparison.OrdinalIgnoreCase);
                var (startX, tabW) = DirectCompositionHost.ComputeTabStripMetrics(cw, ts.Tabs.Count, activeIsPortal, canBack, canHome);
                float curX = startX;
                for (int ti = 0; ti < ts.Tabs.Count; ti++)
                {
                    if (lx >= curX && lx <= curX + tabW && ly >= 4f && ly <= DirectCompositionHost.HeaderHeightPx - 3f)
                    {
                        hitTabIndex = ti;
                        break;
                    }
                    curX += tabW + DirectCompositionHost.TabGapPx;
                }
            }

            string? hitPath = null;
            bool hitIsFolder = false;
            var scrollbarHit = ScrollbarHitZone.None;
            ContainerScrollMetrics scrollMetrics = default;

            if (!c.IsRolledUp && !onHeader)
            {
                if (activeLeaf is HedgeGroup hedge)
                {
                    scrollMetrics = ContainerScrollCalculator.Compute(hedge.Items.Count, isListView: false, cw, ch, hedge.ScrollOffsetDip);
                    if (!onResizeCorner)
                        scrollbarHit = ContainerScrollCalculator.HitTestScrollbar(lx, ly, cw, scrollMetrics);

                    if (scrollbarHit == ScrollbarHitZone.None)
                    {
                        int cols = Math.Max(1, (int)((cw - DirectCompositionHost.GridPaddingPx * 2) / DirectCompositionHost.ItemCellWidthPx));
                        float relX = lx - DirectCompositionHost.GridPaddingPx;
                        float relY = ly - DirectCompositionHost.HeaderHeightPx - DirectCompositionHost.GridPaddingPx + hedge.ScrollOffsetDip;
                        if (relX >= 0 && relY >= 0)
                        {
                            int col = (int)(relX / DirectCompositionHost.ItemCellWidthPx);
                            int row = (int)(relY / DirectCompositionHost.ItemCellHeightPx);
                            if (col < cols)
                            {
                                int idx = row * cols + col;
                                if (idx >= 0 && idx < hedge.Items.Count)
                                {
                                    hitPath = hedge.Items[idx].ShellPidlOrParsingName;
                                    hitIsFolder = hedge.Items[idx].IsFolder;
                                }
                            }
                        }
                    }
                }
                else if (activeLeaf is FolderPortal portal && _portalEntries.TryGetValue(portal.Id, out var snap) && snap.Health == PortalHealthState.Online)
                {
                    var parsed = QuickSearchEngine.ParseFilterQuery(portal.LiveFilterQuery.AsSpan());
                    var visible = SortPortalEntries(snap.Entries, portal.SortOrder, portal.FoldersFirst)
                        .Where(en => QuickSearchEngine.MatchesPortalFilter(en.FileName.AsSpan(), en.Extension.AsSpan(), parsed))
                        .ToList();

                    bool isListView = portal.ViewMode != PortalViewMode.IconGrid;
                    scrollMetrics = ContainerScrollCalculator.Compute(visible.Count, isListView, cw, ch, portal.ScrollOffsetDip);
                    if (!onResizeCorner)
                        scrollbarHit = ContainerScrollCalculator.HitTestScrollbar(lx, ly, cw, scrollMetrics);

                    if (scrollbarHit == ScrollbarHitZone.None)
                    {
                        if (isListView)
                        {
                            float relY = ly - DirectCompositionHost.HeaderHeightPx - 6f + portal.ScrollOffsetDip;
                            if (relY >= 0)
                            {
                                int idx = (int)(relY / DirectCompositionHost.ListRowHeightPx);
                                if (idx >= 0 && idx < visible.Count)
                                {
                                    hitPath = visible[idx].FullPath;
                                    hitIsFolder = visible[idx].IsFolder;
                                }
                            }
                        }
                        else
                        {
                            int cols = Math.Max(1, (int)((cw - DirectCompositionHost.GridPaddingPx * 2) / DirectCompositionHost.ItemCellWidthPx));
                            float relX = lx - DirectCompositionHost.GridPaddingPx;
                            float relY = ly - DirectCompositionHost.HeaderHeightPx - DirectCompositionHost.GridPaddingPx + portal.ScrollOffsetDip;
                            if (relX >= 0 && relY >= 0)
                            {
                                int col = (int)(relX / DirectCompositionHost.ItemCellWidthPx);
                                int row = (int)(relY / DirectCompositionHost.ItemCellHeightPx);
                                if (col < cols)
                                {
                                    int idx = row * cols + col;
                                    if (idx >= 0 && idx < visible.Count)
                                    {
                                        hitPath = visible[idx].FullPath;
                                        hitIsFolder = visible[idx].IsFolder;
                                    }
                                }
                            }
                        }
                    }
                }
            }

            return new HitTestResult(c, activeLeaf, mon, onHeader, onResizeCorner, headerAction, hitTabIndex, hitPath, hitIsFolder, scrollbarHit, ly, scrollMetrics);
        }

        return null;
    }

    public void Dispose()
    {
        _wallpaper.Dispose();
        _textInput.Dispose();
        _watcher.Dispose();
    }

    private bool ResolveIsLightTheme() => ActiveProfile.ThemeMode switch
    {
        ThemeMode.Light => true,
        ThemeMode.Dark => false,
        _ => _isSystemLightTheme
    };

    private (int ScreenX, int ScreenY, int WidthPx) GetContainerHeaderScreenRect(Container container)
    {
        var monitors = _display.GetActiveMonitors();
        var primary = monitors.FirstOrDefault(m => m.IsPrimary);
        var mon = FindMonitorForKey(container.BoundsDip.MonitorKey, monitors, primary);
        double scale = mon.DpiScale > 0 ? mon.DpiScale : 1.0;
        int sx = (int)Math.Round((mon.VirtualLeftDip + container.BoundsDip.OffsetX) * scale);
        int sy = (int)Math.Round((mon.VirtualTopDip + container.BoundsDip.OffsetY) * scale);
        int w = (int)Math.Round(container.BoundsDip.Width * scale);
        return (sx, sy, Math.Max(180, w));
    }

    /// <summary>FR-007: On-demand native inline rename overlay positioned over the container header.</summary>
    private void OpenContainerRenameOverlay(Container container, LeafContainer? activeLeaf)
    {
        var (sx, sy, w) = GetContainerHeaderScreenRect(container);
        string currentTitle = container is TabStack ts && ts.ActiveTab is not null
            ? ts.ActiveTab.EffectiveTitle
            : container.Title;

        void Commit(string text)
        {
            var trimmed = text.Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                if (container is TabStack stack && stack.ActiveTab is not null)
                    stack.ActiveTab.CustomTitle = trimmed;
                else
                    container.Title = trimmed;

                if (activeLeaf is not null && ReferenceEquals(activeLeaf, container))
                    activeLeaf.Title = trimmed;

                _store.SaveWorkspace(_workspace);
                RenderNow();
            }
        }

        _textInput.Show(
            _window.Hwnd,
            sx + 6,
            sy + 3,
            Math.Max(160, w - 52),
            30,
            currentTitle,
            ResolveIsLightTheme(),
            onTextChanged: null,
            onSubmitted: Commit,
            onCancelled: RenderNow,
            onFocusLost: Commit);
    }

    /// <summary>FR-031 / FR-032: Live multi-token Portal filter bar updating in real time as you type.</summary>
    private void OpenPortalFilterBar(Container container, FolderPortal portal)
    {
        var (sx, sy, w) = GetContainerHeaderScreenRect(container);
        string originalQuery = portal.LiveFilterQuery;

        _textInput.Show(
            _window.Hwnd,
            sx + 8,
            sy + (int)DirectCompositionHost.HeaderHeightPx + 2,
            Math.Max(180, w - 16),
            30,
            originalQuery,
            ResolveIsLightTheme(),
            onTextChanged: text =>
            {
                portal.LiveFilterQuery = text;
                portal.ScrollOffsetDip = 0;
                RenderNow();
            },
            onSubmitted: text =>
            {
                portal.LiveFilterQuery = text.Trim();
                portal.ScrollOffsetDip = 0;
                _store.SaveWorkspace(_workspace);
                RenderNow();
            },
            onCancelled: () =>
            {
                portal.LiveFilterQuery = originalQuery;
                RenderNow();
            },
            onFocusLost: text =>
            {
                portal.LiveFilterQuery = text.Trim();
                _store.SaveWorkspace(_workspace);
                RenderNow();
            });
    }

    /// <summary>FR-037..FR-041: Privacy-aware Global Quick Search overlay across all Hedges &amp; Portals.</summary>
    public void OpenGlobalQuickSearch()
    {
        if (_display.IsFullScreenGameOrPresentationActive())
            return;

        RebuildSearchIndex();

        var monitors = _display.GetActiveMonitors();
        var primary = monitors.FirstOrDefault(m => m.IsPrimary);
        double scale = primary.DpiScale > 0 ? primary.DpiScale : 1.0;

        int boxWidthPx = (int)Math.Round(520 * scale);
        int boxHeightPx = (int)Math.Round(38 * scale);
        int screenLeft = (int)Math.Round((primary.VirtualLeftDip + primary.WorkWidthDip * 0.5) * scale) - boxWidthPx / 2;
        int screenTop = (int)Math.Round((primary.VirtualTopDip + Math.Min(140, primary.WorkHeightDip * 0.16)) * scale);

        _quickSearchHostLeft = screenLeft - _window.VirtualLeftPx;
        _quickSearchHostTop = (screenTop + boxHeightPx + 6) - _window.VirtualTopPx;
        _quickSearchWidthPx = boxWidthPx;
        _quickSearchQuery = string.Empty;
        _quickSearchSelectedIndex = 0;
        _quickSearchHits = [];
        _isQuickSearchOpen = true;

        _window.SetPeekElevated(true);
        RenderNow();

        _textInput.Show(
            _window.Hwnd,
            screenLeft,
            screenTop,
            boxWidthPx,
            boxHeightPx,
            string.Empty,
            ResolveIsLightTheme(),
            onTextChanged: query =>
            {
                _quickSearchQuery = query;
                _quickSearchHits = _searchEngine.SearchGlobal(query, suppressPrivacyMasked: true, maxResults: 8);
                _quickSearchSelectedIndex = 0;
                RenderNow();
            },
            onSubmitted: _ =>
            {
                var selected = _quickSearchSelectedIndex >= 0 && _quickSearchSelectedIndex < _quickSearchHits.Count
                    ? _quickSearchHits[_quickSearchSelectedIndex]
                    : null;
                CloseGlobalQuickSearch();
                if (selected is not null)
                {
                    _searchEngine.RecordLaunch(selected.Entry.ItemId);
                    DesktopShellService.LaunchItem(selected.Entry.FullPath);
                }
            },
            onCancelled: CloseGlobalQuickSearch,
            onFocusLost: _ => CloseGlobalQuickSearch(),
            onNavigateDelta: delta =>
            {
                if (_quickSearchHits.Count == 0) return;
                _quickSearchSelectedIndex = ((_quickSearchSelectedIndex + delta) % _quickSearchHits.Count + _quickSearchHits.Count) % _quickSearchHits.Count;
                RenderNow();
            });
    }

    private void CloseGlobalQuickSearch()
    {
        if (!_isQuickSearchOpen) return;
        _isQuickSearchOpen = false;
        _quickSearchHits = [];
        if (!_stateMachine.IsPeeking)
            _window.SetPeekElevated(false);
        RenderNow();
    }

    private void RebuildSearchIndex()
    {
        var env = new EnvironmentRenderContext(
            IsWindowsHighContrast: _display.IsHighContrastActive(),
            IsDesktopFocused: true,
            IsAdaptiveFadeEnabled: ActiveProfile.AdaptiveFade.Enabled,
            PrivacyPolicy: _workspace.PrivacyPolicy);

        var entries = new List<SearchIndexEntry>();
        foreach (var page in ActiveLayout.Pages)
        {
            foreach (var container in page.Containers)
                IndexContainerForSearch(container, page.Id, env, entries);
        }
        foreach (var pinned in ActiveLayout.PinnedContainers)
            IndexContainerForSearch(pinned, null, env, entries);

        _searchEngine.ReplaceIndex(entries);
    }

    private void IndexContainerForSearch(Container container, Guid? pageId, in EnvironmentRenderContext env, List<SearchIndexEntry> target)
    {
        if (container is TabStack stack)
        {
            foreach (var tab in stack.Tabs)
            {
                var eff = _stateMachine.ResolveContainer(
                    new ContainerRuntimeFlags(container.IsRolledUp, false, false, container.ExcludeFromQuickHide, container.IncludeInPeek, container.PrivacyOverride, tab.PrivacyOverride),
                    env);
                IndexLeafForSearch(tab.Content, pageId, container.Id, tab.TabId, tab.EffectiveTitle, eff.IsAnyPrivacyMaskActive, target);
            }
        }
        else if (container is LeafContainer leaf)
        {
            var eff = _stateMachine.ResolveContainer(
                new ContainerRuntimeFlags(container.IsRolledUp, false, false, container.ExcludeFromQuickHide, container.IncludeInPeek, container.PrivacyOverride),
                env);
            IndexLeafForSearch(leaf, pageId, container.Id, null, container.Title, eff.IsAnyPrivacyMaskActive, target);
        }
    }

    private void IndexLeafForSearch(LeafContainer leaf, Guid? pageId, Guid containerId, Guid? tabId, string title, bool isMasked, List<SearchIndexEntry> target)
    {
        if (leaf is HedgeGroup hedge)
        {
            foreach (var item in hedge.Items)
            {
                target.Add(new SearchIndexEntry(
                    item.ShellPidlOrParsingName,
                    item.DisplayName,
                    item.ShellPidlOrParsingName,
                    item.IsFolder ? string.Empty : Path.GetExtension(item.ShellPidlOrParsingName),
                    pageId,
                    containerId,
                    tabId,
                    $"Hedge: {title}",
                    IsCloudPlaceholder: false,
                    IsPrivacyMasked: isMasked));
            }
        }
        else if (leaf is FolderPortal portal && _portalEntries.TryGetValue(portal.Id, out var snap) && snap.Health == PortalHealthState.Online)
        {
            foreach (var en in snap.Entries)
            {
                target.Add(new SearchIndexEntry(
                    en.FullPath,
                    en.DisplayName,
                    en.FullPath,
                    en.Extension,
                    pageId,
                    containerId,
                    tabId,
                    $"Portal: {title}",
                    IsCloudPlaceholder: en.IsCloudPlaceholder,
                    IsPrivacyMasked: isMasked));
            }
        }
    }
}
