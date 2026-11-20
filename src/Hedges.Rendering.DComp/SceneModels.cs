using Hedges.Platform.Win32.Shell;

namespace Hedges.Rendering.DComp;

public sealed record RenderedItemModel(
    string ItemKey,
    string Label,
    string Path,
    bool IsFolder,
    bool IsSelected,
    bool IsHovered,
    ExtractedIconBgra? Icon);

public sealed record RenderedContainerModel(
    Guid Id,
    string Title,
    float HostX,
    float HostY,
    float Width,
    float Height,
    float CornerRadius,
    bool IsRolledUp,
    bool IsLocked,
    bool IsDropTarget,
    bool IsPrivacyMasked,
    int ScrollOffsetPx,
    IReadOnlyList<RenderedItemModel> Items);

public readonly record struct RubberBandRect(float HostX, float HostY, float Width, float Height);

public sealed record SceneRenderModel(
    bool IsLightTheme,
    bool IsHighContrast,
    IReadOnlyList<RenderedContainerModel> Containers,
    RubberBandRect? RightDragRubberBand = null);
