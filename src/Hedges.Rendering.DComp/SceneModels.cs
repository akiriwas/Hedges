using Hedges.Core.Domain;
using Hedges.Platform.Win32.Shell;

namespace Hedges.Rendering.DComp;

public sealed record RenderedItemModel(
    string Key,
    string Label,
    string FullPath,
    bool IsFolder,
    bool IsSelected,
    bool IsHovered,
    ExtractedIconBgra? Icon,
    string? FileSizeText = null,
    string? ModifiedDateText = null);

public sealed record RenderedTabItem(
    Guid TabId,
    string Title,
    bool IsActive,
    bool IsPortal,
    ColorRgba? AccentColor = null);

public sealed record RenderedContainerModel(
    Guid Id,
    string Title,
    float HostX,
    float HostY,
    float WidthPx,
    float HeightPx,
    float CornerRadius,
    bool IsRolledUp,
    bool IsLocked,
    bool IsDropTarget,
    bool IsPrivacyMasked,
    int ScrollOffsetPx,
    IReadOnlyList<RenderedItemModel> Items,
    bool IsPortal = false,
    PortalViewMode ViewMode = PortalViewMode.IconGrid,
    PortalHealthState PortalHealth = PortalHealthState.Online,
    bool CanGoBack = false,
    bool CanReturnHome = false,
    string? ActiveFilterQuery = null,
    bool IsPinned = false,
    TabStyle TabStyle = TabStyle.Rounded,
    IReadOnlyList<RenderedTabItem>? Tabs = null,
    bool? ForceLightTheme = null,
    float? CustomOpacity = null,
    BackdropMaterial Material = BackdropMaterial.Mica,
    float MaterialStrength = 0.8f,
    bool IsClassicTheme = false,
    float WallpaperU0 = 0f,
    float WallpaperV0 = 0f,
    float WallpaperU1 = 1f,
    float WallpaperV1 = 1f,
    bool IsScrollbarActive = false);

public readonly record struct RubberBandRect(float HostX, float HostY, float Width, float Height);

public readonly record struct PageIndicatorModel(
    int ActiveIndex,
    int PageCount,
    string ActivePageName,
    float CenterHostX,
    float BottomHostY);

public sealed record QuickSearchHitModel(
    string Label,
    string FullPath,
    string ContainerTitle,
    bool IsSelected,
    ExtractedIconBgra? Icon);

public sealed record QuickSearchOverlayModel(
    string Query,
    IReadOnlyList<QuickSearchHitModel> Hits,
    float LeftHostX,
    float TopHostY,
    float WidthPx);

public sealed record SceneRenderModel(
    bool IsLightTheme,
    bool IsHighContrast,
    IReadOnlyList<RenderedContainerModel> Containers,
    RubberBandRect? RubberBand = null,
    PageIndicatorModel? PageIndicator = null,
    QuickSearchOverlayModel? QuickSearch = null,
    WallpaperBackdropSet? Wallpaper = null,
    float VirtualWidthPx = 1920f,
    float VirtualHeightPx = 1080f);
