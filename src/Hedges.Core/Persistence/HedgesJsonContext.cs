using System.Text.Json;
using System.Text.Json.Serialization;
using Hedges.Core.Domain;

namespace Hedges.Core.Persistence;

public sealed record PortableBundleManifest(
    int SchemaVersion,
    DateTimeOffset ExportedAtUtc,
    string HedgesVersion,
    List<string> ReferencedPortalPaths,
    List<string> BundledAssetFiles);

/// <summary>
/// NativeAOT-safe polymorphic Container converter supporting out-of-order $type properties
/// and forward-compatible UnknownContainerPlaceholder preservation (NFR-030, Arch 04 §1.2).
/// </summary>
public sealed class ContainerJsonConverter : JsonConverter<Container>
{
    public override Container Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var root = doc.RootElement;
        string discriminator = root.TryGetProperty("$type", out var typeProp) && typeProp.ValueKind == JsonValueKind.String
            ? typeProp.GetString() ?? "unknown"
            : "unknown";

        var inner = HedgesJsonContext.Default;
        return discriminator switch
        {
            "hedge" => root.Deserialize(inner.HedgeGroup) ?? throw new JsonException("Invalid HedgeGroup JSON."),
            "portal" => root.Deserialize(inner.FolderPortal) ?? throw new JsonException("Invalid FolderPortal JSON."),
            "tabStack" => root.Deserialize(inner.TabStack) ?? throw new JsonException("Invalid TabStack JSON."),
            _ => new UnknownContainerPlaceholder
            {
                Id = root.TryGetProperty("id", out var idProp) && idProp.TryGetGuid(out var g) ? g : Guid.NewGuid(),
                Title = root.TryGetProperty("title", out var tProp) ? tProp.GetString() ?? string.Empty : string.Empty,
                OriginalTypeDiscriminator = discriminator,
                RawPayload = root.Clone()
            }
        };
    }

    public override void Write(Utf8JsonWriter writer, Container value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value is UnknownContainerPlaceholder unknown && unknown.RawPayload.ValueKind == JsonValueKind.Object)
        {
            unknown.RawPayload.WriteTo(writer);
            return;
        }

        var inner = HedgesJsonContext.Default;
        JsonElement element = value switch
        {
            HedgeGroup h => JsonSerializer.SerializeToElement(h, inner.HedgeGroup),
            FolderPortal p => JsonSerializer.SerializeToElement(p, inner.FolderPortal),
            TabStack t => JsonSerializer.SerializeToElement(t, inner.TabStack),
            _ => throw new JsonException($"Unsupported container runtime type '{value.GetType().Name}'.")
        };

        writer.WriteStartObject();
        writer.WriteString("$type", value.TypeDiscriminator);
        foreach (var prop in element.EnumerateObject())
        {
            if (prop.NameEquals("$type") || prop.NameEquals("typeDiscriminator"))
                continue;
            prop.WriteTo(writer);
        }
        writer.WriteEndObject();
    }
}

public sealed class LeafContainerJsonConverter : JsonConverter<LeafContainer>
{
    private static readonly ContainerJsonConverter Inner = new();

    public override LeafContainer Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var container = Inner.Read(ref reader, typeof(Container), options);
        if (container is LeafContainer leaf)
            return leaf;
        throw new JsonException($"Expected LeafContainer inside TabEntry, but found '{container.TypeDiscriminator}'.");
    }

    public override void Write(Utf8JsonWriter writer, LeafContainer value, JsonSerializerOptions options) =>
        Inner.Write(writer, value, options);
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    AllowOutOfOrderMetadataProperties = true,
    WriteIndented = true,
    UseStringEnumConverter = true,
    Converters = [typeof(ContainerJsonConverter), typeof(LeafContainerJsonConverter)])]
[JsonSerializable(typeof(Workspace))]
[JsonSerializable(typeof(Layout))]
[JsonSerializable(typeof(StyleProfile))]
[JsonSerializable(typeof(LayoutSnapshot))]
[JsonSerializable(typeof(HedgeGroup))]
[JsonSerializable(typeof(FolderPortal))]
[JsonSerializable(typeof(TabStack))]
[JsonSerializable(typeof(TabEntry))]
[JsonSerializable(typeof(PortableBundleManifest))]
public sealed partial class HedgesJsonContext : JsonSerializerContext;
