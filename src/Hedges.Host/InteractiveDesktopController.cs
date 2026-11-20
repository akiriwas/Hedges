using Hedges.Core.Domain;
using Hedges.Core.Geometry;
using Hedges.Core.Persistence;
using Hedges.Core.Rules;
using Hedges.Core.StateMachine;
using Hedges.Platform.Win32.Desktop;
using Hedges.Platform.Win32.Display;
using Hedges.Platform.Win32.Input;
using Hedges.Platform.Win32.Shell;
using Hedges.Rendering.DComp;

namespace Hedges.Host;

/// <summary>
/// Interactive Tier 1 MVP Desktop Controller bridging Hedges.Core (Workspace, StateMachine, GeometrySolver),
/// DesktopHostWindow pointer/tray events, DesktopShellService (real icons &amp; launch), and DirectCompositionHost.
/// </summary>
internal sealed class InteractiveDesktopController
{
    private const int ResizeEdgeGripPx = 10;

    private enum DragMode { None, MoveContainer, ResizeContainer, DragItem, RightDragCreateHedge }

    private readonly Workspace _workspace;
    private readonly DesktopStateMachine _stateMachine;
    private readonly AtomicFileStore _store;
    private readonly DesktopHostWindow _window;
    private readonly DirectCompositionHost _dcomp;
    private readonly DisplayTopologyService _display;
    private readonly TrayIconService _tray;
    private readonly Action<string> _log;

    private readonly Dictionary<string, ExtractedIconBgra?> _iconCache = new(StringComparer.OrdinalIgnoreCase);

    private DragMode _dragMode;
    private Guid? _activeContainerId;
    private string? _selectedItemKey;
    private string? _hoveredItemKey;
    private string? _draggedItemKey;
    private Guid? _dropTargetContainerId;
    private int _dragStartX, _dragStartY;
    private MonitorRectDip _dragStartRect;
    private RubberBandRect? _rubberBand;
    private bool _isSystemLightTheme;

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

        if (page.Containers.Count == 0)
        {
            var monitors = _display.GetActiveMonitors();
            var primary = monitors.FirstOrDefault(m => m.IsPrimary);
            string monKey = string.IsNullOrEmpty(primary.MonitorKey) ? "primary" : primary.MonitorKey;

            // T1 Onboarding starter Hedges (FR-111) using lightweight built-in classifier.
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

        PreloadIcons(liveItems);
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
            IsChameleonEnabled: profile.Chameleon.Enabled,
            PrivacyPolicy: _workspace.PrivacyPolicy);

        var rendered = new List<RenderedContainerModel>();
        foreach (var container in ActiveLayout.ActivePage.Containers.Concat(ActiveLayout.PinnedContainers))
        {
            var flags = new ContainerRuntimeFlags(
                IsRolledUp: container.IsRolledUp,
                IsChameleonIdle: false,
                IsHovered: false,
                IsExcludedFromQuickHide: container.ExcludeFromQuickHide,
                IsIncludedInPeek: container.IncludeInPeek,
                ContainerPrivacyOverride: container.PrivacyOverride);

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
            if (container is HedgeGroup hedge)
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

            rendered.Add(new RenderedContainerModel(
                container.Id,
                container.Title,
                hostX,
                hostY,
                widthPx,
                heightPx,
                CornerRadius: container.StyleOverride?.CornerRadiusPx ?? profile.CornerRadiusPx,
                IsRolledUp: container.IsRolledUp,
                IsLocked: container.IsLocked,
                IsDropTarget: _dropTargetContainerId == container.Id,
                IsPrivacyMasked: eff.IsAnyPrivacyMaskActive,
                ScrollOffsetPx: scrollOffset,
                Items: items));
        }

        _dcomp.RenderScene(new SceneRenderModel(isLight, highContrast, rendered, _rubberBand));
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
        _window.TrayRightClick += OnTrayMenu;
        _window.TrayLeftClick += OnTrayMenu;
        _window.ExplorerRestarted += () => { _tray.ReinstallAfterExplorerRestart(); RenderNow(); };
        _window.SystemThemeChanged += () => { _isSystemLightTheme = DesktopShellService.IsSystemLightTheme(); RenderNow(); };
    }

    private void OnLeftDown(DesktopPointerInfo e)
    {
        var hit = HitTest(e.X, e.Y);
        if (hit is null)
        {
            _selectedItemKey = null;
            RenderNow();
            return;
        }

        var (container, mon, onHeader, onResizeCorner, item) = hit.Value;

        if (item is not null)
        {
            _selectedItemKey = item.ShellPidlOrParsingName;
            _dragMode = DragMode.DragItem;
            _activeContainerId = container.Id;
            _draggedItemKey = item.ShellPidlOrParsingName;
            _dragStartX = e.X;
            _dragStartY = e.Y;
            _window.CapturePointer();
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
            _dragMode = DragMode.MoveContainer;
            _activeContainerId = container.Id;
            _dragStartX = e.X;
            _dragStartY = e.Y;
            _dragStartRect = container.BoundsDip;
            _window.CapturePointer();
        }
    }

    private void OnPointerMove(DesktopPointerInfo e)
    {
        if (_dragMode == DragMode.None)
        {
            var hit = HitTest(e.X, e.Y);
            string? nextHover = hit?.Item?.ShellPidlOrParsingName;
            if (!string.Equals(nextHover, _hoveredItemKey, StringComparison.OrdinalIgnoreCase))
            {
                _hoveredItemKey = nextHover;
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
                var container = FindContainer(_activeContainerId.Value);
                if (container is null) break;
                var mon = FindMonitorForKey(_dragStartRect.MonitorKey, monitors, primary);
                double scale = mon.DpiScale > 0 ? mon.DpiScale : 1.0;

                double dxDip = (e.X - _dragStartX) / scale;
                double dyDip = (e.Y - _dragStartY) / scale;
                var candidate = _dragStartRect with { OffsetX = _dragStartRect.OffsetX + dxDip, OffsetY = _dragStartRect.OffsetY + dyDip };

                var peers = ActiveLayout.ActivePage.Containers
                    .Where(c => c.Id != container.Id)
                    .Select(c => c.BoundsDip)
                    .ToArray();

                container.BoundsDip = LayoutGeometrySolver.SnapContainer(candidate, mon, peers, new SnapOptions(), bypassSnap: e.AltHeld);
                RenderNow();
                break;
            }
            case DragMode.ResizeContainer when _activeContainerId.HasValue:
            {
                var container = FindContainer(_activeContainerId.Value);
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
                Guid? nextTarget = (over is not null && over.Value.Container.Id != _activeContainerId && over.Value.Container is HedgeGroup)
                    ? over.Value.Container.Id
                    : null;
                if (nextTarget != _dropTargetContainerId)
                {
                    _dropTargetContainerId = nextTarget;
                    RenderNow();
                }
                break;
            }
            case DragMode.RightDragCreateHedge:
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
            // FR-083: Double-click empty desktop toggles Quick-Hide!
            _stateMachine.ToggleQuickHide();
            _workspace.IsQuickHidden = _stateMachine.IsUnderlyingQuickHidden;
            _store.SaveWorkspace(_workspace);
            RenderNow();
            return;
        }

        var (container, _, onHeader, _, item) = hit.Value;
        if (item is not null)
        {
            // Launch file/app/folder natively via ShellExecuteW!
            DesktopShellService.LaunchItem(item.ShellPidlOrParsingName);
            return;
        }

        if (onHeader)
        {
            // FR-080: Double-click container header toggles Roll-Up!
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
            // FR-001: Start right-drag rubber-band to create a new Hedge!
            _dragMode = DragMode.RightDragCreateHedge;
            _dragStartX = e.X;
            _dragStartY = e.Y;
            _rubberBand = new RubberBandRect(e.X, e.Y, 0, 0);
            _window.CapturePointer();
            return;
        }

        ShowContainerContextMenu(hit.Value.Container);
    }

    private void OnRightUp(DesktopPointerInfo e)
    {
        if (_dragMode != DragMode.RightDragCreateHedge) return;
        DesktopHostWindow.ReleasePointer();

        var rb = _rubberBand;
        _rubberBand = null;
        _dragMode = DragMode.None;

        if (rb is { Width: >= 24, Height: >= 24 })
        {
            var choice = TrayIconService.ShowPopupMenuAtCursor(_window.Hwnd, [(1, "Create Hedge Here")]);
            if (choice == 1)
            {
                CreateHedgeFromHostRect(rb.Value);
            }
        }

        RenderNow();
    }

    private void OnMouseWheel(int x, int y, int delta)
    {
        var hit = HitTest(x, y);
        if (hit?.Container is HedgeGroup hedge && !hedge.IsRolledUp)
        {
            int step = delta > 0 ? -48 : 48;
            hedge.ScrollOffsetDip = Math.Max(0, hedge.ScrollOffsetDip + step);
            RenderNow();
        }
    }

    private void OnTrayMenu()
    {
        var cmd = TrayIconService.ShowContextMenu(_window.Hwnd, _stateMachine.IsUnderlyingQuickHidden, _stateMachine.IsPaused);
        if (cmd is null) return;

        switch (cmd.Value)
        {
            case TrayCommandId.ToggleQuickHide:
                _stateMachine.ToggleQuickHide();
                _workspace.IsQuickHidden = _stateMachine.IsUnderlyingQuickHidden;
                _store.SaveWorkspace(_workspace);
                RenderNow();
                break;

            case TrayCommandId.TogglePause:
                if (_stateMachine.IsPaused)
                {
                    _stateMachine.Resume();
                    _window.SetNativeDesktopIconsHidden(true);
                    _window.SetHostVisible(true);
                }
                else
                {
                    _stateMachine.Pause();
                    _window.SetHostVisible(false);
                    _window.SetNativeDesktopIconsHidden(false);
                }
                _workspace.IsPaused = _stateMachine.IsPaused;
                RenderNow();
                break;

            case TrayCommandId.CreateNewHedge:
                CreateEmptyHedgeOnPrimary();
                break;

            case TrayCommandId.GatherOffScreen:
                GatherAllOffScreen();
                break;

            case TrayCommandId.RefreshDesktopItems:
                SyncLiveDesktopItemsIntoExistingHedges(DesktopShellService.EnumerateDesktopItems());
                PreloadIcons(DesktopShellService.EnumerateDesktopItems());
                RenderNow();
                break;

            case TrayCommandId.ExitHedges:
                _store.SaveWorkspace(_workspace);
                _window.SetNativeDesktopIconsHidden(false);
                DesktopHostWindow.RequestQuit();
                break;
        }
    }

    private void ShowContainerContextMenu(Container container)
    {
        var choice = TrayIconService.ShowPopupMenuAtCursor(_window.Hwnd, [
            (1, container.IsRolledUp ? "Expand Hedge" : "Roll Up Hedge"),
            (2, container.IsLocked ? "Unlock Position & Size" : "Lock Position & Size"),
            (3, "Sort Items by Name (A-Z)"),
            (0, string.Empty),
            (4, "Delete Hedge (Keep Files Safe)")
        ]);

        switch (choice)
        {
            case 1:
                container.IsRolledUp = !container.IsRolledUp;
                break;
            case 2:
                container.IsLocked = !container.IsLocked;
                break;
            case 3 when container is HedgeGroup h:
                h.SortOrder = SortOrder.NameAsc;
                h.Items = h.Items.OrderBy(i => !i.IsFolder).ThenBy(i => i.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
                break;
            case 4:
                ActiveLayout.ActivePage.Containers.Remove(container);
                ActiveLayout.PinnedContainers.Remove(container);
                break;
            default:
                return;
        }

        _store.SaveWorkspace(_workspace);
        RenderNow();
    }

    private void CreateHedgeFromHostRect(RubberBandRect rb)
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

        ActiveLayout.ActivePage.Containers.Add(new HedgeGroup
        {
            Title = $"Hedge {ActiveLayout.ActivePage.Containers.Count + 1}",
            BoundsDip = LayoutGeometrySolver.ClampInsideMonitor(rect, owner)
        });
        _store.SaveWorkspace(_workspace);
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
        if (FindContainer(sourceId) is not HedgeGroup src || FindContainer(targetId) is not HedgeGroup dst)
            return;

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

        foreach (var h in ActiveLayout.EnumerateAllContainers().OfType<HedgeGroup>())
        {
            h.Items.RemoveAll(i => !i.IsVirtualShellObject && !liveSet.Contains(i.ShellPidlOrParsingName));
            foreach (var item in h.Items) tracked.Add(item.ShellPidlOrParsingName);
        }

        var firstHedge = ActiveLayout.ActivePage.Containers.OfType<HedgeGroup>().FirstOrDefault();
        if (firstHedge is not null)
        {
            foreach (var item in liveItems)
            {
                if (tracked.Add(item.ShellPidlOrParsingName))
                    firstHedge.Items.Add(item);
            }
        }
    }

    private void PreloadIcons(IEnumerable<DesktopItemRef> items)
    {
        foreach (var item in items)
        {
            if (_iconCache.ContainsKey(item.ShellPidlOrParsingName)) continue;
            _iconCache[item.ShellPidlOrParsingName] =
                DesktopShellService.ExtractIconBgra(item.ShellPidlOrParsingName, item.IsFolder, ActiveProfile.HideCloudBadges);
        }
    }

    private Container? FindContainer(Guid id) =>
        ActiveLayout.EnumerateAllContainers().FirstOrDefault(c => c.Id == id);

    private static MonitorWorkArea FindMonitorForKey(string key, IReadOnlyList<MonitorWorkArea> monitors, MonitorWorkArea primary)
    {
        var found = monitors.FirstOrDefault(m => string.Equals(m.MonitorKey, key, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(found.MonitorKey)) return found;
        return !string.IsNullOrEmpty(primary.MonitorKey) ? primary : (monitors.Count > 0 ? monitors[0] : new MonitorWorkArea("primary", 0, 0, 1920, 1040, 1.0, true));
    }

    private (Container Container, MonitorWorkArea Monitor, bool OnHeader, bool OnResizeCorner, DesktopItemRef? Item)? HitTest(int hostX, int hostY)
    {
        var monitors = _display.GetActiveMonitors();
        var primary = monitors.FirstOrDefault(m => m.IsPrimary);

        var containers = ActiveLayout.ActivePage.Containers.Concat(ActiveLayout.PinnedContainers).Reverse();
        foreach (var c in containers)
        {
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

            DesktopItemRef? hitItem = null;
            if (!c.IsRolledUp && !onHeader && c is HedgeGroup hedge)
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
                            hitItem = hedge.Items[idx];
                    }
                }
            }

            return (c, mon, onHeader, onResizeCorner, hitItem);
        }

        return null;
    }
}
