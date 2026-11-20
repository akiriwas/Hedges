using System.Text.Json;
using Hedges.Ipc.Contracts;
using Xunit;

namespace Hedges.Core.Tests;

public sealed class CliCommandParserTests
{
    [Fact]
    public void PortalCreate_SupportsNegativeDipCoordinatesAndLaunchFlag()
    {
        var result = CliCommandParser.Parse([
            "portal", "create",
            "--path", @"D:\Work\ClientX",
            "--monitor", "primary",
            "--x=-1920",
            "--y=-120",
            "--width", "420",
            "--height", "320",
            "--create-dir",
            "--launch"
        ]);

        Assert.True(result.IsSuccess);
        Assert.Equal(CliExitCodes.Success, result.ExitCode);
        Assert.Equal(IpcMethods.PortalCreate, result.Command!.IpcMethod);
        Assert.True(result.Command.LaunchHostIfStopped);
        Assert.Equal(@"D:\Work\ClientX", result.Command.PortalCreate!.Path);
        Assert.Equal(-1920, result.Command.PortalCreate.X);
        Assert.Equal(-120, result.Command.PortalCreate.Y);
        Assert.Equal(420, result.Command.PortalCreate.Width);
        Assert.Equal(320, result.Command.PortalCreate.Height);
        Assert.True(result.Command.PortalCreate.CreateDir);
    }

    [Fact]
    public void PortalCreate_RejectsTooSmallBoundsPerFR003()
    {
        var result = CliCommandParser.Parse(["portal", "create", "--path", @"C:\Temp", "--width", "100"]);
        Assert.False(result.IsSuccess);
        Assert.Equal(CliExitCodes.InvalidArguments, result.ExitCode);
    }

    [Fact]
    public void PortalClose_RequiresExactlyOneOfIdOrPath()
    {
        var both = CliCommandParser.Parse(["portal", "close", "--id", Guid.NewGuid().ToString(), "--path", @"C:\Temp"]);
        var neither = CliCommandParser.Parse(["portal", "close"]);
        var valid = CliCommandParser.Parse(["portal", "close", "--path", @"C:\Temp"]);

        Assert.False(both.IsSuccess);
        Assert.False(neither.IsSuccess);
        Assert.True(valid.IsSuccess);
        Assert.Equal(@"C:\Temp", valid.Command!.PortalClose!.Path);
    }

    [Theory]
    [InlineData("layout", "apply", "Work Mode", IpcMethods.LayoutApply)]
    [InlineData("profile", "apply", "Nordic Frost", IpcMethods.ProfileApply)]
    public void NamedApply_ParsesCorrectly(string group, string sub, string name, string expectedMethod)
    {
        var result = CliCommandParser.Parse([group, sub, name]);
        Assert.True(result.IsSuccess);
        Assert.Equal(expectedMethod, result.Command!.IpcMethod);
        Assert.Equal(name, result.Command.NamedTarget!.Name);
    }

    [Fact]
    public void ListAndRulesDryRun_SupportJsonFlag()
    {
        var list = CliCommandParser.Parse(["portal", "list", "--json"]);
        var rules = CliCommandParser.Parse(["rules", "run", "--dry-run", "--json"]);

        Assert.True(list.IsSuccess);
        Assert.True(list.Command!.JsonOutput);
        Assert.Equal(IpcMethods.PortalList, list.Command.IpcMethod);

        Assert.True(rules.IsSuccess);
        Assert.True(rules.Command!.JsonOutput);
        Assert.True(rules.Command.RulesRun!.DryRun);
    }

    [Fact]
    public void StateTogglesAndPeek_ValidateActions()
    {
        Assert.True(CliCommandParser.Parse(["privacy", "on"]).IsSuccess);
        Assert.True(CliCommandParser.Parse(["quickhide", "toggle"]).IsSuccess);
        Assert.True(CliCommandParser.Parse(["peek"]).IsSuccess);
        Assert.Equal(CliExitCodes.InvalidArguments, CliCommandParser.Parse(["privacy", "maybe"]).ExitCode);
    }

    [Fact]
    public void IpcJsonContext_RoundTripsRequestAndResponseUnderAot()
    {
        var paramElem = JsonSerializer.SerializeToElement(
            new PortalCreateParams(@"D:\Projects", "primary", -1920, 80, 400, 300, true),
            IpcJsonContext.Default.PortalCreateParams);
        var req = JsonRpcRequest.Create("req-1", IpcMethods.PortalCreate, paramElem);

        var json = JsonSerializer.Serialize(req, IpcJsonContext.Default.JsonRpcRequest);
        var back = JsonSerializer.Deserialize(json, IpcJsonContext.Default.JsonRpcRequest);

        Assert.NotNull(back);
        Assert.Equal(IpcMethods.PortalCreate, back!.Method);
        var parsedParams = back.Params!.Value.Deserialize(IpcJsonContext.Default.PortalCreateParams);
        Assert.Equal(-1920, parsedParams!.X);
    }
}
