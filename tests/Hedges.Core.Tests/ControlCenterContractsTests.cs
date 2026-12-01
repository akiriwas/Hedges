using System.Text.Json;
using Hedges.Ipc.Contracts;
using Xunit;

namespace Hedges.Core.Tests;

public sealed class ControlCenterContractsTests
{
    [Fact]
    public void ControlCenterSnapshotDto_RoundTripsUnderSourceGeneratedAotJson()
    {
        var dto = new ControlCenterSnapshotDto(
            IsPaused: false,
            IsQuickHidden: true,
            LaunchAtSignIn: true,
            IsPortableMode: false,
            OnboardingCompleted: true,
            ActiveLayoutName: "Default",
            ActivePageName: "Page 1",
            PageCount: 2,
            HedgeCount: 3,
            PortalCount: 1,
            Style: new ControlCenterStyleDto(
                Guid.NewGuid(), "Default", "Auto", "Mica", 0.8f, 12, 0.85f, "Rounded", true, false, false),
            Privacy: new PrivacyUpdateParams(true, false, true, true, true, false, "DesktopActive"),
            Hotkeys: new HotkeysUpdateParams("Ctrl+Alt+H", "Ctrl+Alt+Space", "Ctrl+Alt+P", "Ctrl+Shift+Space", "Ctrl+Alt+Left", "Ctrl+Alt+Right"),
            Layouts: [new NamedSummaryDto(Guid.NewGuid(), "Default", true)],
            Profiles: [new NamedSummaryDto(Guid.NewGuid(), "Default", true)],
            Portals: [new PortalSummaryDto(Guid.NewGuid(), "Downloads", @"C:\Users\Test\Downloads", @"C:\Users\Test\Downloads", "primary", 40, 40, 420, 300)],
            Rules: [new SortRuleSummaryDto(Guid.NewGuid(), "PDFs", 1, true, ".pdf", "Documents", true)],
            Snapshots: [new SnapshotSummaryDto("manual-1.json", "Before Test", "Manual", "2026-11-29 22:00")]);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(dto, IpcJsonContext.Default.ControlCenterSnapshotDto);
        var roundTripped = JsonSerializer.Deserialize(bytes, IpcJsonContext.Default.ControlCenterSnapshotDto);

        Assert.NotNull(roundTripped);
        Assert.Equal("Default", roundTripped.ActiveLayoutName);
        Assert.Equal(2, roundTripped.PageCount);
        Assert.Equal(12, roundTripped.Style.CornerRadiusPx);
        Assert.True(roundTripped.Style.HideCloudBadges);
        Assert.Single(roundTripped.Rules);
        Assert.Single(roundTripped.Snapshots);
    }

    [Fact]
    public void StylePatchAndOnboardingParams_RoundTripUnderAotJson()
    {
        var patch = new StylePatchParams(CornerRadiusPx: 18, Opacity: 0.72f, DefaultTabStyle: "Segmented", AdaptiveFadeEnabled: true);
        var req = JsonRpcRequest.Create("42", IpcMethods.PreviewStylePatch, JsonSerializer.SerializeToElement(patch, IpcJsonContext.Default.StylePatchParams));
        var wire = JsonSerializer.SerializeToUtf8Bytes(req, IpcJsonContext.Default.JsonRpcRequest);
        var parsedReq = JsonSerializer.Deserialize(wire, IpcJsonContext.Default.JsonRpcRequest);

        Assert.NotNull(parsedReq);
        var parsedPatch = parsedReq.Params?.Deserialize(IpcJsonContext.Default.StylePatchParams);
        Assert.NotNull(parsedPatch);
        Assert.Equal(18, parsedPatch.CornerRadiusPx);
        Assert.Equal("Segmented", parsedPatch.DefaultTabStyle);
        Assert.True(parsedPatch.AdaptiveFadeEnabled);

        var onboard = new OnboardingApplyParams("starter", true);
        var obJson = JsonSerializer.Serialize(onboard, IpcJsonContext.Default.OnboardingApplyParams);
        var parsedOb = JsonSerializer.Deserialize(obJson, IpcJsonContext.Default.OnboardingApplyParams);
        Assert.Equal("starter", parsedOb?.Preset);
        Assert.True(parsedOb?.LaunchAtSignIn);
    }
}
