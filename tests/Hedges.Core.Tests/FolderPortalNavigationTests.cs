using Hedges.Core.Domain;
using Hedges.Core.Search;
using Xunit;

namespace Hedges.Core.Tests;

public sealed class FolderPortalNavigationTests
{
    [Fact]
    public void FolderPortal_InPlaceNavigationBackForwardAndHomeWorkCleanly()
    {
        var portal = new FolderPortal
        {
            Title = "Projects",
            RootPath = @"D:\Projects"
        };

        Assert.Equal(@"D:\Projects", portal.EffectivePath);
        Assert.Empty(portal.NavBackStack);

        portal.NavigateTo(@"D:\Projects\Hedges");
        portal.NavigateTo(@"D:\Projects\Hedges\docs");
        Assert.Equal(@"D:\Projects\Hedges\docs", portal.EffectivePath);
        Assert.Equal(2, portal.NavBackStack.Count);

        Assert.True(portal.NavigateBack());
        Assert.Equal(@"D:\Projects\Hedges", portal.EffectivePath);
        Assert.Single(portal.NavForwardStack);

        Assert.True(portal.NavigateForward());
        Assert.Equal(@"D:\Projects\Hedges\docs", portal.EffectivePath);

        // FR-029: Home button returns immediately to RootPath.
        portal.ReturnHome();
        Assert.Equal(@"D:\Projects", portal.EffectivePath);
        Assert.Empty(portal.NavForwardStack);
    }

    [Fact]
    public void FolderPortal_LiveFilterWorksWithExtensionAndSubstring()
    {
        var portal = new FolderPortal
        {
            Title = "Downloads",
            RootPath = @"C:\Users\Test\Downloads",
            LiveFilterQuery = "setup .msi"
        };

        var parsed = QuickSearchEngine.ParseFilterQuery(portal.LiveFilterQuery.AsSpan());
        Assert.True(QuickSearchEngine.MatchesPortalFilter("Hedges-setup-x64.msi", ".msi", parsed));
        Assert.False(QuickSearchEngine.MatchesPortalFilter("Hedges-setup-x64.zip", ".zip", parsed));
    }
}
