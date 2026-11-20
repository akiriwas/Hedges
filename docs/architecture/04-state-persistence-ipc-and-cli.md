# Architecture 04 — State Persistence, Search Index, IPC & CLI

This document specifies the AOT-safe versioned JSON storage layout, Defender-resilient atomic persistence (`NFR-010`), portable `.hedges.zip` bundles (`FR-116`), background-indexed Global Quick Search (`FR-038`), Medium-IL security-hardened Named Pipe IPC with auto-revert live preview (`FR-079`, `FR-117`–`FR-119`, `NFR-017`), and the platform-agnostic `Hedges.Core` abstraction boundary (`NFR-028`).

---

## 1. Storage Layout & AOT-Safe Atomic Persistence (`NFR-010`, `NFR-030`)

### 1.1 Directory Layout (`%APPDATA%\Hedges\` or `.\data\` in Portable Mode)

```text
%APPDATA%\Hedges\
├── workspace.json                # Root workspace config (schemaVersion: 1, active IDs, hotkeys, privacy, rules)
├── workspace.json.bak            # Previous known-good backup (auto-fallback if primary is unreadable)
├── layouts\
│   ├── <layout-uuid>.json        # Individual Named Layouts (pages, pinned containers, ungrouped items)
│   └── ...
├── profiles\
│   ├── <profile-uuid>.json       # Individual Named Style Profiles
│   └── ...
├── snapshots\
│   ├── pre-install-native.json   # Permanent Pre-Install Native Snapshot + captureMonitorDpis (never auto-pruned)
│   ├── manual-<timestamp>.json   # User manual Snapshots (never auto-pruned)
│   └── auto-<timestamp>.json     # Rolling automatic Snapshots (pruned > 20 count or > 30 days, FR-103)
├── assets\
│   └── <sha256>.<ext>            # Content-addressed copies of custom container background images (FR-069)
└── logs\
    └── hedges.log                # Local-only rotating diagnostic log (max 5 MB, zero upload NFR-014)

%LOCALAPPDATA%\Hedges\WebView2\   # Explicit WebView2 userDataFolder (or .\data\WebView2\ in Portable Mode, ADR-003)
```

### 1.2 NativeAOT-Safe JSON Schema & Forward Compatibility (`NFR-030`)
- All serialization uses **`System.Text.Json` source generators** (`[JsonSerializable(typeof(WorkspaceDocument))]`) configured with **`AllowOutOfOrderMetadataProperties = true`** (so hand-edited or exported JSON works even if `$type` isn't the first property) and **`DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull`**.
- **Strongly-Typed `StyleOverride` DTO**: Uses explicit nullable properties (`ThemeMode?`, `BackdropMaterial?`, `int? CornerRadiusPx`, `float? Opacity`, etc.)—never `Dictionary<string, object>`—guaranteeing 100% NativeAOT compatibility and clean per-property reset (`FR-076`).
- **Forward-Compatible Polymorphic `$type` (`NFR-030`)**: A custom AOT-safe `JsonConverter<Container>` dispatches known discriminators (`"hedge"`, `"portal"`, `"tabStack"`) and deserializes any unknown future v2 discriminator (e.g., `"widget"`) into a non-fatal `UnknownContainerPlaceholder` preserving its raw `JsonElement` so downgrading or opening newer configs never crashes or destroys user data.

### 1.3 Defender-Resilient Atomic Write Protocol (`NFR-010`)
1. **Child-Before-Parent Ordering**: Always write modified `profiles/*.json` and `layouts/*.json` *before* updating `workspace.json` so `workspace.json` never references a missing child file.
2. **Write-Temp-Flush-Swap**:
   - Create `<target>.tmp.<pid>.<nonce>` in the **same directory** (same NTFS volume) and call `FileStream.Flush(flushToDisk: true)`.
   - If `<target>` does **not** yet exist (first write), use `File.Move(tempPath, targetPath)`.
   - If `<target>` exists, swap via `File.Replace(tempPath, targetPath, backupPath)` wrapped in a **5-attempt exponential-backoff retry loop (15 ms → 30 → 60 → 120 → 250 ms)** to absorb transient Windows Defender (`MsMpEng.exe`) real-time scan locks cleanly.
3. **Startup Hygiene & Recovery**: Sweep orphaned `*.tmp.*` files on startup; if `workspace.json` fails schema validation, fall back automatically to `workspace.json.bak` and preserve the damaged file as `.corrupt.<ts>`.

### 1.4 Portable Export / Import Bundle (`FR-116`)
- Exports a single `.hedges.zip` archive (or plain `.hedges.json` if zero custom background images exist) containing `manifest.json`, `workspace.json`, `layouts/*.json`, `profiles/*.json`, and `assets/*` (custom background images from `FR-069`).
- Import validates the entire archive in memory before mutating disk state, captures a pre-import Snapshot (`FR-103`), extracts bundled assets, and prompts to remap machine-specific Portal paths.

---

## 2. Background Global Quick Search & Multi-Token Filter Engine (`FR-031`–`FR-041`, `NFR-005`, `NFR-006`, `NFR-007`)

- **Background Priority Indexing (`NFR-005`)**: Portal search indexing runs asynchronously on an MTA background worker set to **`THREAD_MODE_BACKGROUND_BEGIN`** so slow local disks or UNC Portals never delay the 1.5 s cold startup SLA or starve foreground apps.
- **Bounded Scope (`FR-038`, `NFR-031`)**: Indexes all Hedges, ungrouped desktop items, and Folder Portals at **top-level depth by default** (configurable depth ≤ 2, hard cap **10,000 entries per Portal**, default exclusions `.git`, `node_modules`, `obj`, `bin`, `$RECYCLE.BIN`, and strict zero cloud placeholder hydration `NFR-031`).
- **Prefix/Fuzzy Scoring & Privacy-Safe Recency (`FR-038`, `FR-041`)**:
  - Compact flat `SearchEntry[]` array (< 600 KB RAM for 2,500 items) scored via zero-allocation `ReadOnlySpan<char>` prefix + subsequence fuzzy scoring combined with a small MRU recency boost persisted locally in `search-mru.json` (capped at 200 entries).
  - Before ranking Global Quick Search results, any entry (and MRU boost) belonging to a currently privacy-masked container/tab is unconditionally stripped (`FR-041`, `NFR-016`).
- **Multi-Token Portal Filter Parser (`FR-032`)**: Splits queries on whitespace while preserving `"quoted phrases"`; `.ext` / `*.ext` tokens match extensions case-insensitively; remaining tokens combine with logical **AND** substring matching in **~2–8 ms** (`NFR-006` ≤ 50 ms).

---

## 3. Hardened Named Pipe IPC, Single-Instance Mutexes & CLI Contract

### 3.1 Security-Hardened Multi-Instance Named Pipe (`NFR-017`)
- **Pipe Name**: `\\.\pipe\Hedges.IPC.<CurrentUserSID>`.
- **Low-IL & Remote Client Protection**: Created via `CsWin32` P/Invoke to **`CreateNamedPipeW`** with:
  - **`PIPE_REJECT_REMOTE_CLIENTS`** (blocks SMB remote pipe access),
  - **`maxNumberOfServerInstances = 8`** (so `hedges.exe` CLI requests never block while `hedges-host.exe --settings` holds an open live-preview pipe!),
  - Explicit **SDDL security descriptor** combining a DACL granting `GENERIC_ALL` strictly to `<CurrentUserSID>` **plus a Medium Integrity Mandatory Label SACL (`S:(ML;;NW;;;ME)`)** so compromised Low-Integrity / AppContainer browser processes running under the same user SID cannot connect or manipulate desktop state (`NFR-017`).
- **Framing & Limits**: 4-byte little-endian length prefix validated **before** buffer allocation (hard cap 4 MB, 5 s read timeout) + UTF-8 JSON-RPC 2.0 payload serialized onto a single `Hedges.Core` command queue.
- **Session-Scoped Single-Instance Mutexes**:
  - `Local\Hedges.Host.<UserSID>`: Prevents duplicate resident desktop hosts fighting over `Progman` or `workspace.json`.
  - `Local\Hedges.Settings.<UserSID>`: Prevents duplicate Control Center windows (a second invocation focuses the existing Settings window instead).
  - `Local\Hedges.Host.Ready.<UserSID>` (`EventWaitHandle`): Signals deterministic IPC readiness for `hedges.exe --launch` (3-second bounded handshake).

### 3.2 Crash-Safe Live Preview Protocol (`FR-079`)

```mermaid
sequenceDiagram
    participant CLI as hedges.exe (CLI)
    participant SET as hedges-host.exe --settings (WebView2)
    participant PIPE as Multi-Instance Named Pipe (User-SID + Medium-IL SACL)
    participant CORE as Hedges.Core Command Queue
    participant DCOMP as DirectComposition Renderer

    CLI->>PIPE: {"method":"layout.apply","params":{"name":"Work Mode"}}
    PIPE->>CORE: ApplyLayout("Work Mode")
    CORE->>DCOMP: Commit per-container visuals + linked StyleProfile
    PIPE-->>CLI: {"result":{"applied":"Work Mode"}} (Exit 0)

    SET->>PIPE: Open dedicated duplex pipe + {"method":"preview.begin"}
    PIPE->>CORE: Capture pre-preview checkpoint bound to pipe session
    SET->>PIPE: {"method":"preview.stylePatch","params":{"cornerRadiusPx":14}}
    PIPE->>DCOMP: Live-update visuals in <16ms (unpersisted)
    alt User clicks Apply
        SET->>PIPE: {"method":"preview.commit"}
        PIPE->>CORE: Persist atomically (Defender-retry File.Replace)
    else User clicks Revert OR Settings process crashes / pipe EOF
        PIPE->>CORE: Auto-revert to pre-preview checkpoint immediately!
        CORE->>DCOMP: Restore exact pre-preview visuals
    end
```

### 3.3 CLI Command & Exit-Code Contract (`FR-117`–`FR-119`)

All commands accept the optional global flag **`--launch`** (starts `hedges-host.exe` and waits up to 3 s on `Local\Hedges.Host.Ready.<UserSID>` if not yet running).

| Command | Arguments & Flags | IPC Method |
| :--- | :--- | :--- |
| `hedges portal create` | `--path <dir> [--monitor <id\|primary>] [--x <dip>] [--y <dip>] [--width <dip>] [--height <dip>] [--create-dir]` *(supports negative DIPs via `--x=-1920`)* | `portal.create` |
| `hedges portal list` | `[--json]` | `portal.list` |
| `hedges portal close` | `--id <uuid> \| --path <dir>` | `portal.close` |
| `hedges layout apply` | `<name>` *(case-insensitive unique match)* | `layout.apply` |
| `hedges layout list` | `[--json]` | `layout.list` |
| `hedges profile apply` | `<name>` *(case-insensitive unique match)* | `profile.apply` |
| `hedges profile list` | `[--json]` | `profile.list` |
| `hedges privacy` | `on \| off \| toggle` | `state.privacy` |
| `hedges quickhide` | `on \| off \| toggle` | `state.quickhide` |
| `hedges peek` | *(no args)* | `state.peek` |
| `hedges rules run` | `[--dry-run] [--json]` | `rules.run` |

**Standardized Exit Codes**: `0` Success · `1` Runtime/operational error · `2` Invalid CLI args · `3` `hedges-host.exe` not running (without `--launch` or handshake timeout) · `4` Target not found.

---

## 4. Platform-Agnostic Core Boundaries (`Hedges.Core.Abstractions`, `NFR-028`)

| Interface | Responsibility | Cross-Platform Test Double |
| :--- | :--- | :--- |
| `IShellAdapter` | Enumerate Desktop PIDLs (`IFolderView`), `IContextMenu3`, `IFileOperation` + undo sink, cloud-placeholder attribute query | `InMemoryShellAdapter` |
| `IFileWatcherAdapter` | Async directory stream (added, removed, renamed, overflow rescan, USB eject / offline health) | `SyntheticWatcherStream` |
| `IDisplayAdapter` | Hardware monitor topology snapshots, per-monitor DPI, auto-hide taskbar clearance, HPD debounce, power/fullscreen status | `FakeMultiMonitorTopology` |
| `IRenderBridge` | Declarative state diff commands → DirectComposition per-container visual/animation updates | `RecordingRenderSpy` |
| `IClock` | Wall-clock & monotonic timers (debounce, safe-save correlation, hover dwell, snapshot retention) | `ManualTestClock` |
| `IFileSystem` | Atomic temp-flush-replace with retry backoff, `.hedges.zip` bundling | `TempDirFileSystem` |
