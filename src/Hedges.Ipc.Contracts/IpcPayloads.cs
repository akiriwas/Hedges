using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hedges.Ipc.Contracts;

public sealed record JsonRpcRequest(
    [property: JsonPropertyName("jsonrpc")] string JsonRpc,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("method")] string Method,
    [property: JsonPropertyName("params")] JsonElement? Params = null)
{
    public static JsonRpcRequest Create(string id, string method, JsonElement? parameters = null) =>
        new("2.0", id, method, parameters);
}

public sealed record JsonRpcError(
    [property: JsonPropertyName("code")] int Code,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("exitCode")] int ExitCode = CliExitCodes.RuntimeError);

public sealed record JsonRpcResponse(
    [property: JsonPropertyName("jsonrpc")] string JsonRpc,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("result")] JsonElement? Result = null,
    [property: JsonPropertyName("error")] JsonRpcError? Error = null)
{
    public static JsonRpcResponse Ok(string id, JsonElement? result = null) =>
        new("2.0", id, result, null);

    public static JsonRpcResponse Fail(string id, int code, string message, int exitCode = CliExitCodes.RuntimeError) =>
        new("2.0", id, null, new JsonRpcError(code, message, exitCode));
}

public sealed record PortalCreateParams(
    string Path,
    string? Monitor = null,
    int? X = null,
    int? Y = null,
    int? Width = null,
    int? Height = null,
    bool CreateDir = false);

public sealed record PortalCloseParams(
    Guid? Id = null,
    string? Path = null);

public sealed record PortalSummaryDto(
    Guid Id,
    string Title,
    string RootPath,
    string CurrentPath,
    string MonitorKey,
    int X,
    int Y,
    int Width,
    int Height);

public sealed record NamedTargetParams(string Name);

public sealed record NamedSummaryDto(Guid Id, string Name, bool IsActive);

public sealed record StateToggleParams(string Action); // "on" | "off" | "toggle"

public sealed record RulesRunParams(bool DryRun = false);

public sealed record RuleMovePreviewDto(string ItemName, string SourceLocation, string TargetHedgeName, string RuleName);

public sealed record RulesRunResultDto(bool DryRun, int MatchedCount, IReadOnlyList<RuleMovePreviewDto> Moves);

public sealed record StylePatchParams(
    int? CornerRadiusPx = null,
    float? Opacity = null,
    float? MaterialStrength = null,
    string? ThemeMode = null,
    string? Material = null);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(JsonRpcRequest))]
[JsonSerializable(typeof(JsonRpcResponse))]
[JsonSerializable(typeof(JsonRpcError))]
[JsonSerializable(typeof(PortalCreateParams))]
[JsonSerializable(typeof(PortalCloseParams))]
[JsonSerializable(typeof(PortalSummaryDto))]
[JsonSerializable(typeof(List<PortalSummaryDto>))]
[JsonSerializable(typeof(NamedTargetParams))]
[JsonSerializable(typeof(NamedSummaryDto))]
[JsonSerializable(typeof(List<NamedSummaryDto>))]
[JsonSerializable(typeof(StateToggleParams))]
[JsonSerializable(typeof(RulesRunParams))]
[JsonSerializable(typeof(RuleMovePreviewDto))]
[JsonSerializable(typeof(RulesRunResultDto))]
[JsonSerializable(typeof(StylePatchParams))]
public sealed partial class IpcJsonContext : JsonSerializerContext;
