namespace Hedges.Core.Domain;

public enum ThemeMode { Auto, Light, Dark, Classic }
public enum BackdropMaterial { Mica, MicaAlt, Acrylic, BlurBehind, Solid }
public enum TabStyle { MenuOnly, Flat, Segmented, Rounded }
public enum HeaderPlacement { Top, Bottom, Left, Right }
public enum TitleVisibility { Always, OnMouseOver, Never }
public enum ScrollbarMode { OnHover, Always, Hidden }
public enum PortalViewMode { IconGrid, CompactList, Details }
public enum SortOrder { NameAsc, NameDesc, DateModifiedAsc, DateModifiedDesc, ItemTypeAsc, FileSizeAsc, FileSizeDesc, Manual }
public enum PortalHealthState { Online, Loading, Offline, AccessDenied, Missing }
public enum MaskVisualStyle { GaussianBlur, RedactedBars, PlaceholderIcons }
public enum RevealTrigger { DesktopActive, MouseOverContainer, MouseOverItem, StrictLockOnly }
public enum PrivacyOverride { FollowGlobal, AlwaysMask, NeverMask }
public enum SnapshotSource { PreInstallNative, Manual, AutoPreRuleRun, AutoPreDisplayChange, AutoPreImport, AutoScheduled }
public enum TopologyAction { AutoSwitch, PromptUser, DoNothing }
public enum ResolutionScalingMode { PreserveDipAnchor, ScaleProportional }
public enum BindingTargetType { Layout, DesktopPage }
public enum ClickOpenMode { FollowWindows, SingleClick, DoubleClick }
public enum BackgroundFillMode { Fill, Fit, Stretch, Tile }
public enum FileCategory { Application, Document, Image, AudioVideo, Archive, CodeScript, WebLink, Folder, Other }
public enum AutoHideTaskbarEdge { None, Bottom, Top, Left, Right }

/// <summary>
/// Monitor-relative container rectangle in Device-Independent Pixels (DIPs),
/// supporting negative virtual origins across mixed-DPI monitors (FR-105, FR-109, NFR-021).
/// </summary>
public readonly record struct MonitorRectDip(
    string MonitorKey,
    double OffsetX,
    double OffsetY,
    double Width,
    double Height)
{
    public const double MinWidthDip = 160.0;
    public const double MinHeightDip = 120.0;

    public double Right => OffsetX + Width;
    public double Bottom => OffsetY + Height;

    public MonitorRectDip WithMinimumSize() =>
        this with
        {
            Width = Math.Max(Width, MinWidthDip),
            Height = Math.Max(Height, MinHeightDip)
        };
}

public readonly record struct PointDip(double X, double Y);

public readonly record struct ColorRgba(byte R, byte G, byte B, byte A = 255)
{
    public static ColorRgba FromHex(uint argb) =>
        new((byte)((argb >> 16) & 0xFF), (byte)((argb >> 8) & 0xFF), (byte)(argb & 0xFF), (byte)((argb >> 24) & 0xFF));
}

public readonly record struct MonitorWorkArea(
    string MonitorKey,
    double VirtualLeftDip,
    double VirtualTopDip,
    double WorkWidthDip,
    double WorkHeightDip,
    double DpiScale,
    bool IsPrimary,
    AutoHideTaskbarEdge AutoHideEdge = AutoHideTaskbarEdge.None);

public sealed record MonitorDpiSnapshot(
    string MonitorKey,
    int OriginPhysicalX,
    int OriginPhysicalY,
    int WidthPhysicalPx,
    int HeightPhysicalPx,
    double DpiScale);

public sealed record NativeIconCoord(
    string ShellPidlOrParsingName,
    int PhysicalX,
    int PhysicalY);

public sealed record ExplorerDesktopFlags(
    bool HideIcons,
    bool AutoArrange,
    bool DoubleClickInWebView);
