# Changelog

All notable changes to **Hedges** are documented in this file.  
Versioning follows [Semantic Versioning](https://semver.org/) (`MAJOR.MINOR.PATCH`), managed centrally via `<Version>` in `Directory.Build.props`.

## [0.3.2] — 2026-12-26

### Fixed
- **Interactive container scrollbars**: Hedge and Folder Portal scrollbars can now be dragged directly by the thumb or jumped by clicking anywhere on the scrollbar track (including on locked containers), with visual hover/drag highlight feedback.
- **Scroll clamping**: Mouse-wheel scrolling and container resizing now clamp scroll offsets cleanly to the valid content range, preventing downward overscroll.

## [0.3.1] — 2026-12-26

### Fixed
- **Multi-monitor container dragging**: Containers can now be dragged seamlessly across monitors (including negative-X and mixed-DPI displays) instead of being clamped to their starting monitor.
- **Monitor-aware container creation**: Right-clicking empty desktop space on any monitor and choosing **Create New Hedge** or **Create Folder Portal...** now creates the container on the clicked monitor at the cursor location.

### Changed
- Centralized app versioning in `Directory.Build.props` (dynamically reflected in the Control Center About tab, portable bundle metadata, `hedges --version`, `build-release.ps1`, and GitHub Release workflows).

## [0.3.0] — 2026-12-26

### Added
- **Control Center (`hedges-host.exe --settings`) & First-Run Setup Wizard**: Isolated on-demand native `WebView2Loader.dll` UI with duplex Named Pipe live preview (Apply / crash-safe Auto-Revert), Appearance, Portals & Layouts, Auto-Organize Rules (with Dry-Run preview), Privacy & Hotkeys, Snapshots & `.hedges.zip` Bundles, and About (MIT License).
- **Live Folder Portals**: Local/LAN/cloud directory mirroring with Icon Grid, Compact List, and Details views, in-place subfolder navigation, Home button, live multi-token filtering, and zero cloud-placeholder hydration.
- **Tab Stacks, Desktop Pages, Hotkeys, Peek & Global Quick Search**: Mixed Hedge + Portal tab stacking, horizontal page switching with Page Indicator dots, `Ctrl+Shift+Space` privacy-aware Quick Search, and `Ctrl+Alt+Space` Peek overlay.
- **Wallpaper-Sampled Backdrop Materials**: WIC wallpaper decoding with live `Mica`, `MicaAlt`, `Acrylic`, `BlurBehind`, and `Solid` rendering.
- **Native Windows Desktop Right-Click Menu**: Integrated `IContextMenu2/3` desktop background menu with Hedges quick actions.
- **Hedges Branding & Packaging**: Multi-resolution Windows app icon (`hedges.ico`), WiX v5 zero-UAC per-user MSI installer (`win-x64` & `win-arm64`), and Portable `.zip` release pipeline.
