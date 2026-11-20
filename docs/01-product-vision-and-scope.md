# 01 — Product Vision, Scope & Competitive Benchmark

## 1. Product Vision

**Hedges** gives Windows 10 and Windows 11 users a calm, fast, distraction-free desktop without forcing them to choose between **powerful rule-driven desktop grouping** (Stardock Fences 7) and **lightweight, customizable folder-mirroring widgets** (Portals).

Hedges is guided by five core design principles:

1. **Non-Destructive & Shell-Safe**: Hedges never corrupts, permanently hides, or destructively moves user files behind proprietary storage. Native files stay in their real Windows Desktop directories (`FOLDERID_Desktop` and `FOLDERID_PublicDesktop`, fully OneDrive Known Folder Move safe); uninstalling or pausing Hedges cleanly restores the standard Windows desktop.
2. **Unified Virtual + Folder Model**: Users can combine **Hedges** (virtual groups over native desktop items and virtual Shell objects, automated by Rules) and **Portals** (live interactive windows into any real directory anywhere on disk, LAN, or cloud sync) seamlessly—even inside the same **Tab Stack**.
3. **Zero Bloat, Zero Telemetry, Consumer-First**: Inspired by the lightweight ethos of Portals and modern open-source Windows 11 organizers, Hedges carries zero commercial DRM, zero account sign-in, zero cross-promotional upsells, and **zero telemetry**.
4. **Windows 11 Native Aesthetics with Windows 10 Grace**: Embraces Windows 11 Mica-matched translucency, rounded corners, dynamic Light/Dark theming, and Per-Monitor DPI v2, while degrading gracefully to Acrylic/Blur/Solid styles on Windows 10.
5. **Keyboard, Presentation & Script Friendly**: Built for modern workflows—instant screen-sharing privacy (**Privacy Mode**), instant over-window file access (**Peek**), universal **Quick Search**, non-colliding OS-respectful hotkeys, and scriptable **CLI Automation**.

---

## 2. Terminology & Ubiquitous Language

| Term | Definition |
| :--- | :--- |
| **Hedge** | A resizable, movable, labeled virtual container on the desktop that organizes items residing in the user's Windows Desktop folders (`FOLDERID_Desktop` and `FOLDERID_PublicDesktop`) as well as virtual Shell namespace objects (e.g., Recycle Bin, This PC, Network) without altering file-system paths. |
| **Portal** *(Folder Portal)* | A desktop container bound to any local, UNC network, or cloud-synced directory, mirroring its live contents and supporting Icon/List/Details views, in-place navigation, live filtering, and direct file operations without hydrating cloud-only placeholder files. |
| **Container** | Generic supertype referring to a **Hedge**, a **Portal**, or a **Tab Stack** (and cleanly extensible via `LeafContainer` in the future for **Widget Containers**). |
| **Unified Desktop Canvas** | Hedges' managed desktop rendering layer, which renders both grouped containers and ungrouped desktop items consistently while active and unpaused—ensuring Privacy Mode, Global Icon Tint, and Cloud Badge Hiding apply uniformly without leaking ungrouped items on native `SysListView32`. |
| **Tab Stack** | A single container window housing two or more leaf containers (**Hedges** and/or **Portals**) selectable via tab headers (never nested inside another Tab Stack). |
| **Desktop Page** | A horizontal virtual desktop canvas managed by Hedges, allowing users to swipe or switch between separate sets of non-pinned containers. |
| **Layout** | A uniquely named, savable workspace arrangement containing pages, pinned containers, container geometries, and an optionally linked **Style Profile**. |
| **Snapshot** | A point-in-time backup of the active desktop layout, ungrouped icon positions, and container states (captured manually or automatically before major changes) for instant rollback. |
| **Style Profile** | A uniquely named, reusable visual preset (theme, material, colors, opacity, corner radius, typography, spacing, icon tint, Chameleon settings). |
| **Display Setup** | A saved monitor topology signature (hardware monitor target/path IDs, serial/EDID hashes, count, resolutions, scaling, arrangement) mapped to a preferred Layout. |

---

## 3. Target Consumer Personas

1. **The Everyday Organizer ("Clutter Tamer")**  
   Accumulates downloads, screenshots, installers, and shortcuts on the desktop. Wants one-click onboarding, automatic sorting rules, New Item inside Hedge, and Roll-Up / Quick-Hide so the desktop stays clean effortlessly.
2. **The Remote Worker & Presenter ("Screen-Sharer")**  
   Frequently shares their screen in Teams, Zoom, Discord, or OBS. Relies on **Privacy Mode** (including Strict Presentation Lock covering both containers and ungrouped desktop icons), **Quick-Hide**, and **Peek** to grab files without exposing private desktop clutter.
3. **The Multi-Monitor & Laptop Commuter ("Docking Power User")**  
   Switches daily between a HiDPI laptop panel and a multi-monitor desk dock. Demands rock-solid **Display Setups** (immune to DisplayPort sleep/wake glitches), automatic **Snapshots**, Per-Monitor DPI accuracy, and zero scrambled icons on resolution changes.
4. **The Aesthetic Minimalist ("Desktop Customizer")**  
   Cares deeply about clean wallpapers and visual harmony. Uses **Windows 11 Mica**, **Dynamic Light/Dark Mode**, **Chameleon**, **Icon Tint + Eyedropper**, **Cloud Sync Badge Hiding**, **Custom Background Images**, **Style Profiles**, and **Copy/Paste Style**.
5. **The Workflow Automator ("Power User")**  
   Uses deep folder hierarchies, keyboard launchers, Virtual Desktops, AutoHotkey, or Stream Deck. Relies on **Folder Portals** with **Live Filtering** and **Home** navigation, **Global Quick Search**, **Tabbed Portals**, and **CLI Automation**.

---

## 4. Competitive Benchmark & Feature Synthesis Matrix

Hedges targets **100% consumer feature parity with Stardock Fences 7** while integrating the best differentiators from **Portals** (`portals-app.com`), **iTop Easy Desktop**, **Nimi Places**, and lightweight modern Windows 11 organizers (**Deskora**, **PecoFence / Racks**).

| Capability | Stardock Fences 7 | Portals (`portals-app.com`) | iTop Easy Desktop | Nimi Places | **Hedges Target & Exact Tiers** | Requirement IDs |
| :--- | :---: | :---: | :---: | :---: | :--- | :--- |
| Virtual Desktop Grouping ("Hedges") | Full | No (Folder-only) | Full | Partial | **T1 Core** (`FR-005` edge margins in **T2**) | `FR-001`–`FR-013`, `FR-123`–`FR-124` |
| Live Folder Portals (Local/Cloud/LAN) | Full | Full (Core) | Full | Full | **T1 Core** (`FR-030`, `FR-036` in **T2**) | `FR-023`–`FR-030`, `FR-034`–`FR-036`, `FR-122`, `FR-126` |
| Portal "Home" Button & In-Place Nav | Partial | **Standout** | Partial | Partial | **Full (T1)** | `FR-028`–`FR-029` |
| Live Filtering & Search in Portals | **New in v7** | Quick Search | Partial | No | **Full (T2)** | `FR-031`–`FR-033` |
| Global Cross-Container Quick Search | No | No | **Standout** | No | **Full (T2)** | `FR-037`–`FR-041` |
| Tabbed Containers (4 Styles + Mixed Tabs) | Full (v6/v7) | Tabs (Folders) | Partial | Partial | **Full + Mixed Tabs (T2)** | `FR-014`–`FR-022` |
| Privacy Mode (Mask Names/Icons/Titles) | **New in v7** | No | No | No | **Full + Ungrouped Coverage (T2)** | `FR-042`–`FR-049` |
| Peek Overlay | Full | Full | No | No | **Full (T2)** | `FR-050`–`FR-055` |
| Chameleon Wallpaper Blending | Full (v5–v7) | No | No | No | **Full (T2)** | `FR-056`–`FR-058`, `FR-063` |
| Icon Tint + Wallpaper Eyedropper | Full (v6/v7) | No | No | No | **Full (T2)** | `FR-059`–`FR-062` |
| Win11 Mica + Dynamic Light/Dark Modes | **New in v7** | Light/Dark/Classic | Basic | Older UI | **Auto Light/Dark + Win10 Blur (T1); Mica/Classic (T2)** | `FR-064`–`FR-067` |
| Cloud Sync Badge Hiding (OneDrive etc.) | **New in v7** | No | No | No | **Full (T2)** | `FR-077`–`FR-078` |
| Copy/Paste Style & Named Style Profiles | Basic | **Standout** | No | Partial | **Copy/Paste (T1); Profiles & Layout Link (T2)** | `FR-073`–`FR-076` |
| Custom Bg Images & Flexible Header Pos. | Limited | **Standout** | Basic | Full | **Full (T2)** | `FR-069`–`FR-070`, `FR-072` |
| Roll-Up (Hover Delay / Click) & Quick-Hide | Full (v6.20+) | Basic Hide | Full | Full | **Full (T1)** | `FR-080`–`FR-086` |
| Desktop Pages (Multi-Page Swipe) | Full | No | Partial | No | **Full (T2)** | `FR-087`–`FR-091`, `FR-093` |
| Windows Virtual Desktop Layout Binding | No | No | No | No | **Full w/ Build-Safe Fallback (T3)** | `FR-092` |
| Auto-Organization Rules Engine | Full | No | Full | Scripted | **Full + Dry-Run & Safe-Save Guard (T2)** | `FR-094`–`FR-101` |
| Snapshots, Named Layouts & Display Setups | Full | **Standout** | Basic | Basic | **Snapshots & Multi-Mon (T1); Layouts/Setups (T2)** | `FR-102`–`FR-110` |
| CLI Automation Interface | Enterprise only | **Standout** | No | No | **Full Consumer CLI (T3)** | `FR-117`–`FR-119` |
| Portable JSON Profile Export/Import | Paid/Admin | Basic | No | Manual | **Full w/ Asset Bundling (T3)** | `FR-116` |
| Lightweight Zero-Bloat / Zero-Telemetry | Moderate / Paid | **Standout** | Cross-promos | Lightweight | **Strict Commitment (All Tiers)** | `NFR-001`–`NFR-007`, `NFR-014`–`NFR-015` |
| Native x64 + ARM64 Windows 10 & 11 | Full | x64 | x64 | Legacy | **Full x64 + ARM64 (All Tiers)** | `NFR-019`–`NFR-020` |
| Utility Widgets (Notes, Media, Clock) | No | No | Yes | **Standout** | **Future Backlog (Post-v1 Todo)** | Section 7 |

---

## 5. Release Tiers

### Tier 1 — MVP (Lightweight Core Desktop Organization)
Delivers a fast, daily-drivable consumer organizer for files, folders, shortcuts, and virtual Shell objects:
- Virtual **Hedges** (right-drag create, move, resize, snap, lock, rename, sort, scroll, drag-and-drop, in-container marquee selection, Create New Item inside Hedge).
- Live **Folder Portals** (local/LAN/cloud sync with zero placeholder hydration, Icon/List/Details view switcher, in-place subfolder navigation, Home button, native Win32 Shell context menus, single/double-click respect, offline path resilience).
- **Roll-Up** (with hover-delay / click-only safety) and **Quick-Hide** (with exclusions).
- Core visual customization (Auto Light/Dark OS theme matching, Win10/11 blur/solid transparency, opacity click-through safeguard, title visibility, **Copy/Paste Style**, live preview).
- Manual & automatic **Snapshots**, multi-monitor positioning, mixed-DPI accuracy, and off-screen recovery.
- First-run Onboarding Wizard (with lightweight built-in starter classifier), Launch at Sign-In toggle, Full-Screen Game/Presentation auto-suppress, progressively disclosed Control Center & System Tray, Pause Mode, Explorer crash recovery, and Clean Uninstallation.

### Tier 2 — Full Fences 7 Consumer Parity + Core Peer Differentiators
Completes full consumer parity with Stardock Fences 7 and adds top workflow differentiators:
- **Privacy Mode** (mask file names, icon images, container titles across containers and ungrouped desktop items; desktop-focus / mouse-over / strict-toggle reveals; capture & UIA redaction).
- **Portal Live Filtering & Search** (top-right filter bar, multi-token/extension syntax, optional recursive toggle with junction-loop guards) + **Global Cross-Container Quick Search**.
- **Tab Stacks** (4 tab styles, mixed Hedge+Portal stacks, drag files onto tab headers, custom tab colors).
- **Peek Overlay** (non-colliding default hotkey + optional opt-in `Win+Space`, taskbar/tray trigger, drag-and-drop into open windows).
- **Windows 11 Mica-matched backdrop**, **Classic theme**, granular corner radius & material strength, intelligent display-edge margins, custom background images, flexible header placement, fine-grained typography/spacing, **Named Style Profiles** linked to **Named Layouts**, **Cloud Sync Badge & Shortcut Arrow hiding**, and **Hedges-owned Portal Undo (`Ctrl+Z`)**.
- **Chameleon** wallpaper blending + **Icon Tint** with built-in **Eyedropper**.
- **Desktop Pages** (multi-page swipe/hotkey/indicator navigation, Layout-owned pinning).
- **Auto-Organization Rules Engine** (extensions, categories, wildcards/regex with ReDoS bounds, age rules, priorities, exclusions, dry-run preview, Office safe-save & `F2` rename protection).
- **Display Setups** (debounced automatic switch or prompt on dock/undock, resolution scaling modes).

### Tier 3 — Power-User Automation & Portability
Elevates power-user scripting, multi-workspace organization, and machine migration:
- **CLI Automation Interface** (`hedges portal create|list|close`, `hedges layout apply|list`, `hedges profile apply|list`, `hedges privacy on|off|toggle`, `hedges quickhide on|off|toggle`, `hedges peek`, `hedges rules run`, `--json` output, standardized exit codes).
- **Windows Virtual Desktop Layout Binding** (map Layouts/Pages to native Windows Virtual Desktops, with build-safe graceful fallback).
- **Portable Configuration Export/Import** (human-readable versioned JSON bundle with custom background asset packaging and path-remapping wizard).

---

## 6. Explicit Out-of-Scope Boundaries

The following items are **explicitly excluded** from Hedges:
1. **Enterprise Fleet Management & IT Administration**: No Intune/SCCM deployment tooling, no Active Directory / Group Policy enforcement, and no admin *Locked / Flexible / Unlocked* kiosk restriction modes (consumer focus only).
2. **Commercial Licensing, DRM & Accounts**: No license keys, activation servers, cloud account sign-in requirements, or feature paywalls.
3. **Adware, Cross-Promotions & Telemetry**: Strictly zero telemetry, zero analytics, zero bundled third-party utilities, and zero promotional pop-ups (`NFR-014`, `NFR-015`).
4. **Full File Explorer Replacement**: Hedges complements Windows File Explorer; it does not replace Explorer windows, system taskbars, or Start menus.
5. **Non-Windows Operating Systems**: Hedges is strictly engineered for Windows 10 and Windows 11.

---

## 7. Future Roadmap / Backlog (Post-v1 Todo List)

The following ideas are intentionally deferred beyond v1 so initial delivery stays laser-focused on **files, folders, and shortcuts**, while our domain model (`docs/05-domain-model-and-state-machines.md`) and `NFR-030` preserve clean extension points for them:

- [ ] **Extensible Desktop Widget Containers** *(inspired by Nimi Places & iTop Easy Desktop)*:
  - Lightweight built-in utility containers implementing `LeafContainer` and sharing snapping, styling, Mica/Chameleon, Roll-Up, Privacy Mode, and Tab Stack lifecycles:
    - **Sticky Notes / Markdown Scratchpad** widget
    - **Quick To-Do / Checklist** widget
    - **Image / Media Gallery Preview** widget
    - **Minimal Clock / Calendar / System Glance** widget
  - Optional sandboxed community plugin contract for third-party desktop widgets.
- [ ] **Smart Dynamic Portals (Saved Search / Virtual Tag Views)**: Portals backed by live queries (e.g., "Modified in last 7 days across Documents + Downloads").
- [ ] **Optional User-Owned Sync Bridge**: Sync portable profile bundles via a user-selected OneDrive/Dropbox/Git folder across personal Windows devices.
