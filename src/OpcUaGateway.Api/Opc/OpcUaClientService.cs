using System.Text.Json;
using Opc.Ua;
using Opc.Ua.Client;
using OpcUaGateway.Api.Models;

namespace OpcUaGateway.Api.Opc;

/// <summary>
/// Services OPC UA exposés par l'API : lecture, écriture, navigation, détails de nœud, appel de méthode.
/// Les identifiants de nœud acceptent la syntaxe standard ("ns=2;s=Machine.Temp", "i=2258")
/// ou la forme avec URI d'espace de noms ("nsu=http://exemple.com/UA/;s=Machine.Temp").
/// </summary>
public sealed class OpcUaClientService(OpcUaSessionManager sessions)
{
    public async Task<IReadOnlyList<NodeValueDto>> ReadValuesAsync(IReadOnlyList<string> nodeIds, CancellationToken ct)
    {
        var session = await sessions.GetSessionAsync(ct);
        var parsed = nodeIds.Select(id => ParseNodeId(session, id)).ToList();

        var toRead = new ReadValueIdCollection(parsed.Select(n => new ReadValueId { NodeId = n, AttributeId = Attributes.Value }));
        var response = await session.ReadAsync(null, 0, TimestampsToReturn.Both, toRead, ct);
        ClientBase.ValidateResponse(response.Results, toRead);

        return response.Results.Select((dv, i) => ToDto(nodeIds[i], dv, session.MessageContext)).ToList();
    }

    public async Task<IReadOnlyList<WriteResultDto>> WriteValuesAsync(IReadOnlyList<WriteItem> items, CancellationToken ct)
    {
        var session = await sessions.GetSessionAsync(ct);
        var nodeIds = items.Select(i => ParseNodeId(session, i.NodeId)).ToList();

        // 1. Lecture du type attendu (DataType + ValueRank) de chaque nœud.
        var typeRead = new ReadValueIdCollection();
        foreach (var n in nodeIds)
        {
            typeRead.Add(new ReadValueId { NodeId = n, AttributeId = Attributes.DataType });
            typeRead.Add(new ReadValueId { NodeId = n, AttributeId = Attributes.ValueRank });
        }
        var typeResponse = await session.ReadAsync(null, 0, TimestampsToReturn.Neither, typeRead, ct);
        ClientBase.ValidateResponse(typeResponse.Results, typeRead);

        // 2. Conversion JSON -> Variant typé.
        var results = new WriteResultDto?[items.Count];
        var toWrite = new WriteValueCollection();
        var indexMap = new List<int>();
        for (var i = 0; i < items.Count; i++)
        {
            var dataTypeDv = typeResponse.Results[2 * i];
            var valueRankDv = typeResponse.Results[2 * i + 1];
            if (StatusCode.IsBad(dataTypeDv.StatusCode))
            {
                results[i] = new WriteResultDto(items[i].NodeId, StatusCodeName(dataTypeDv.StatusCode), false, "Impossible de lire le type du nœud.");
                continue;
            }

            try
            {
                var dataTypeId = (NodeId)dataTypeDv.Value;
                var builtIn = await TypeInfo.GetBuiltInTypeAsync(dataTypeId, session.TypeTree, ct);
                var valueRank = valueRankDv.Value is int vr ? vr : ValueRanks.Scalar;
                var variant = VariantJson.FromJson(items[i].Value, builtIn, valueRank);

                toWrite.Add(new WriteValue
                {
                    NodeId = nodeIds[i],
                    AttributeId = Attributes.Value,
                    Value = new DataValue(variant),
                });
                indexMap.Add(i);
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidCastException or OverflowException or ServiceResultException)
            {
                results[i] = new WriteResultDto(items[i].NodeId, StatusCodeName(StatusCodes.BadTypeMismatch), false, ex.Message);
            }
        }

        // 3. Écriture groupée.
        if (toWrite.Count > 0)
        {
            var writeResponse = await session.WriteAsync(null, toWrite, ct);
            ClientBase.ValidateResponse(writeResponse.Results, toWrite);
            for (var k = 0; k < writeResponse.Results.Count; k++)
            {
                var i = indexMap[k];
                var sc = writeResponse.Results[k];
                results[i] = new WriteResultDto(items[i].NodeId, StatusCodeName(sc), StatusCode.IsGood(sc));
            }
        }

        return results.Select(r => r!).ToList();
    }

    public async Task<BrowseResultDto> BrowseAsync(string nodeId, bool includeAllReferences, CancellationToken ct)
    {
        var session = await sessions.GetSessionAsync(ct);
        var startNode = ParseNodeId(session, nodeId);

        var toBrowse = new BrowseDescriptionCollection
        {
            new BrowseDescription
            {
                NodeId = startNode,
                BrowseDirection = BrowseDirection.Forward,
                ReferenceTypeId = includeAllReferences ? ReferenceTypeIds.References : ReferenceTypeIds.HierarchicalReferences,
                IncludeSubtypes = true,
                NodeClassMask = 0,
                ResultMask = (uint)BrowseResultMask.All,
            },
        };

        var response = await session.BrowseAsync(null, null, 0, toBrowse, ct);
        ClientBase.ValidateResponse(response.Results, toBrowse);

        var result = response.Results[0];
        if (StatusCode.IsBad(result.StatusCode))
        {
            throw new ServiceResultException(result.StatusCode);
        }

        var references = new List<ReferenceDescription>(result.References);
        var continuationPoint = result.ContinuationPoint;
        while (continuationPoint is { Length: > 0 })
        {
            var next = await session.BrowseNextAsync(null, false, new ByteStringCollection { continuationPoint }, ct);
            var nextResult = next.Results[0];
            if (StatusCode.IsBad(nextResult.StatusCode))
            {
                break;
            }
            references.AddRange(nextResult.References);
            continuationPoint = nextResult.ContinuationPoint;
        }

        var dtos = new List<ReferenceDto>(references.Count);
        foreach (var r in references)
        {
            dtos.Add(new ReferenceDto(
                FormatNodeId(r.NodeId),
                r.BrowseName?.ToString() ?? string.Empty,
                r.DisplayName?.Text ?? string.Empty,
                r.NodeClass.ToString(),
                r.TypeDefinition is null || r.TypeDefinition.IsNull ? null : FormatNodeId(r.TypeDefinition),
                await TypeNameAsync(session, r.ReferenceTypeId, ct),
                r.IsForward));
        }

        return new BrowseResultDto(nodeId, dtos);
    }

    public async Task<NodeDetailsDto> GetNodeDetailsAsync(string nodeId, CancellationToken ct)
    {
        var session = await sessions.GetSessionAsync(ct);
        var id = ParseNodeId(session, nodeId);

        uint[] attributes =
        [
            Attributes.NodeClass, Attributes.BrowseName, Attributes.DisplayName, Attributes.Description,
            Attributes.DataType, Attributes.ValueRank, Attributes.UserAccessLevel, Attributes.Value,
        ];
        var toRead = new ReadValueIdCollection(attributes.Select(a => new ReadValueId { NodeId = id, AttributeId = a }));
        var response = await session.ReadAsync(null, 0, TimestampsToReturn.Both, toRead, ct);
        ClientBase.ValidateResponse(response.Results, toRead);
        var r = response.Results;

        if (StatusCode.IsBad(r[0].StatusCode))
        {
            throw new ServiceResultException(r[0].StatusCode);
        }

        T? Get<T>(int i) => StatusCode.IsGood(r[i].StatusCode) && r[i].Value is T t ? t : default;

        var nodeClass = (NodeClass)Get<int>(0);
        var dataType = Get<NodeId>(4);
        var hasValue = nodeClass is NodeClass.Variable or NodeClass.VariableType;

        return new NodeDetailsDto(
            nodeId,
            nodeClass.ToString(),
            Get<QualifiedName>(1)?.ToString() ?? string.Empty,
            Get<LocalizedText>(2)?.Text ?? string.Empty,
            Get<LocalizedText>(3)?.Text,
            dataType is null ? null : await TypeNameAsync(session, dataType, ct),
            hasValue ? Get<int>(5) : null,
            hasValue ? FormatAccessLevel(Get<byte>(6)) : null,
            hasValue ? ToDto(nodeId, r[7], session.MessageContext) : null);
    }

    public async Task<CallResultDto> CallMethodAsync(MethodCallRequest request, CancellationToken ct)
    {
        var session = await sessions.GetSessionAsync(ct);
        var objectId = ParseNodeId(session, request.ObjectId);
        var methodId = ParseNodeId(session, request.MethodId);
        var jsonArgs = request.InputArguments ?? [];

        // Lecture de la propriété InputArguments de la méthode pour typer les arguments.
        var definitions = await ReadMethodArgumentsAsync(session, methodId, ct);
        if (definitions.Count != jsonArgs.Count)
        {
            throw new ArgumentException($"La méthode attend {definitions.Count} argument(s), {jsonArgs.Count} fourni(s).");
        }

        var inputs = new VariantCollection();
        for (var i = 0; i < definitions.Count; i++)
        {
            var builtIn = await TypeInfo.GetBuiltInTypeAsync(definitions[i].DataType, session.TypeTree, ct);
            inputs.Add(VariantJson.FromJson(jsonArgs[i], builtIn, definitions[i].ValueRank));
        }

        var toCall = new CallMethodRequestCollection
        {
            new CallMethodRequest { ObjectId = objectId, MethodId = methodId, InputArguments = inputs },
        };
        var response = await session.CallAsync(null, toCall, ct);
        ClientBase.ValidateResponse(response.Results, toCall);
        var result = response.Results[0];

        return new CallResultDto(
            StatusCodeName(result.StatusCode),
            StatusCode.IsGood(result.StatusCode),
            result.OutputArguments.Select(v => VariantJson.ToJson(v, session.MessageContext)).ToList());
    }

    private static async Task<IReadOnlyList<Argument>> ReadMethodArgumentsAsync(ISession session, NodeId methodId, CancellationToken ct)
    {
        var browsePaths = new BrowsePathCollection
        {
            new BrowsePath
            {
                StartingNode = methodId,
                RelativePath = new RelativePath(new QualifiedName(BrowseNames.InputArguments)),
            },
        };
        var translate = await session.TranslateBrowsePathsToNodeIdsAsync(null, browsePaths, ct);
        var target = translate.Results.FirstOrDefault();
        if (target is null || StatusCode.IsBad(target.StatusCode) || target.Targets.Count == 0)
        {
            return []; // Méthode sans argument d'entrée.
        }

        var propertyId = ExpandedNodeId.ToNodeId(target.Targets[0].TargetId, session.NamespaceUris);
        var dv = await session.ReadValueAsync(propertyId, ct);
        return dv.Value is ExtensionObject[] arr
            ? arr.Select(e => e.Body).OfType<Argument>().ToList()
            : [];
    }

    // ---------- Helpers ----------

    public static NodeId ParseNodeId(ISession session, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("NodeId vide.");
        }

        try
        {
            if (text.StartsWith("nsu=", StringComparison.Ordinal))
            {
                var expanded = ExpandedNodeId.Parse(text);
                return ExpandedNodeId.ToNodeId(expanded, session.NamespaceUris)
                    ?? throw new ArgumentException($"Espace de noms inconnu du serveur : {expanded.NamespaceUri}");
            }
            return NodeId.Parse(text);
        }
        catch (Exception ex) when (ex is ServiceResultException or ArgumentException or FormatException)
        {
            throw new ArgumentException($"NodeId invalide '{text}'. Formats acceptés : 'ns=2;s=Nom', 'i=2258', 'nsu=<uri>;s=Nom'.", ex);
        }
    }

    internal static NodeValueDto ToDto(string nodeId, DataValue dv, IServiceMessageContext context) => new(
        nodeId,
        StatusCode.IsBad(dv.StatusCode) ? null : VariantJson.ToJson(dv.WrappedValue, context),
        dv.WrappedValue.TypeInfo?.ToString(),
        StatusCodeName(dv.StatusCode),
        StatusCode.IsGood(dv.StatusCode),
        dv.SourceTimestamp == DateTime.MinValue ? null : dv.SourceTimestamp,
        dv.ServerTimestamp == DateTime.MinValue ? null : dv.ServerTimestamp);

    internal static string StatusCodeName(StatusCode sc) => StatusCodes.GetBrowseName(sc.CodeBits) ?? sc.ToString();

    private static string FormatNodeId(ExpandedNodeId id) => id.ToString();

    /// <summary>Nom lisible d'un nœud de type (ReferenceType, DataType), mis en cache par le SDK.</summary>
    private static async Task<string> TypeNameAsync(ISession session, NodeId typeId, CancellationToken ct)
    {
        try
        {
            var name = await session.NodeCache.GetDisplayTextAsync(typeId, ct);
            return string.IsNullOrEmpty(name) ? typeId.ToString() : name;
        }
        catch (ServiceResultException)
        {
            return typeId.ToString();
        }
    }

    private static string FormatAccessLevel(byte level)
    {
        var parts = new List<string>();
        if ((level & AccessLevels.CurrentRead) != 0) parts.Add("Read");
        if ((level & AccessLevels.CurrentWrite) != 0) parts.Add("Write");
        if ((level & AccessLevels.HistoryRead) != 0) parts.Add("HistoryRead");
        return parts.Count == 0 ? "None" : string.Join(", ", parts);
    }
}
