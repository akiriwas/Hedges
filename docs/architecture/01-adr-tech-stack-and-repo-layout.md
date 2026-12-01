# Architecture 01 — ADRs, Tech Stack & Repository Layout

This document records the foundational Architecture Decision Records (`ADR-001`–`ADR-006`), the C# (.NET 10 LTS NativeAOT) engineering guardrails required to satisfy `NFR-001`–`NFR-032`, the two-binary multi-process runtime architecture, and the monorepo layout.

---

## 1. Architecture Decision Records

### ADR-001: Primary Implementation Language & Windows Interop Boundary
- **Status**: Accepted *(Rev 1.1)*
- **Decision**: Build Hedges in **C# on .NET 10 (LTS) with NativeAOT** (`<PublishAot>true</PublishAot>`), enforcing a **strict two-way COM interop split**:
  1. **Outbound OS COM Calls (`CsWin32` with `"allowMarshaling": false`)**: Use Microsoft `CsWin32` generating zero-allocation, NativeAOT-safe `unsafe struct*` vtable projections for all OS APIs (`ID3D11Device`, `ID2D1DeviceContext`, `IDWriteFactory`, `IWICImagingFactory`, `IDCompositionDesktopDevice`, `IShellFolder`, `IContextMenu`, `IFileOperation`, `IShellItemImageFactory`, `IDesktopWallpaper`, `IFolderView`, `IImageList`). This avoids both runtime marshaling overhead and the MSVC C++ x64/ARM64 small-struct-return ABI bug (e.g., `ID2D1Bitmap::GetSize()`).
  2. **Inbound Managed COM Callbacks / CCWs (`[GeneratedComInterface]`)**: Reserve .NET's source-generated `[GeneratedComInterface]` strictly for C#-implemented COM callbacks handed to Windows (`IDropTarget`, `IDropSource`, `IDataObject`, `IFileOperationProgressSink`, UI Automation `IRawElementProvider*`, and minimal native WebView2 event handlers).
- **Rationale**:
  - Meets **`NFR-001` (≤ 25 MB)** with zero external .NET Runtime prerequisite (~12–16 MB total across both binaries).
  - Meets **`NFR-002` (≤ 60 MB idle RAM)** by bypassing heavy managed UI frameworks (WPF/WinUI 3) in the resident desktop host and rendering directly via Direct2D/DirectComposition (~25–45 MB idle working set).
  - Meets **`NFR-005` (≤ 1.5 s cold startup)** via NativeAOT (~50–150 ms process boot, zero JIT warmup).
  - Meets **`NFR-020` (native x64 + ARM64)** via `win-x64` and `win-arm64` NativeAOT publishing (preserving full ICU globalization for `NFR-029`—`InvariantGlobalization` is explicitly **disabled**).
  - Enables `Hedges.Core` to build and run full unit/property tests natively on both Linux and Windows (`NFR-028`).
- **Mandatory NativeAOT & Performance Guardrails**:
  1. **Zero runtime reflection**: All JSON serialization uses `System.Text.Json` source generators (`[JsonSerializable]`) with strongly-typed nullable DTOs (never `Dictionary<string, object>`).
  2. **Zero-allocation hot render path (`NFR-004`)**: Frame rendering and hit-testing prohibit per-frame LINQ, boxing, string interpolation, or heap allocations—using `readonly struct`, `Span<T>`, object pools, pre-cached Direct2D brushes/text layouts, and Workstation GC (`<ServerGarbageCollection>false</ServerGarbageCollection>`).
  3. **Linear-time regex (`FR-096`)**: All user-supplied Auto-Organize regexes mandate `RegexOptions.NonBacktracking` + explicit 50 ms match timeout to guarantee ReDoS immunity.
  4. **Explicit unmanaged lifetime isolation**: All `unsafe` Win32 pointers, `ITEMIDLIST` (PIDL) buffers, `NativeMemory` allocations, and `GCHandle` pins live strictly inside `Hedges.Platform.Win32` wrapped in `SafeHandle` / `IDisposable` primitives.

---

### ADR-002: Two-Binary, Multi-Process Runtime Architecture
- **Status**: Accepted *(Rev 1.1 — Optimized for `NFR-001` ≤ 25 MB)*
- **Decision**: Ship **two** NativeAOT executables (instead of three, eliminating ~6–10 MB of duplicated NativeAOT runtime/ICU/CoreLib payload) that still execute as **three isolated OS processes**:
  1. **`hedges-host.exe`** *(Multi-Mode WinExe GUI Binary, ~10–13 MB)*:
     - **Default mode (`hedges-host.exe`)**: Runs continuously as the resident desktop engine (~25–45 MB idle RAM), hosting the Unified Desktop Canvas, DirectComposition renderer, Shell/Portal watchers, hotkeys, System Tray, UIA provider, and local Named Pipe IPC server. Guarded by a session-scoped single-instance mutex (`Local\Hedges.Host.<UserSID>`).
     - **Settings mode (`hedges-host.exe --settings`)**: Spawned lazily as a **separate OS process** only when the user opens Onboarding or Control Center, guarded by `Local\Hedges.Settings.<UserSID>`, communicating live-preview mutations over Named Pipe IPC, and **exiting completely on window close (0 MB idle RAM `NFR-002`)**.
     - **Uninstall restore mode (`hedges-host.exe --uninstall-restore`)**: Headless desktop restoration entry point invoked by the MSI uninstaller or Portable Mode users (`FR-120`, `NFR-013`, `NFR-032`).
  2. **`hedges.exe`** *(Thin Console-Subsystem CLI Binary, ~2–3 MB)*: Separate Console PE (required on Windows so `cmd.exe`/PowerShell block synchronously and capture stdout/stderr/exit codes), referencing **only** the minimal `Hedges.Ipc.Contracts` project (zero dependency on `Hedges.Core`, Direct2D, or Shell APIs). Parses CLI arguments (`FR-117`–`FR-119`), sends one JSON-RPC request over Named Pipe IPC, and exits immediately with standardized exit codes (`0`–`4`).
- **Rationale**: Keeps total installed binaries at **~12–16 MB** (comfortably passing `NFR-001` ≤ 25 MB even with full ICU globalization `NFR-029`), preserves strict 0 MB idle Settings RAM (`NFR-002`), and isolates Control Center crashes from the resident desktop host.

```mermaid
flowchart TB
    subgraph CONTRACTS["Hedges.Ipc.Contracts (Minimal Shared JSON-RPC DTOs — Cross-Platform)"]
        DTO["CLI & IPC Request/Response DTOs + Exit Codes"]
    end

    subgraph CORE["Hedges.Core (Pure Cross-Platform .NET 10 Library — Linux & Windows)"]
        DM["Domain Entities & Versioned JSON Schema"]
        SM["Orthogonal State Machine & Precedence Engine"]
        RULES["Auto-Organize Rules Engine & Safe-Save Correlator"]
        GEOM["Snap, Margin & Multi-Monitor DIP Solver"]
        SEARCH["Bounded Quick Search Index & Multi-Token Filter"]
    end

    subgraph HOST_BIN["hedges-host.exe (Single Multi-Mode NativeAOT WinExe — ~10-13 MB)"]
        subgraph P_HOST["Process 1: Resident Desktop Host (~25-45 MB Idle RAM)"]
            PLAT["Hedges.Platform.Win32 (Progman, PIDLs, Shell, IOCP Watchers, DisplayConfig)"]
            REND["Hedges.Rendering.DComp (D3D11/D2D/DComp Per-Container Surfaces, Mica, Privacy, UIA)"]
            PIPE_S["Multi-Instance Named Pipe Server (User-SID DACL + Medium-IL SACL)"]
        end
        subgraph P_SET["Process 2: hedges-host.exe --settings (On-Demand — 0 MB Idle RAM When Closed)"]
            WV2["Native WebView2Loader.dll + Minimal [GeneratedComInterface] Host"]
            WEB["Embedded Local HTML/CSS/TS Fluent Control Center UI"]
        end
    end

    subgraph CLI_BIN["hedges.exe (Separate Thin Console NativeAOT — ~2-3 MB)"]
        CLI_P["CLI Parser & Exit Code Formatter"]
    end

    CORE --> CONTRACTS
    P_HOST --> CORE
    P_SET --> CONTRACTS
    CLI_BIN --> CONTRACTS
    P_SET <--> |"Duplex Named Pipe (Auto-Revert Live Preview)"| PIPE_S
    CLI_BIN <--> |"Named Pipe (JSON-RPC 2.0)"| PIPE_S
```

---

### ADR-003: NativeAOT-Safe On-Demand WebView2 Control Center
- **Status**: Accepted *(Rev 1.1)*
- **Decision**: Render `hedges-host.exe --settings` using a thin Win32 host window that P/Invokes `CreateCoreWebView2EnvironmentWithOptions` directly from the native **`WebView2Loader.dll`** (~160 KB, x64/ARM64) and binds the ~10 required WebView2 COM interfaces/callbacks via **`[GeneratedComInterface]`**—explicitly avoiding the managed `Microsoft.Web.WebView2.Core` NuGet SDK (which relies on built-in `[ComImport]` marshaling incompatible with NativeAOT). Load all Control Center UI assets from embedded static resources (zero remote URLs, zero network calls, zero ads/upsells/DRM `NFR-014`, `NFR-015`).
- **User Data Folder Hygiene (`NFR-013`)**: Explicitly pass `userDataFolder = %LOCALAPPDATA%\Hedges\WebView2\` (or `.\data\WebView2\` in Portable Mode) so WebView2 never writes cache directories beside the executable inside `%LOCALAPPDATA%\Programs\Hedges\`, and remove it cleanly on uninstall.
- **Rationale**: Adds < 1 MB to payload (`NFR-001`), consumes 0 MB RAM when closed (`NFR-002`), and provides built-in ARIA accessibility (`NFR-024`, `NFR-025`), High Contrast (`forced-colors: active`, `NFR-026`), Reduced Motion (`prefers-reduced-motion`, `NFR-027`), and RTL (`dir="rtl"`, `NFR-029`).
- **Security Hardening**: Disable external navigation, DevTools in Release builds, and remote scripts; serve assets via in-memory `WebResourceRequested` stream under strict CSP (`default-src 'self'`).

---

### ADR-004: Owned Top-Level Desktop Hosting Across Windows 10 & Windows 11 24H2/25H2+
- **Status**: Accepted & Hardware-Verified *(Spike 2.0 passed on Windows 11 25H2 `10.0.26200.0` dual-monitor negative-X)*
- **Decision**: Host `HedgesDesktopHost` on an **`OleInitialize` STA UI thread** as a **true top-level `WS_POPUP` window** (`WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`, `hCursor = IDC_ARROW`) owned by the Windows desktop host (`Progman` on Win11 24H2+, or `SHELLDLL_DefView`'s `WorkerW`/`Progman` on Win10–Win11 23H2) via `SetWindowLongPtr(GWL_HWNDPARENT, owner)` and clamped strictly to `HWND_BOTTOM` in `WM_WINDOWPOSCHANGING`—suppressing native `SysListView32` via `ShowWindow(SW_HIDE)` (never mutating `SSF_HIDEICONS` in registry).
- **Rationale**: Cross-process `SetParent(WS_CHILD)` to `Progman` causes `IDCompositionDesktopDevice::CreateTargetForHwnd` to fail with `DCOMPOSITION_ERROR_ACCESS_DENIED` and links input queues (`AttachThreadInput`). Using an owned top-level `WS_POPUP` window lets DirectComposition bind natively, eliminates Explorer input-queue deadlocks, survives `Win+D` (Show Desktop), and works cleanly across Windows 10, Windows 11 24H2, and Windows 11 25H2 (`10.0.26200.0`). Detailed in [02-windows-desktop-and-shell-integration.md](02-windows-desktop-and-shell-integration.md).

---

### ADR-005: Per-Container DirectComposition Surfaces, Wallpaper-Sampled Mica & Native Text Overlays
- **Status**: Accepted *(Rev 1.1)*
- **Decision**: Render on a single shared minimum-power **Direct3D 11 + Direct2D 1.3 + DirectComposition** device (`DXGI_GPU_PREFERENCE_MINIMUM_POWER` `NFR-022`), allocating **per-container `IDCompositionSurface`** instances sized at each container's owning monitor DPI (`GetDpiForMonitor`) plus a sparse **`IDCompositionVirtualSurface`** for ungrouped icons (never a full-virtual-desktop swap chain), driving transitions via native **`IDCompositionAnimation`** curves (`NFR-004`), implementing unfocused-safe **Windows 11 Mica** via wallpaper sampling, baking **Privacy Mode** offscreen before DWM commit (`NFR-016`), and hosting on-demand borderless Win32 **`RICHEDIT50W`/`EDIT`** overlays for native IME/RTL/UIA text input (`FR-007`, `FR-031`, `FR-037`, `NFR-029`).
- **Rationale**: Keeps GPU surface memory **< 8 MB** even on multi-4K displays (`NFR-002`), eliminates D3D11's 16,384 px texture cap, ensures razor-sharp mixed-DPI rendering (`NFR-021`), achieves 0% CPU per-monitor 60–240 Hz animations, and delivers full CJK IME/RTL support without months of custom text-editor work. Detailed in [03-rendering-mica-and-privacy-pipeline.md](03-rendering-mica-and-privacy-pipeline.md).

---

### ADR-006: Per-User WiX v5 Installer, Upgrade-Safe Uninstallation & Portable Distribution
- **Status**: Accepted *(Rev 1.1)*
- **Decision**: Distribute Hedges via:
  1. **Per-user WiX v5 MSI** (`Scope="perUser"`) installing into `%LOCALAPPDATA%\Programs\Hedges\` with **zero UAC elevation required** (`NFR-017`), closing running processes `Before="InstallValidate"`, gating `--uninstall-restore` strictly on `REMOVE="ALL" AND NOT UPGRADINGPRODUCTCODE` (so upgrades never wipe layouts), supporting headless silent uninstalls (`PURGEDATA=1`), and purging `%LOCALAPPDATA%\Hedges\WebView2\` (`NFR-013`).
  2. **Portable `.zip`** release (`hedges-win-x64.zip`, `hedges-win-arm64.zip`) storing all config, WebView2 data, and logs inside `.\data\` when a `.portable` marker file is present, with built-in `--uninstall-restore` support.
- **Rationale**: Avoids MSIX sandbox restrictions on desktop `Progman` parenting and arbitrary Portal paths while guaranteeing safe upgrades, clean uninstalls, and HSM/cloud Authenticode signing readiness (`NFR-018`).

---

## 2. Repository & Solution Layout

The solution enforces a strict **dependency inversion boundary (`NFR-028`)**: `Hedges.Ipc.Contracts` and `Hedges.Core` have **zero** OS dependencies, enabling fast local builds and full xUnit/property testing on Linux (`ubuntu-latest`) as well as Windows (`x64` and `ARM64`).

```text
Hedges/
├── Hedges.sln
├── Directory.Build.props                # Shared .NET 10, nullable, AOT analyzers, TreatWarningsAsErrors
├── Directory.Packages.props             # Central NuGet package version management
├── docs/                                # Phase 0 Requirements + Phase 1 Architecture docs
│   ├── 01-product-vision-and-scope.md
│   ├── ...
│   └── architecture/
│       ├── 01-adr-tech-stack-and-repo-layout.md
│       ├── 02-windows-desktop-and-shell-integration.md
│       ├── 03-rendering-mica-and-privacy-pipeline.md
│       ├── 04-state-persistence-ipc-and-cli.md
│       └── 05-testing-ci-and-release-engineering.md
├── src/
│   ├── Hedges.Ipc.Contracts/            # Ultra-thin cross-platform JSON-RPC DTOs, CLI models & exit codes
│   │
│   ├── Hedges.Core/                     # Cross-platform .NET 10 library (0 OS deps)
│   │   ├── Domain/                      # Workspace, Layout, Container, LeafContainer, StyleOverride DTO, PrivacyPolicy
│   │   ├── StateMachine/                # Orthogonal Workspace/Collapse/Idle state + Precedence resolver
│   │   ├── Rules/                       # Priority RuleEngine (NonBacktracking Regex), SafeSaveCorrelator
│   │   ├── Geometry/                    # Snap/Margin solver, Negative DIP math, Resolution scaling
│   │   ├── Search/                      # Bounded Quick Search index (fuzzy/recency) & multi-token Portal filter
│   │   ├── Persistence/                 # [JsonSerializable] v1 schema, AtomicFileStore (retry), .hedges.zip bundler
│   │   └── Abstractions/                # IShellAdapter, IDisplayAdapter, IFileWatcherAdapter, IRenderBridge, IClock
│   │
│   ├── Hedges.Platform.Win32/           # Windows-only interop (CsWin32 allowMarshaling:false + CCW [GeneratedComInterface])
│   │   ├── NativeMethods.json           # { "allowMarshaling": false, "public": false }
│   │   ├── NativeMethods.txt            # Minimal CsWin32 Win32 API allowlist
│   │   ├── Desktop/                     # Progman/WorkerW dual-path host, SysListView32 ShowWindow, Explorer recovery
│   │   ├── Shell/                       # SafePidlHandle, IShellFolder, IContextMenu3, IFileOperationProgressSink, OLE DnD
│   │   ├── Watchers/                    # Overlapped ReadDirectoryChangesW (32KB SMB cap, overflow rescan, USB eject, zero-hydration)
│   │   ├── Display/                     # QueryDisplayConfig topology hash, HPD debouncer, DPI v2, Power/Fullscreen/AutoHide
│   │   ├── Input/                       # RegisterHotKey, WM_MOUSEHWHEEL, TrayIcon, VirtualDesktop build-safe adapter
│   │   └── Ipc/                         # CreateNamedPipeW (PIPE_REJECT_REMOTE_CLIENTS + User-SID + Medium-IL SACL) + Mutexes
│   │
│   ├── Hedges.Rendering.DComp/          # Windows-only D3D11 + Direct2D 1.3 + DirectComposition + UIA
│   │   ├── Device/                      # Minimum-Power D3D11/D2D/DComp/WIC manager + device-lost recovery
│   │   ├── Visuals/                     # Per-container IDCompositionSurface, sparse VirtualSurface, IDCompositionAnimation
│   │   ├── Effects/                     # Wallpaper-sampled Mica (TranscodedWallpaper watch), Adaptive Fade, Icon Tint, Privacy Blur
│   │   ├── Icons/                       # Bounded LRU atlas (SHIL_EXTRALARGE/JUMBO) + selective IDO_SHGIOI_LINK overlay
│   │   ├── TextInput/                   # On-demand borderless RICHEDIT50W/EDIT native IME/RTL overlay host
│   │   └── Accessibility/               # Win32 UI Automation (IRawElementProvider* + Control Patterns + Privacy Redaction)
│   │
│   ├── Hedges.Settings.Host/            # Library compiled into hedges-host.exe for `--settings` process mode
│   │   ├── NativeWebView2/              # Native WebView2Loader.dll P/Invoke + ~10 [GeneratedComInterface] bindings
│   │   └── webui/                       # Embedded static HTML/CSS/TypeScript Fluent Control Center UI
│   │
│   ├── Hedges.Host/                     # Executable 1: hedges-host.exe (Multi-mode NativeAOT WinExe: host | --settings | --uninstall-restore)
│   └── Hedges.Cli/                      # Executable 2: hedges.exe (Thin Console NativeAOT CLI client)
│
├── tests/
│   ├── Hedges.Core.Tests/               # Cross-platform xUnit + property tests (runs on Linux & Windows)
│   ├── Hedges.Platform.Win32.Tests/     # Headless Windows CI Shell/PIDL/IPC/Watcher/WARP-Privacy integration tests
│   └── Hedges.Benchmarks/               # Footprint, startup, search latency & 168-hour GPU-rig soak harnesses
│
└── installer/                           # WiX v5 per-user MSI + portable .zip packager + HSM signing scripts
```

---

## 3. Project Dependency Rules

```mermaid
flowchart BT
    IPC["Hedges.Ipc.Contracts (Cross-Platform)"]
    CORE["Hedges.Core (Cross-Platform)"]
    PLAT["Hedges.Platform.Win32 (Win32/Shell)"]
    REND["Hedges.Rendering.DComp (D2D/DComp/UIA)"]
    SET["Hedges.Settings.Host (Native WebView2)"]
    HOST["Hedges.Host (hedges-host.exe)"]
    CLI["Hedges.Cli (hedges.exe)"]

    CORE --> IPC
    PLAT --> CORE
    REND --> CORE
    REND --> PLAT
    SET --> IPC
    HOST --> CORE
    HOST --> PLAT
    HOST --> REND
    HOST --> SET
    CLI --> IPC
```

- **Strict rule**: `Hedges.Ipc.Contracts` and `Hedges.Core` NEVER reference any Windows-specific package.
- **Strict rule**: `Hedges.Cli` references **ONLY** `Hedges.Ipc.Contracts` (plus minimal raw `CreateFileW`/pipe P/Invoke), keeping `hedges.exe` **~2–3 MB** and instantaneous.
- **Strict rule**: `Hedges.Settings.Host` (`--settings` mode) NEVER directly mutates `workspace.json` while the resident host is running; all live edits route through the Named Pipe IPC (`ADR-002`) so there is always a single atomic writer (`NFR-010`).
