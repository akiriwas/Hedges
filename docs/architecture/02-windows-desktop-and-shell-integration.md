# Architecture 02 — Windows Desktop & Shell Integration

This document details how `Hedges.Platform.Win32` integrates cleanly, non-destructively, and without administrator elevation (`NFR-017`) with Windows 10 (1903+) and Windows 11 (22H2+/24H2+) desktop internals—including explicit threading contracts, Explorer crash HWND recreation, SMB/cloud watcher hardening, and hardware display topology management.

---

## 1. Threading Model & Dual-Path Desktop Parenting

### 1.1 Explicit Threading Architecture
Because Windows Shell (`IShellFolder`, `IContextMenu`, `IFileOperation`, `IFolderView`) and OLE drag-and-drop (`RegisterDragDrop`, `DoDragDrop`) strictly require a Single-Threaded Apartment initialized with **`OleInitialize`** (not plain `CoInitializeEx`), `hedges-host.exe` enforces three isolated execution lanes:

1. **Thread 1 — Main STA UI / Shell / OLE Thread (`OleInitialize`)**: Owns `HedgesDesktopHost` and `HedgesPeekHost` HWNDs, Win32 message pump, `IContextMenu3`, OLE `IDropTarget`/`IDropSource`, `IFileOperation`, UI Automation (`WM_GETOBJECT`), and DirectComposition commit calls. **Never performs blocking disk/UNC I/O or blocking VSync waits.**
2. **Thread 2 — Dedicated Interactive VSync / Drag Pacer Thread**: Used strictly during active interactive drag/scroll gestures (while standard transitions run at 0% CPU inside `dwm.exe` via `IDCompositionAnimation`), keeping blocking VSync calls (`DCompositionWaitForCompositorClock` / `DwmFlush`) completely off Thread 1.
3. **Background Worker Pools (MTA / `THREAD_MODE_BACKGROUND_BEGIN`)**: Dedicated IOCP thread for `ReadDirectoryChangesW` watchers, async Portal directory enumeration & icon extraction pool, Named Pipe IPC listener pool, and low-priority background Global Quick Search indexer.

### 1.2 OS-Aware Attachment Algorithm (`ADR-004`, `NFR-019`)

```mermaid
flowchart TD
    START["CreateAndAttachDesktopHost()"] --> CREATE["Create HedgesDesktopHost (WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOOLWINDOW)"]
    CREATE --> FIND["FindWindow('Progman', 'Program Manager')"]
    FIND --> BUILD{"Windows 11 24H2+ (OS Build >= 26100)?"}

    BUILD -- "Yes (Win11 24H2+)" --> FIND_W["Locate Progman's SHELLDLL_DefView & Wallpaper WorkerW children"]
    FIND_W --> PARENT1["SetParent(HedgesDesktopHost, Progman) + WS_CHILD"]
    PARENT1 --> ZORDER1["SetWindowPos(SWP_ASYNCWINDOWPOS): place strictly above wallpaper WorkerW / Wallpaper Engine"]

    BUILD -- "No (Win10 / Win11 <= 23H2)" --> FIND_DEF2["Locate SHELLDLL_DefView host (Progman or WorkerW)"]
    FIND_DEF2 --> PARENT2["SetParent(HedgesDesktopHost, parentOf(SHELLDLL_DefView))"]
    PARENT2 --> ZORDER2["SetWindowPos(SWP_ASYNCWINDOWPOS): anchor cleanly on desktop layer"]

    ZORDER1 --> DCOMP["Bind IDCompositionDesktopDevice::CreateTargetForHwnd AFTER SetParent"]
    ZORDER2 --> DCOMP
    DCOMP --> HIDE_LV["Record Explorer Flags & Hide Native SysListView32 via ShowWindow(SW_HIDE)"]
    HIDE_LV --> WATCH["Register TaskbarCreated + Watchdog for Explorer Crash Recovery (NFR-009)"]
```

- **Cross-Process `SetParent` Deadlock Protection**: Because parenting a `WS_CHILD` window to `Progman` (owned by `explorer.exe`) implicitly links Win32 input queues, `hedges-host.exe` **never** issues synchronous `SendMessage` calls to `Progman`, `WorkerW`, or `SHELLDLL_DefView`—using exclusively `SendMessageTimeoutW(..., SMTO_ABORTIFHUNG)` and `SetWindowPos(..., SWP_ASYNCWINDOWPOS)`.
- **Non-Destructive Native `SysListView32` Hiding (`NFR-032`)**:
  - Hedges reads the user's native Explorer flags via `SHGetSetSettings` (`SSF_HIDEICONS`, `SSF_AUTOARRANGE`, `SSF_DOUBLECLICKINWEBVIEW`) and **never mutates `SSF_HIDEICONS` in the registry** while running (so an abnormal termination never leaves desktop icons permanently hidden across reboots).
  - Instead, if native icons were visible, Hedges hides `SysListView32` solely via `ShowWindow(hSysListView, SW_HIDE)` and restores it via `ShowWindow(hSysListView, SW_SHOW)` on Pause (`FR-115`), exit, or Uninstall (`FR-120`).
  - Native icon positions are captured via public COM (`IShellWindows` → `SWC_DESKTOP` → `IFolderView::GetItemPosition`, with `RPC_E_CALL_REJECTED` retry backoff) and stored alongside each monitor's DPI/origin metadata (`LayoutSnapshot.captureMonitorDpis`) since `GetItemPosition` returns physical pixels. On restore, `IFolderView::SelectAndPositionItems` runs only when `SSF_AUTOARRANGE` is disabled.
- **Mandatory Milestone 2 Validation Spike**: Prior to full rendering implementation, a dedicated Win10 + Win11 24H2+ spike validates `SetParent` + `WS_EX_NOREDIRECTIONBITMAP` + child `WorkerW` Z-order + `Win+D` / `Win+M` Show Desktop behavior + keyboard focus (`FR-020`, `FR-031`, `FR-044`).

### 1.3 `explorer.exe` Crash & Restart Recovery (`NFR-009`)
When `explorer.exe` crashes or restarts, `win32k` **synchronously destroys `Progman` and all cross-process `WS_CHILD` windows** before `TaskbarCreated` fires. Therefore:
1. `HedgesDesktopHost` treats unexpected `WM_DESTROY` / invalid parent HWND as an Explorer-loss event—immediately tearing down its DirectComposition target and surfaces while keeping `Hedges.Core` domain state untouched.
2. Upon receiving `RegisterWindowMessage("TaskbarCreated")` (or via a lightweight disconnected-state poll with exponential backoff during crash loops, `UC-21` E1), Hedges waits for the new `Progman` + `SHELLDLL_DefView`, **recreates `HedgesDesktopHost` from scratch**, rebinds DirectComposition, re-hides `SysListView32`, and repaints all containers within **≤ 2.0 seconds** (`NFR-009`).

---

## 2. Shell Namespace, Virtual Objects & OLE Operations

### 2.1 Filtered Desktop Enumeration & Shell PIDL Identity (`FR-012`, `FR-126`)
Hardcoded `%USERPROFILE%\Desktop` paths break under **OneDrive Known Folder Move (KFM)** and fail for virtual Shell objects (`Recycle Bin`, `This PC`, `Network`).
- Desktop roots resolve via `SHGetKnownFolderIDList(FOLDERID_Desktop)` and `SHGetKnownFolderIDList(FOLDERID_PublicDesktop)`.
- **Accurate Visible Desktop Enumeration**: Raw `SHGetDesktopFolder().EnumObjects()` leaks Navigation Pane roots (`Libraries`, `Linux`/WSL, `Control Panel`) even when hidden from the desktop. Hedges enumerates visible desktop items via Desktop's **`IFolderView::Items(SVGIO_ALLVIEW)`** (with fallback filtering out `SFGAO_NONENUMERATED`, `SFGAO_HIDDEN` when hidden, and Explorer's `HideDesktopIcons\NewStartPanel` registry policy).
- **Safe Unmanaged PIDLs**: Every `ITEMIDLIST*` is owned by `SafePidlHandle : SafeHandle` calling `CoTaskMemFree`, serialized stably via `IShellFolder::GetDisplayNameOf(..., SHGDN_FORPARSING)`.
- **Single-Click vs. Double-Click Open (`FR-126`)**: Reads `SHELLSTATE.fDoubleClickInWebView` via `SHGetSetSettings(..., SSF_DOUBLECLICKINWEBVIEW)` and updates dynamically on `WM_SETTINGCHANGE`.
- **Virtual Shell Object Drop Targets**: Dragging a file onto **Recycle Bin** hosted inside a Hedge queries `IShellFolder::GetUIObjectOf(..., IID_IDropTarget)` for Recycle Bin's PIDL and forwards OLE drag-and-drop natively.

### 2.2 Native Win32 Context Menus, OLE Drag-and-Drop & `IFileOperation` (`FR-010`, `FR-024`, `FR-026`, `FR-027`, `FR-053`, `FR-123`)
- **Context Menu (`FR-027`)**: Queries `IShellFolder::GetUIObjectOf(..., IID_IContextMenu)` upgraded to `IContextMenu2`/`IContextMenu3`, forwards `WM_INITMENUPOPUP`, `WM_DRAWITEM`, `WM_MEASUREITEM`, and `WM_MENUCHAR` in `WndProc` to `IContextMenu3::HandleMenuMsg2`, calls `SetForegroundWindow` before and `PostMessage(WM_NULL)` after `TrackPopupMenuEx`.
  - **Verb Interception**: Intercepts `"rename"` (invoking inline `RICHEDIT50W` rename `FR-007`), `"cut"`/`"copy"`/`"paste"`, and `"delete"` (routing through `IFileOperation` so Recycle Bin undo works).
  - **New Item Inside Hedge (`FR-123`)**: Hosts Desktop's background menu (`IShellView::GetItemObject(SVGIO_BACKGROUND, IID_IContextMenu)` / `CDefFolderMenu_Create2`). Because localized new filenames vary (`NFR-029`, e.g., `"Nouveau document texte.txt"`), invoking a `New →` command arms a short `(targetHedgeId, pendingCreateExpiryUtc = now + 5s)` tag so the next `FILE_ACTION_ADDED` in `FOLDERID_Desktop` pins directly into that Hedge.
- **File Mutations, UAC Delegation & Tier 2 Undo (`FR-012`, `FR-026`, `NFR-008`, `NFR-012`, `NFR-017`)**:
  - Virtual Hedge grouping never mutates or moves underlying files on disk (`NFR-008`); all user-initiated copy, move, rename, and recycle (`FOF_ALLOWUNDO`) operations execute through COM **`IFileOperation`** attached to an **`IFileOperationProgressSink`** CCW (`[GeneratedComInterface]`).
  - Mutations targeting `FOLDERID_PublicDesktop` trigger Windows' per-operation UAC consent automatically without elevating `hedges-host.exe` (`NFR-017`).
  - **Tier 2 Portal Undo (`FR-026`)**: `IFileOperationProgressSink::PostDeleteItem`, `PostRenameItem`, and `PostMoveItem` capture the resulting destination/Recycle-Bin `$R*` PIDLs into a per-Portal 50-op undo ring buffer so `Ctrl+Z` restores recycled, moved, or renamed items reliably.
- **OLE Drag-and-Drop Mechanics (`FR-010`, `FR-024`, `FR-053`)**:
  - **Right-Drag Portal Creation (`FR-024`)**: Because Windows clears `MK_RBUTTON` before `IDropTarget::Drop()`, our `IDropTarget` CCW caches `wasRightButtonDrag` during `DragEnter`/`DragOver` and presents the native-style drop menu (**Copy Here / Move Here / Create Shortcut / Create Portal Here**) on release.
  - **Drag-Out From Peek (`FR-053`)**: While `DoDragDrop` runs its modal loop from a Peeking container, our `IDropSource::GiveFeedback` CCW checks cursor exit beyond container bounds and calls `ShowWindow(HedgesPeekHost, SW_HIDE)` **without destroying the window or aborting `DoDragDrop`**, exposing the target application underneath cleanly.

---

## 3. Asynchronous Folder Portal & Desktop Watcher Engine

### 3.1 Strict Zero Cloud Placeholder Hydration (`NFR-031`)
Every directory scan (`FindFirstFileExW` with `FindExInfoBasic`), Portal refresh, recursive filter (`FR-033`), Global Quick Search pass (`FR-038`), and Rule evaluation (`FR-094`) inspects both `dwFileAttributes` and reparse tags **before** any file open or thumbnail request:

```csharp
const uint CloudAttributeMask =
    0x00400000 /* FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS */ |
    0x00040000 /* FILE_ATTRIBUTE_RECALL_ON_OPEN */ |
    0x00001000 /* FILE_ATTRIBUTE_OFFLINE */;

bool isCloudReparse =
    (findData.dwFileAttributes & 0x00000400 /* FILE_ATTRIBUTE_REPARSE_POINT */) != 0 &&
    (findData.dwReserved0 & 0xFFFF0FFF) == 0x9000001A; /* IO_REPARSE_TAG_CLOUD* family */

bool isCloudPlaceholder =
    (findData.dwFileAttributes & CloudAttributeMask) != 0 || isCloudReparse;
```

- When `isCloudPlaceholder == true`:
  - **Never** open file content handles (`CreateFileW` read access is forbidden).
  - **Never** call `IShellItemImageFactory::GetImage` for thumbnails (third-party thumbnail handlers can still trigger `cldflt.sys` hydration even with `SIIGBF_INCACHEONLY`). Strictly resolve the icon by extension via `SHGetFileInfoW(..., SHGFI_USEFILEATTRIBUTES | SHGFI_SYSICONINDEX)`, guaranteeing **0 bytes downloaded**.
- **Junction-Loop Check Safety (`FR-033`)**: When reading `FILE_ID_INFO` / `GetFileInformationByHandle` on directories to detect NTFS junction/symlink cycles, open directory handles strictly with **`dwDesiredAccess = 0`** + `FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT`.

### 3.2 Hardened IOCP Watchers, USB Safe-Eject & Safe-Save Correlation (`FR-025`, `FR-034`, `FR-094`, `NFR-011`)

```mermaid
sequenceDiagram
    participant FS as Windows NTFS / SMB / Cloud
    participant IOCP as Async IOCP Watcher (32KB SMB / 64KB Local NativeMemory)
    participant CORR as Safe-Save & Debounce Correlator (Hedges.Core)
    participant UI as Desktop / Portal View Model

    FS->>IOCP: FILE_ACTION_ADDED (~WRL0001.tmp)
    IOCP->>CORR: Ignore transient .tmp / .crdownload
    FS->>IOCP: FILE_ACTION_REMOVED (report.docx)
    IOCP->>CORR: Hold pending removal (500ms window, remember HedgeId)
    FS->>IOCP: FILE_ACTION_RENAMED (~WRL0001.tmp -> report.docx)
    CORR->>CORR: Correlate! Same filename within 500ms -> Atomic Safe-Save
    CORR->>UI: Keep report.docx in original Hedge (refresh metadata only)
```

- **SMB Buffer Size Cap (`FR-023`)**: Local NTFS watchers allocate 64 KB unmanaged `NativeMemory` buffers; UNC/network shares cap buffers at **32 KB** (≤ 60 KB avoids SMB `ERROR_INVALID_PARAMETER` failures on `ReadDirectoryChangesW`).
- **Buffer Overflow Recovery (`FR-025`)**: Whenever `GetQueuedCompletionStatus` reports `bytesTransferred == 0` or `ERROR_NOTIFY_ENUM_DIR` (e.g., `npm install` or `.zip` extraction burst), the watcher schedules a debounced asynchronous full-directory rescan so Portals never go silently stale.
- **USB / Removable Drive Safe-Eject (`FR-034`)**: Each removable-drive Portal registers `RegisterDeviceNotification(DBT_DEVTYP_HANDLE)`. Upon `WM_DEVICECHANGE` (`DBT_DEVICEQUERYREMOVE`), Hedges immediately closes the watched directory handle and transitions the Portal cleanly to `PortalHealthState.Offline` so Windows Safe Removal is never blocked.
- **Offline Path Timeout (`FR-034`, `NFR-011`)**: Portal scans run on the MTA background pool with a 3-second UNC timeout; unreachable shares transition to `Offline` (Retry / Change Folder / Remove Portal) without blocking the STA UI thread.

---

## 4. Hardware Display Topology, Input, Power & OS State

### 4.1 Hardware Monitor Identification, Auto-Hide Taskbar & HPD Debouncing (`FR-105`–`FR-110`, `NFR-021`, `NFR-023`)
- Queries **`QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS)`** + **`DISPLAYCONFIG_TARGET_DEVICE_NAME`** to build a stable `topologyHash` from `(monitorDevicePath, edidManufactureId, edidProductCodeId, targetId, resolutionPx, dpiScale, orientation, virtualOriginDip)`—immune to volatile `\\.\DISPLAYn` renumbering and distinguishing identical dual monitors.
- **Monitor-Relative DIP Storage (`FR-105`, `NFR-021`)**: Containers persist `(monitorKey, offsetX_dip, offsetY_dip, width_dip, height_dip)`, translating accurately across negative virtual coordinates and mixed-DPI monitors via `GetDpiForMonitor`.
- **Auto-Hide Taskbar Clearance (`NFR-023`)**: Queries `SHAppBarMessage(ABM_GETSTATE)` / `ABM_GETTASKBARPOS` and listens to `WM_SETTINGCHANGE(SPI_SETWORKAREA)` so edge-snapped containers leave a 2-DIP reveal strip along any auto-hide taskbar edge.
- **DisplayPort HPD Storm Debouncer (`FR-107`)**: `WM_DISPLAYCHANGE` and `GUID_DEVINTERFACE_MONITOR` events feed a configurable **1,750 ms trailing debounce timer** before applying `DisplaySetup` transitions.

### 4.2 Hotkeys, Touchpad Swipes, Battery Saver, Full-Screen Suppress & Virtual Desktops
- **Global Hotkeys (`FR-050`, `FR-088`, `FR-113`)**: Registered via non-elevated `RegisterHotKey` (zero `WH_KEYBOARD_LL` hooks by default, preserving AV/anti-cheat trust `NFR-018`/`NFR-022`). Defaults: Peek = `Ctrl+Alt+Space` (opt-in `Win+Space` with IME/UIPI notice), Quick Search = `Ctrl+Shift+Space`, Desktop Pages = desktop-focused `Alt+Left/Right` + optional global `Ctrl+Alt+Left/Right`.
- **Touchpad Horizontal Page Swipes (`FR-088`)**: Handles Precision Touchpad `WM_MOUSEHWHEEL` deltas on `HedgesDesktopHost` (not legacy `WM_GESTURE`) with velocity/threshold gating for smooth Desktop Page transitions.
- **Battery Saver & Full-Screen Auto-Suppress (`FR-125`, `NFR-003`, `NFR-022`)**: Subscribes to `RegisterPowerSettingNotification(GUID_POWER_SAVING_STATUS)` to suspend non-essential Chameleon/wallpaper updates on battery saver, and checks `SHQueryUserNotificationState` (`QUNS_RUNNING_D3D_FULL_SCREEN` / `QUNS_PRESENTATION_MODE`) to auto-suppress toasts, polling, and global hotkeys during games and presentations.
- **Virtual Desktop Binding (`FR-092`, Tier 3)**: Isolated behind `IVirtualDesktopAdapter` probed defensively at startup; disables cleanly with an informational banner if a Windows cumulative update changes undocumented internal COM IIDs.
