namespace Hedges.Core.Domain;

public sealed record AdaptiveFadeConfig(
    bool Enabled = false,
    float BlendStrength = 0.5f,
    float IdleOpacity = 0.35f,
    int IdleDelayMs = 3000,
    int WakeDurationMs = 200);

public sealed record IconTintConfig(
    bool Enabled = false,
    ColorRgba TintColor = default,
    float Strength = 0.65f);

public sealed record TypographyConfig(
    string FontFamily = "Segoe UI Variable",
    float FontSizeDip = 12f,
    int MaxLabelLines = 2,
    int IconSizeDip = 32,
    int HorizontalSpacingDip = 12,
    int VerticalSpacingDip = 12,
    int PaddingDip = 8,
    bool LabelShadow = true);

public sealed record BackgroundImageConfig(
    string AssetHashOrPath,
    BackgroundFillMode FillMode = BackgroundFillMode.Fill,
    float Opacity = 0.35f);

public sealed record StyleProfile
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; set; } = "Default";
    public ThemeMode ThemeMode { get; set; } = ThemeMode.Auto;
    public BackdropMaterial Material { get; set; } = BackdropMaterial.Mica;
    public float MaterialStrength { get; set; } = 0.8f;
    public int CornerRadiusPx { get; set; } = 12;
    public ColorRgba BackgroundColor { get; set; } = new(32, 32, 32, 180);
    public ColorRgba HeaderColor { get; set; } = new(24, 24, 24, 200);
    public ColorRgba BorderColor { get; set; } = new(255, 255, 255, 36);
    public int BorderWidthPx { get; set; } = 1;
    public float Opacity { get; set; } = 0.85f;
    public BackgroundImageConfig? BackgroundImage { get; set; }
    public TitleVisibility TitleVisibility { get; set; } = TitleVisibility.Always;
    public ScrollbarMode ScrollbarMode { get; set; } = ScrollbarMode.OnHover;
    public TabStyle DefaultTabStyle { get; set; } = TabStyle.Rounded;
    public bool TabAccentColorsEnabled { get; set; } = true;
    public AdaptiveFadeConfig AdaptiveFade { get; set; } = new();
    public IconTintConfig IconTint { get; set; } = new();
    public TypographyConfig Typography { get; set; } = new();
    public bool HideCloudBadges { get; set; }
    public bool HideShortcutArrows { get; set; }
}

/// <summary>
/// NativeAOT-safe strongly-typed nullable per-container visual override DTO (FR-073, FR-076, Arch 04 §1.2).
/// Null properties inherit from the active StyleProfile.
/// </summary>
public sealed record StyleOverride
{
    public ThemeMode? ThemeMode { get; set; }
    public BackdropMaterial? Material { get; set; }
    public float? MaterialStrength { get; set; }
    public int? CornerRadiusPx { get; set; }
    public ColorRgba? BackgroundColor { get; set; }
    public ColorRgba? HeaderColor { get; set; }
    public ColorRgba? BorderColor { get; set; }
    public int? BorderWidthPx { get; set; }
    public float? Opacity { get; set; }
    public BackgroundImageConfig? BackgroundImage { get; set; }
    public TitleVisibility? TitleVisibility { get; set; }
    public ScrollbarMode? ScrollbarMode { get; set; }
    public IconTintConfig? IconTint { get; set; }
    public TypographyConfig? Typography { get; set; }

    public bool HasAnyOverride =>
        ThemeMode.HasValue || Material.HasValue || MaterialStrength.HasValue || CornerRadiusPx.HasValue ||
        BackgroundColor.HasValue || HeaderColor.HasValue || BorderColor.HasValue || BorderWidthPx.HasValue ||
        Opacity.HasValue || BackgroundImage is not null || TitleVisibility.HasValue || ScrollbarMode.HasValue ||
        IconTint is not null || Typography is not null;

    public void ResetAll()
    {
        ThemeMode = null;
        Material = null;
        MaterialStrength = null;
        CornerRadiusPx = null;
        BackgroundColor = null;
        HeaderColor = null;
        BorderColor = null;
        BorderWidthPx = null;
        Opacity = null;
        BackgroundImage = null;
        TitleVisibility = null;
        ScrollbarMode = null;
        IconTint = null;
        Typography = null;
    }

    public StyleOverride Copy() => this with { };

    public StyleProfile ResolveEffective(StyleProfile baseProfile)
    {
        ArgumentNullException.ThrowIfNull(baseProfile);
        return baseProfile with
        {
            ThemeMode = ThemeMode ?? baseProfile.ThemeMode,
            Material = Material ?? baseProfile.Material,
            MaterialStrength = MaterialStrength ?? baseProfile.MaterialStrength,
            CornerRadiusPx = CornerRadiusPx ?? baseProfile.CornerRadiusPx,
            BackgroundColor = BackgroundColor ?? baseProfile.BackgroundColor,
            HeaderColor = HeaderColor ?? baseProfile.HeaderColor,
            BorderColor = BorderColor ?? baseProfile.BorderColor,
            BorderWidthPx = BorderWidthPx ?? baseProfile.BorderWidthPx,
            Opacity = Opacity ?? baseProfile.Opacity,
            BackgroundImage = BackgroundImage ?? baseProfile.BackgroundImage,
            TitleVisibility = TitleVisibility ?? baseProfile.TitleVisibility,
            ScrollbarMode = ScrollbarMode ?? baseProfile.ScrollbarMode,
            IconTint = IconTint ?? baseProfile.IconTint,
            Typography = Typography ?? baseProfile.Typography
        };
    }
}
