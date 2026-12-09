using System.Text.Json;

namespace OpcUaGateway.Contracts;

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

/// <summary>Nœud trouvé lors d'un browse.</summary>
public sealed record ReferenceDto(
    string NodeId,
    string BrowseName,
    string DisplayName,
    string NodeClass,
    string? TypeDefinition,
    string ReferenceType,
    bool IsForward,
    bool HasChildren,
    string? DataType = null,
    int? ValueRank = null,
    string? AccessLevel = null)
{
    /// <summary>Enfants (browse en arbre uniquement ; null si le nœud n'a pas été développé).</summary>
    public IReadOnlyList<ReferenceDto>? Children { get; init; }
}

public sealed record BrowseResultDto(string NodeId, IReadOnlyList<ReferenceDto> References);

/// <summary>Résultat d'un browse en arbre.</summary>
public sealed record BrowseTreeDto(string NodeId, int Depth, int NodeCount, bool Truncated, IReadOnlyList<ReferenceDto> Children);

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

/// <summary>Changement de valeur d'un nœud : événement SSE "datachange" et message SignalR "DataChange" (même format).</summary>
public sealed record DataChangeDto(string NodeId, JsonElement? Value, string StatusCode, bool IsGood, DateTime? SourceTimestamp);

/// <summary>Variable trouvée par l'exploration (équivalent d'une ligne de la feuille Nodes_Disponibles du script Python).</summary>
public sealed record VariableInfoDto(
    string NodeId,
    string Name,
    string Path,
    string DataType,
    string ExcelType,
    string Access);

public sealed record VariableExplorationDto(
    string StartNodeId,
    int VariableCount,
    bool Truncated,
    IReadOnlyList<VariableInfoDto> Variables);
