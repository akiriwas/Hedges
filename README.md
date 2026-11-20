# Hedges — Requirements & System Architecture Specification

**Hedges** *(a play on Fences)* is a lightweight, consumer-focused Windows desktop organization application designed to achieve full feature parity with **Stardock Fences 7** while incorporating standout workflow, customization, and automation strengths from peer desktop organizers such as **Portals** (`portals-app.com`), **iTop Easy Desktop**, **Nimi Places**, and modern Windows 11 utilities.

> **Current Phase**: Phase 1 — System Architecture & Technical Design Complete *(Rev 1.1 — Post Independent Architecture Review; Ready for Phase 2 Milestone 1)*  
> **Primary Tech Stack**: C# (.NET 10 LTS NativeAOT) + `CsWin32` (`allowMarshaling: false`) + Direct3D 11 / Direct2D 1.3 / DirectComposition + Native `WebView2Loader.dll` On-Demand Control Center  
> **Target Platforms**: Windows 10 (1903+) & Windows 11 (22H2+/24H2+), native x64 and ARM64  
> **Core Scope**: Consumer desktop organization for **files, folders, and shortcuts**

---

## Phase 0 — Requirements & Use-Case Specification

| Document | Purpose | Key Artifacts |
| :--- | :--- | :--- |
| [01 — Product Vision, Scope & Competitive Benchmark](docs/01-product-vision-and-scope.md) | Product vision, terminology, personas, competitive synthesis (Fences 7, Portals, iTop, Nimi Places), release tiers, out-of-scope rules, and future backlog | Parity Matrix, Personas, Backlog/Todo |
| [02 — Functional Requirements](docs/02-functional-requirements.md) | Complete numbered functional specification across 13 consumer domains | `FR-001` – `FR-126` |
| [03 — Non-Functional Requirements](docs/03-non-functional-requirements.md) | Quantifiable performance, footprint, shell safety, cloud-placeholder protection, privacy, OS/display compatibility, accessibility, and extensibility requirements | `NFR-001` – `NFR-032` |
| [04 — Use-Case Specification](docs/04-use-case-specification.md) | Detailed user & system interaction flows with alternate/exception handling, per-ID traceability matrix, and build/soak NFR verification gates | `UC-01` – `UC-25`, Per-ID Matrix |
| [05 — Domain Model & State Machines](docs/05-domain-model-and-state-machines.md) | Implementation-agnostic entity model, orthogonal container visibility/interaction state machine, precedence rules, and safe auto-organize pipeline | Mermaid Class, State & Flow Diagrams |

---

## Phase 1 — System Architecture & Technical Design

| Document | Purpose | Key Artifacts |
| :--- | :--- | :--- |
| [01 — ADRs, Tech Stack & Repository Layout](docs/architecture/01-adr-tech-stack-and-repo-layout.md) | Architecture Decision Records (`ADR-001`–`ADR-006`), .NET 10 NativeAOT coding contracts, process split, and solution layout | ADRs, Solution Tree, Dependency Graph |
| [02 — Windows Desktop & Shell Integration](docs/architecture/02-windows-desktop-and-shell-integration.md) | Win10 & Win11 24H2+ `Progman` desktop parenting, PIDLs, `IContextMenu`/`IFileOperation`, async IOCP watchers, zero cloud hydration, Display Topology, and `explorer.exe` recovery | Sequence & Hosting Diagrams, Win32 Contracts |
| [03 — Rendering, Mica & Privacy Pipeline](docs/architecture/03-rendering-mica-and-privacy-pipeline.md) | Shared D3D11/D2D/DirectComposition engine, zero-alloc 60–240 Hz pacing, wallpaper-sampled Mica, Chameleon/Icon Tint, badge suppression, capture-safe Privacy Mode, and UIA | Visual Tree & Render-Graph Diagrams |
| [04 — State Persistence, Search, IPC & CLI](docs/architecture/04-state-persistence-ipc-and-cli.md) | AOT-safe versioned JSON storage, atomic writes, `.hedges.zip` bundles, bounded Quick Search index, User-SID Named Pipe JSON-RPC, CLI contract, and Settings WebView2 bridge | Storage Layout, IPC Protocol, Core Interfaces |
| [05 — Testing, CI & Release Engineering](docs/architecture/05-testing-ci-and-release-engineering.md) | Cross-platform `Hedges.Core` test suite, Windows NativeAOT x64/ARM64 CI matrix, automated NFR quality gates (`NFR-001`/`002`/`004`/`018`), installer/uninstaller design, and MVP build sequence | CI Pipeline Diagram, Quality Gates, Roadmap |

---

## Core Terminology

- **Hedge**: A virtual container on the Windows desktop that visually groups desktop items (files, folders, shortcuts, and virtual Shell objects such as Recycle Bin and This PC) while leaving underlying files safely in their native Windows desktop locations (`FOLDERID_Desktop` and `FOLDERID_PublicDesktop`).
- **Portal** *(Folder Portal)*: A live desktop container that mirrors any real directory on local storage, network shares (UNC), or cloud-synced drives (e.g., OneDrive, Dropbox) with direct in-place file management, view-mode switching, and live filtering—without accidentally hydrating cloud-only placeholder files.
- **Tab Stack**: A unified container formed by stacking multiple **Hedges** and/or **Portals** together under switchable tabs.
- **Layout**: A named, uniquely identified arrangement of desktop pages, pinned containers, container geometries, and an optionally linked **Style Profile**.
- **Style Profile**: A named, uniquely identified visual configuration (theme, material, colors, typography, spacing, transparency) that can be applied globally or linked to a Layout.

---

## Release Tier Roadmap

1. **Tier 1 — MVP (Lightweight Core Desktop Organization)**: Virtual Hedges (right-drag create, marquee selection, New Item in Hedge), live Folder Portals (Icon/List/Details views, in-place subfolder navigation, Home button, native Win32 Shell context menus, offline path resilience), drag-and-drop, snapping, lock-in-place, Roll-Up, Quick-Hide, Auto Light/Dark OS theme + Copy/Paste Style, basic Snapshots, multi-monitor positioning, Launch at Sign-In, Full-Screen Game/Presentation auto-suppress, Onboarding & Control Center, Explorer crash recovery, and Clean Uninstallation.
2. **Tier 2 — Full Fences 7 Consumer Parity + Core Peer Differentiators**: Live Filtering & Search in Portals, Global Cross-Container Quick Search, Tab Stacks (4 styles + mixed tabs), Peek overlay, Privacy Mode (mask names/icons/titles across Hedges, Portals, and ungrouped desktop items), Windows 11 Mica-matched backdrop & Classic theme, Chameleon & Icon Tint (with Eyedropper), Custom Background Images, Flexible Header Placement, Named Style Profiles & Display Setups, Cloud Sync Badge hiding, Desktop Pages, Auto-Organization Rules (with dry-run preview & safe-save guards), and Hedges-managed Portal Undo (`Ctrl+Z`).
3. **Tier 3 — Power-User Automation & Portability**: Programmatic CLI automation (`hedges portal create|list|close`, `hedges layout apply|list`, `hedges profile apply|list`, `hedges privacy on|off|toggle`, `hedges quickhide on|off|toggle`, `hedges peek`, `hedges rules run`), Windows Virtual Desktop layout binding (with OS-build-safe fallback), and single-bundle portable JSON configuration export/import (including custom background assets).
4. **Future Backlog (Post-v1 Todo)**: Extensible Desktop Widget Containers (e.g., Sticky Notes, To-Do checklists, Media Previews, Clock/Calendar) built cleanly on the core `LeafContainer` abstraction.
