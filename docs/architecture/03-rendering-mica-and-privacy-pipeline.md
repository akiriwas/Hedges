# Architecture 03 — Rendering, Mica, Privacy, Text Input & Accessibility Pipeline

This document specifies `Hedges.Rendering.DComp`—the GPU-accelerated **Direct3D 11 + Direct2D 1.3 + DirectComposition** rendering engine using **per-container surfaces**, compositor-driven **`IDCompositionAnimation`** transitions, wallpaper-sampled Mica/Adaptive Fade/Icon-Tint effects, high-DPI icon extraction with selective overlay compositing, on-demand native Win32 **IME/RTL text overlays**, capture-safe **Privacy Mode**, and complete **Win32 UI Automation**.

---

## 1. Graphics Device, Per-Container Surfaces & Frame Pacing (`NFR-002`, `NFR-003`, `NFR-004`, `NFR-021`, `NFR-022`)

### 1.1 Single Minimum-Power Device & Per-Container Surface Architecture (`ADR-005`)
- `hedges-host.exe` creates **one** shared `ID3D11Device` via `IDXGIFactory6::EnumAdapterByGpuPreference(..., DXGI_GPU_PREFERENCE_MINIMUM_POWER)` so hybrid-GPU laptops stay on the integrated GPU (iGPU) and never wake discrete GPUs at idle (`NFR-022`).
- **Why NO Full-Virtual-Desktop Swap Chain**: A single swap chain spanning multi-4K or L-shaped monitor layouts allocates 150–250+ MB VRAM/RAM (`NFR-002` failure), fails above D3D11's 16,384 px texture cap, and breaks mixed-DPI rendering (`NFR-021`) because a spanning HWND has only one DPI.
- **Per-Container `IDCompositionSurface` + Sparse `IDCompositionVirtualSurface`**:
  1. `HedgesDesktopHost` uses `WS_EX_NOREDIRECTIONBITMAP` (0-byte HWND backing store).
  2. Each visible **Container** owns a compact **`IDCompositionSurface`** allocated strictly to its bounds at its owning monitor's exact DPI (`GetDpiForMonitor`, reallocated cleanly when dragged across monitors `FR-109`, `NFR-021`).
  3. Ungrouped desktop icons render onto a sparse **`IDCompositionVirtualSurface`** (allocating tiles only where icons exist).
  4. Total surface memory stays **< 8 MB** even across multi-4K negative-coordinate setups (`FR-105`, `NFR-002`).
- **Device-Lost Recovery**: Handles `DXGI_ERROR_DEVICE_REMOVED` / `DXGI_ERROR_DEVICE_RESET` by recreating GPU resources and re-committing the visual tree cleanly from `Hedges.Core`.

### 1.2 Compositor-Driven `IDCompositionAnimation` & Zero-Alloc Hot Path (`NFR-003`, `NFR-004`, `NFR-019`)
- **Zero-CPU Transitions (`IDCompositionAnimation`)**: Roll-Up height/clip, Quick-Hide opacity, Peek scale/opacity, Adaptive Fade fade, and Desktop Page horizontal slides are submitted as **native `IDCompositionAnimation` cubic/keyframe curves** (`IDCompositionDevice::CreateAnimation`) and evaluated directly by `dwm.exe` independently per monitor at **60 Hz–240 Hz** with **0% CPU and zero managed frames** (`NFR-003`, `NFR-004`).
- **Interactive Drag/Scroll Pacing**: Only active pointer drag/scroll uses Thread 2's VSync pacer—dynamically loading Windows 11's `DCompositionWaitForCompositorClock` via `GetProcAddress` (falling back to `DwmFlush` on Windows 10 `NFR-019`) and never blocking Thread 1 (STA UI).
- **Occlusion & Battery-Saver Throttling (`NFR-003`)**: Suspends background wallpaper/Adaptive Fade refreshes whenever monitors are occluded or `GUID_POWER_SAVING_STATUS` reports Battery Saver.
- **Zero-Allocation C# Render Rules**: Pre-cache Direct2D brushes/text formats/layouts; use `readonly struct` and `Span<T>` on the draw path to eliminate GC pauses.

---

## 2. DirectComposition Visual Tree

```mermaid
flowchart TD
    DCOMP["IDCompositionDesktopDevice"] --> TARGET_D["Target: HedgesDesktopHost (WS_EX_NOREDIRECTIONBITMAP, Progman child)"]
    DCOMP --> TARGET_P["Target: HedgesPeekHost (WS_EX_NOREDIRECTIONBITMAP, Topmost while Peeking)"]

    TARGET_D --> ROOT_D["Root Visual (Virtual Desktop Origin)"]
    ROOT_D --> UNGROUPED["Ungrouped Desktop Icons Visual (Sparse IDCompositionVirtualSurface)"]
    ROOT_D --> PAGES["Active Desktop Page Visual (IDCompositionAnimation Horizontal Slide)"]
    ROOT_D --> PINNED["Layout Pinned Containers Visual"]

    PAGES --> C1["Container Visual (IDCompositionRectangleClip 0-24px + IDCompositionAnimation Opacity/Clip)"]
    C1 --> SURF["Per-Container IDCompositionSurface (Sized at Owning Monitor DPI via GetDpiForMonitor)"]
    SURF --> LAYERS["Baked Passes: Mica/Adaptive Fade/CustomImage -> Header/Tabs -> Items -> Privacy Pre-Composite"]

    TARGET_P --> DIM["Subtle Backdrop Dim Visual"]
    TARGET_P --> PEEK_CLONE["Elevated Peek-Enabled Container Visuals (Preserves Privacy Mask)"]
```

- **Arbitrary Rounded Corners (`FR-067`)**: Enforced via `IDCompositionRectangleClip` (`0px`–`24px`, independent of DWM's 3-enum limit).
- **Zero-Opacity Click-Through Safeguard (`FR-068`)**: Hit-testing runs inside `HedgesDesktopHost`'s managed geometry hit-tester rather than alpha-zero Win32 click-through, keeping 0%-opacity containers interactive.

---

## 3. Wallpaper-Sampled Mica, Adaptive Fade & Icon Tint (`FR-056`–`FR-069`, `NFR-022`)

### 3.1 Per-Monitor Wallpaper Sampling, Slideshow/Spotlight Watch & HDR Color Transform (`ADR-005`)
- **Reliable Wallpaper Change Detection (`FR-063`)**: Because `IDesktopWallpaper` has no event callback and Windows Slideshow/Spotlight often skip `SPI_SETDESKWALLPAPER`, Hedges watches **`%APPDATA%\Microsoft\Windows\Themes\TranscodedWallpaper`** and **`CachedFiles\`** via `ReadDirectoryChangesW` (plus `WM_SETTINGCHANGE`), achieving instant zero-polling updates (`NFR-003`).
- **Per-Monitor Fit/Span & Solid-Color Support**: Queries `IDesktopWallpaper::GetMonitorDevicePathAt`, `GetWallpaper`, `GetMonitorRECT`, `GetPosition` (`FILL` / `FIT` / `STRETCH` / `TILE` / `CENTER` / `SPAN`), and `GetBackgroundColor` (for solid-color backgrounds).
- **WIC HDR → sRGB Tone Mapping (`NFR-022`)**: Decodes wallpapers (including Windows 11 24H2 HDR `.jxr` wallpapers) and custom container background images (`FR-069`) via **`IWICImagingFactory`** color-transformed to **`GUID_WICPixelFormat32bppPBGRA`** (sRGB premultiplied alpha) so Mica and Eyedropper never wash out on HDR monitors.
- **Unfocused-Safe Mica & Hard Blur Borders (`FR-064`, `FR-065`, `FR-067`)**: Pre-computes a 1/4-resolution per-monitor blurred wallpaper texture via `CLSID_D2D1GaussianBlur` with **`D2D1_GAUSSIANBLUR_PROP_BORDER_MODE = D2D1_BORDER_MODE_HARD`** (preventing dark edge vignettes on edge-snapped containers `FR-004`) + Light/Dark luminosity tint synced to `WM_SETTINGCHANGE("ImmersiveColorSet")` (`FR-066`). Works identically when unfocused on Win11 and falls back cleanly on Win10.

### 3.2 Luminance-Preserving Icon Tint & Wallpaper Eyedropper (`FR-059`–`FR-062`)
- **Icon Tint Shader**: Runs `CLSID_D2D1ColorMatrix` (luminance extraction) → `CLSID_D2D1Flood` (target hue) → tint blend (`0%`–`100%`) cached per icon + tint color in the bounded LRU atlas (`NFR-002`).
- **Built-In Eyedropper (`FR-061`)**: Samples directly from the cached sRGB per-monitor wallpaper texture with a 9×9 pixel magnifier loupe (`Esc` cancels).

---

## 4. High-DPI Icon Atlas & Registry-Free Selective Overlay Suppression (`FR-077`, `FR-078`, `NFR-002`, `NFR-021`, `NFR-031`)

- **Crisp High-DPI Icons (`NFR-021`, `FR-072`)**: Instead of `SHGetFileInfoW(..., SHGFI_ICON)` (capped at 32×32), Hedges retrieves the system image list via **`SHGetImageList(SHIL_EXTRALARGE)` (48×48)** and **`SHIL_JUMBO` (256×256)**—including a bounding-box check to detect legacy 32×32 icons parked in the top-left corner of a 256×256 `SHIL_JUMBO` bitmap and scale/frame them cleanly.
- **Registry-Free Cloud Badge & Shortcut Arrow Control (`FR-077`, `FR-078`, `NFR-017`)**:
  - Modern OneDrive Files On-Demand renders sync icons via `PKEY_StorageProviderUIStatus` inside Explorer rather than legacy icon overlays—so rendering base icons from `IImageList` automatically hides cloud badges when `hideCloudBadges = true` with zero registry changes.
  - When `hideCloudBadges = true` and `hideShortcutArrows = false`, Hedges extracts the clean base icon and selectively composites **only** the shortcut arrow overlay (`SHGetIconOverlayIndex(null, IDO_SHGIOI_LINK)`) for items bearing `SFGAO_LINK`.
  - Cloud-placeholder items (`NFR-031`) resolve solely via `SHGetFileInfoW(..., SHGFI_USEFILEATTRIBUTES | SHGFI_SYSICONINDEX)`, never calling `IShellItemImageFactory` thumbnails.
- **Bounded LRU Texture Atlas (`NFR-002`)**: Packs decoded/tinted icons into Direct2D texture atlases capped strictly at **≤ 24 MB** across all DPIs with automatic LRU eviction.

---

## 5. Capture-Safe Privacy Mode, Native Text Input & UI Automation (`FR-007`, `FR-031`, `FR-037`, `FR-042`–`FR-049`, `NFR-016`, `NFR-024`–`NFR-029`)

### 5.1 Pre-Composited Capture-Safe Privacy Rendering (`NFR-016`)

```mermaid
flowchart LR
    ITEM["Container / Ungrouped Item"] --> CHECK{"Privacy Mask Active for Item?"}
    CHECK -- No --> NORMAL["Draw Clean Icon + Clean Label + Clean Title"]
    CHECK -- Yes --> STYLE{"Mask Visual Style (FR-043)"}
    STYLE -- "Gaussian Blur" --> BLUR["Offscreen Render -> CLSID_D2D1GaussianBlur (BORDER_MODE_HARD) -> Draw Blurred Only"]
    STYLE -- "Redacted Bars" --> BARS["Never Draw Source Text -> Draw Solid Rounded Redaction Pills"]
    STYLE -- "Placeholder Icons" --> PLACE["Never Draw Source Thumbnail -> Draw Generic Silhouette"]
    BLUR --> DWM["Commit to Per-Container IDCompositionSurface (Only Masked Pixels Exist in DWM)"]
    BARS --> DWM
    PLACE --> DWM
```

- **Zero 1-Frame Leaks (`FR-044`, `FR-046`, `NFR-016`)**: On foreground-window change (`EVENT_SYSTEM_FOREGROUND`) while Auto-Privacy is active, Hedges **synchronously re-commits** masked container surfaces on Thread 1 before returning, and on Strict Lock activation (`FR-046`), immediately evicts any cached unmasked offscreen surfaces across both Desktop and Peek visuals.
- **GPU Fallback (`UC-09` E1)**: If Direct2D hardware blur is unavailable (e.g., WARP/RDP), falls back immediately to Redacted Bars + Placeholder Icons.
- **Tooltip & UIA Redaction**: Masked items suppress hover infotips and expose generic redacted UIA names (`"Protected item"`, `"Protected container"`).

### 5.2 On-Demand Native Text Input Overlays (`FR-007`, `FR-031`, `FR-037`, `NFR-025`, `NFR-029`)
To deliver rock-solid **CJK IME composition (TSF/IMM32)**, **RTL/Bidi caret movement**, clipboard shortcuts, emoji picker, and native UIA **`ITextProvider`** without building a text engine from scratch on DirectWrite:
- Inline **Hedge/Tab Rename (`FR-007`)**, **Portal Live Filter Bar (`FR-031`)**, and the **Global Quick Search Overlay (`FR-037`)** dynamically position and show a borderless, DPI-scaled, theme-styled native Win32 **`RICHEDIT50W` (`msftedit.dll`) / `EDIT`** child HWND strictly while text entry is active, destroying/hiding it immediately on `Enter`/`Esc`/focus loss.

### 5.3 Complete Win32 UI Automation, High Contrast & Reduced Motion (`NFR-024`–`NFR-027`)
- **UI Automation Provider (`NFR-025`)**: `HedgesDesktopHost` and `HedgesPeekHost` handle `WM_GETOBJECT` gated strictly on `(int)lParam == UiaRootObjectId`, calling `UiaReturnRawElementProvider` with our `[GeneratedComInterface]` `IRawElementProviderFragmentRoot` implementation:
  - Exposes physical-pixel `BoundingRectangle`, unique `GetRuntimeId`, sibling/parent/child `Navigate`, and full Control Patterns: **`IInvokeProvider`** (open item), **`ISelectionItemProvider`** (select item / switch tab), **`IScrollProvider`** (container scroll), **`IExpandCollapseProvider`** (Roll-Up `FR-080`), and **`ITextProvider`** (delegated automatically by native `RICHEDIT50W` during text input).
- **High Contrast (`NFR-026`)**: Listens to `WM_THEMECHANGED` / `SPI_GETHIGHCONTRAST`; bypasses Mica/Adaptive Fade/background images/Icon Tint and binds brushes directly to `GetSysColor(...)`.
- **Reduced Motion (`NFR-027`)**: Reads `SPI_GETCLIENTAREAANIMATION`; clamps all `IDCompositionAnimation` durations to `0 ms` when system animations are disabled.
