# 02 — Functional Requirements Specification

Each functional requirement is uniquely identified (`FR-001`–`FR-126`), assigned a **Release Tier** (`T1` MVP, `T2` Full Parity + Differentiators, `T3` Power-User Automation/Portability), and defined with testable **Acceptance Criteria**.

---

## Domain 1: Core Virtual Containers — Hedges (`FR-001`–`FR-013`, `FR-123`–`FR-124`)

| ID | Tier | Title | Requirement & Acceptance Criteria |
| :--- | :---: | :--- | :--- |
| **FR-001** | T1 | Right-Drag-to-Create Hedge | Users shall be able to **right-click and drag** a selection rectangle on empty desktop space and choose **Create Hedge Here** from the release menu to spawn a new virtual container at those bounds *(preserving native left-drag desktop lasso selection)*. Any ungrouped desktop icons enclosed within the dragged rectangle shall be placed inside the new Hedge automatically. |
| **FR-002** | T1 | Context-Menu Hedge Creation | Users shall be able to create a new empty Hedge via the desktop right-click context menu or the Control Center, placed in an available non-overlapping position on the active monitor. |
| **FR-003** | T1 | Move and Resize Containers | Users shall be able to move any unlocked container by dragging its header/border (or holding `Alt`+dragging any container region when the header is hidden) and resize it from any edge or corner handle, constrained to a minimum usable size of **≥ 160 × 120 DIPs** so the title and at least one item remain legible. |
| **FR-004** | T1 | Edge, Grid & Container Snapping | While moving or resizing, containers shall optionally snap to monitor work-area edges (respecting the taskbar), adjacent container edges, and a configurable alignment grid. Holding `Alt` while moving/resizing (or `Shift` if `Alt` is used to drag headerless containers) shall temporarily bypass snapping. |
| **FR-005** | T2 | Intelligent Display-Edge Margin Spacing | Containers snapped near display edges or adjacent containers shall maintain consistent, configurable visual margins *(Fences 6.20+ behavior)* so multi-container grids look evenly padded without manual pixel nudging. |
| **FR-006** | T1 | Internal Scrolling & Overflow Indicators | When a container holds more items than fit within its visible bounds, it shall display a subtle, theme-matched vertical scrollbar (appearing on hover or always, per setting) and support mouse-wheel, touchpad, and keyboard scrolling. |
| **FR-007** | T1 | Container Title Bar Renaming | Users shall be able to rename any Hedge via context menu **Rename**, `F2` when the container header is focused, or optional slow-click on the title text (distinct from double-click Roll-Up). Empty titles shall be permitted for minimalist layouts. |
| **FR-008** | T1 | Lock Container Position & Size | Users shall be able to lock individual containers—or lock all containers globally—so they cannot be accidentally moved, resized, or deleted while still allowing item interaction and drag-and-drop of files *(Fences & Portals)*. |
| **FR-009** | T1 | Drag-and-Drop Items Across Hedges & Desktop | Users shall be able to drag single or multi-selected items from the open desktop into a Hedge, between Hedges, or from a Hedge back onto the open desktop with clear visual drop-target highlighting. |
| **FR-010** | T1 | Cross-Drive Drag-and-Drop Semantics | Dragging files into or between containers shall honor native Windows Shell transfer semantics: **Move** within the same volume, **Copy** across different volumes, and modifier overrides (`Shift` = Move, `Ctrl` = Copy, `Alt` = Create Shortcut) *(Portals & Windows standard)*. |
| **FR-011** | T1 | In-Container Sorting | Each Hedge shall support independent sorting by **Name**, **Date Modified**, **Item Type**, **File Size** (ascending/descending), or **Manual/Custom** drag order, with an option to group folders before files. Virtual Shell objects (e.g., Recycle Bin, This PC) without dates/sizes shall sort deterministically at the top or bottom without errors. |
| **FR-012** | T1 | Non-Destructive Virtual Grouping & Shell PIDL Identity | Placing a desktop item inside a Hedge shall be strictly logical/visual: underlying files shall remain in their native Windows Desktop locations (`FOLDERID_Desktop`, including OneDrive Known Folder Move paths, and `FOLDERID_PublicDesktop`), and items shall be tracked by **Shell PIDL / Parsing Name** so both real files and virtual Shell namespace objects (Recycle Bin, This PC, Network, Control Panel) retain native dynamic icons and drop-target behavior (e.g., dropping a file onto Recycle Bin inside a Hedge deletes it). Modifying/deleting items located in `FOLDERID_PublicDesktop` shall delegate to Windows Shell `IFileOperation` with standard OS UAC consent rather than elevating Hedges (`NFR-017`). |
| **FR-013** | T1 | Non-Destructive Container Deletion | Deleting a Hedge container shall prompt for confirmation (unless empty) and allow the user to return all contained items safely to the ungrouped desktop **or move them into another chosen Hedge**, without deleting any underlying files or shortcuts. |
| **FR-123** | T1 | Create New Item Inside a Hedge | Right-clicking empty interior space inside a Hedge shall expose the native Windows **New → Folder / Text Document / Shortcut** menu and place newly created items directly inside that Hedge rather than spawning them ungrouped on the desktop. |
| **FR-124** | T1 | In-Container Marquee / Lasso Multi-Selection | Left-clicking and dragging across empty interior space inside a Hedge or Folder Portal shall draw a selection marquee to multi-select items cleanly without accidentally dragging the container window itself. |

---

## Domain 2: Tabbed Containers — Tab Stacks (`FR-014`–`FR-022`)

| ID | Tier | Title | Requirement & Acceptance Criteria |
| :--- | :---: | :--- | :--- |
| **FR-014** | T2 | Drag-and-Drop Stacking | Users shall be able to drag any leaf container (Hedge or Portal) onto another container's header (or drop zone) to merge them into a single **Tab Stack** occupying one screen footprint *(Fences 6/7 & Portals)*. Nested `TabStack`-inside-`TabStack` structures shall be prohibited (dragging one Tab Stack onto another merges their tabs flatly). |
| **FR-015** | T2 | Add, Rename, Reorder & Detach Tabs | Users shall be able to add a new tab (`+` button or context menu), rename tabs, reorder tabs via horizontal drag-and-drop (or via the dropdown/tab-manager menu when using *Menu-only* style), and detach any tab back into a standalone container by dragging it out of the tab strip. |
| **FR-016** | T2 | Drag-and-Drop Files onto Tab Headers | Dragging one or more files over an inactive tab header and hovering briefly (configurable, default ~400 ms) shall switch to that tab, or releasing directly onto the tab header shall route/move the dropped items into that tab's container. When using *Menu-only* style (`FR-017`), hovering a dragged file over the tab selector button shall open the tab flyout menu so items can be dropped onto any listed tab. |
| **FR-017** | T2 | Four Tab Visual Styles | Tab Stacks shall support four distinct visual tab-header styles: **Menu-only** (compact dropdown switcher), **Flat** (uniform bar with highlighted active text), **Segmented** (classic segmented tabs), and **Rounded** (modern Windows 11 pill/rounded tabs) *(Fences 6/7)*. |
| **FR-018** | T2 | Active & Custom Per-Tab Color Highlights | Users shall be able to enable/disable tab accent colors globally and assign distinct custom highlight colors to individual tabs to visually differentiate categories *(Fences 6/7)*. |
| **FR-019** | T2 | Mixed Tab Stacks (Hedges + Portals) | A single Tab Stack shall be able to combine virtual **Hedges** and live **Folder Portals** side-by-side as tabs within the same container *(Hedges synthesis of Fences & Portals)*. |
| **FR-020** | T2 | Keyboard Tab Switching | When a Tab Stack has keyboard focus, `Ctrl+Tab`, `Ctrl+Shift+Tab`, and `Ctrl+1`..`Ctrl+9` shall switch cleanly between tabs. |
| **FR-021** | T2 | Independent Per-Tab Sort & View State | Each tab in a Tab Stack shall persist its own sort order, scroll position, view mode, and (for Portal tabs) active directory path independently. |
| **FR-022** | T2 | Tab Stack Roll-Up Behavior | Rolling up a Tab Stack shall collapse the entire stack to its tabbed header bar, preserving the active tab selection upon expansion. |

---

## Domain 3: Folder Portals & Live Search/Filtering (`FR-023`–`FR-036`, `FR-122`, `FR-126`)

| ID | Tier | Title | Requirement & Acceptance Criteria |
| :--- | :---: | :--- | :--- |
| **FR-023** | T1 | Live Directory Mirroring | Users shall be able to create a **Portal** pointing to any real directory on local drives, mapped/UNC network shares, or cloud-synced storage (OneDrive, Dropbox, Google Drive, iCloud), displaying its live items directly on the desktop without hydrating cloud-only placeholder files (`NFR-031`) *(Fences & Portals)*. |
| **FR-024** | T1 | Multiple Portal Creation Flows | Users shall be able to create a Portal via: (a) right-dragging on empty desktop space and choosing **Create Portal Here**, (b) **right-dragging** any folder onto the desktop and selecting **Create Portal Here** from the drop menu *(avoiding `Alt+Drag` shortcut collision with `FR-010`)*, or (c) selecting a folder from the Control Center or System Tray. |
| **FR-025** | T1 | Real-Time File System Synchronization | A Portal shall monitor its target directory asynchronously and update automatically (debounced) whenever files or subfolders are created, modified, renamed, or deleted externally. |
| **FR-026** | T1 | Direct Native File Operations (T2 Undo Stack) | Activating items opens them with their registered Windows default handler; drag-and-drop in/out performs real file move/copy via Windows Shell `IFileOperation` (prompting UAC via OS only when targeting protected locations); `F2` renames; `Delete` sends to Recycle Bin (`Shift+Delete` permanent delete with confirmation); `Ctrl+C`/`Ctrl+X`/`Ctrl+V` work natively. **Tier 2** adds a Hedges-maintained local operation undo stack (`Ctrl+Z`) for Portal rename/move/delete actions. |
| **FR-027** | T1 | Native Win32 Windows Shell Context Menu | Right-clicking any file, folder, or empty space inside a Portal shall invoke the native Windows Shell `IContextMenu` (preserving third-party shell extensions, Open With, Properties, Send To, and standard file actions). |
| **FR-028** | T1 | In-Place Subfolder Navigation | Activating a subfolder inside a Portal shall navigate into that subfolder in place (with an optional setting to open in File Explorer instead), providing **Back**, **Forward**, **Up**, and clickable **Breadcrumb** navigation controls *(Fences & Portals)*. |
| **FR-029** | T1 | Portal "Home" Root-Return Button | When navigated into any subfolder, the Portal header shall display a dedicated **Home** button (and support `Alt+Home`) that immediately returns the view to the Portal's configured root directory *(Portals standout feature)*. |
| **FR-030** | T2 | Portal Parent-Folder View State Inheritance | When navigating into subfolders inside a Portal, subfolders shall inherit the parent Portal's display/view settings (view mode, icon size, sort column) unless the user pins a subfolder-specific view override *(scoped cleanly to Hedges-managed state without relying on undocumented Explorer ShellBags)*. |
| **FR-031** | T2 | Integrated Live Search & Filter Bar | Each Portal shall feature a compact, non-intrusive **Live Search & Filter** trigger/input in the top-right corner of the Portal header (or floated in the top interior strip when the header is placed on Left/Right `FR-070`), also focusable via `Ctrl+F` when the Portal is focused *(Fences 7 headline feature)*. |
| **FR-032** | T2 | Live Filter Syntax & Instant Reset | Typing in a Portal's live filter bar shall filter displayed items in real time using case-insensitive space-separated **multi-token AND** substring matching, quoted exact phrases (`"Q4 report"`), and extension filters (`.pdf`, `*.png`). Pressing `Esc` or clicking the clear (`×`) icon shall immediately restore all items. |
| **FR-033** | T2 | Optional Recursive Subfolder Search Toggle | The Portal filter bar shall include an optional toggle to expand live filtering from the current directory into nested subfolders, displaying relative subfolder hints, enforcing **NTFS directory junction / symlink cycle detection**, and skipping cloud placeholder hydration (`NFR-031`). |
| **FR-034** | T1 | Offline / Disconnected Path Resilience | If a Portal's target folder becomes temporarily unavailable (disconnected NAS, unplugged USB drive, deleted directory), the Portal shall display a non-blocking status banner with **Retry**, **Change Folder**, and **Remove Portal** actions—without hanging the UI or losing configuration. |
| **FR-035** | T1 | Open Portal in File Explorer | Every Portal header/context menu shall provide a one-click **Open in File Explorer** action that launches Windows Explorer at the Portal's currently browsed directory. |
| **FR-036** | T2 | Per-Portal Hidden & System File Visibility | Each Portal shall allow independently toggling whether Windows **Hidden** files and/or **Protected Operating System** files are displayed, defaulting to the user's Windows Explorer preference. |
| **FR-122** | T1 | First-Class Portal View Mode Switcher | Every Folder Portal shall provide a one-click view mode switcher in its header/context menu supporting **Icon Grid**, **Compact List**, and **Details** (Name, Date Modified, Size) views independently per Portal. |
| **FR-126** | T1 | Respect Windows Single-Click vs. Double-Click Open | Hedges and Portals shall automatically respect the user's Windows Folder Options click setting (*Double-click to open* vs. *Single-click to open, point to select*), with an optional per-app override in the Control Center. |

---

## Domain 4: Global Cross-Container Quick Search (`FR-037`–`FR-041`)

| ID | Tier | Title | Requirement & Acceptance Criteria |
| :--- | :---: | :--- | :--- |
| **FR-037** | T2 | Global Quick Search Hotkey & Overlay | Pressing a configurable, non-OS-colliding global hotkey (default **`Ctrl+Shift+Space`**, avoiding Windows System Menu `Alt+Space`) shall open a lightweight floating **Quick Search** overlay centered on the active monitor *(iTop Easy Desktop / Deskora inspiration)*. |
| **FR-038** | T2 | Bounded Universal Cross-Container Indexing | Global Quick Search shall index all Hedges, all ungrouped desktop items, and all Folder Portals (including inactive tabs and non-active Desktop Pages), ranking results by prefix/fuzzy match and recent usage. Portal indexing shall default to **top-level directory contents** (with optional user-configurable depth ≤ 2, hard cap of 10,000 items per Portal, default exclusions for `.git`/`node_modules`, and zero cloud placeholder hydration `NFR-031`) to guarantee `NFR-002`/`NFR-003`/`NFR-007`. |
| **FR-039** | T2 | Instant Keyboard Launch & Quick-Action Menu | Users shall be able to navigate search results with arrow keys, press `Enter` to launch the item directly, or press `Shift+F10` / click `…` to open a quick-action menu (**Open Containing Folder**, **Copy Full Path**, **Properties**). |
| **FR-040** | T2 | "Reveal in Container" Navigation | Selecting **Reveal in Container** (`Ctrl+Enter`) on a search result shall automatically switch to the item's Desktop Page and Tab, un-roll the container if rolled up, scroll to the item, and briefly pulse-highlight it. |
| **FR-041** | T2 | Privacy-Mode-Aware Search Masking | When **Privacy Mode** is strictly locked on (or actively masking a container), Global Quick Search shall suppress matches and previews from masked containers so sensitive filenames are never leaked during screen sharing. |

---

## Domain 5: Privacy Mode (`FR-042`–`FR-049`)

| ID | Tier | Title | Requirement & Acceptance Criteria |
| :--- | :---: | :--- | :--- |
| **FR-042** | T2 | Independent Masking Dimensions & Unified Desktop Scope | Users shall be able to independently toggle masking for: (a) **File & Item Names**, (b) **Icon Images / Thumbnails**, and (c) **Container / Tab Titles** across **all Hedges, Portals, and ungrouped desktop items** via the Unified Desktop Canvas *(Fences 7 headline feature)*. While masked, hover tooltips/infotips shall be suppressed and UIA `Name` metadata redacted (`NFR-016`, `NFR-025`). |
| **FR-043** | T2 | Configurable Masking Visual Styles | Users shall be able to choose how masked elements appear: **Gaussian Blur**, **Redacted Blocks/Bars**, or **Generic Placeholder Icons**, ensuring original text and thumbnails are visually unreadable. |
| **FR-044** | T2 | Reveal on Desktop Active / Focus | Privacy Mode shall support an **Auto-Mask When Desktop Inactive** trigger that automatically masks desktop content whenever any application window has focus and reveals content only when the desktop itself becomes active *(Fences 7)*. |
| **FR-045** | T2 | Reveal on Mouse-Over Gesture (With Screen-Share Warning) | Privacy Mode shall support a **Mouse-Over Reveal** option (configurable as per-container or per-item hover with optional brief dwell delay). The Control Center shall explicitly warn users that Mouse-Over Reveal unmasks into the live framebuffer (visible on full-monitor screen shares) and recommend **Strict Presentation Lock** (`FR-046`) during calls. |
| **FR-046** | T2 | Strict Presentation Lock Mode | Privacy Mode shall support a **Strict / Presentation Lock** mode where masked elements remain hidden even on hover, desktop focus, or Peek until the user explicitly toggles Privacy Mode off via global hotkey or System Tray *(Fences 7)*. |
| **FR-047** | T2 | Per-Container & Per-Tab Privacy Overrides | Individual containers **and individual tabs inside a Tab Stack** shall support privacy policy overrides: **Follow Global Setting**, **Always Mask (Sensitive)**, or **Never Mask (Public/Safe)**. |
| **FR-048** | T2 | Active Privacy Status Indicator | When Privacy Mode is enabled, Hedges shall display a clear System Tray badge/icon state (and optional subtle container lock badge) so the user always knows whether their desktop is protected before sharing their screen. |
| **FR-049** | T2 | Privacy Interaction Precedence | Privacy Mode masking shall remain enforced across **Peek**, **Desktop Pages**, and **Roll-Up** expansions. By default, triggering **Peek** while Auto-Privacy (`FR-044`) is active **keeps containers masked** (safe-by-default for presenters) unless the user enables an opt-in *"Unmask during Peek"* toggle; Strict Privacy Lock (`FR-046`) always stays masked during Peek. |

---

## Domain 6: Peek Overlay (`FR-050`–`FR-055`)

| ID | Tier | Title | Requirement & Acceptance Criteria |
| :--- | :---: | :--- | :--- |
| **FR-050** | T2 | Instant Over-Window Peek Hotkey | Pressing a configurable global hotkey (default **`Ctrl+Alt+Space`** so Windows OS IME switching `Win+Space` is never broken; `Win+Space` available as an explicit opt-in with an inline IME/UIPI notice) shall instantly elevate Peek-enabled desktop containers on top of all open application windows with a subtle backdrop dim, without minimizing any windows *(Fences & Portals)*. |
| **FR-051** | T2 | Taskbar / System Tray Peek Trigger | Users shall be able to trigger Peek via a single click on the System Tray icon (configurable) or an optional pinned Taskbar shortcut. |
| **FR-052** | T2 | Full Interactive Operations During Peek | While Peek is active, users shall be able to scroll containers, switch tabs, use Portal live search, browse subfolders, and launch files or applications normally. |
| **FR-053** | T2 | Drag-and-Drop From Peek Into Active Apps | Users shall be able to start dragging a file from a Peeking container; once the drag leaves the container bounds (or after a short threshold), Peek shall automatically dismiss so the user can drop the file directly into an underlying app (e.g., email composer, browser upload, IDE). |
| **FR-054** | T2 | Peek Dismiss Triggers & State Restoration | Peek shall dismiss smoothly when the user clicks empty background space, presses `Esc`, presses the Peek hotkey again, or (configurable) launches an item—restoring the exact underlying desktop visibility state (including **Quick-Hide** if it was active prior to Peek). |
| **FR-055** | T2 | Per-Container Peek Inclusion | Users shall be able to exclude specific containers from appearing during Peek so Peek stays focused on high-priority containers. |

---

## Domain 7: Chameleon & Icon Tint (`FR-056`–`FR-063`)

| ID | Tier | Title | Requirement & Acceptance Criteria |
| :--- | :---: | :--- | :--- |
| **FR-056** | T2 | Chameleon Wallpaper-Adaptive Blending | Enabling **Chameleon** shall dynamically sample the wallpaper region behind containers and tint/blend container surfaces to harmonize visually with the desktop wallpaper *(Fences 5–7)*. |
| **FR-057** | T2 | Chameleon Idle Fade & Wake-Up | When Chameleon idle-blending is enabled, containers (whether expanded or rolled up) and/or icons shall softly fade to a configurable low-contrast resting state while idle and smoothly restore full clarity on mouse hover or keyboard focus. |
| **FR-058** | T2 | Chameleon Blend Strength & Timing | Users shall be able to adjust Chameleon opacity/blending intensity, wake-up animation duration, and idle delay independently. |
| **FR-059** | T2 | Global Desktop Icon Tint | Users shall be able to apply a uniform color hue/tint across all desktop icons (inside Hedges, Portals, and ungrouped desktop items via the Unified Desktop Canvas) so icons visually unify with a wallpaper *(Fences 6/7)*. |
| **FR-060** | T2 | Per-Container Icon Tint Overrides | Individual Hedges and Portals shall be able to override the global Icon Tint with a container-specific color (or opt out of tinting altogether) to color-code workflows *(Fences 6/7)*. |
| **FR-061** | T2 | Built-In Wallpaper Eyedropper Tool | Color pickers for Container Tint, Chameleon Accent, and Icon Tint shall include a native **Eyedropper** tool that magnifies and samples exact pixel colors directly from the desktop wallpaper *(Fences 6/7)*. |
| **FR-062** | T2 | Tint Intensity & Legibility Preservation | Icon Tint shall provide a strength slider (`0%`–`100%`) and luminance-preserving blending so tinted icons remain recognizable and legible against both light and dark container surfaces. |
| **FR-063** | T2 | Dynamic Wallpaper Change Detection | When Windows changes the desktop wallpaper (manual change, slideshow, Windows Spotlight), Chameleon shall detect the change and re-sample container blending automatically within 2 seconds. |

---

## Domain 8: Visual Styling, Windows 11 Materials & Style Profiles (`FR-064`–`FR-079`)

| ID | Tier | Title | Requirement & Acceptance Criteria |
| :--- | :---: | :--- | :--- |
| **FR-064** | T2 | Windows 11 Mica-Matched Backdrop Material | On Windows 11, containers shall support Windows 11's translucent **Mica** (and Mica Alt) visual language—implemented via native DWM or wallpaper-sampled DirectComposition compositing so desktop containers retain authentic Mica translucency even while unfocused *(Fences 7 headline feature)*. |
| **FR-065** | T1 | Graceful Windows 10 Material Fallback | On Windows 10 (or when Mica is disabled by user/OS policy), containers shall support **Acrylic**, **Blur-Behind**, and **Solid Translucent** backdrops seamlessly with zero visual artifacts. |
| **FR-066** | T1 | Dynamic Light & Dark Modes (T2 Classic Theme) | In **Tier 1**, Hedges shall provide **Light**, **Dark**, and **Auto (Match Windows)** themes that update container surfaces, headers, and Control Center UI automatically when Windows switches system theme. **Tier 2** adds the optional **Classic** theme preset *(Fences 7 & Portals)*. |
| **FR-067** | T2 | Per-Container Corner Radius & Material Strength | Users shall be able to customize container corner radius (`0px` sharp through `24px` rounded, rendered via DirectComposition/custom clipping independent of DWM's 3-step enum) and material tint/blur strength globally and per container *(Fences 7)*. |
| **FR-068** | T1 | Color, Opacity & Border Controls (Click-Through Safeguard) | Users shall be able to configure container background color, header color, border width/color, and opacity (`0%`–`100%`). Setting background opacity to `0%` shall keep the container hit-testable for interacting with icons and headers (preventing accidental click-through lockouts). |
| **FR-069** | T2 | Custom Container Background Images | Users shall be able to assign a custom image (`.png`, `.jpg`, `.webp`) as a container background with fill mode (*Fill*, *Fit*, *Stretch*, *Tile*) and image opacity controls *(Portals feature)*. |
| **FR-070** | T2 | Flexible Header Placement | Users shall be able to position a container's header bar at the **Top**, **Bottom**, **Left**, or **Right** edge *(Portals feature)*. When placed on the **Left** or **Right**, Portal breadcrumbs and the live filter bar (`FR-031`) shall float cleanly in a compact top interior strip when active so horizontal text remains readable. |
| **FR-071** | T1 | Title Bar Visibility Modes & Headerless Access | Users shall be able to set container title bars to display **Always**, **On Mouse-Over Only**, or **Never** *(Fences)*. When set to **Never**, holding `Alt` while dragging any interior border/corner (or right-clicking empty container space) shall still allow moving, resizing, rolling up, and opening container settings without deadlocking management. |
| **FR-072** | T2 | Fine-Grained Typography & Item Grid Controls | Users shall be able to customize font family, text size, label shadow/color, label max lines, item alignment, icon size (Small/Medium/Large/Custom px), and horizontal/vertical padding & spacing globally or per container *(Portals)*. |
| **FR-073** | T1 | One-Click Copy Style / Paste Style | Users shall be able to right-click any container, select **Copy Style**, and choose **Paste Style** on one or more other containers to clone all visual styling properties instantly *(Portals standout feature)*. |
| **FR-074** | T2 | Named Style Profiles (Unique Names) | Users shall be able to save their current global visual configuration as a **case-insensitively uniquely named Style Profile** (e.g., `"Daylight Mica"`, `"OLED Stealth"`), switch between profiles in one click, duplicate, rename, or delete profiles *(Portals)*. |
| **FR-075** | T2 | Link Style Profiles to Named Layouts | A saved **Layout** (`FR-104`) shall be able to optionally link to a **Style Profile** so activating that Layout automatically applies its paired aesthetic *(Portals)*. |
| **FR-076** | T1 | Style Inheritance & Reset to Global | Any container with per-container visual overrides shall clearly indicate overridden properties and provide a one-click **Reset to Global / Active Profile** action. |
| **FR-077** | T2 | Hide Cloud Sync Status Indicator Badges | Hedges shall offer a toggle to suppress cloud-storage sync overlay badges (e.g., OneDrive checkmarks/clouds, Dropbox sync overlays) across all icons rendered by Hedges (Hedges, Portals, and ungrouped desktop items on the Unified Desktop Canvas) without modifying Windows registry keys *(Fences 7 headline feature)*. |
| **FR-078** | T2 | Optional Shortcut Arrow Overlay Toggle | Hedges shall offer an optional toggle to hide the small shortcut arrow overlay on `.lnk` icons rendered across the Unified Desktop Canvas and Portals without modifying global Windows registry hacks. |
| **FR-079** | T1 | Real-Time Live Styling Preview With Revert/Cancel | Adjusting any visual setting in the Control Center shall preview live on the desktop in real time, with explicit **Apply** and **Revert / Cancel** controls to discard unsaved visual experiments cleanly. |

---

## Domain 9: Roll-Up & Quick-Hide (`FR-080`–`FR-086`)

| ID | Tier | Title | Requirement & Acceptance Criteria |
| :--- | :---: | :--- | :--- |
| **FR-080** | T1 | Double-Click Header to Roll Up | Double-clicking a container's header bar (or clicking its optional collapse chevron / selecting Roll-Up from context menu) shall collapse ("Roll Up") the container to just its header bar, freeing desktop space *(Fences)*. |
| **FR-081** | T1 | Configurable Roll-Up Expansion Trigger | Users shall be able to choose whether rolled-up containers expand on **Click Only** or on **Mouse Hover** with a configurable hover dwell delay (default ~250 ms) to prevent accidental expansions when passing the cursor across the desktop *(Fences 6.20+)*. |
| **FR-082** | T1 | Direction-Aware Roll-Up | Containers positioned near the bottom edge of a monitor shall roll down toward their bottom edge (or keep their header anchored in place) so the collapsed bar never disappears off-screen or overlaps the taskbar. |
| **FR-083** | T1 | Double-Click Empty Desktop for Quick-Hide | Double-clicking empty desktop space shall smoothly hide all non-excluded desktop icons and containers; double-clicking empty desktop space again shall immediately restore them *(Fences)*. New files arriving on the desktop while Quick-Hide is active shall be routed by Rules if enabled and remain hidden until Quick-Hide is turned off. |
| **FR-084** | T1 | Hotkey & System Tray Quick-Hide Toggle | Quick-Hide shall also be toggleable via a configurable global hotkey and a System Tray menu action *(Fences & Portals)*. |
| **FR-085** | T1 | Quick-Hide Exclusion List | Users shall be able to mark individual containers or individual ungrouped desktop icons (including virtual Shell objects like Recycle Bin) as **Exclude from Quick-Hide** so critical items remain visible when everything else hides *(Fences)*. |
| **FR-086** | T1 | Smooth Roll-Up & Quick-Hide Animations | Roll-Up and Quick-Hide state transitions shall animate smoothly and automatically switch to instant transitions when Windows Reduced Motion is active. |

---

## Domain 10: Desktop Pages & Windows Virtual Desktops (`FR-087`–`FR-093`)

| ID | Tier | Title | Requirement & Acceptance Criteria |
| :--- | :---: | :--- | :--- |
| **FR-087** | T2 | Multi-Page Horizontal Desktop Workspaces | Users shall be able to create, name, reorder, and delete multiple **Desktop Pages**, each holding its own independent arrangement of non-pinned containers *(Fences)*. |
| **FR-088** | T2 | Desktop Page Navigation Controls | Users shall be able to switch Desktop Pages via: (a) clicking/dragging from left/right screen edges, (b) touchpad horizontal swipe on the desktop, (c) `Alt+Left`/`Alt+Right` **strictly when the desktop has focus** (plus optional non-colliding global hotkey `Ctrl+Alt+Left`/`Ctrl+Alt+Right`), or (d) an optional minimal on-screen page indicator dots bar. |
| **FR-089** | T2 | Move Containers Between Pages | Dragging a container to the left or right edge of the screen and holding briefly shall transition to the adjacent Desktop Page (creating a new page if enabled) and drop the container there; users may also move containers via context menu **Move to Page →**. |
| **FR-090** | T2 | Layout-Owned Pinned Containers Across All Pages | Users shall be able to **Pin** any container at the Layout level so it remains persistently visible in the same position across all Desktop Pages, unaffected by deleting individual pages. |
| **FR-091** | T2 | Optional Auto-Return to Primary Page | Users shall be able to configure whether Desktop Pages stay on the last visited page or automatically return to Page 1 after a configurable idle interval. |
| **FR-092** | T3 | Windows Virtual Desktop Layout Binding (Build-Safe Fallback) | Users shall be able to optionally bind **either** a Hedges **Layout** or a **Desktop Page** (mutually exclusive) to each native Windows 10/11 Virtual Desktop. If a Windows update changes internal Virtual Desktop COM interfaces so binding is unavailable on that OS build, Hedges shall disable the feature cleanly with an informational notice rather than crashing. |
| **FR-093** | T2 | Non-Disruptive Page Deletion | Deleting a non-empty Desktop Page shall prompt the user to either move its non-pinned containers to Page 1 or unpack their items onto the primary desktop, never deleting underlying files or pinned containers. |

---

## Domain 11: Auto-Organization Rules (`FR-094`–`FR-101`)

| ID | Tier | Title | Requirement & Acceptance Criteria |
| :--- | :---: | :--- | :--- |
| **FR-094** | T2 | Safe Automated Routing of Incoming Desktop Items | Hedges shall monitor `FOLDERID_Desktop` (and `FOLDERID_PublicDesktop`) for newly created files, folders, and shortcuts and automatically route matching items into their configured target **Hedge** container—explicitly guarding against hijacking items already assigned to a Hedge on `F2` rename and correlating Office/editor atomic safe-saves (`~WRL*.tmp` → delete → rename within ~500 ms) so edited files remain in their original Hedge. |
| **FR-095** | T2 | Extension & File-Category Criteria | Rules shall support matching by explicit file extensions (e.g., `.png, .jpg, .webp`) and built-in semantic categories (*Applications/Shortcuts*, *Documents*, *Images*, *Audio/Video*, *Archives*, *Code/Scripts*, *Web Links*, *Folders*). |
| **FR-096** | T2 | Filename Pattern, Bounded Regex & Age Criteria | Rules shall support matching by filename wildcards (`Screenshot*`, `*invoice*`), linear-time/timeout-bounded regular expressions (preventing ReDoS), and file age/date criteria (`older than N days`, evaluated on **Run Rules Now** or an optional configurable periodic schedule such as hourly/daily). |
| **FR-097** | T2 | Target Hedge Assignment & Fallback | Each rule shall assign matched items to a chosen target Hedge (with an option to auto-create the Hedge if it does not yet exist) and allow an optional catch-all default rule for unmatched items. |
| **FR-098** | T2 | Sequential Priority Ordering | Rules shall be displayed in an ordered list with drag-to-reorder priority and per-rule enable/disable toggles; evaluation shall execute strictly top-to-bottom on a **first-match-wins** basis *(Fences)*. |
| **FR-099** | T2 | Manual "Run Rules Now" Action | Users shall be able to trigger rule evaluation on demand across currently ungrouped desktop items (or optionally re-sort all Hedges) from the Control Center or System Tray. |
| **FR-100** | T2 | Per-Item & Per-Pattern Rule Exclusions | Users shall be able to mark specific desktop icons (including virtual Shell objects like Recycle Bin and `This PC`) or filename patterns as **Excluded from Rules** so automation never moves them. |
| **FR-101** | T2 | Rule Dry-Run / Preview Mode | Before executing **Run Rules Now** across existing desktop items, users shall be able to preview a summary of which items will move into which Hedges, with an automatic pre-run Snapshot created for one-click undo *(Hedges safety enhancement)*. |

---

## Domain 12: Layouts, Snapshots & Display Setups (`FR-102`–`FR-110`)

| ID | Tier | Title | Requirement & Acceptance Criteria |
| :--- | :---: | :--- | :--- |
| **FR-102** | T1 | Manual Layout Snapshots | Users shall be able to capture named point-in-time **Snapshots** of all container geometries, tabs, and icon positions (including ungrouped native coordinates), browse saved snapshots with timestamps/monitor metadata, restore any snapshot in one click, and delete old snapshots *(Fences)*. |
| **FR-103** | T1 | Automatic Pre-Change & Scheduled Snapshots (Bounded Retention) | Hedges shall automatically capture rolling backup Snapshots before bulk/structural actions (first-run onboarding, rule bulk execution, display resolution change, config import) and on a configurable daily/weekly cadence, pruning automatic snapshots beyond a configurable retention limit (default: **last 20 automatic snapshots or 30 days**; manual snapshots never auto-pruned). |
| **FR-104** | T2 | Named Layouts (Unique Names) | Users shall be able to save, switch, rename, duplicate, and delete **case-insensitively uniquely named Layouts** (e.g., `"Work Mode"`, `"Gaming Minimal"`), storing Hedges, Portals, Pages, pinned containers, positions, and optional linked **Style Profile** *(Portals)*. |
| **FR-105** | T1 | Independent Multi-Monitor Positioning (Negative Coords Safe) | Users shall be able to place and manage containers independently across any number of connected monitors—including monitors at **negative virtual coordinates** (left/above primary)—respecting each monitor's distinct work area and taskbar location. |
| **FR-106** | T2 | Hardware-Identified Display Setups | Hedges shall identify distinct monitor topologies using stable hardware target/path IDs and serial/EDID hashes (not volatile `\\.\DISPLAYn` indices, distinguishing identical dual monitors), storing independent Layout mappings per **Display Setup** *(Fences & Portals)*. |
| **FR-107** | T2 | Debounced Automatic Switch or Prompt on Dock/Undock | When monitors connect, disconnect, or rearrange, Hedges shall debounce transient DisplayPort HPD sleep/wake storms (configurable, default **1.5–2.0 seconds**) before automatically applying the matching **Display Setup** Layout or presenting a non-intrusive toast prompt *(Portals & Fences)*. |
| **FR-108** | T2 | Resolution Scaling Strategy | Users shall be able to choose how containers adapt to resolution changes on a monitor: **Preserve DIP Dimensions & Anchor to Nearest Edge** or **Scale Proportionally** to the new work area. |
| **FR-109** | T1 | Mixed-DPI Per-Monitor Scaling | Dragging or displaying containers across monitors with different Windows DPI scaling factors (e.g., 100% external monitor + 200% laptop screen) shall rescale cleanly without blurry text, clipped icons, or coordinate drift. |
| **FR-110** | T1 | Off-Screen Container Recovery | Hedges shall ensure no container is permanently stranded off-screen after display changes and provide a one-click **Gather Off-Screen Containers to Primary Monitor** action in the System Tray and Control Center. |

---

## Domain 13: Onboarding, Control Center, Portability & CLI Automation (`FR-111`–`FR-121`, `FR-125`)

| ID | Tier | Title | Requirement & Acceptance Criteria |
| :--- | :---: | :--- | :--- |
| **FR-111** | T1 | First-Run Onboarding Wizard | On first launch, Hedges shall present a concise onboarding wizard letting the user choose between: (a) **Auto-Organize My Desktop** (captures a Pre-Install Snapshot and creates starter Hedges like *Applications*, *Folders*, and *Files* using a lightweight T1 built-in starter classifier independent of the T2 Rules Engine), or (b) **Start Clean** (empty canvas), plus quick-start tips *(Fences)*. |
| **FR-112** | T1 | Centralized Control Center UI (Progressive Tier Disclosure) | Users shall be able to open the **Hedges Control Center** via the desktop context menu (**Configure Hedges**), System Tray, or Start Menu. Tier 1 surfaces *General*, *Appearance*, *Snapshots*, *Hotkeys*, and *About*; Tier 2/3 progressively expose *Profiles*, *Privacy Mode*, *Rules*, *Layouts & Display Setups*, and *Import/Export*. |
| **FR-113** | T1 | Global Hotkey Manager with Conflict Detection | All active global hotkeys (Tier 1: Quick-Hide; Tier 2+: Peek, Privacy Toggle, Global Quick Search, optional Desktop Page global chords) shall be user-customizable in one settings panel, with automatic conflict detection (internal & OS-registered) and a **Reset to Defaults** button. |
| **FR-114** | T1 | System Tray Quick-Actions Menu (Progressive Tier Disclosure) | Hedges shall provide a lightweight System Tray icon offering quick actions for all enabled tiers—Tier 1: **Toggle Quick-Hide**, **Gather Off-Screen Containers**, **Pause Hedges**, **Open Control Center**, **Exit**; Tier 2+: **Toggle Privacy Mode**, **Trigger Peek**, **Switch Layout**, **Switch Style Profile**, **Run Rules Now**. |
| **FR-115** | T1 | Pause / Temporarily Disable Mode | Users shall be able to toggle **Pause Hedges** from the System Tray to temporarily disable the Unified Desktop Canvas and restore standard native Windows desktop icon visibility without losing any saved layouts, rules, or settings; resuming restores the exact pre-pause visibility state (including Quick-Hide if active). |
| **FR-116** | T3 | Portable Configuration Export & Import (With Asset Bundling) | Users shall be able to export all Layouts, Style Profiles, Rules, Hotkeys, Settings, and referenced custom background images (`FR-069`) into a single portable archive/bundle (`.hedges.zip` containing versioned human-readable JSON + bundled images, or pure `.hedges.json` when no custom images are used) and import it on another Windows PC with validation and a path-remapping wizard for machine-specific Portal directories. |
| **FR-117** | T3 | CLI Automation — Portal Management | When Hedges is running, users and scripts shall be able to manage Portals programmatically over a current-user-SID-ACL'd local IPC pipe: `hedges portal create --path <dir> [--monitor <id|primary>] [--x <dip>] [--y <dip>] [--width <dip>] [--height <dip>] [--create-dir]` (supporting negative DIP coordinates via `--x=-1920`), `hedges portal list [--json]`, and `hedges portal close --id <id> | --path <dir>`, with standardized exit codes (`0` OK, `1` error, `2` invalid args, `3` host not running, `4` not found). |
| **FR-118** | T3 | CLI Automation — Layouts & Style Profiles | Users and scripts shall be able to list and switch uniquely named Layouts and Style Profiles via CLI: `hedges layout apply <name>`, `hedges layout list [--json]`, `hedges profile apply <name>`, and `hedges profile list [--json]` *(Portals CLI parity)*. |
| **FR-119** | T3 | CLI Automation — Interactive States & Rules | Users and scripts shall be able to control interactive desktop states and rules via CLI: `hedges privacy on|off|toggle`, `hedges quickhide on|off|toggle`, `hedges peek`, and `hedges rules run` *(Hedges enhancement)*. |
| **FR-120** | T1 | Clean Uninstallation & Native Desktop Restoration | Uninstalling Hedges shall cleanly restore native Windows Desktop icon visibility and positions (using the Pre-Install Snapshot or current visual coordinates, respecting prior Explorer desktop settings `NFR-032`), remove startup entries and hooks, and offer an optional checkbox to retain or delete user configuration files. |
| **FR-121** | T1 | Launch at Windows Sign-In Toggle | Control Center → *General* shall provide a toggle for **Launch Hedges automatically at Windows sign-in** (default on after install, registered cleanly under per-user Startup/Run scope without admin privileges `NFR-017`). |
| **FR-125** | T1 | Full-Screen Game & Presentation Auto-Suppress | Hedges shall automatically detect active full-screen D3D games and Windows Presentation Mode (`SHQueryUserNotificationState`) and suspend non-essential DisplaySetup toasts, background animations/polling, and optional global hotkeys until the full-screen session exits (`NFR-022`). |
