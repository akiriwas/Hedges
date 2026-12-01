# 04 — Use-Case Specification

This document defines the actors, system boundary, 25 structured Use Cases (`UC-01`–`UC-25`), a **per-ID Bidirectional Traceability Matrix** covering every Functional Requirement (`FR-001`–`FR-126`) and runtime Non-Functional Requirement (`NFR-003`–`NFR-032`), plus a dedicated **Build, Soak & Release Verification Gate Mapping** for non-UI NFRs (`NFR-001`, `NFR-002`, `NFR-018`).

---

## 1. Actors & System Context

| Actor | Role Description |
| :--- | :--- |
| **Primary User** | Everyday Windows 10/11 consumer organizing desktop files, folders, shortcuts, aesthetics, and multi-monitor layouts. |
| **Presenter / Screen-Sharer** | User actively sharing their screen or presenting who requires Privacy Mode, Quick-Hide, and Peek safeguards. |
| **Automation Script / CLI User** | Power user invoking Hedges via terminal scripts, AutoHotkey, Stream Deck, or Task Scheduler. |
| **Windows Shell & OS Events** | Windows Explorer (`explorer.exe`), Display/DPI manager, Theme/Wallpaper broadcaster, Virtual Desktop manager, Full-Screen Notification state, and OS accessibility settings. |
| **File System Watcher** | Asynchronous local, UNC network, and cloud-sync directory monitors supplying live creation/rename/delete events without hydrating cloud placeholders. |

```mermaid
flowchart LR
    USER["Primary User"]
    PRES["Presenter / Screen-Sharer"]
    CLI["Automation Script / CLI User"]
    OS["Windows Shell & OS Events"]
    FS["File System Watcher"]

    subgraph HEDGES["Hedges Desktop Organization System"]
        CORE["Containers: Hedges, Portals & Tab Stacks"]
        SEARCH["Portal Live Filter & Global Quick Search"]
        PRIV["Privacy Mode, Peek, Roll-Up & Quick-Hide"]
        STYLE["Mica/Themes, Adaptive Fade, Icon Tint & Profiles"]
        AUTO["Auto-Organize Rules, Pages & Layouts"]
        CTRL["Control Center, Tray, CLI & Portability"]
    end

    USER --> CORE
    USER --> SEARCH
    USER --> STYLE
    USER --> AUTO
    USER --> CTRL
    PRES --> PRIV
    PRES --> SEARCH
    CLI --> CTRL
    OS --> CORE
    OS --> STYLE
    OS --> AUTO
    FS --> CORE
    FS --> AUTO
```

---

## 2. Detailed Use Cases (`UC-01`–`UC-25`)

---

### UC-01: First-Run Onboarding & Initial Desktop Auto-Organization
- **Tier**: T1 | **Actors**: Primary User, Windows Shell & OS Events
- **Linked Requirements**: `FR-012`, `FR-103`, `FR-111`, `FR-112`, `FR-121` | `NFR-005`, `NFR-008`, `NFR-010`, `NFR-032`
- **Preconditions**: Hedges is installed on Windows 10/11 and launched for the first time with no existing user layout file.
- **Trigger**: User launches Hedges after installation (or at first sign-in).
- **Main Success Scenario**:
  1. Hedges reads native desktop items via `FOLDERID_Desktop`, `FOLDERID_PublicDesktop`, and Shell PIDLs (`FR-012`), records native Explorer desktop flags (`NFR-032`), and automatically captures a **Pre-Install Native Snapshot** (`FR-103`).
  2. Hedges presents the First-Run Onboarding Wizard (`FR-111`) offering **Auto-Organize My Desktop** or **Start Clean**, plus a toggle for **Launch at Windows Sign-In** (`FR-121`).
  3. User selects **Auto-Organize My Desktop**.
  4. Using its lightweight built-in T1 starter classifier, Hedges creates starter Hedges (*Applications*, *Folders*, *Files*) without moving any underlying files (`FR-012`, `NFR-008`) and snaps them cleanly inside the primary monitor work area within ≤ 1.5 s (`NFR-005`).
  5. User dismisses the brief quick-tips overlay (showing Right-Drag create, Roll-Up, Quick-Hide, and Control Center entry points).
  6. Hedges saves the initial layout atomically (`NFR-010`) and minimizes cleanly to the System Tray.
- **Alternate Flows**:
  - **A1 (Start Clean)**: At Step 3, user chooses **Start Clean**. Hedges leaves desktop icons ungrouped on the Unified Desktop Canvas ready for manual Hedge/Portal creation.
  - **A2 (Open Control Center)**: User clicks **Customize More** at Step 5 to jump straight into the Control Center (`FR-112`).
- **Exception Flows**:
  - **E1 (Empty Desktop or Native Icons Hidden)**: If the desktop has zero icons, Hedges offers empty starter Hedges or a Portal to *Downloads*/*Documents*. If Explorer's *Show desktop icons* was Off (`NFR-032`), Hedges notifies the user before activating the desktop canvas.
- **Postconditions**: Pre-Install Native Snapshot and Explorer view flags are stored atomically; all user files remain untouched on disk.

---

### UC-02: Create, Resize, Snap, Lock, and Rename a Hedge Container
- **Tier**: T1 (T2 for `FR-005`) | **Actors**: Primary User
- **Linked Requirements**: `FR-001`, `FR-002`, `FR-003`, `FR-004`, `FR-005`, `FR-006`, `FR-007`, `FR-008`, `FR-013`, `FR-123` | `NFR-004`, `NFR-008`, `NFR-021`
- **Preconditions**: Hedges is active and not paused; desktop is visible.
- **Trigger**: User right-drags a selection rectangle on empty desktop space (or right-clicks desktop → **Create Hedge**).
- **Main Success Scenario**:
  1. User **right-clicks and drags** across empty desktop space enclosing three shortcuts and chooses **Create Hedge Here** (`FR-001`), leaving left-drag free for native desktop marquee selection.
  2. Hedges spawns a new Hedge container (≥ 160 × 120 DIPs `FR-003`) containing those shortcuts and focuses the title field (`FR-007`).
  3. User types `"Daily Tools"` and presses `Enter`.
  4. User drags the Hedge toward the top-left monitor edge; it snaps cleanly to the work area with consistent edge margin spacing (`FR-003`, `FR-004`, `FR-005`, `NFR-004`, `NFR-021`).
  5. User right-clicks empty space inside the Hedge and chooses **New → Text Document** (`FR-123`), creating `todo.txt` directly inside `"Daily Tools"`.
  6. User resizes the Hedge smaller than its icon count; a themed vertical scrollbar appears (`FR-006`).
  7. User opens the Hedge header menu and toggles **Lock Position & Size** (`FR-008`).
- **Alternate Flows**:
  - **A1 (Context Menu Creation)**: User right-clicks empty desktop → **Create Hedge** (`FR-002`) to spawn an empty container.
  - **A2 (Bypass Snap)**: User holds `Alt` while dragging/resizing to bypass grid/edge snapping (`FR-004`).
  - **A3 (Delete Hedge — Release or Move Items)**: User unlocks and deletes the Hedge (`FR-013`). Hedges prompts to either return contained items to the ungrouped desktop **or move them into another chosen Hedge**, without deleting any underlying files (`NFR-008`).
- **Exception Flows**:
  - **E1 (Attempted Drag While Locked)**: Dragging a locked container shows a subtle lock indicator and prevents movement.
- **Postconditions**: Container bounds, title, lock state, and items are persisted atomically.

---

### UC-03: Drag, Drop, Sort, and Manage Items Across Desktop, Hedges, and Drives
- **Tier**: T1 | **Actors**: Primary User
- **Linked Requirements**: `FR-009`, `FR-010`, `FR-011`, `FR-012`, `FR-124`, `FR-126` | `NFR-008`, `NFR-012`, `NFR-017`
- **Preconditions**: At least one Hedge exists alongside ungrouped desktop items or another Hedge.
- **Trigger**: User selects and drags files/shortcuts/virtual Shell icons into, out of, or between Hedges, activates an item, or selects a sort order.
- **Main Success Scenario**:
  1. User left-drags a selection marquee inside an existing Hedge (`FR-124`) or multi-selects two shortcuts on the open desktop and drags them over `"Daily Tools"` (`FR-009`).
  2. The target Hedge highlights; on drop, items move logically into the Hedge while remaining in `FOLDERID_Desktop` (`FR-012`, `NFR-008`).
  3. User opens the Hedge sort menu and chooses **Sort by Name (A–Z), Folders First** (`FR-011`); virtual Shell objects (e.g., Recycle Bin) sort deterministically without errors (`FR-011`, `FR-012`).
  4. User opens a shortcut using their configured Windows click mode (single-click or double-click) (`FR-126`).
- **Alternate Flows**:
  - **A1 (Manual Order)**: User sets sort mode to **Manual** and drags an icon to a specific slot within the Hedge (`FR-011`).
  - **A2 (Cross-Drive Drop & Modifiers)**: User drags a file from drive `E:\` into a Hedge; Hedges honors Windows cross-drive semantics (Copy by default, `Shift` = Move, `Ctrl` = Copy, `Alt` = Create Shortcut) (`FR-010`).
  - **A3 (Drop onto Virtual Recycle Bin Inside Hedge)**: User drags an unwanted desktop file onto the Recycle Bin icon hosted inside a Hedge; the file is recycled natively (`FR-012`).
- **Exception Flows**:
  - **E1 (Public Desktop Item Mutation)**: Attempting to rename or delete a shortcut owned by `FOLDERID_PublicDesktop` delegates cleanly to `IFileOperation` for per-action OS UAC consent without elevating Hedges (`FR-012`, `NFR-012`, `NFR-017`).
  - **E2 (Locked File)**: Moving a locked file aborts cleanly with a user-facing error notification (`NFR-012`).
- **Postconditions**: Item membership and sort preferences persist; native desktop file integrity is preserved.

---

### UC-04: Stack and Manage Tabbed Containers (Hedges & Portals)
- **Tier**: T2 | **Actors**: Primary User
- **Linked Requirements**: `FR-014`, `FR-015`, `FR-016`, `FR-017`, `FR-018`, `FR-019`, `FR-020`, `FR-021`, `FR-022` | `NFR-004`, `NFR-024`
- **Preconditions**: At least two leaf containers exist (e.g., a Hedge `"Apps"` and a Folder Portal `"Downloads"`).
- **Trigger**: User drags one container onto another container's header bar.
- **Main Success Scenario**:
  1. User drags the `"Downloads"` Portal onto the header of the `"Apps"` Hedge (`FR-014`).
  2. Hedges merges both into a single flat mixed **Tab Stack** (`FR-019`, preventing nested TabStack-in-TabStack `FR-014`).
  3. User switches between tabs by clicking headers or pressing `Ctrl+Tab` / `Ctrl+1`–`Ctrl+2` (`FR-020`, `NFR-024`), with each tab keeping its own sort order, scroll position, view mode, and Portal path (`FR-021`).
  4. User drags a `.zip` file over the inactive `"Downloads"` tab header; after ~400 ms the tab activates, or releasing directly onto the tab moves the file into `"Downloads"` (`FR-016`).
  5. User opens Tab Appearance settings, selects the **Rounded** tab style (`FR-017`), and assigns custom per-tab accent colors (`FR-018`).
- **Alternate Flows**:
  - **A1 (Menu-Only Tab Style)**: User selects **Menu-only** style (`FR-017`); tabs are reordered via the tab-dropdown manager (`FR-015`), and dragging a file over the compact menu button opens the tab flyout so the file can be dropped onto any tab (`FR-016`).
  - **A2 (Add / Reorder / Detach Tabs)**: User clicks `+` to add a tab, drags tabs horizontally to reorder, or drags a tab out of the strip to detach it (`FR-015`).
  - **A3 (Roll-Up Tab Stack)**: User double-clicks the header area to roll up the entire Tab Stack to its tab strip (`FR-022`, `NFR-004`).
- **Exception Flows**:
  - **E1 (Last Tab Detached)**: When only one tab remains, Hedges automatically unwraps it back into a standalone Hedge or Portal.
- **Postconditions**: Tab Stack structure, styles, and independent tab states are saved atomically.

---

### UC-05: Create, Browse, and Return-Home Inside a Folder Portal
- **Tier**: T1 (T2 for `FR-030`, `FR-036`) | **Actors**: Primary User, File System Watcher
- **Linked Requirements**: `FR-023`, `FR-024`, `FR-025`, `FR-028`, `FR-029`, `FR-030`, `FR-035`, `FR-036`, `FR-122`, `FR-126` | `NFR-011`, `NFR-012`, `NFR-031`
- **Preconditions**: A target directory exists on local storage, a cloud-sync folder (e.g., OneDrive Files On-Demand), or a LAN share.
- **Trigger**: User right-drags a folder onto the desktop and selects **Create Portal Here** (or right-drags empty desktop → **Create Portal Here**).
- **Main Success Scenario**:
  1. User **right-drags** `C:\Users\Alex\OneDrive\Projects` onto the desktop and chooses **Create Portal Here** (`FR-024`, preserving `Alt`+drag for shortcuts).
  2. Hedges creates a live **Portal**, enumerating directory entries asynchronously off the UI thread (`FR-023`, `NFR-011`) while inspecting cloud attributes so cloud-only placeholders are **never** hydrated (`NFR-031`).
  3. User switches the Portal view mode from **Icon Grid** to **Compact List** or **Details** via the header view switcher (`FR-122`).
  4. User activates subfolder `2026-Designs` (`FR-126`); the Portal navigates in place, inheriting the parent Portal's view settings (`FR-030`) and displaying breadcrumbs plus Back/Forward/Up controls (`FR-028`).
  5. Another app saves `mockup.fig` into `2026-Designs`; the File System Watcher updates the Portal live (`FR-025`).
  6. User clicks the **Home** button (or presses `Alt+Home`) to return immediately to the root `Projects` folder (`FR-029`).
- **Alternate Flows**:
  - **A1 (Open in File Explorer)**: User clicks **Open in File Explorer** from the Portal header (`FR-035`).
  - **A2 (Toggle Hidden & System Files — T2)**: User independently toggles **Show Hidden Files** and/or **Show Protected System Files** for that Portal (`FR-036`).
- **Exception Flows**:
  - **E1 (Access Denied Subfolder)**: Activating a restricted subfolder displays a non-blocking permission banner without closing the Portal (`NFR-012`).
- **Postconditions**: Portal remains bound to its root directory and stays synchronized without triggering unintended cloud downloads.

---

### UC-06: Live Filter and Search Files Inside a Folder Portal
- **Tier**: T2 | **Actors**: Primary User
- **Linked Requirements**: `FR-031`, `FR-032`, `FR-033` | `NFR-006`, `NFR-031`
- **Preconditions**: A Folder Portal is open and contains files/subfolders.
- **Trigger**: User clicks the search icon in the top-right corner of the Portal header (or top interior strip on Left/Right-header Portals) or presses `Ctrl+F`.
- **Main Success Scenario**:
  1. The integrated live filter input expands cleanly (`FR-031`).
  2. User types `invoice .pdf` (multi-token AND query); within ≤ 50 ms (`NFR-006`), the Portal filters displayed items in real time to matching PDF files (`FR-032`).
  3. User toggles **Include Subfolders** (`FR-033`); recursive search streams nested matches asynchronously with relative subfolder hints, skipping NTFS junction/symlink cycles and never hydrating cloud placeholders (`NFR-031`).
  4. User opens the desired PDF.
  5. User presses `Esc` (or clicks `×`) to clear the filter and restore the full directory listing (`FR-032`).
- **Alternate Flows**:
  - **A1 (Quoted Phrase & Zero Matches)**: Searching `"Q4 report"` matches the exact phrase (`FR-032`); zero matches show a concise empty state with a **Clear Filter** button.
- **Exception Flows**:
  - **E1 (Junction Loop or Rapid Re-Typing)**: Recursive search tracks visited directory IDs to prevent infinite cycles and cancels stale scans immediately when the query changes.
- **Postconditions**: Clearing the filter restores the original Portal directory view and scroll state.

---

### UC-07: Execute Native File Operations & Shell Context Menus in a Folder Portal
- **Tier**: T1 (T2 for Undo Stack) | **Actors**: Primary User, Windows Shell & OS Events
- **Linked Requirements**: `FR-010`, `FR-026`, `FR-027`, `FR-124` | `NFR-008`, `NFR-012`, `NFR-017`
- **Preconditions**: A Folder Portal is displaying accessible files.
- **Trigger**: User right-clicks an item, uses clipboard/delete shortcuts, marquee-selects items, or drags items out of the Portal.
- **Main Success Scenario**:
  1. User right-clicks `report.docx` inside a Portal; Hedges invokes the native Win32 Windows Shell `IContextMenu` (`FR-027`), preserving third-party extensions without elevation (`NFR-017`).
  2. User selects **Rename** (or presses `F2`), enters `Q4-report.docx`, and confirms (`FR-026`).
  3. User marquee-selects (`FR-124`) two obsolete files and presses `Delete`; Hedges recycles them safely via `IFileOperation` (`FR-026`, `NFR-008`).
  4. User drags `Q4-report.docx` onto another Portal on drive `D:`; Hedges applies standard Windows cross-drive Copy semantics (`FR-010`).
- **Alternate Flows**:
  - **A1 (Hedges Operation Undo — T2)**: Pressing `Ctrl+Z` inside the Portal reverts the last rename/move/recycle using Hedges' local operation undo stack (`FR-026`).
- **Exception Flows**:
  - **E1 (File In Use or Protected Folder)**: Locked files show the standard Windows error dialog safely; targeting a protected folder prompts UAC via `IFileOperation` (`NFR-012`, `NFR-017`).
- **Postconditions**: File operations execute directly on the underlying file system and reflect live in the Portal.

---

### UC-08: Perform Global Cross-Container Quick Search
- **Tier**: T2 | **Actors**: Primary User, Presenter / Screen-Sharer
- **Linked Requirements**: `FR-037`, `FR-038`, `FR-039`, `FR-040`, `FR-041` | `NFR-007`, `NFR-016`, `NFR-024`, `NFR-031`
- **Preconditions**: Hedges is running with items distributed across Hedges, Portals, Tabs, and/or Desktop Pages.
- **Trigger**: User presses the Global Quick Search hotkey (default `Ctrl+Shift+Space`, `FR-037`).
- **Main Success Scenario**:
  1. Hedges opens a centered floating Quick Search bar on the active monitor.
  2. User types `budget`; within ≤ 100 ms (`NFR-007`), ranked matches appear from Hedges, ungrouped desktop items, and bounded Portal indexes (without hydrating cloud placeholders `FR-038`, `NFR-031`), displaying each match's container/page location.
  3. User navigates with arrow keys (`NFR-024`) and presses `Enter` to launch the item directly (`FR-039`).
- **Alternate Flows**:
  - **A1 (Quick-Action Menu)**: User presses `Shift+F10` (or clicks `…`) on a result to choose **Open Containing Folder**, **Copy Full Path**, or **Properties** (`FR-039`).
  - **A2 (Reveal in Container)**: User presses `Ctrl+Enter` (**Reveal in Container**) (`FR-040`); Hedges switches to the item's Desktop Page and Tab, expands the container if rolled up, scrolls to the item, and pulse-highlights it.
  - **A3 (Privacy Mode Active)**: When Privacy Mode masks a container, Global Quick Search suppresses results and previews from that container (`FR-041`, `NFR-016`).
- **Exception Flows**:
  - **E1 (Stale Index Entry)**: If an item was deleted just before launch, Hedges refreshes the entry and notifies the user cleanly.
- **Postconditions**: Selected item is launched or revealed, and the search overlay dismisses.

---

### UC-09: Configure and Trigger Privacy Mode for Screen Sharing
- **Tier**: T2 | **Actors**: Presenter / Screen-Sharer, Windows Shell & OS Events
- **Linked Requirements**: `FR-042`, `FR-043`, `FR-044`, `FR-045`, `FR-046`, `FR-047`, `FR-048`, `FR-049` | `NFR-014`, `NFR-016`, `NFR-025`
- **Preconditions**: Hedges is running with containers and ungrouped desktop items holding sensitive files.
- **Trigger**: User configures Privacy Mode in Control Center or toggles Privacy Mode via hotkey / System Tray before joining a call.
- **Main Success Scenario**:
  1. User opens Control Center → **Privacy Mode** and enables masking for **File Names**, **Icon Images**, and **Container Titles** across all containers **and ungrouped desktop items** (`FR-042`) using **Gaussian Blur** (`FR-043`).
  2. User sets the `"Finance"` Portal and an individual `"HR"` tab inside a Tab Stack to **Always Mask** (`FR-047`).
  3. User enables **Auto-Mask When Desktop Inactive** (`FR-044`) and reviews the inline warning that **Mouse-Over Reveal** (`FR-045`) unmasks into the live framebuffer if sharing an entire monitor.
  4. Before joining a Teams/Zoom call, user activates **Strict Presentation Lock** (`FR-046`); the System Tray privacy indicator illuminates (`FR-048`), standard screen capture sees only blurred/redacted output, hover tooltips are suppressed, and UIA `Name` metadata is redacted (`FR-042`, `NFR-016`, `NFR-025`).
  5. Even if the user triggers Peek during the call, Strict Lock keeps masked containers redacted (`FR-049`).
- **Alternate Flows**:
  - **A1 (Non-Sharing Mouse-Over Reveal)**: When working in a public cafe (not screen-sharing), user uses Auto-Mask + Mouse-Over Reveal (`FR-044`, `FR-045`) to inspect one container on hover while the rest stays blurred.
- **Exception Flows**:
  - **E1 (GPU Blur Unavailable)**: Hedges automatically falls back to solid **Redacted Blocks + Placeholder Icons** (`FR-043`) so sensitive text is never exposed (`NFR-016`).
- **Postconditions**: Desktop privacy state is enforced uniformly with zero network activity (`NFR-014`).

---

### UC-10: Peek Over Active Application Windows
- **Tier**: T2 | **Actors**: Primary User, Presenter / Screen-Sharer
- **Linked Requirements**: `FR-049`, `FR-050`, `FR-051`, `FR-052`, `FR-053`, `FR-054`, `FR-055`, `FR-125` | `NFR-004`, `NFR-022`
- **Preconditions**: One or more application windows cover the desktop; user has configured Peek inclusion per container (`FR-055`).
- **Trigger**: User presses the Peek hotkey (default `Ctrl+Alt+Space`, or opt-in `Win+Space` `FR-050`) or clicks the System Tray/Taskbar Peek trigger (`FR-051`).
- **Main Success Scenario**:
  1. User previously excluded `"Archive"` from Peek (`FR-055`).
  2. User triggers Peek; Hedges elevates only Peek-enabled containers above open application windows at native display refresh rate without minimizing any app (`FR-050`, `NFR-004`).
  3. User browses a Portal (`FR-052`) and drags `attachment.pdf` out of the container bounds toward an open email composer behind Peek.
  4. Peek automatically dismisses on drag-out (`FR-053`), exposing the email client so the user drops `attachment.pdf` directly into it.
- **Alternate Flows**:
  - **A1 (Peek While Quick-Hidden)**: If Quick-Hide was active underneath, Peek temporarily reveals Peek-enabled containers and **restores Quick-Hide** upon dismiss (`FR-054`).
  - **A2 (Auto-Privacy + Peek)**: By default, Peek respects active Auto-Privacy (`FR-044`) and keeps containers masked unless the user opted into *"Unmask during Peek"* (`FR-049`).
  - **A3 (Direct Launch / Cancel)**: Launching an item, pressing `Esc`, clicking backdrop space, or pressing the Peek hotkey dismisses Peek (`FR-054`).
- **Exception Flows**:
  - **E1 (Full-Screen Game / Presentation)**: When `SHQueryUserNotificationState` reports a full-screen D3D game or presentation (`FR-125`), Peek auto-suppresses to avoid focus theft or frame-pacing disruption (`NFR-022`).
- **Postconditions**: Open windows remain undisturbed and exact prior desktop visibility state is restored.

---

### UC-11: Roll Up and Expand Containers (Click vs. Hover-Delay)
- **Tier**: T1 | **Actors**: Primary User
- **Linked Requirements**: `FR-022`, `FR-080`, `FR-081`, `FR-082`, `FR-086` | `NFR-004`, `NFR-027`
- **Preconditions**: One or more containers are expanded on the desktop.
- **Trigger**: User double-clicks a container's header bar (or clicks its collapse chevron).
- **Main Success Scenario**:
  1. User double-clicks the header of `"Archive"` (`FR-080`); the container smoothly collapses to its header bar (`FR-086`, `NFR-004`).
  2. User passes the mouse briefly across the rolled-up header; because hover-dwell delay (~250 ms) is active, it does **not** accidentally pop open (`FR-081`).
  3. User pauses the cursor over the header (or clicks it in Click-Only mode); `"Archive"` smoothly expands (`FR-081`).
- **Alternate Flows**:
  - **A1 (Bottom-Edge Container)**: A container near the bottom taskbar rolls down toward its bottom anchor so its header remains reachable (`FR-082`).
  - **A2 (Tab Stack Roll-Up)**: Double-clicking a Tab Stack header collapses the stack to its tab strip (`FR-022`).
  - **A3 (Reduced Motion Enabled)**: Transitions execute instantaneously (`NFR-027`).
- **Exception Flows**:
  - **E1 (Headerless Container)**: When title visibility is *Never* (`FR-071`), the user rolls up or expands via right-click context menu or hover corner grip.
- **Postconditions**: Rolled-up state is persisted across restarts and preserves orthogonal Adaptive Fade idle state.

---

### UC-12: Quick-Hide and Restore Desktop with Exclusions
- **Tier**: T1 | **Actors**: Primary User, Presenter / Screen-Sharer
- **Linked Requirements**: `FR-083`, `FR-084`, `FR-085`, `FR-086` | `NFR-004`, `NFR-027`
- **Preconditions**: Desktop displays containers and/or ungrouped icons.
- **Trigger**: User double-clicks empty desktop space (`FR-083`), presses the Quick-Hide hotkey, or selects **Quick-Hide** from the System Tray (`FR-084`).
- **Main Success Scenario**:
  1. User marked `"Active Sprint"` Portal and the Recycle Bin icon as **Exclude from Quick-Hide** (`FR-085`).
  2. User double-clicks empty desktop space; all non-excluded containers and desktop icons smoothly fade out (`FR-086`, `NFR-004`), leaving a clean wallpaper with only excluded items visible.
  3. A browser download lands on the desktop while Quick-Hidden; it is routed by Rules if enabled and remains hidden (`FR-083`).
  4. User double-clicks empty desktop space again; all hidden containers and icons fade back in at their exact prior coordinates.
- **Alternate Flows**:
  - **A1 (Reduced Motion)**: Fade transitions execute instantaneously (`NFR-027`).
- **Exception Flows**:
  - **E1 (Restart While Quick-Hidden)**: System Tray clearly indicates Quick-Hide is active so the user never thinks their desktop icons vanished.
- **Postconditions**: Visibility toggles cleanly without altering container positions or desktop files.

---

### UC-13: Navigate Desktop Pages & Bind Windows Virtual Desktops
- **Tier**: T2 (T3 for `FR-092`) | **Actors**: Primary User, Windows Shell & OS Events
- **Linked Requirements**: `FR-087`, `FR-088`, `FR-089`, `FR-090`, `FR-091`, `FR-092`, `FR-093` | `NFR-004`, `NFR-008`, `NFR-019`
- **Preconditions**: Hedges is running; user wants separate desktop canvases for different workflows.
- **Trigger**: User creates a second Desktop Page, navigates pages, or binds a Layout/Page to a Windows Virtual Desktop.
- **Main Success Scenario**:
  1. User creates Page 2 (`"Gaming & Media"`) alongside Page 1 (`"Work"`) (`FR-087`).
  2. User pins `"Downloads"` Portal at the Layout level so it remains visible across all pages (`FR-090`).
  3. User drags `"Game Launchers"` Hedge to the right screen edge; Hedges transitions to Page 2 and drops it there (`FR-089`).
  4. User swipes horizontally on the touchpad or presses desktop-focused `Alt+Left`/`Alt+Right` (or global `Ctrl+Alt+Left/Right`) to glide between pages (`FR-088`, `NFR-004`).
- **Alternate Flows**:
  - **A1 (Auto-Return to Page 1)**: After configured idle minutes, Hedges returns automatically to Page 1 (`FR-091`).
  - **A2 (Windows Virtual Desktop Binding — T3)**: User binds Layout `"Work"` to Windows Virtual Desktop 1 and `"Personal"` to Virtual Desktop 2 (`FR-092`); switching Windows Virtual Desktops switches desktop organization (`NFR-019`).
  - **A3 (Delete Page)**: User deletes Page 2; Hedges prompts to move non-pinned containers to Page 1 or unpack items to the primary desktop, leaving pinned containers intact and losing zero files (`FR-093`, `NFR-008`).
- **Exception Flows**:
  - **E1 (Windows Update Changes Internal Virtual Desktop COM API)**: Hedges detects incompatibility on startup, gracefully disables Virtual Desktop binding with a non-blocking informational notice, and continues operating normally (`FR-092`).
- **Postconditions**: Page assignments, Layout-owned pins, and Virtual Desktop bindings persist atomically.

---

### UC-14: Configure, Preview, and Execute Auto-Organization Rules
- **Tier**: T2 | **Actors**: Primary User, File System Watcher
- **Linked Requirements**: `FR-094`, `FR-095`, `FR-096`, `FR-097`, `FR-098`, `FR-099`, `FR-100`, `FR-101`, `FR-103` | `NFR-008`, `NFR-010`, `NFR-012`, `NFR-031`
- **Preconditions**: At least one target Hedge exists (or auto-create is enabled).
- **Trigger**: User creates/reorders rules in Control Center → **Rules**, runs **Run Rules Now**, or a new file lands on the desktop.
- **Main Success Scenario**:
  1. User creates Rule 1: `Filename matches "Screenshot*" OR Extension in (.png, .jpg)` → route to `"Screenshots"` Hedge (`FR-095`, `FR-096`, `FR-097`).
  2. User creates Rule 2: `Age > 14 days` → route to `"Old Desktop Items"` (evaluated on Run Rules Now or daily check `FR-096`), ordered below Rule 1 (`FR-098`).
  3. User marks `Recycle Bin`, `This PC`, and `README.txt` as excluded from rules (`FR-100`).
  4. User clicks **Preview Rules** (`FR-101`) to inspect proposed moves, then clicks **Run Rules Now** (`FR-099`).
  5. Hedges automatically captures a pre-run Snapshot (`FR-103`, `NFR-010`) and routes matching ungrouped items into target Hedges without hydrating cloud placeholders or moving files on disk (`NFR-008`, `NFR-031`).
  6. Later, `Screenshot_2026.png` is created in `FOLDERID_Desktop`; Hedges debounces and routes it automatically into `"Screenshots"` (`FR-094`).
- **Alternate Flows**:
  - **A1 (Rename or Safe-Save Inside Existing Hedge)**: User presses `F2` to rename `notes.txt` inside `"Work"`, or Word performs an atomic temp-delete-rename safe-save (`~WRL*.tmp` → `report.docx`); Hedges correlates the existing membership and keeps the file in `"Work"` (`FR-094`, `NFR-012`).
- **Exception Flows**:
  - **E1 (Unsafe Regex Pattern)**: User enters a potentially catastrophic regex; Hedges rejects or enforces linear-time/timeout-bounded execution cleanly (`FR-096`).
- **Postconditions**: Rules execute deterministically in priority order without hijacking manually grouped or edited files.

---

### UC-15: Customize Per-Container Styling (Mica, Light/Dark, Corner Radius, Background Image, Header Placement)
- **Tier**: T1/T2 | **Actors**: Primary User, Windows Shell & OS Events
- **Linked Requirements**: `FR-064`, `FR-065`, `FR-066`, `FR-067`, `FR-068`, `FR-069`, `FR-070`, `FR-071`, `FR-072`, `FR-076`, `FR-079` | `NFR-019`, `NFR-022`, `NFR-026`
- **Preconditions**: At least one container exists; Control Center or container style drawer is open.
- **Trigger**: User modifies visual styling settings globally or per container, or Windows changes system Light/Dark theme.
- **Main Success Scenario**:
  1. User sets Theme to **Auto (Match Windows)** (`FR-066`, T1) and on Windows 11 selects the **Mica-matched** translucent backdrop (`FR-064`, `NFR-019`), which stays translucent even while containers are unfocused.
  2. User adjusts Corner Radius (`12px`), Material Strength (`FR-067`), font size, icon size, and item padding (`FR-072`); every adjustment previews live on the desktop (`FR-079`).
  3. On `"Art Reference"` Portal, user applies a custom background image at 30% opacity (`FR-069`), moves the header to the **Left** edge (`FR-070`, floating breadcrumbs/filter in the top interior strip when active), and tests **Revert / Cancel** before committing (`FR-079`).
  4. When Windows switches from Light to Dark mode, Hedges updates theme-synced surfaces automatically (`FR-066`).
- **Alternate Flows**:
  - **A1 (Windows 10 Fallback)**: On Windows 10, Mica gracefully maps to Acrylic/Blur/Solid (`FR-065`, `NFR-019`).
  - **A2 (Zero Opacity & Headerless Access)**: Setting opacity to `0%` preserves hit-testing (`FR-068`); setting title bar to *Never* (`FR-071`) still allows `Alt`+drag moving and right-click management.
  - **A3 (Reset Overrides)**: Clicking **Reset to Global / Active Profile** clears per-container overrides (`FR-076`).
- **Exception Flows**:
  - **E1 (High Contrast / HDR / Multi-GPU)**: Windows High Contrast overrides custom translucency/background images (`NFR-026`); HDR and multi-GPU laptops render accurately without waking discrete GPUs at idle (`NFR-022`).
- **Postconditions**: Committed styling persists cleanly without restarting Hedges.

---

### UC-16: Copy/Paste Container Styles & Manage Named Style Profiles
- **Tier**: T1 (`FR-073`, `FR-076`) / T2 (`FR-074`, `FR-075`) | **Actors**: Primary User
- **Linked Requirements**: `FR-073`, `FR-074`, `FR-075`, `FR-076` | `NFR-010`
- **Preconditions**: User has styled at least one container or configured global visual settings.
- **Trigger**: User copies styling between containers, or saves/switches a named Style Profile.
- **Main Success Scenario**:
  1. User right-clicks a styled Hedge and selects **Copy Style** (`FR-073`).
  2. User right-clicks two other containers and selects **Paste Style**, instantly cloning colors, material, corner radius, typography, and spacing.
  3. User opens Control Center → **Appearance & Profiles** and saves the global setup as uniquely named Style Profile `"Nordic Frost"` (`FR-074`).
  4. User links `"Nordic Frost"` to Layout `"Deep Focus"` (`FR-075`); activating `"Deep Focus"` applies `"Nordic Frost"` automatically.
- **Alternate Flows**:
  - **A1 (Independent Switch & Reset)**: User switches to `"OLED Stealth"` from the System Tray (`FR-074`) and resets an overridden container back to the active profile (`FR-076`).
- **Exception Flows**:
  - **E1 (Delete Linked Profile / Duplicate Name)**: Attempting a duplicate profile name prompts for a unique name (`FR-074`); deleting a profile linked to a Layout warns the user and unlinks that Layout cleanly back to the default profile (`FR-074`, `FR-075`, `NFR-010`).
- **Postconditions**: Style Profiles and Layout links are stored atomically.

---

### UC-17: Configure Adaptive Fade Blending and Icon Tint with Eyedropper
- **Tier**: T2 | **Actors**: Primary User, Windows Shell & OS Events
- **Linked Requirements**: `FR-056`, `FR-057`, `FR-058`, `FR-059`, `FR-060`, `FR-061`, `FR-062`, `FR-063` | `NFR-003`, `NFR-004`, `NFR-023`
- **Preconditions**: Desktop displays a wallpaper and containers/icons.
- **Trigger**: User enables Adaptive Fade or Icon Tint in Control Center, or Windows changes the wallpaper.
- **Main Success Scenario**:
  1. User enables **Adaptive Fade** (`FR-056`) and adjusts Idle Fade strength and wake-up timing (`FR-057`, `FR-058`).
  2. Hedges samples wallpaper colors behind each container and softly blends idle containers (both expanded and rolled-up) into the wallpaper, smoothly waking on hover (`NFR-004`).
  3. User enables **Global Icon Tint** (`FR-059`), clicks the **Eyedropper** tool (`FR-061`) to sample a wallpaper accent pixel, and sets tint intensity to 65% (`FR-062`), tinting icons across Hedges, Portals, and ungrouped desktop items.
  4. User applies a warm amber per-container Icon Tint override on `"Urgent"` Hedge (`FR-060`).
  5. When Windows Spotlight changes the wallpaper, Hedges re-samples Adaptive Fade blending automatically within 2 seconds (`FR-063`, `NFR-003`).
- **Alternate Flows**:
  - **A1 (Animated Wallpaper Utility)**: Adaptive Fade falls back cleanly to static/throttled sampling to stay within ≤ 0.5% idle CPU (`NFR-003`, `NFR-023`).
- **Exception Flows**:
  - **E1 (Eyedropper Cancelled)**: Pressing `Esc` cancels sampling and restores the prior color.
- **Postconditions**: Adaptive Fade and Icon Tint configurations apply live and persist.

---

### UC-18: Toggle Cloud Sync Indicator and Shortcut Arrow Overlays
- **Tier**: T2 | **Actors**: Primary User
- **Linked Requirements**: `FR-077`, `FR-078` | `NFR-008`, `NFR-017`
- **Preconditions**: Desktop or Portals display cloud-synced items (e.g., OneDrive) and/or `.lnk` shortcuts.
- **Trigger**: User toggles overlay visibility options in Control Center → **Appearance**.
- **Main Success Scenario**:
  1. User enables **Hide Cloud Sync Status Badges** (`FR-077`) and **Hide Shortcut Arrows** (`FR-078`).
  2. Hedges suppresses cloud sync checkmarks/clouds and `.lnk` arrows across all icons rendered by Hedges (Hedges, Portals, and ungrouped desktop items on the Unified Desktop Canvas) without modifying Windows registry keys or underlying files (`NFR-008`, `NFR-017`).
  3. Icons refresh immediately with a clean appearance.
- **Alternate Flows**:
  - **A1 (Re-Enable Overlays)**: Toggling the options off immediately restores native badge rendering.
- **Exception Flows**:
  - **E1 (Unrecognized Third-Party Shell Overlay)**: Unrecognized overlays degrade safely without breaking icon display.
- **Postconditions**: Overlay preferences persist without requiring administrator rights.

---

### UC-19: Capture, Save, and Restore Named Layouts & Snapshots
- **Tier**: T1 (`FR-102`, `FR-103`) / T2 (`FR-104`, `FR-075`) | **Actors**: Primary User
- **Linked Requirements**: `FR-075`, `FR-102`, `FR-103`, `FR-104` | `NFR-010`
- **Preconditions**: User has arranged containers on the desktop.
- **Trigger**: User saves a uniquely named Layout, captures a manual Snapshot, or restores a previous Snapshot/Layout.
- **Main Success Scenario**:
  1. User saves the current arrangement as uniquely named Layout `"Coding Workspace"` linked to Style Profile `"Nordic Frost"` (`FR-104`, `FR-075`).
  2. User clicks **Take Snapshot Now** (`FR-102`) before experimenting.
  3. To revert, user selects the saved Snapshot (with timestamp and display topology metadata) and clicks **Restore** (`FR-102`).
  4. Hedges restores exact container geometries, tabs, and ungrouped icon positions while keeping rolling automatic backups pruned to the last 20 snapshots / 30 days (`FR-103`, `NFR-010`).
- **Alternate Flows**:
  - **A1 (Quick Layout Switch)**: User switches Layouts from the System Tray in one click.
- **Exception Flows**:
  - **E1 (Items Deleted Since Snapshot)**: Missing files are skipped silently; newer items remain visible ungrouped.
- **Postconditions**: Desktop accurately reflects the restored Snapshot or selected Layout.

---

### UC-20: Handle Multi-Monitor Display Setup Changes, Mixed-DPI, and Off-Screen Recovery
- **Tier**: T1 (`FR-105`, `FR-109`, `FR-110`) / T2 (`FR-106`, `FR-107`, `FR-108`) | **Actors**: Primary User, Windows Shell & OS Events
- **Linked Requirements**: `FR-105`, `FR-106`, `FR-107`, `FR-108`, `FR-109`, `FR-110` | `NFR-021`, `NFR-022`, `NFR-023`
- **Preconditions**: User operates a multi-monitor workstation (including monitors at negative coordinates) or a laptop with an external dock.
- **Trigger**: User positions containers across mixed-DPI displays, changes resolution, or docks/undocks monitors.
- **Main Success Scenario**:
  1. User positions containers across a 200% laptop display and a 100% 4K external monitor located at negative X coordinates (`FR-105`, `FR-109`, `NFR-021`); Hedges identifies this topology via hardware target/path IDs and serial/EDID hashes as Display Setup `"Desk Dock"` (`FR-106`).
  2. User undocks the laptop; Hedges debounces transient DisplayPort HPD events (~1.5–2 s) (`FR-107`) and then automatically applies `"Laptop Mobile"` Layout (or shows a toast prompt).
  3. On re-dock, `"Desk Dock"` restores exact dual-monitor coordinates without drift (`FR-106`, `NFR-021`, `NFR-022`).
- **Alternate Flows**:
  - **A1 (Resolution Change Scaling)**: Resolution changes apply the user's chosen strategy (Preserve DIP Size & Anchor vs. Proportional Scale) (`FR-108`) while respecting taskbar bounds (`NFR-023`).
  - **A2 (Manual Off-Screen Recovery)**: Clicking **Gather Off-Screen Containers to Primary Monitor** brings any stranded container onto the primary display (`FR-110`).
- **Exception Flows**:
  - **E1 (Unseen Display Topology)**: Hedges captures a pre-change Snapshot, clamps visible containers within work areas, and offers to save the new topology.
- **Postconditions**: All containers stay crisp, reachable, and aligned across monitor configurations.

---

### UC-21: Recover Gracefully from Windows Explorer Restart or Offline Network Paths
- **Tier**: T1 | **Actors**: Windows Shell & OS Events, File System Watcher, Primary User
- **Linked Requirements**: `FR-025`, `FR-034`, `FR-103` | `NFR-008`, `NFR-009`, `NFR-011`, `NFR-012`
- **Preconditions**: Hedges is running with active Hedges and a Portal bound to a NAS/removable path.
- **Trigger**: `explorer.exe` restarts/crashes, or a NAS/USB drive disconnects.
- **Main Success Scenario**:
  1. Windows Explorer restarts; Hedges detects desktop host recreation across Win10 or Win11 24H2 and restores all containers cleanly within ≤ 2.0 seconds (`NFR-009`) with zero file loss (`NFR-008`).
  2. Independently, `\\NAS\Media` goes offline; because Portal I/O is asynchronous (`NFR-011`), the rest of the desktop stays fluid while the affected Portal displays an offline banner with **Retry**, **Change Folder**, and **Remove Portal** (`FR-034`).
  3. When the NAS reconnects, the Portal resumes live file watching (`FR-025`).
- **Alternate Flows**:
  - **A1 (Folder Deleted Externally)**: Banner offers **Recreate Folder**, **Change Folder**, or **Remove Portal**.
- **Exception Flows**:
  - **E1 (Explorer Crash Loop)**: Hedges applies exponential backoff on re-attachment and preserves the latest Snapshot (`FR-103`, `NFR-012`).
- **Postconditions**: Desktop stays stable, responsive, and recoverable without rebooting.

---

### UC-22: Customize Global Hotkeys, System Tray Actions, Startup, and Pause Mode
- **Tier**: T1 | **Actors**: Primary User, Windows Shell & OS Events
- **Linked Requirements**: `FR-112`, `FR-113`, `FR-114`, `FR-115`, `FR-121`, `FR-125` | `NFR-003`, `NFR-014`, `NFR-015`, `NFR-017`, `NFR-032`
- **Preconditions**: Hedges is running in the System Tray under standard user privileges (`NFR-017`).
- **Trigger**: User opens Control Center, configures hotkeys/startup, launches a full-screen game, or toggles Pause Mode.
- **Main Success Scenario**:
  1. User opens Control Center (`FR-112`, progressively displaying enabled tier panels), confirms **Launch at Windows Sign-In** (`FR-121`), and customizes global hotkeys with live conflict detection (`FR-113`).
  2. When the user launches a full-screen D3D game, Hedges detects `SHQueryUserNotificationState` (`FR-125`) and suppresses toasts, animations, and polling (`NFR-003`).
  3. Later, user right-clicks the System Tray (`FR-114`) and toggles **Pause Hedges** (`FR-115`); Hedges suspends the Unified Desktop Canvas and restores native Explorer desktop icon visibility (`NFR-032`), then resumes cleanly back to the exact pre-pause state.
- **Alternate Flows**:
  - **A1 (Reset Hotkeys)**: Clicking **Reset to Defaults** restores non-colliding default hotkeys (`FR-113`).
- **Exception Flows**:
  - **E1 (OS Hotkey Conflict)**: Conflicts with already-registered hotkeys are flagged inline and rejected cleanly.
- **Postconditions**: Runtime behavior respects user preferences with zero telemetry/ads (`NFR-014`, `NFR-015`).

---

### UC-23: Automate Portals, Layouts, Profiles, and States via CLI
- **Tier**: T3 | **Actors**: Automation Script / CLI User
- **Linked Requirements**: `FR-117`, `FR-118`, `FR-119` | `NFR-017`, `NFR-020`, `NFR-028`
- **Preconditions**: Hedges is running (native x64 or ARM64 `NFR-020`) in the current user session (`NFR-017`).
- **Trigger**: A script, Stream Deck macro, or terminal invokes `hedges.exe`.
- **Main Success Scenario**:
  1. Macro runs `hedges privacy on` and `hedges layout apply "Streaming Clean"` (`FR-118`, `FR-119`); the CLI communicates over a current-user-SID-ACL'd IPC pipe (`NFR-017`, `NFR-028`) and exits `0`.
  2. Script runs `hedges portal create --path "D:\Work\ClientX" --monitor primary --x=-1920 --y 80 --width 420 --height 320 --create-dir` (`FR-117`), creating the directory if missing and spawning the Portal at those DIP coordinates.
  3. Script queries `hedges portal list --json` and later closes it via `hedges portal close --path "D:\Work\ClientX"` (`FR-117`).
- **Alternate Flows**:
  - **A1 (Switch Profile / Run Rules / Peek / Quick-Hide)**: `hedges profile apply "Daylight Mica"`, `hedges rules run`, `hedges peek`, and `hedges quickhide toggle` execute deterministically (`FR-118`, `FR-119`).
- **Exception Flows**:
  - **E1 (Invalid Args / Host Stopped / Unknown Target)**: CLI writes diagnostics to `stderr` and exits with documented codes (`2` invalid args, `3` host not running, `4` target not found).
- **Postconditions**: Desktop state reflects scripted commands reliably.

---

### UC-24: Export/Import Portable Configurations and Perform Clean Uninstallation
- **Tier**: T1 (`FR-120`) / T3 (`FR-116`) | **Actors**: Primary User
- **Linked Requirements**: `FR-116`, `FR-120` | `NFR-008`, `NFR-010`, `NFR-013`, `NFR-014`, `NFR-030`, `NFR-032`
- **Preconditions**: User has configured Hedges and wants to migrate to another PC or uninstall.
- **Trigger**: User exports/imports a portable bundle in Control Center, or runs the Windows uninstaller.
- **Main Success Scenario**:
  1. User exports Layouts, Style Profiles, Rules, Hotkeys, Settings, and custom container background images into `my-setup.hedges.zip` (`FR-116`, versioned schema `NFR-030`).
  2. On a new PC, user imports `my-setup.hedges.zip`; Hedges validates the schema, captures a pre-import Snapshot (`NFR-010`), unpacks custom images, and prompts to remap machine-specific Portal folder paths (`FR-116`).
  3. Separately, uninstalling Hedges via Windows Settings (`FR-120`) restores native Windows desktop icons and original Explorer view flags (`NFR-008`, `NFR-032`), removes all startup entries and hooks (`NFR-013`), and asks whether to keep or delete `%APPDATA%\Hedges`.
- **Alternate Flows**:
  - **A1 (Selective Import)**: User imports only Style Profiles and Rules while preserving the target PC's Layouts.
- **Exception Flows**:
  - **E1 (Corrupt Archive / Schema Error)**: Import validates before mutating state and reports actionable errors cleanly (`NFR-010`).
- **Postconditions**: Configuration migrates locally with zero cloud/telemetry dependency (`NFR-014`), or uninstallation leaves the Windows desktop completely clean.

---

### UC-25: Operate Hedges with Keyboard Navigation, High Contrast, and Reduced Motion
- **Tier**: T1/T2 | **Actors**: Primary User, Windows Shell & OS Events
- **Linked Requirements**: `FR-006`, `FR-007`, `FR-020`, `FR-086`, `FR-112`, `FR-113` | `NFR-024`, `NFR-025`, `NFR-026`, `NFR-027`, `NFR-029`
- **Preconditions**: User relies on keyboard navigation, a screen reader (Narrator/NVDA), Windows High Contrast, Reduced Motion, IME input, or RTL/Unicode locales.
- **Trigger**: User operates Hedges via keyboard with OS accessibility settings active.
- **Main Success Scenario**:
  1. User enables Windows **High Contrast** and turns off **Animation effects**; Hedges adapts borders/text to the High Contrast system palette (`NFR-026`) and switches transitions to instant (`FR-086`, `NFR-027`).
  2. User cycles focus among containers, navigates items with arrow keys (`FR-006`, `NFR-024`), renames a Hedge with `F2` (`FR-007`), switches tabs with `Ctrl+Tab` (`FR-020`), and opens the active window System Menu with `Alt+Space` unimpeded (`NFR-024`).
  3. Screen reader announces accurate UIA names/states across containers and Control Center (`FR-112`, `FR-113`, `NFR-025`).
  4. CJK/emoji filenames, Windows IME switching (`Win+Space`), and RTL layouts operate cleanly (`NFR-029`).
- **Alternate Flows**:
  - **A1 (Disable High Contrast)**: Turning off High Contrast restores the active Style Profile immediately.
- **Exception Flows**:
  - **E1 (Focus in Empty Container)**: `Tab`/`F6` always escapes focus cleanly to the next container or desktop.
- **Postconditions**: Full functionality remains accessible without mouse precision or visual translucency cues.

---

## 3. Per-ID Bidirectional Traceability & Verification Mapping

### 3.1 Functional Requirements (`FR-001`–`FR-126`) → Use Cases

| FR ID | Use Case(s) | FR ID | Use Case(s) | FR ID | Use Case(s) | FR ID | Use Case(s) |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `FR-001` | `UC-02` | `FR-033` | `UC-06` | `FR-065` | `UC-15` | `FR-097` | `UC-14` |
| `FR-002` | `UC-02` | `FR-034` | `UC-21` | `FR-066` | `UC-15` | `FR-098` | `UC-14` |
| `FR-003` | `UC-02` | `FR-035` | `UC-05` | `FR-067` | `UC-15` | `FR-099` | `UC-14` |
| `FR-004` | `UC-02` | `FR-036` | `UC-05` | `FR-068` | `UC-15` | `FR-100` | `UC-14` |
| `FR-005` | `UC-02` | `FR-037` | `UC-08` | `FR-069` | `UC-15` | `FR-101` | `UC-14` |
| `FR-006` | `UC-02`, `UC-25` | `FR-038` | `UC-08` | `FR-070` | `UC-15` | `FR-102` | `UC-19` |
| `FR-007` | `UC-02`, `UC-25` | `FR-039` | `UC-08` | `FR-071` | `UC-15` | `FR-103` | `UC-01`, `UC-14`, `UC-19`, `UC-21` |
| `FR-008` | `UC-02` | `FR-040` | `UC-08` | `FR-072` | `UC-15` | `FR-104` | `UC-19` |
| `FR-009` | `UC-03` | `FR-041` | `UC-08` | `FR-073` | `UC-16` | `FR-105` | `UC-20` |
| `FR-010` | `UC-03`, `UC-07` | `FR-042` | `UC-09` | `FR-074` | `UC-16` | `FR-106` | `UC-20` |
| `FR-011` | `UC-03` | `FR-043` | `UC-09` | `FR-075` | `UC-16`, `UC-19` | `FR-107` | `UC-20` |
| `FR-012` | `UC-01`, `UC-03` | `FR-044` | `UC-09` | `FR-076` | `UC-15`, `UC-16` | `FR-108` | `UC-20` |
| `FR-013` | `UC-02` | `FR-045` | `UC-09` | `FR-077` | `UC-18` | `FR-109` | `UC-20` |
| `FR-014` | `UC-04` | `FR-046` | `UC-09` | `FR-078` | `UC-18` | `FR-110` | `UC-20` |
| `FR-015` | `UC-04` | `FR-047` | `UC-09` | `FR-079` | `UC-15` | `FR-111` | `UC-01` |
| `FR-016` | `UC-04` | `FR-048` | `UC-09` | `FR-080` | `UC-11` | `FR-112` | `UC-01`, `UC-22`, `UC-25` |
| `FR-017` | `UC-04` | `FR-049` | `UC-09`, `UC-10` | `FR-081` | `UC-11` | `FR-113` | `UC-22`, `UC-25` |
| `FR-018` | `UC-04` | `FR-050` | `UC-10` | `FR-082` | `UC-11` | `FR-114` | `UC-22` |
| `FR-019` | `UC-04` | `FR-051` | `UC-10` | `FR-083` | `UC-12` | `FR-115` | `UC-22` |
| `FR-020` | `UC-04`, `UC-25` | `FR-052` | `UC-10` | `FR-084` | `UC-12` | `FR-116` | `UC-24` |
| `FR-021` | `UC-04` | `FR-053` | `UC-10` | `FR-085` | `UC-12` | `FR-117` | `UC-23` |
| `FR-022` | `UC-04`, `UC-11` | `FR-054` | `UC-10` | `FR-086` | `UC-11`, `UC-12`, `UC-25` | `FR-118` | `UC-23` |
| `FR-023` | `UC-05` | `FR-055` | `UC-10` | `FR-087` | `UC-13` | `FR-119` | `UC-23` |
| `FR-024` | `UC-05` | `FR-056` | `UC-17` | `FR-088` | `UC-13` | `FR-120` | `UC-24` |
| `FR-025` | `UC-05`, `UC-21` | `FR-057` | `UC-17` | `FR-089` | `UC-13` | `FR-121` | `UC-01`, `UC-22` |
| `FR-026` | `UC-07` | `FR-058` | `UC-17` | `FR-090` | `UC-13` | `FR-122` | `UC-05` |
| `FR-027` | `UC-07` | `FR-059` | `UC-17` | `FR-091` | `UC-13` | `FR-123` | `UC-02` |
| `FR-028` | `UC-05` | `FR-060` | `UC-17` | `FR-092` | `UC-13` | `FR-124` | `UC-03`, `UC-07` |
| `FR-029` | `UC-05` | `FR-061` | `UC-17` | `FR-093` | `UC-13` | `FR-125` | `UC-10`, `UC-22` |
| `FR-030` | `UC-05` | `FR-062` | `UC-17` | `FR-094` | `UC-14` | `FR-126` | `UC-03`, `UC-05` |
| `FR-031` | `UC-06` | `FR-063` | `UC-17` | `FR-095` | `UC-14` | | |
| `FR-032` | `UC-06` | `FR-064` | `UC-15` | `FR-096` | `UC-14` | | |

### 3.2 Runtime Non-Functional Requirements → Use Cases

| NFR ID | Verified In Use Case(s) | NFR ID | Verified In Use Case(s) | NFR ID | Verified In Use Case(s) |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `NFR-003` | `UC-17`, `UC-22` | `NFR-013` | `UC-24` | `NFR-024` | `UC-04`, `UC-08`, `UC-25` |
| `NFR-004` | `UC-02`, `UC-04`, `UC-10`, `UC-11`, `UC-12`, `UC-13`, `UC-17` | `NFR-014` | `UC-09`, `UC-22`, `UC-24` | `NFR-025` | `UC-09`, `UC-25` |
| `NFR-005` | `UC-01` | `NFR-015` | `UC-22` | `NFR-026` | `UC-15`, `UC-25` |
| `NFR-006` | `UC-06` | `NFR-016` | `UC-08`, `UC-09` | `NFR-027` | `UC-11`, `UC-12`, `UC-25` |
| `NFR-007` | `UC-08` | `NFR-017` | `UC-03`, `UC-07`, `UC-18`, `UC-22`, `UC-23` | `NFR-028` | `UC-23` |
| `NFR-008` | `UC-01`, `UC-02`, `UC-03`, `UC-07`, `UC-13`, `UC-14`, `UC-18`, `UC-21`, `UC-24` | `NFR-019` | `UC-13`, `UC-15` | `NFR-029` | `UC-25` |
| `NFR-009` | `UC-21` | `NFR-020` | `UC-23` | `NFR-030` | `UC-24` |
| `NFR-010` | `UC-01`, `UC-14`, `UC-16`, `UC-19`, `UC-24` | `NFR-021` | `UC-02`, `UC-20` | `NFR-031` | `UC-05`, `UC-06`, `UC-08`, `UC-14` |
| `NFR-011` | `UC-05`, `UC-21` | `NFR-022` | `UC-10`, `UC-15`, `UC-20` | `NFR-032` | `UC-01`, `UC-22`, `UC-24` |
| `NFR-012` | `UC-03`, `UC-05`, `UC-07`, `UC-14`, `UC-21` | `NFR-023` | `UC-17`, `UC-20` | | |

### 3.3 Build, Soak & Release Quality-Gate Verification (Non-UI NFRs)

Non-functional requirements that govern packaging, long-duration stability, and signing cannot be verified by a single interactive user flow and are enforced via automated CI/Release gates:

| NFR ID | Quality Gate | Verification Method |
| :--- | :--- | :--- |
| `NFR-001` | **CI Packaging Gate** | Measure installed payload size on x64 and ARM64 release artifacts; fail CI if > 25 MB. |
| `NFR-002` | **7-Day Soak & Memory Gate** | Automated 6-container idle benchmark (Control Center closed) measuring working set ≤ 60 MB, LRU cache cap enforcement, and zero monotonic heap growth across 168 hours. |
| `NFR-018` | **Release Signing Gate** | Verify Authenticode signature validity, reproducible build hash check, and clean Defender/SmartScreen scan on release binaries and installer. |
