using Hedges.Core.Domain;

namespace Hedges.Core.StateMachine;

/// <summary>
/// History-preserving workspace visibility layer (Docs 05 §2).
/// Dismissing Peek or resuming from Pause ALWAYS restores the exact prior DesktopVisible / QuickHidden state.
/// </summary>
public enum WorkspaceLayerState
{
    DesktopVisible,
    QuickHidden,
    PeekingOverVisible,
    PeekingOverQuickHidden,
    PausedFromVisible,
    PausedFromQuickHidden
}

public readonly record struct ContainerRuntimeFlags(
    bool IsRolledUp,
    bool IsAdaptiveFadeIdle,
    bool IsHovered,
    bool IsExcludedFromQuickHide,
    bool IsIncludedInPeek,
    PrivacyOverride ContainerPrivacyOverride,
    PrivacyOverride TabPrivacyOverride = PrivacyOverride.FollowGlobal);

public readonly record struct EnvironmentRenderContext(
    bool IsWindowsHighContrast,
    bool IsDesktopFocused,
    bool IsAdaptiveFadeEnabled,
    PrivacyPolicy PrivacyPolicy);

public readonly record struct EffectiveContainerRenderState(
    bool IsVisible,
    bool IsElevatedAboveApps,
    bool IsRolledUp,
    bool IsAdaptiveFadeIdleApplied,
    bool UseHighContrastPalette,
    bool MaskFileNames,
    bool MaskIconImages,
    bool MaskContainerTitles,
    bool SuppressTooltipsAndRedactUia)
{
    public bool IsAnyPrivacyMaskActive => MaskFileNames || MaskIconImages || MaskContainerTitles;
}

/// <summary>
/// Implements the 3-region orthogonal state machine and 8-level deterministic Precedence Matrix (Docs 05 §2).
/// </summary>
public sealed class DesktopStateMachine
{
    public WorkspaceLayerState LayerState { get; private set; } = WorkspaceLayerState.DesktopVisible;

    public bool IsPaused => LayerState is WorkspaceLayerState.PausedFromVisible or WorkspaceLayerState.PausedFromQuickHidden;
    public bool IsPeeking => LayerState is WorkspaceLayerState.PeekingOverVisible or WorkspaceLayerState.PeekingOverQuickHidden;
    public bool IsUnderlyingQuickHidden => LayerState is
        WorkspaceLayerState.QuickHidden or
        WorkspaceLayerState.PeekingOverQuickHidden or
        WorkspaceLayerState.PausedFromQuickHidden;

    public void SetQuickHide(bool hidden)
    {
        LayerState = LayerState switch
        {
            WorkspaceLayerState.DesktopVisible when hidden => WorkspaceLayerState.QuickHidden,
            WorkspaceLayerState.QuickHidden when !hidden => WorkspaceLayerState.DesktopVisible,
            WorkspaceLayerState.PeekingOverVisible when hidden => WorkspaceLayerState.PeekingOverQuickHidden,
            WorkspaceLayerState.PeekingOverQuickHidden when !hidden => WorkspaceLayerState.PeekingOverVisible,
            WorkspaceLayerState.PausedFromVisible when hidden => WorkspaceLayerState.PausedFromQuickHidden,
            WorkspaceLayerState.PausedFromQuickHidden when !hidden => WorkspaceLayerState.PausedFromVisible,
            _ => LayerState
        };
    }

    public void ToggleQuickHide() => SetQuickHide(!IsUnderlyingQuickHidden);

    public bool TriggerPeek()
    {
        if (IsPaused) return false;
        LayerState = LayerState switch
        {
            WorkspaceLayerState.DesktopVisible => WorkspaceLayerState.PeekingOverVisible,
            WorkspaceLayerState.QuickHidden => WorkspaceLayerState.PeekingOverQuickHidden,
            _ => LayerState
        };
        return IsPeeking;
    }

    public void DismissPeek()
    {
        LayerState = LayerState switch
        {
            WorkspaceLayerState.PeekingOverVisible => WorkspaceLayerState.DesktopVisible,
            WorkspaceLayerState.PeekingOverQuickHidden => WorkspaceLayerState.QuickHidden,
            _ => LayerState
        };
    }

    public void Pause()
    {
        LayerState = LayerState switch
        {
            WorkspaceLayerState.DesktopVisible or WorkspaceLayerState.PeekingOverVisible => WorkspaceLayerState.PausedFromVisible,
            WorkspaceLayerState.QuickHidden or WorkspaceLayerState.PeekingOverQuickHidden => WorkspaceLayerState.PausedFromQuickHidden,
            _ => LayerState
        };
    }

    public void Resume()
    {
        LayerState = LayerState switch
        {
            WorkspaceLayerState.PausedFromVisible => WorkspaceLayerState.DesktopVisible,
            WorkspaceLayerState.PausedFromQuickHidden => WorkspaceLayerState.QuickHidden,
            _ => LayerState
        };
    }

    /// <summary>
    /// Evaluates the exact 8-level Precedence Matrix (Docs 05 §2.1) for any container.
    /// </summary>
    public EffectiveContainerRenderState ResolveContainer(
        in ContainerRuntimeFlags flags,
        in EnvironmentRenderContext env)
    {
        // Priority 1: Paused Mode disables Unified Desktop Canvas overlays completely.
        if (IsPaused)
        {
            return new EffectiveContainerRenderState(
                IsVisible: false,
                IsElevatedAboveApps: false,
                IsRolledUp: flags.IsRolledUp,
                IsAdaptiveFadeIdleApplied: false,
                UseHighContrastPalette: env.IsWindowsHighContrast,
                MaskFileNames: false,
                MaskIconImages: false,
                MaskContainerTitles: false,
                SuppressTooltipsAndRedactUia: false);
        }

        // Priority 5 & 6: Peek vs. Quick-Hide visibility.
        bool isElevated = IsPeeking && flags.IsIncludedInPeek;
        bool isVisible = IsPeeking
            ? flags.IsIncludedInPeek
            : (!IsUnderlyingQuickHidden || flags.IsExcludedFromQuickHide);

        if (!isVisible)
        {
            return new EffectiveContainerRenderState(
                IsVisible: false,
                IsElevatedAboveApps: false,
                IsRolledUp: flags.IsRolledUp,
                IsAdaptiveFadeIdleApplied: false,
                UseHighContrastPalette: env.IsWindowsHighContrast,
                MaskFileNames: false,
                MaskIconImages: false,
                MaskContainerTitles: false,
                SuppressTooltipsAndRedactUia: false);
        }

        // Priority 2: High Contrast overrides Adaptive Fade idle state / visual translucency.
        bool useHighContrast = env.IsWindowsHighContrast;

        // Priority 3 & 4: Privacy Mode (Strict Lock > Auto-Privacy, safe-by-default on Peek).
        bool privacyApplies = EvaluatePrivacyMask(flags, env, isElevated);
        var policy = env.PrivacyPolicy;
        bool maskNames = privacyApplies && policy.MaskFileNames;
        bool maskIcons = privacyApplies && policy.MaskIconImages;
        bool maskTitles = privacyApplies && policy.MaskContainerTitles;

        // Priority 7 & 8: Roll-Up is orthogonal to AdaptiveFadeIdle; AdaptiveFadeIdle applies even when RolledUp
        // unless hovered, Peeking, or suppressed by High Contrast.
        bool adaptiveFadeIdle = !useHighContrast && env.IsAdaptiveFadeEnabled && !isElevated && flags.IsAdaptiveFadeIdle && !flags.IsHovered;

        return new EffectiveContainerRenderState(
            IsVisible: true,
            IsElevatedAboveApps: isElevated,
            IsRolledUp: flags.IsRolledUp,
            IsAdaptiveFadeIdleApplied: adaptiveFadeIdle,
            UseHighContrastPalette: useHighContrast,
            MaskFileNames: maskNames,
            MaskIconImages: maskIcons,
            MaskContainerTitles: maskTitles,
            SuppressTooltipsAndRedactUia: maskNames || maskIcons || maskTitles);
    }

    private static bool EvaluatePrivacyMask(
        in ContainerRuntimeFlags flags,
        in EnvironmentRenderContext env,
        bool isPeeking)
    {
        var policy = env.PrivacyPolicy;

        // Per-tab override takes precedence over container override if explicitly set.
        var effectiveOverride = flags.TabPrivacyOverride != PrivacyOverride.FollowGlobal
            ? flags.TabPrivacyOverride
            : flags.ContainerPrivacyOverride;

        if (effectiveOverride == PrivacyOverride.NeverMask)
            return false;

        if (effectiveOverride == PrivacyOverride.AlwaysMask)
        {
            // Strict Lock keeps AlwaysMask containers masked even on hover.
            if (policy.StrictLockActive)
                return true;
            return !(policy.RevealTrigger is RevealTrigger.MouseOverContainer or RevealTrigger.MouseOverItem && flags.IsHovered);
        }

        if (!policy.Enabled)
            return false;

        // Priority 3: Strict Lock stays masked across Desktop, Roll-Up, and Peek regardless of hover/focus.
        if (policy.StrictLockActive || policy.RevealTrigger == RevealTrigger.StrictLockOnly)
            return true;

        // Priority 4: Auto-Privacy + Peek is safe-by-default unless user explicitly opted in (FR-049).
        if (isPeeking)
        {
            if (policy.UnmaskDuringPeek)
                return false;
            if (policy.RevealTrigger is RevealTrigger.MouseOverContainer or RevealTrigger.MouseOverItem && flags.IsHovered)
                return false;
            return true;
        }

        return policy.RevealTrigger switch
        {
            RevealTrigger.DesktopActive => !env.IsDesktopFocused,
            RevealTrigger.MouseOverContainer or RevealTrigger.MouseOverItem => !flags.IsHovered,
            _ => true
        };
    }
}
