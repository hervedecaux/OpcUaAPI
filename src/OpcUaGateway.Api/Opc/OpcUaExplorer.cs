using Opc.Ua;
using Opc.Ua.Client;
using OpcUaGateway.Api.Models;

namespace OpcUaGateway.Api.Opc;

/// <summary>
/// Exploration de l'espace d'adressage qui reproduit le script opcua_browse.py (xlwings) :
/// - parcours récursif depuis Objects (ou un nœud de départ), profondeur max 12, 3000 variables max ;
/// - seuls les Object et Variable sont retenus et parcourus ; les NodeId non textuels (i=..., données
///   standard OPC UA) sont ignorés, ainsi que les nœuds dont le nom commence par "_" (ex. _System)
///   ou contient "generic modbus" (insensible à la casse, "_" équivaut à un espace), avec leur sous-arborescence ;
/// - un NodeId déjà vu n'est traité qu'une fois ;
/// - accès : lecture d'après AccessLevel, écriture d'après AccessLevel restreint par UserAccessLevel
///   (cas Kepware "Client Access = Read Only").
/// Différence d'implémentation : les nœuds d'un même niveau sont parcourus et lus en requêtes groupées
/// (beaucoup moins d'allers-retours), puis la liste est remise dans l'ordre d'un parcours en profondeur.
/// </summary>
public sealed class OpcUaExplorer(OpcUaSessionManager sessions)
{
    public const int DefaultMaxDepth = 12;
    public const int DefaultMaxVariables = 3000;

    private static readonly string[] IgnoredPrefixes = ["_"];
    private static readonly string[] IgnoredKeywords = ["generic modbus"];

    private static readonly Dictionary<string, string> ExcelTypes = new()
    {
        ["Float"] = "Float", ["Double"] = "Float",
        ["SByte"] = "Int", ["Byte"] = "Int", ["Int16"] = "Int", ["UInt16"] = "Int",
        ["Int32"] = "Int", ["UInt32"] = "Int", ["Int64"] = "Int", ["UInt64"] = "Int",
        ["Boolean"] = "Bool",
        ["String"] = "String",
    };

    private sealed class Item(string nodeIdText, NodeId nodeId, string name, string path, NodeClass nodeClass)
    {
        public string NodeIdText { get; } = nodeIdText;
        public NodeId NodeId { get; } = nodeId;
        public string Name { get; } = name;
        public string Path { get; } = path;
        public NodeClass NodeClass { get; } = nodeClass;
        public List<Item> Children { get; } = [];
        public VariableInfoDto? Variable { get; set; }
    }

    public async Task<VariableExplorationDto> ExploreVariablesAsync(string? startNodeId, int maxDepth, int maxVariables, CancellationToken ct)
    {
        var session = await sessions.GetSessionAsync(ct);
        maxDepth = Math.Clamp(maxDepth, 0, 50);
        maxVariables = Math.Clamp(maxVariables, 1, 100_000);

        var startId = string.IsNullOrWhiteSpace(startNodeId) ? ObjectIds.ObjectsFolder : OpcUaClientService.ParseNodeId(session, startNodeId);
        var startPath = string.IsNullOrWhiteSpace(startNodeId) ? "Objects" : startNodeId;
        var root = new Item(startId.ToString(), startId, startPath, startPath, NodeClass.Object);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var variableCount = 0;
        var truncated = false;
        var level = new List<Item> { root };

        // Profondeur 0 = enfants du nœud de départ, comme dans le script (arrêt quand profondeur > maxDepth).
        for (var depth = 0; depth <= maxDepth && level.Count > 0; depth++)
        {
            if (variableCount >= maxVariables)
            {
                truncated = true;
                break;
            }

            var browse = await BrowseChildrenAsync(session, level.Select(i => i.NodeId).ToList(), ct);
            var next = new List<Item>();
            var newVariables = new List<Item>();

            for (var p = 0; p < level.Count; p++)
            {
                var parent = level[p];
                foreach (var desc in browse[p])
                {
                    var nodeIdText = desc.NodeId.ToString();
                    if (!seen.Add(nodeIdText))
                    {
                        continue; // Évite les boucles (références circulaires).
                    }

                    var name = desc.BrowseName?.Name ?? string.Empty;
                    if (ShouldIgnore(name) || desc.NodeId.IdType != IdType.String)
                    {
                        continue; // Nœud et sous-arborescence ignorés.
                    }
                    if (desc.NodeClass is not (NodeClass.Object or NodeClass.Variable))
                    {
                        continue; // Méthodes, types, etc.
                    }

                    var nodeId = ExpandedNodeId.ToNodeId(desc.NodeId, session.NamespaceUris);
                    if (nodeId is null)
                    {
                        continue; // Nœud d'un autre serveur.
                    }

                    var item = new Item(nodeIdText, nodeId, name, $"{parent.Path}/{name}", desc.NodeClass);
                    parent.Children.Add(item);
                    next.Add(item);
                    if (item.NodeClass == NodeClass.Variable)
                    {
                        newVariables.Add(item);
                    }
                }
            }

            if (variableCount + newVariables.Count > maxVariables)
            {
                truncated = true;
            }
            await DescribeVariablesAsync(session, newVariables, ct);
            variableCount += newVariables.Count;
            level = next;
        }

        if (level.Count > 0 && !truncated && variableCount < maxVariables)
        {
            // Profondeur max atteinte : des nœuds plus profonds peuvent exister.
            truncated = level.Any(i => i.NodeClass == NodeClass.Object);
        }

        // Ordre d'un parcours en profondeur, limité à maxVariables.
        var variables = new List<VariableInfoDto>(Math.Min(variableCount, maxVariables));
        void Walk(Item item)
        {
            foreach (var child in item.Children)
            {
                if (variables.Count >= maxVariables)
                {
                    return;
                }
                if (child.Variable is not null)
                {
                    variables.Add(child.Variable);
                }
                Walk(child);
            }
        }
        Walk(root);

        return new VariableExplorationDto(startNodeId ?? "i=85", variables.Count, truncated, variables);
    }

    private static bool ShouldIgnore(string name)
    {
        if (IgnoredPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)))
        {
            return true;
        }
        var normalized = name.ToLowerInvariant().Replace('_', ' ');
        return IgnoredKeywords.Any(k => normalized.Contains(k, StringComparison.Ordinal));
    }

    /// <summary>Browse groupé (paquets de 500) des références hiérarchiques, avec points de continuation.</summary>
    private static async Task<List<List<ReferenceDescription>>> BrowseChildrenAsync(ISession session, List<NodeId> nodes, CancellationToken ct)
    {
        var results = new List<List<ReferenceDescription>>(nodes.Count);
        foreach (var chunk in nodes.Chunk(500))
        {
            var toBrowse = new BrowseDescriptionCollection(chunk.Select(n => new BrowseDescription
            {
                NodeId = n,
                BrowseDirection = BrowseDirection.Forward,
                ReferenceTypeId = ReferenceTypeIds.HierarchicalReferences,
                IncludeSubtypes = true,
                NodeClassMask = (uint)(NodeClass.Object | NodeClass.Variable),
                ResultMask = (uint)BrowseResultMask.All,
            }));
            var response = await session.BrowseAsync(null, null, 0, toBrowse, ct);
            ClientBase.ValidateResponse(response.Results, toBrowse);

            foreach (var result in response.Results)
            {
                var refs = new List<ReferenceDescription>();
                if (StatusCode.IsGood(result.StatusCode))
                {
                    refs.AddRange(result.References);
                    var cp = result.ContinuationPoint;
                    while (cp is { Length: > 0 })
                    {
                        var next = await session.BrowseNextAsync(null, false, new ByteStringCollection { cp }, ct);
                        var r = next.Results[0];
                        if (StatusCode.IsBad(r.StatusCode))
                        {
                            break;
                        }
                        refs.AddRange(r.References);
                        cp = r.ContinuationPoint;
                    }
                }
                results.Add(refs);
            }
        }
        return results;
    }

    /// <summary>Lit DataType, AccessLevel et UserAccessLevel des variables en requêtes groupées.</summary>
    private static async Task DescribeVariablesAsync(ISession session, List<Item> variables, CancellationToken ct)
    {
        foreach (var chunk in variables.Chunk(300))
        {
            var toRead = new ReadValueIdCollection();
            foreach (var v in chunk)
            {
                toRead.Add(new ReadValueId { NodeId = v.NodeId, AttributeId = Attributes.DataType });
                toRead.Add(new ReadValueId { NodeId = v.NodeId, AttributeId = Attributes.AccessLevel });
                toRead.Add(new ReadValueId { NodeId = v.NodeId, AttributeId = Attributes.UserAccessLevel });
            }

            DataValueCollection results;
            try
            {
                var response = await session.ReadAsync(null, 0, TimestampsToReturn.Neither, toRead, ct);
                ClientBase.ValidateResponse(response.Results, toRead);
                results = response.Results;
            }
            catch (ServiceResultException)
            {
                foreach (var v in chunk)
                {
                    v.Variable = new VariableInfoDto(v.NodeIdText, v.Name, v.Path, "?", string.Empty, "?");
                }
                continue;
            }

            for (var k = 0; k < chunk.Length; k++)
            {
                var v = chunk[k];
                var dataType = "?";
                if (StatusCode.IsGood(results[3 * k].StatusCode) && results[3 * k].Value is NodeId dt)
                {
                    try
                    {
                        var builtIn = await TypeInfo.GetBuiltInTypeAsync(dt, session.TypeTree, ct);
                        dataType = builtIn == BuiltInType.Null ? "?" : builtIn.ToString();
                    }
                    catch (ServiceResultException)
                    {
                    }
                }

                v.Variable = new VariableInfoDto(
                    v.NodeIdText, v.Name, v.Path, dataType,
                    ExcelTypes.GetValueOrDefault(dataType, string.Empty),
                    Access(results[3 * k + 1], results[3 * k + 2]));
            }
        }
    }

    private static string Access(DataValue accessLevel, DataValue userAccessLevel)
    {
        if (StatusCode.IsBad(accessLevel.StatusCode) || accessLevel.Value is not byte raw)
        {
            return "?";
        }

        var read = (raw & AccessLevels.CurrentRead) != 0;
        var write = (raw & AccessLevels.CurrentWrite) != 0;
        if (StatusCode.IsGood(userAccessLevel.StatusCode) && userAccessLevel.Value is byte user)
        {
            write = write && (user & AccessLevels.CurrentWrite) != 0;
        }

        return (read, write) switch
        {
            (true, true) => "Lecture/Ecriture",
            (true, false) => "Lecture",
            (false, true) => "Ecriture",
            _ => "Aucun",
        };
    }
}
