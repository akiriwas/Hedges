# 05 — Conceptual Domain Model & State Machines

This document captures the **implementation-agnostic** conceptual domain entities, orthogonal container visibility/interaction state machine (with explicit history-preserving transitions and precedence rules), and safe auto-organization rule evaluation pipeline. These models bridge Phase 0 (Requirements) and Phase 1 (Windows Architecture & Technical Design).

---

## 1. Core Domain Entity Model

Key structural guarantees baked into this model:
- **Polymorphic `Container` → `LeafContainer` hierarchy**: `TabStack` aggregates `2..*` `LeafContainer` instances (`HedgeGroup`, `FolderPortal`, and post-v1 `FutureWidgetContainer`), making recursive `TabStack`-inside-`TabStack` structurally impossible (`FR-014`, `NFR-030`).
- **First-class ungrouped desktop items & Shell PIDL identity**: `DesktopItemRef` lives both inside `HedgeGroup` and in `Layout.ungroupedItems` (with native `(x, y)` coordinates, Shell PIDL/parsing-name identity for virtual Shell objects like Recycle Bin / `This PC`, and per-icon exclusion flags).
- **Layout-owned pinned containers**: `Layout.pinnedContainers` owns containers pinned across all pages (`FR-090`) so deleting any `DesktopPage` (`FR-093`) never causes an ownership conflict.
- **Explicit `TabEntry` & `StyleOverride` types**: Per-tab accent colors, per-tab privacy overrides, and per-property style reset (`FR-018`, `FR-047`, `FR-076`) are cleanly represented.

```mermaid
classDiagram
    class Workspace {
        +UUID id
        +String activeLayoutId
        +String activeStyleProfileId
        +Boolean isPaused
        +Boolean isQuickHidden
        +Boolean launchAtSignIn
        +ClickOpenMode clickOpenMode
        +ExplorerDesktopFlags savedExplorerFlags
        +String[] globalRuleExclusionPatterns
    }

    class DisplaySetup {
        +String topologyHash
        +String name
        +MonitorHardwareInfo[] monitors
        +String mappedLayoutId
        +TopologyAction onConnectAction
        +ResolutionScalingMode scalingStrategy
        +Int debounceMs
    }

    class VirtualDesktopBinding {
        +GUID windowsVirtualDesktopId
        +BindingTargetType targetType
        +String targetLayoutOrPageId
    }

    class Layout {
        +UUID id
        +String name
        +String linkedStyleProfileId
        +UUID activePageId
        +Int autoReturnPageIdleSec
        +DesktopPage[] pages
        +Container[] pinnedContainers
        +DesktopItemRef[] ungroupedItems
    }

    class LayoutSnapshot {
        +UUID id
        +String label
        +DateTime capturedAt
        +SnapshotSource source
        +String topologyHash
        +Layout layoutCopy
        +NativeIconCoord[] nativeDesktopCoords
        +MonitorDpiSnapshot[] captureMonitorDpis
    }

    class StyleProfile {
        +UUID id
        +String name
        +ThemeMode themeMode
        +BackdropMaterial material
        +Float materialStrength
        +Int cornerRadiusPx
        +Color backgroundColor
        +Color headerColor
        +Color borderColor
        +Int borderWidthPx
        +Float opacity
        +BackgroundImageConfig backgroundImage
        +TitleVisibility titleVisibility
        +ScrollbarMode scrollbarMode
        +TabStyle defaultTabStyle
        +Boolean tabAccentColorsEnabled
        +AdaptiveFadeConfig adaptiveFade
        +IconTintConfig iconTint
        +TypographyConfig typography
        +Boolean hideCloudBadges
        +Boolean hideShortcutArrows
    }

    class StyleOverride {
        +ThemeMode? themeMode
        +BackdropMaterial? material
        +Float? materialStrength
        +Int? cornerRadiusPx
        +Color? backgroundColor
        +Color? headerColor
        +Color? borderColor
        +Int? borderWidthPx
        +Float? opacity
        +BackgroundImageConfig? backgroundImage
        +TitleVisibility? titleVisibility
        +IconTintConfig? iconTint
        +TypographyConfig? typography
        +resetAll()
    }

    class DesktopPage {
        +UUID id
        +String name
        +Int orderIndex
        +Container[] containers
    }

    class Container {
        <<abstract>>
        +UUID id
        +String title
        +MonitorRect boundsDip
        +Boolean isLocked
        +Boolean isRolledUp
        +Boolean excludeFromQuickHide
        +Boolean includeInPeek
        +HeaderPlacement headerPlacement
        +PrivacyOverride privacyOverride
        +StyleOverride styleOverride
    }

    class LeafContainer {
        <<abstract>>
        +Int scrollOffsetDip
    }

    class HedgeGroup {
        +SortOrder sortOrder
        +Boolean foldersFirst
        +DesktopItemRef[] items
    }

    class FolderPortal {
        +String rootPath
        +String currentPath
        +String[] navBackStack
        +String[] navForwardStack
        +String liveFilterQuery
        +Boolean recursiveFilter
        +PortalViewMode viewMode
        +SortOrder sortOrder
        +Boolean foldersFirst
        +Boolean inheritParentViewState
        +Boolean openSubfoldersInExplorer
        +Boolean showHiddenFiles
        +Boolean showSystemFiles
        +PortalHealthState healthState
    }

    class TabStack {
        +TabStyle tabStyle
        +Int activeTabIndex
        +TabEntry[] tabs
    }

    class TabEntry {
        +UUID tabId
        +String customTitle
        +Color accentColor
        +PrivacyOverride privacyOverride
        +LeafContainer content
    }

    class FutureWidgetContainer {
        <<backlog>>
        +String widgetTypeId
        +JSON widgetPayload
    }

    class DesktopItemRef {
        +String shellPidlOrParsingName
        +Boolean isVirtualShellObject
        +PointDip nativeCoord
        +Int manualSlotIndex
        +Boolean excludeFromRules
        +Boolean excludeFromQuickHide
    }

    class SortRule {
        +UUID id
        +Int priorityOrder
        +Boolean enabled
        +RuleCriteria criteria
        +UUID targetHedgeId
        +Boolean autoCreateTarget
    }

    class PrivacyPolicy {
        +Boolean enabled
        +Boolean maskFileNames
        +Boolean maskIconImages
        +Boolean maskContainerTitles
        +MaskVisualStyle maskStyle
        +RevealTrigger revealTrigger
        +Boolean strictLockActive
        +Boolean unmaskDuringPeek
    }

    Workspace "1" *-- "*" Layout
    Workspace "1" *-- "*" StyleProfile
    Workspace "1" *-- "*" DisplaySetup
    Workspace "1" *-- "*" LayoutSnapshot
    Workspace "1" *-- "*" SortRule
    Workspace "1" *-- "*" VirtualDesktopBinding
    Workspace "1" *-- "1" PrivacyPolicy
    Layout "1" *-- "1..*" DesktopPage
    Layout "1" *-- "*" Container : pinnedContainers
    Layout "1" *-- "*" DesktopItemRef : ungroupedItems
    Layout "*" --> "0..1" StyleProfile : linkedStyle
    DisplaySetup "*" --> "0..1" Layout : applies
    DesktopPage "1" *-- "*" Container
    Container <|-- LeafContainer
    Container <|-- TabStack
    LeafContainer <|-- HedgeGroup
    LeafContainer <|-- FolderPortal
    LeafContainer <|.. FutureWidgetContainer : "Post-v1 Extension"
    HedgeGroup "1" *-- "*" DesktopItemRef
    TabStack "1" *-- "2..*" TabEntry
    TabEntry "1" *-- "1" LeafContainer
    Container "1" *-- "0..1" StyleOverride
```

### 1.1 `DisplaySetup` vs. `VirtualDesktopBinding` Precedence
- Each `VirtualDesktopBinding` maps to **either** a `Layout` or a `DesktopPage` (`BindingTargetType`), never both simultaneously.
- When a hardware monitor topology change occurs (dock/undock), `DisplaySetup` resolves first (after the ~1.5–2 s debounce window) to ensure all coordinates fit the physical monitors; if the active Windows Virtual Desktop has a compatible binding for that topology, it is applied on top.

---

## 2. Container Visibility & Interaction State Machine

Container state is modeled cleanly across **three orthogonal dimensions** so combined states (such as *Rolled-Up + Adaptive Fade Idle*, *Peeking over Quick-Hide*, or *Privacy-Masked during Peek*) never contradict or lose prior state:

1. **Workspace Layer State** (history-preserving across `Peek` and `Pause`).
2. **Per-Container Collapse State** (`Expanded` vs. `RolledUp`) — orthogonal to Adaptive Fade Idle!
3. **Per-Container Idle/Wake State** (`Awake` vs. `AdaptiveFadeIdle`) — preserved even while `RolledUp`!

```mermaid
stateDiagram-v2
    state "1. Workspace Layer (History-Preserving)" as WSLayer {
        [*] --> DesktopVisible
        DesktopVisible --> QuickHidden : Quick-Hide ON
        QuickHidden --> DesktopVisible : Quick-Hide OFF

        DesktopVisible --> PeekingOverVisible : Peek Trigger
        PeekingOverVisible --> DesktopVisible : Dismiss Peek

        QuickHidden --> PeekingOverQuickHidden : Peek Trigger (Temporary Reveal)
        PeekingOverQuickHidden --> QuickHidden : Dismiss Peek (Preserves Quick-Hide)

        DesktopVisible --> PausedFromVisible : Pause Hedges ON
        PausedFromVisible --> DesktopVisible : Resume Hedges

        QuickHidden --> PausedFromQuickHidden : Pause Hedges ON
        PausedFromQuickHidden --> QuickHidden : Resume Hedges (Preserves Quick-Hide)

        PeekingOverVisible --> PausedFromVisible : Pause Hedges ON
        PeekingOverQuickHidden --> PausedFromQuickHidden : Pause Hedges ON
    }

    state "2. Per-Container Collapse (Orthogonal)" as CollapseLayer {
        [*] --> Expanded
        Expanded --> RolledUp : Double-click header / Collapse
        RolledUp --> Expanded : Click or Hover-Dwell >= delay
    }

    state "3. Per-Container Adaptive Fade Idle (Orthogonal)" as IdleLayer {
        [*] --> Awake
        Awake --> AdaptiveFadeIdle : Idle timeout (Adaptive Fade ON)
        AdaptiveFadeIdle --> Awake : Hover / Focus
    }
```

### 2.1 Deterministic Interaction Precedence Matrix

**Privacy Mode** and **Windows High Contrast** act as orthogonal rendering overlays. When multiple states are active simultaneously, Hedges enforces this strict top-down precedence (highest priority first):

| Priority | Mode / Policy | Deterministic Interaction Rule |
| :---: | :--- | :--- |
| **1 (Highest)** | **Paused Mode** (`FR-115`) | Suspends the Unified Desktop Canvas and restores native Windows Explorer desktop icon visibility; remembers underlying `QuickHidden` state upon Resume. |
| **2** | **Windows High Contrast** (`NFR-026`) | Overrides Mica, Adaptive Fade, custom background images, and Icon Tint with accessible OS High Contrast palette. |
| **3** | **Strict Privacy Lock** (`FR-046`, `FR-049`) | Keeps masked names, icons, titles, tooltips, and UIA names redacted across `DesktopVisible`, `RolledUp`, `Peeking`, and `Global Quick Search` until explicitly unlocked. |
| **4** | **Auto-Privacy Masking** (`FR-044`, `FR-045`, `FR-049`) | Masks content when an app window has focus. **Safe-by-default on Peek**: triggering Peek keeps content masked unless the user explicitly opted into *"Unmask during Peek"* (`PrivacyPolicy.unmaskDuringPeek`). |
| **5** | **Peek Overlay** (`FR-050`–`FR-055`) | Temporarily elevates Peek-enabled containers above open apps—even when `QuickHidden` is active underneath—and restores the exact prior layer (`DesktopVisible` or `QuickHidden`) on dismiss. Preserves per-container `RolledUp` state unless expanded while peeking. |
| **6** | **Quick-Hide** (`FR-083`–`FR-085`) | Hides all non-excluded containers and ungrouped desktop items on the desktop layer while preserving their prior `RolledUp` states and coordinates. |
| **7** | **Roll-Up** (`FR-080`–`FR-082`) | Collapses container body to header bar; remains orthogonal to `AdaptiveFadeIdle` and `Privacy` title masking. |
| **8 (Lowest)** | **Adaptive Fade Idle Fade** (`FR-056`–`FR-058`) | Applies resting transparency/blending to unfocused, unhovered containers (both `Expanded` and `RolledUp`). |

---

## 3. Auto-Organization Rule Evaluation Pipeline

Incoming file-system events on `FOLDERID_Desktop` (and `FOLDERID_PublicDesktop`) pass through a guarded, debounced evaluation pipeline that protects manual placements, `F2` renames inside existing Hedges, Office/editor atomic safe-saves, and cloud-only placeholder files (`NFR-031`).

```mermaid
flowchart TD
    EVT["File System Event (Create / Rename on Desktop)"] --> DEBOUNCE["Debounce & Finalize Check (Ignore .tmp / .crdownload / active locks / no cloud hydration)"]
    DEBOUNCE --> SAFESAVE{"Correlates with Atomic Safe-Save or F2 Rename of Existing Hedge Item?"}
    SAFESAVE -- Yes --> KEEP["Update DesktopItemRef in Existing Hedge (Do Not Re-Route)"]
    SAFESAVE -- No --> USERDRAG{"Was item manually dragged by user?"}
    USERDRAG -- Yes --> SKIP1["Respect User Placement (Do Not Override)"]
    USERDRAG -- No --> EXCL{"Matches Item, Virtual Object, or Pattern Exclusion?"}
    EXCL -- Yes --> SKIP2["Leave Item Ungrouped on Desktop"]
    EXCL -- No --> LOOP["Evaluate Enabled Rules Top-to-Bottom (First-Match-Wins, Bounded Regex)"]

    LOOP --> MATCH{"First Rule Matching Extension / Category / Pattern?"}
    MATCH -- No --> UNGROUPED["Leave Ungrouped (or Catch-All Rule if Configured)"]
    MATCH -- Yes --> TARGET{"Does Target Hedge Exist?"}

    TARGET -- Yes --> ROUTE["Assign Logical DesktopItemRef to Target Hedge"]
    TARGET -- No --> AUTOCREATE{"Auto-Create Target Enabled?"}
    AUTOCREATE -- Yes --> SPAWN["Create Target Hedge on Active/Primary Page"] --> ROUTE
    AUTOCREATE -- No --> UNGROUPED

    ROUTE --> SORT["Apply Target Hedge Sort Order & Persist Atomically"]
```

---

## 4. Handoff Readiness for Phase 1 (Architecture & Technical Design)

With Phase 0 hardened by independent review, Phase 1 (System Architecture & Windows Technical Design) will evaluate and specify:
1. **Technology Stack Selection**: Given our strict lightweight budgets (`NFR-001` ≤ 25 MB binary, `NFR-002` ≤ 60 MB idle RAM across 6 containers, `NFR-020` native x64 + ARM64), Phase 1 should prioritize lightweight native Win32 + DirectComposition/Direct2D stacks (e.g., **C++20/WinRT** or **Rust + `windows-rs`**) over heavier managed/self-contained UI frameworks (such as WinUI 3 / Windows App SDK or Electron) that risk breaching the footprint NFRs.
2. **Unified Desktop Canvas & Shell Hosting Strategy**: Safe parenting across both Windows 10 and Windows 11 24H2's refactored `Progman`/`WorkerW` hierarchy, `FOLDERID_Desktop`/`PublicDesktop` + Shell PIDL enumeration, native Win32 `IContextMenu`/`IFileOperation` hosting, cloud placeholder guards (`NFR-031`), and ≤ 2 s `explorer.exe` crash recovery (`NFR-009`).
3. **Rendering & Privacy Compositing Pipeline**: Wallpaper-sampled DirectComposition Mica emulation (so unfocused containers retain translucent Mica + arbitrary corner radius + strength sliders), capture-safe Privacy Mode rendering, Adaptive Fade/Icon Tint shaders, and registry-free cloud badge/shortcut-arrow suppression.
4. **Local IPC & CLI Bridge**: Current-user-SID-ACL'd named pipe protocol supporting `hedges.exe` automation (`FR-117`–`FR-119`).
