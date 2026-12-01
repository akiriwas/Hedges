using Hedges.Core.Domain;
using Hedges.Core.StateMachine;
using Xunit;

namespace Hedges.Core.Tests;

public sealed class DesktopStateMachineTests
{
    [Fact]
    public void PeekOverQuickHidden_DismissesBackToQuickHiddenWithoutUnToggling()
    {
        var sm = new DesktopStateMachine();
        sm.SetQuickHide(true);
        Assert.Equal(WorkspaceLayerState.QuickHidden, sm.LayerState);

        Assert.True(sm.TriggerPeek());
        Assert.Equal(WorkspaceLayerState.PeekingOverQuickHidden, sm.LayerState);

        sm.DismissPeek();
        Assert.Equal(WorkspaceLayerState.QuickHidden, sm.LayerState);
        Assert.True(sm.IsUnderlyingQuickHidden);
    }

    [Fact]
    public void PauseAndResume_PreservesUnderlyingQuickHiddenState()
    {
        var sm = new DesktopStateMachine();
        sm.SetQuickHide(true);
        sm.Pause();
        Assert.Equal(WorkspaceLayerState.PausedFromQuickHidden, sm.LayerState);
        Assert.False(sm.TriggerPeek());

        sm.Resume();
        Assert.Equal(WorkspaceLayerState.QuickHidden, sm.LayerState);
    }

    [Fact]
    public void RolledUp_PreservesOrthogonalAdaptiveFadeIdleState()
    {
        var sm = new DesktopStateMachine();
        var env = new EnvironmentRenderContext(
            IsWindowsHighContrast: false,
            IsDesktopFocused: false,
            IsAdaptiveFadeEnabled: true,
            PrivacyPolicy: new PrivacyPolicy { Enabled = false });

        var flags = new ContainerRuntimeFlags(
            IsRolledUp: true,
            IsAdaptiveFadeIdle: true,
            IsHovered: false,
            IsExcludedFromQuickHide: false,
            IsIncludedInPeek: true,
            ContainerPrivacyOverride: PrivacyOverride.FollowGlobal);

        var state = sm.ResolveContainer(flags, env);
        Assert.True(state.IsVisible);
        Assert.True(state.IsRolledUp);
        Assert.True(state.IsAdaptiveFadeIdleApplied);

        // Hover wakes Adaptive Fade while remaining rolled up until dwell/click expands it.
        var hovered = sm.ResolveContainer(flags with { IsHovered = true }, env);
        Assert.True(hovered.IsRolledUp);
        Assert.False(hovered.IsAdaptiveFadeIdleApplied);
    }

    [Fact]
    public void AutoPrivacy_IsSafeByDefaultDuringPeekUnlessUserOptedIn()
    {
        var sm = new DesktopStateMachine();
        sm.TriggerPeek();

        var baseFlags = new ContainerRuntimeFlags(
            IsRolledUp: false,
            IsAdaptiveFadeIdle: false,
            IsHovered: false,
            IsExcludedFromQuickHide: false,
            IsIncludedInPeek: true,
            ContainerPrivacyOverride: PrivacyOverride.FollowGlobal);

        var safeEnv = new EnvironmentRenderContext(
            IsWindowsHighContrast: false,
            IsDesktopFocused: false,
            IsAdaptiveFadeEnabled: false,
            PrivacyPolicy: new PrivacyPolicy
            {
                Enabled = true,
                RevealTrigger = RevealTrigger.DesktopActive,
                UnmaskDuringPeek = false
            });

        var safeState = sm.ResolveContainer(baseFlags, safeEnv);
        Assert.True(safeState.IsElevatedAboveApps);
        Assert.True(safeState.IsAnyPrivacyMaskActive);
        Assert.True(safeState.SuppressTooltipsAndRedactUia);

        var optInEnv = safeEnv with
        {
            PrivacyPolicy = new PrivacyPolicy
            {
                Enabled = true,
                RevealTrigger = RevealTrigger.DesktopActive,
                UnmaskDuringPeek = true
            }
        };
        var optInState = sm.ResolveContainer(baseFlags, optInEnv);
        Assert.False(optInState.IsAnyPrivacyMaskActive);
    }

    [Fact]
    public void StrictPrivacyLock_OverridesHoverAndPeekAndTabOverridesWork()
    {
        var sm = new DesktopStateMachine();
        sm.TriggerPeek();

        var env = new EnvironmentRenderContext(
            IsWindowsHighContrast: false,
            IsDesktopFocused: true,
            IsAdaptiveFadeEnabled: true,
            PrivacyPolicy: new PrivacyPolicy
            {
                Enabled = true,
                StrictLockActive = true,
                UnmaskDuringPeek = true
            });

        var hoveredFlags = new ContainerRuntimeFlags(
            IsRolledUp: false,
            IsAdaptiveFadeIdle: false,
            IsHovered: true,
            IsExcludedFromQuickHide: false,
            IsIncludedInPeek: true,
            ContainerPrivacyOverride: PrivacyOverride.FollowGlobal);

        var strict = sm.ResolveContainer(hoveredFlags, env);
        Assert.True(strict.MaskFileNames);
        Assert.True(strict.MaskIconImages);
        Assert.True(strict.MaskContainerTitles);

        // Per-tab NeverMask override (FR-047) still permits explicit public tab.
        var publicTab = sm.ResolveContainer(hoveredFlags with { TabPrivacyOverride = PrivacyOverride.NeverMask }, env);
        Assert.False(publicTab.IsAnyPrivacyMaskActive);
    }

    [Fact]
    public void HighContrast_OverridesAdaptiveFadeIdleAndPausedHidesAll()
    {
        var sm = new DesktopStateMachine();
        var env = new EnvironmentRenderContext(
            IsWindowsHighContrast: true,
            IsDesktopFocused: true,
            IsAdaptiveFadeEnabled: true,
            PrivacyPolicy: new PrivacyPolicy { Enabled = false });

        var flags = new ContainerRuntimeFlags(false, true, false, false, true, PrivacyOverride.FollowGlobal);

        var hc = sm.ResolveContainer(flags, env);
        Assert.True(hc.UseHighContrastPalette);
        Assert.False(hc.IsAdaptiveFadeIdleApplied);

        sm.Pause();
        var paused = sm.ResolveContainer(flags, env);
        Assert.False(paused.IsVisible);
    }
}
