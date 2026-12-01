# 03 — Non-Functional Requirements Specification

Each non-functional requirement (`NFR-001`–`NFR-032`) specifies a measurable quality attribute, boundary condition, or engineering constraint that applies across Hedges regardless of the implementation technology selected in Phase 1.

---

## 1. Lightweight Footprint & Performance (`NFR-001`–`NFR-007`)

*Engineered for lightweight performance, low idle resource usage, and modern Windows 10/11 integration.*

| ID | Category | Title | Target Metric & Verification Criteria |
| :--- | :--- | :--- | :--- |
| **NFR-001** | Footprint | Compact Binary & Installer Size | The installed application binary payload shall target **≤ 25 MB** on disk (excluding OS-provided runtimes), avoiding bundled browser runtimes (e.g., Electron) or multi-hundred-MB self-contained frameworks so installation and updates remain fast and lean. |
| **NFR-002** | Footprint | Low Idle Memory Footprint & Bounded Caches | With 6 typical containers active (4 Hedges + 2 Portals holding ~150 total items) and the Control Center closed, total resident working set memory at idle shall remain **≤ 60 MB** (stretch target ≤ 35 MB), icon/thumbnail caches shall enforce strict LRU memory caps, and 7-day soak tests shall exhibit zero unbounded memory growth. |
| **NFR-003** | Performance | Negligible Idle CPU & Battery Impact | Measured as a 60-second average on a baseline 4-core modern mobile CPU (e.g., Core i5 / Ryzen 5 / Snapdragon X), idle desktop CPU usage (or when occluded by full-screen apps/games) shall remain **≤ 0.5%**, suspending background animations and wallpaper polling while occluded or on battery saver mode. |
| **NFR-004** | Performance | Smooth High-Refresh-Rate Animations | Interactive animations (Roll-Up, Quick-Hide, Peek, Desktop Page swipe, Adaptive Fade wake-up, drag-and-drop snapping) shall pace cleanly to the active display's native refresh rate (**60 Hz through 240 Hz**) with **p99 frame time ≤ 1× the active refresh interval** (≤ 16.6 ms at 60 Hz, ≤ 8.3 ms at 120 Hz, ≤ 4.1 ms at 240 Hz). |
| **NFR-005** | Performance | Fast Cold Startup (Async Remote Hydration) | Hedges shall initialize, restore the local desktop layout, and become interactive within **≤ 1.5 seconds** of sign-in or manual launch; slow UNC/cloud Folder Portals shall hydrate asynchronously (`NFR-011`) and never block the 1.5-second local readiness SLA. |
| **NFR-006** | Performance | Portal Live Search & Filter Latency | Typing into a Folder Portal's live filter bar (`FR-031`) on a directory containing **1,000 items** shall update visible filtered results within **≤ 50 ms** per keystroke without dropping input characters. |
| **NFR-007** | Performance | Global Quick Search Latency | Invoking Global Quick Search (`FR-037`) and filtering across **2,500 indexed items** spanning Hedges, Portals, and tabs shall present ranked results within **≤ 100 ms**. |

---

## 2. Windows Shell Safety & Reliability (`NFR-008`–`NFR-013`, `NFR-031`–`NFR-032`)

| ID | Category | Title | Target Metric & Verification Criteria |
| :--- | :--- | :--- | :--- |
| **NFR-008** | Reliability | Zero Destructive File Mutation | Hedges shall **never** corrupt, orphan, or delete real user files or shortcuts during container creation, deletion, sorting, rule execution, crashes, or updates. Virtual Hedges shall only store Shell PIDL metadata references to native desktop items. |
| **NFR-009** | Reliability | Graceful `explorer.exe` Restart & Crash Recovery | If Windows Explorer (`explorer.exe`) restarts, crashes, or reloads desktop host windows (`TaskbarCreated` / desktop host recreation across Win10 and Win11 24H2), Hedges shall automatically re-attach and restore all containers cleanly within **≤ 2.0 seconds** without requiring user intervention. |
| **NFR-010** | Reliability | Atomic Configuration Persistence | All layout, snapshot, profile, and rule saves shall use atomic write-to-temp-and-rename semantics with at least one rolling `.bak` previous-known-good file so an unexpected power loss or crash never corrupts user configuration. |
| **NFR-011** | Reliability | Non-Blocking Async I/O for Slow/Offline Paths | All file-system enumeration, thumbnail extraction, icon loading, and UNC/cloud directory watches in Folder Portals shall run asynchronously off the UI thread so an unresponsive NAS, sleeping HDD, or offline cloud folder never freezes the desktop or other containers. |
| **NFR-012** | Reliability | Graceful File-Lock & Permission Handling | Attempting to move, rename, or route a file that is locked by another process, undergoing atomic editor safe-save, or protected by OS/UAC permissions (e.g., `FOLDERID_PublicDesktop`) shall delegate cleanly to Windows Shell `IFileOperation` or fail gracefully with an actionable user notification rather than crashing or looping infinitely. |
| **NFR-013** | Reliability | Clean Uninstall & Residual Hygiene | Uninstalling Hedges shall leave zero orphaned Shell hooks, zero startup entries, zero broken desktop icon states, and restore all user desktop icons to visible native positions (`FR-120`). |
| **NFR-031** | Reliability | Zero Cloud Files On-Demand Accidental Hydration | Hedges shall inspect Windows cloud-placeholder attributes (`FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS`, `FILE_ATTRIBUTE_RECALL_ON_OPEN`, `FILE_ATTRIBUTE_OFFLINE`) and **never** trigger accidental download/hydration of OneDrive, Dropbox, Google Drive, or iCloud cloud-only files during Portal enumeration (`FR-023`), thumbnail extraction, recursive filtering (`FR-033`), Global Quick Search indexing (`FR-038`), or Auto-Organize rule evaluation (`FR-094`). |
| **NFR-032** | Compatibility | Windows Explorer Desktop View State Compatibility | Hedges shall detect and record the user's native Explorer desktop view flags (*Show desktop icons* On/Off and *Auto-arrange icons* On/Off) on launch, never fight Explorer's native desktop state while running, and cleanly restore the original Explorer flags upon Pause (`FR-115`) and Uninstall (`FR-120`). |

---

## 3. Privacy, Security & Consumer Trust (`NFR-014`–`NFR-018`)

| ID | Category | Title | Target Metric & Verification Criteria |
| :--- | :--- | :--- | :--- |
| **NFR-014** | Trust | Strictly Zero Telemetry & Local-First Operation | Hedges shall collect **zero telemetry, zero analytics, zero crash uploads, and zero usage tracking**, and shall require **zero network connectivity** for 100% of functionality (matching `01` Section 6 unconditionally). |
| **NFR-015** | Trust | Zero Ads, Upsells, Accounts, or DRM | Hedges shall contain no sign-in walls, commercial license checks, nagging trial banners, or third-party software cross-promotions. |
| **NFR-016** | Privacy | Screen-Capture & Metadata Protection for Privacy Mode | When **Privacy Mode** (`FR-042`–`FR-049`) is actively masking content, the rendered framebuffer captured by standard desktop/window capture tools (Microsoft Teams, Zoom, Discord, OBS, Windows Snipping Tool) shall display only the masked/blurred/redacted representation across all containers and ungrouped desktop items, and hover tooltips/infotips plus UIA item names shall be redacted/gated so original filenames are never leaked. |
| **NFR-017** | Security | Least-Privilege Non-Elevated Runtime & IPC Isolation | Normal runtime operation (Hedges, Portals, Privacy Mode, Peek, Hotkeys, Startup registration, and CLI commands) shall execute under **standard non-administrator user privileges** without UAC elevation. Local IPC pipes for CLI (`FR-117`–`FR-119`) shall enforce DACLs restricted strictly to the current user's Windows SID. Any user-initiated file mutation targeting a protected directory (e.g., `FOLDERID_PublicDesktop`) shall delegate to Windows Shell `IFileOperation` for per-operation OS UAC consent. |
| **NFR-018** | Security | Code-Signing & Windows SmartScreen Readiness | Release installers and executables shall be structured for standard Authenticode code signing and clean reproducible builds to minimize false-positive Windows Defender / Smart App Control friction during consumer installation. |

---

## 4. OS & Display Compatibility (`NFR-019`–`NFR-023`)

| ID | Category | Title | Target Metric & Verification Criteria |
| :--- | :--- | :--- | :--- |
| **NFR-019** | Compatibility | Windows 10 & Windows 11 Support | Hedges shall support **Windows 10 (version 1903+)** and **Windows 11 (22H2 / 23H2 / 24H2+)**, automatically enabling Windows 11 Mica-matched styling and rounded corners on Windows 11 and falling back gracefully to Acrylic/Blur/Solid on Windows 10. |
| **NFR-020** | Compatibility | Native x64 and ARM64 Architecture Support | Hedges shall compile and ship natively for both **x86_64 (Intel/AMD)** and **ARM64 (Windows-on-ARM / Snapdragon)** without relying on x64 emulation overhead. |
| **NFR-021** | Display | Per-Monitor DPI Awareness v2 | Hedges shall declare and implement **Per-Monitor DPI Awareness v2**, rendering crisp icons, borders, and text across heterogeneous scaling factors (100%–250%) and negative virtual monitor coordinates with zero coordinate drift during cross-monitor drags or display switches. |
| **NFR-022** | Display | HDR, Multi-GPU & Full-Screen Game Coexistence | Hedges shall render accurate colors and transparency on **HDR** displays and hybrid/multi-GPU laptops (avoiding unnecessary discrete-GPU wakeups when idle), and shall never steal focus from, flicker over, or degrade frame pacing of borderless/exclusive full-screen games or presentations (`FR-125`). |
| **NFR-023** | Compatibility | Taskbar & Wallpaper Engine Coexistence | Hedges shall respect Windows taskbar positioning (bottom, top, left, right, auto-hide) on every monitor and coexist cleanly with Windows Spotlight, slideshows, and popular third-party animated wallpaper utilities without z-order fights. |

---

## 5. Accessibility & Usability (`NFR-024`–`NFR-027`)

| ID | Category | Title | Target Metric & Verification Criteria |
| :--- | :--- | :--- | :--- |
| **NFR-024** | Accessibility | Full Keyboard Accessibility | Every core workflow—focusing containers, navigating items, switching tabs (`Ctrl+Tab`), filtering portals (`Ctrl+F`), triggering Peek/Quick-Hide/Privacy, and using the Control Center—shall be operable entirely via keyboard without overriding standard OS accessibility chords (such as `Alt+Space`), with clear visible focus indicators. |
| **NFR-025** | Accessibility | Screen-Reader & UI Automation Support | The Control Center, System Tray menus, Quick Search overlay, and container headers/tabs/items shall expose accurate **Windows UI Automation (UIA)** names, roles, and states for Narrator, NVDA, and JAWS—while respecting Privacy Mode redaction (`NFR-016`) when items are masked. |
| **NFR-026** | Accessibility | Windows High Contrast Theme Compliance | When a Windows High Contrast theme is active, Hedges shall disable conflicting translucency/tint/background-image overrides and honor system High Contrast foreground, background, border, and selection colors so all text maintains ≥ 7:1 contrast. |
| **NFR-027** | Accessibility | Reduced-Motion Preference Compliance | Hedges shall observe the Windows system animation setting (`SPI_GETCLIENTAREAANIMATION` / *Animation effects* off) and immediately replace slide/fade/roll animations with crisp instant transitions. |

---

## 6. Maintainability, Localization & Future Extensibility (`NFR-028`–`NFR-030`)

| ID | Category | Title | Target Metric & Verification Criteria |
| :--- | :--- | :--- | :--- |
| **NFR-028** | Architecture | Implementation-Agnostic Core Boundaries | The specification and subsequent Phase 1 architecture shall decouple core domain logic (Layouts, Rules, Profiles, State Machine, CLI command routing) from Windows Shell/Rendering adapters so core logic can be verified through automated unit and integration tests. |
| **NFR-029** | Localization | I18N, UTF-8, IME & RTL Readiness | All user-facing UI strings shall be externalized into resource tables supporting full Unicode/UTF-8 filenames (including CJK and emoji), locale-aware sorting/date formatting, unbroken Windows IME/keyboard-layout switching, and Right-to-Left (RTL) layout mirroring. |
| **NFR-030** | Extensibility | Future Widget Container Extension Point | The container domain schema, serialization format (versioned JSON), and lifecycle state machine shall model containers polymorphically (`Container` → `LeafContainer` → `HedgeGroup`, `FolderPortal`; and `TabStack`) so future Backlog **Extensible Widget Containers** (Sticky Notes, To-Do, Media Preview, Clock) can be added cleanly in v2+ without breaking existing user layouts or file/folder schemas. |
