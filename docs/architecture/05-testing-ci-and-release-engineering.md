# Architecture 05 — Testing, CI/CD & Release Engineering

This document defines the multi-layer verification architecture (cleanly separating **Headless CI** from **Interactive GPU-Rig** verification), automated NFR quality gates (`NFR-001`, `NFR-002`, `NFR-004`, `NFR-018`), dual-architecture (`x64` + `ARM64`) CI/CD pipeline, upgrade-safe WiX v5 installer/uninstaller design (`FR-120`, `NFR-013`, `NFR-032`), and phased implementation roadmap.

---

## 1. Multi-Layer Test Pyramid (`NFR-028`)

Because headless cloud CI runners have **no hardware GPU, no physical EDID monitors, and no interactive `Progman` desktop session**, Windows verification is explicitly split into **Headless CI** vs. **Interactive GPU Rig** tiers:

| Layer | Scope & Targets | Where It Runs | Key Verifications |
| :--- | :--- | :--- | :--- |
| **1. Core Unit & Property Tests** (`Hedges.Core.Tests`) | Domain model, Orthogonal State Machine & Precedence Matrix, Rule Engine (`NonBacktracking` regex + 50 ms timeout), Safe-Save Correlator, Negative-DIP Snap/Margin Solver, Multi-Token Filter & Fuzzy/MRU Quick Search, AOT JSON Schema (`StyleOverride` DTO + unknown `$type`), Atomic Persistence retries, CLI Parser | **Linux (`ubuntu-latest`) & Windows** (`dotnet test` in < 5 s) | 100% deterministic verification of all `FR-*` business rules, history-preserving transitions (`QuickHidden` ↔ `Peek` ↔ `Paused`), and forward-compatible JSON persistence |
| **2. Headless Windows Integration & WARP Tests** (`Hedges.Platform.Win32.Tests`) | `SafePidlHandle` & Known Folders, `ReadDirectoryChangesW` (32 KB SMB cap, overflow rescan, Office safe-save), Cloud-Placeholder zero-hydration check (`NFR-031`), Named Pipe User-SID + Medium-IL SACL denial (`NFR-017`), `IFileOperation` in temp dirs, and **D3D11 WARP offscreen Privacy Mode pixel verification (`NFR-016`)** | **Headless GitHub Actions (`windows-latest` & `windows-11-arm`)** | Real OS handle/memory leak checks, Low-IL pipe rejection, zero-hydration verification, and pixel-level proof that Privacy Blur/Redaction emits zero readable source text |
| **3. Interactive GPU-Rig & Accessibility Suite** (`Hedges.Benchmarks`) | Dual-path `Progman`/Win11 24H2 child `WorkerW` parenting + `Win+D`, `explorer.exe` crash ≤ 2.0 s recreation (`NFR-009`), real `QueryDisplayConfig` multi-monitor & 100%/200% mixed-DPI drag (`NFR-021`), 60–240 Hz p99 frame pacing (`NFR-004`), Narrator/NVDA UIA walk (`NFR-025`), High Contrast & Reduced Motion | **Dedicated Interactive Windows 10 & Windows 11 24H2 GPU Rig** (pre-release gate) | Verifies live desktop compositor behavior, multi-GPU iGPU preference (`NFR-022`), auto-hide taskbar clearance (`NFR-023`), and native IME/RTL overlays |
| **4. Automated NFR Quality Gates** | Installed payload size, 168-hour idle RAM & soak stability, latency benchmarks, Authenticode signing | **CI Release Pipeline & Nightly Soak Runner** | Hard CI gates for `NFR-001` (≤ 25 MB), `NFR-002` (≤ 60 MB + 7-day flat heap), `NFR-005` (≤ 1.5 s), `NFR-006`/`007` (≤ 50/100 ms), `NFR-018` (HSM/cloud signing) |

---

## 2. Dual-Architecture GitHub Actions CI/CD Pipeline (`NFR-020`)

```mermaid
flowchart LR
    PUSH["PR / Push to main"] --> CORE_LIN["ubuntu-latest: dotnet test Hedges.Core.Tests"]
    PUSH --> BUILD_X64["windows-latest (x64): NativeAOT Publish + Headless Win32/WARP Tests"]
    PUSH --> BUILD_ARM["windows-11-arm (or x64->win-arm64 Cross-Compile): NativeAOT Publish + Tests"]

    CORE_LIN --> GATE_SIZE["NFR-001 Size Gate: hedges-host.exe + hedges.exe + WebView2Loader.dll <= 25 MB"]
    BUILD_X64 --> GATE_SIZE
    BUILD_ARM --> GATE_SIZE

    GATE_SIZE --> PKG["Build Per-User WiX v5 MSI + Portable .zip (x64 & ARM64)"]
    PKG --> SIGN["NFR-018 HSM/Cloud Authenticode Signing (Inner .exes + Outer .msi + RFC 3161 Timestamp)"]
    SIGN --> REL["Signed Release Artifacts + SHA-256 Checksums"]
```

### Automated NFR Enforcement Thresholds
- **`NFR-001` Size Gate**: Combined `hedges-host.exe` (~10–13 MB) + `hedges.exe` (~2–3 MB) + `WebView2Loader.dll` (~160 KB) must remain **≤ 25 MB** per architecture (target **~12–16 MB** with `<IlcOptimizationPreference>Size</IlcOptimizationPreference>`, `<StripSymbols>true</StripSymbols>`, and full ICU globalization preserved for `NFR-029`).
- **`win-arm64` Runner Resilience (`NFR-020`)**: Publishes natively on `windows-11-arm` when available, with deterministic .NET 10 NativeAOT **x64 → `win-arm64` cross-compilation** via MSVC ARM64 build tools as CI fallback.
- **`NFR-002` Memory & Soak Gate**: Nightly/pre-release GPU-rig harness runs `hedges-host.exe` with 4 Hedges + 2 Portals (~150 items) and Control Center closed, verifying idle working set **≤ 60 MB**, ≤ 24 MB LRU icon atlas cap, and zero monotonic heap growth across 168 hours.
- **`NFR-018` Modern Authenticode Signing**: Uses **HSM-backed / Cloud Code Signing** (e.g., Azure Trusted Signing or equivalent FIPS 140-2 KMS/HSM provider—never obsolete plain `.pfx` secrets), signing **both** inner `.exe`/`.dll` binaries and the outer `.msi` with RFC 3161 timestamps.

---

## 3. Upgrade-Safe Per-User WiX v5 Installer, Clean Uninstall & Portable Mode (`ADR-006`, `FR-120`, `NFR-013`, `NFR-017`, `NFR-032`)

### 3.1 Per-User Installation (Zero UAC)
- Installs cleanly into `%LOCALAPPDATA%\Programs\Hedges\` via **WiX v5 Per-User MSI** (`Scope="perUser"`):
  - Registers Add/Remove Programs under `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\Hedges`.
  - Adds `%LOCALAPPDATA%\Programs\Hedges\` to user `PATH` so `hedges` CLI commands work immediately.
  - Registers optional Launch-at-Sign-In (`FR-121`) via `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (zero admin required).
  - Schedules graceful process shutdown (`util:CloseApplication` + IPC shutdown signal) **`Before="InstallValidate"`** so upgrades and uninstalls never trigger Windows Restart Manager reboot prompts on locked binaries.

### 3.2 Upgrade-Safe & Headless-Safe Clean Uninstallation (`FR-120`, `NFR-013`, `NFR-032`)
1. **Strict Upgrade Guard**: The `UninstallRestore` custom action executes `hedges-host.exe --uninstall-restore` **strictly conditioned on `REMOVE="ALL" AND NOT UPGRADINGPRODUCTCODE`** so major version upgrades never wipe or reset the user's desktop layout!
2. **Headless & Silent Uninstall Safety**: Scheduled in `InstallExecuteSequence` with `Return="ignore"` (so uninstall never fails if `explorer.exe` is not running) and safe headless defaults during `msiexec /x /qn` / Windows 11 Settings uninstall:
   - Restores native `SysListView32` visibility (`ShowWindow(SW_SHOW)` if original `SSF_HIDEICONS` was false) and restores native icon positions via `IFolderView::SelectAndPositionItems` (only when `SSF_AUTOARRANGE` was off) using `pre-install-native.json` (interactive UI offers *"Restore Pre-Install Positions"* vs. *"Keep Current Positions"*).
   - Always deletes `%LOCALAPPDATA%\Hedges\WebView2\` (`ADR-003`, `NFR-013`) and removes `HKCU` Startup + user `PATH` entries.
   - Retains `%APPDATA%\Hedges\` by default during silent uninstall unless `PURGEDATA=1` is passed (interactive uninstall UI exposes the opt-in checkbox).

### 3.3 Portable Mode
- `hedges-win-x64.zip` and `hedges-win-arm64.zip` include a `.portable` marker file directing all config, snapshots, logs, and `WebView2` user data into `.\data\`, writing zero registry keys. Portable users can cleanly restore their native desktop anytime via the System Tray or `hedges-host.exe --uninstall-restore`.

---

## 4. Phased Implementation Roadmap (Ready for Phase 2 Coding)

1. **Milestone 1 — Solution Scaffold & `Hedges.Core` Engine** *(Buildable & 100% testable immediately on Linux + Windows)*:
   - Scaffold `Hedges.sln`, `Hedges.Ipc.Contracts`, `Hedges.Core`, and `Hedges.Core.Tests`.
   - Implement Domain Model (strongly-typed `StyleOverride` DTO), Orthogonal State Machine + Precedence Resolver, Snap/Margin/Negative-DIP Solver, Bounded Fuzzy/MRU Search & Multi-Token Filter, Rules Engine (`NonBacktracking` regex) + Safe-Save Correlator, Defender-resilient Atomic JSON Persistence + `.hedges.zip` bundler, and CLI contracts with full xUnit coverage.
2. **Milestone 2 — Win10/Win11 24H2 Parenting Spike & Tier 1 MVP Windows Desktop Engine**:
   - **Spike 2.0**: Validate `SetParent` + `WS_EX_NOREDIRECTIONBITMAP` + Win11 24H2 child `WorkerW` Z-order + `Win+D` + keyboard focus on real Win10 and Win11 24H2 machines.
   - Build `Hedges.Platform.Win32`, `Hedges.Rendering.DComp` (per-container `IDCompositionSurface`, sparse `VirtualSurface`, `IDCompositionAnimation`, on-demand `RICHEDIT50W`), and `Hedges.Host` covering Virtual Hedges, Live Folder Portals (Icon/List/Details, Home button, `IContextMenu3`, `IFileOperation`, 32 KB SMB watchers, zero cloud hydration `NFR-031`), Roll-Up, Quick-Hide, Auto Light/Dark, Snapshots, Multi-Monitor/DPI v2, Full-Screen auto-suppress, Explorer crash recreation (`NFR-009`), and `--uninstall-restore`.
3. **Milestone 3 — Tier 1 Control Center (`--settings` Native WebView2) & Onboarding**:
   - Native `WebView2Loader.dll` + `[GeneratedComInterface]` host, Named Pipe duplex auto-revert live preview (`FR-079`), First-Run Onboarding Wizard, and T1 Control Center panels.
4. **Milestone 4 — Tier 2 Full Fences 7 Consumer Parity + Core Peer Differentiators**:
   - Pre-composited Privacy Mode (blur/redact/UIA redaction), Portal Live Filter + Global Quick Search, Tab Stacks (4 styles + mixed tabs), Peek overlay (`GiveFeedback` drag-out), Wallpaper-Sampled Mica (`TranscodedWallpaper` watch + WIC HDR→sRGB) + Chameleon + Icon Tint + Eyedropper, High-DPI `SHIL_JUMBO` + selective `IDO_SHGIOI_LINK`, Named Style Profiles & Display Setups, Desktop Pages (`WM_MOUSEHWHEEL`), Auto-Organization Rules UI, and `IFileOperationProgressSink` Portal Undo (`Ctrl+Z`).
5. **Milestone 5 — Tier 3 Power-User Automation, Portability & Release Gates**:
   - Thin `hedges.exe` CLI client (`FR-117`–`FR-119`, `--launch`), Windows Virtual Desktop build-safe binding (`FR-092`), `.hedges.zip` import/export wizard (`FR-116`), Headless + GPU-Rig CI Quality Gates (`NFR-001`, `NFR-002`, `NFR-004`, `NFR-018`), and upgrade-safe WiX v5 per-user MSI + portable `.zip`.
