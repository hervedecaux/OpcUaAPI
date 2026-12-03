using System.Text.Json;

namespace OpcUaGateway.Api.Models;

/// <summary>Valeur lue sur un nœud OPC UA.</summary>
public sealed record NodeValueDto(
    string NodeId,
    JsonElement? Value,
    string? DataType,
    string StatusCode,
    bool IsGood,
    DateTime? SourceTimestamp,
    DateTime? ServerTimestamp);

public sealed record ReadValuesRequest(IReadOnlyList<string> NodeIds);

public sealed record WriteItem(string NodeId, JsonElement Value);

public sealed record WriteValuesRequest(IReadOnlyList<WriteItem> Items);

public sealed record WriteResultDto(string NodeId, string StatusCode, bool IsGood, string? Error = null);

public sealed record ReferenceDto(
    string NodeId,
    string BrowseName,
    string DisplayName,
    string NodeClass,
    string? TypeDefinition,
    string ReferenceType,
    bool IsForward);

public sealed record BrowseResultDto(string NodeId, IReadOnlyList<ReferenceDto> References);

public sealed record NodeDetailsDto(
    string NodeId,
    string NodeClass,
    string BrowseName,
    string DisplayName,
    string? Description,
    string? DataType,
    int? ValueRank,
    string? AccessLevel,
    NodeValueDto? Value);

public sealed record MethodCallRequest(string ObjectId, string MethodId, IReadOnlyList<JsonElement>? InputArguments);

public sealed record CallResultDto(string StatusCode, bool IsGood, IReadOnlyList<JsonElement?> OutputArguments);

public sealed record ServerStatusDto(
    string EndpointUrl,
    bool Connected,
    bool Reconnecting,
    string? SecurityMode,
    string? SecurityPolicy,
    string? ServerState,
    DateTime? ServerCurrentTime,
    string? ProductName,
    string? SoftwareVersion,
    IReadOnlyList<string> NamespaceUris);

/// <summary>Notification envoyée sur le flux temps réel (Server-Sent Events).</summary>
public sealed record DataChangeDto(string NodeId, JsonElement? Value, string StatusCode, bool IsGood, DateTime? SourceTimestamp);
