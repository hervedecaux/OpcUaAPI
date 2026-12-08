using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using OpcUaGateway.Api.Models;
using OpcUaGateway.Api.Opc;
using OpcUaGateway.Api.Options;
using OpcUaGateway.Api.Security;

namespace OpcUaGateway.Api.Realtime;

/// <summary>Méthodes appelées par le serveur sur les clients connectés au hub.</summary>
public interface IOpcUaHubClient
{
    /// <summary>Changement de valeur d'un nœud suivi (message "DataChange").</summary>
    Task DataChange(DataChangeDto change);
}

/// <summary>
/// Hub SignalR temps réel (route /hubs/opcua).
/// Le client s'abonne et se désabonne à la volée ; chaque nœud correspond à un groupe SignalR,
/// et un seul monitored item OPC UA est partagé par nœud entre tous les clients (voir <see cref="SharedSubscriptionManager"/>).
/// Authentification : la même clé d'API que l'API REST (?apiKey=..., en-tête X-Api-Key ou accessTokenFactory).
/// </summary>
public sealed class OpcUaHub(
    SharedSubscriptionManager subscriptions,
    OpcUaClientService opc,
    OpcUaExplorer explorer,
    IOptions<ApiSecurityOptions> security,
    ILogger<OpcUaHub> logger) : Hub<IOpcUaHubClient>
{
    /// <summary>
    /// S'abonne à une liste de nœuds. Retourne, pour chaque nœud, s'il est accepté et la dernière valeur connue
    /// (si le nœud était déjà suivi par un autre client) ; les valeurs suivantes arrivent par "DataChange".
    /// </summary>
    public async Task<IReadOnlyList<SubscribeResultDto>> Subscribe(string[] nodeIds)
    {
        if (nodeIds is not { Length: > 0 })
        {
            throw new HubException("Au moins un nodeId est requis.");
        }

        var ct = Context.ConnectionAborted;
        var distinct = nodeIds.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.Ordinal).ToList();

        // On rejoint les groupes avant de créer les items pour ne pas manquer la première notification.
        foreach (var nodeId in distinct)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, SharedSubscriptionManager.GroupName(nodeId), ct);
        }

        IReadOnlyList<SubscribeResultDto> results;
        try
        {
            results = await subscriptions.SubscribeAsync(Context.ConnectionId, distinct, ct);
        }
        catch
        {
            await LeaveGroupsAsync(distinct);
            throw;
        }

        await LeaveGroupsAsync(results.Where(r => !r.Ok).Select(r => r.NodeId));
        return results;
    }

    /// <summary>
    /// S'abonne à toutes les variables d'un équipement (exploration récursive sous le nœud, comme /api/nodes/variables).
    /// Pratique pour alimenter une grille : la réponse contient la description des variables et les résultats d'abonnement.
    /// </summary>
    public async Task<EquipmentSubscriptionDto> SubscribeEquipment(string nodeId, int? maxVariables = null)
    {
        if (string.IsNullOrWhiteSpace(nodeId))
        {
            throw new HubException("nodeId est requis.");
        }

        var exploration = await explorer.ExploreVariablesAsync(nodeId, OpcUaExplorer.DefaultMaxDepth,
            Math.Min(maxVariables ?? OpcUaExplorer.DefaultMaxVariables, OpcUaExplorer.DefaultMaxVariables), Context.ConnectionAborted);
        if (exploration.Variables.Count == 0)
        {
            return new EquipmentSubscriptionDto(nodeId, exploration.Truncated, [], []);
        }

        var results = await Subscribe(exploration.Variables.Select(v => v.NodeId).ToArray());
        return new EquipmentSubscriptionDto(nodeId, exploration.Truncated, exploration.Variables, results);
    }

    /// <summary>Se désabonne de certains nœuds. Retourne les nœuds retirés.</summary>
    public async Task<IReadOnlyList<string>> Unsubscribe(string[] nodeIds)
    {
        var removed = await subscriptions.UnsubscribeAsync(Context.ConnectionId, nodeIds ?? [], Context.ConnectionAborted);
        await LeaveGroupsAsync(removed);
        return removed;
    }

    /// <summary>Se désabonne de tous les nœuds de la connexion.</summary>
    public async Task<IReadOnlyList<string>> UnsubscribeAll()
    {
        var removed = await subscriptions.UnsubscribeAsync(Context.ConnectionId, null, Context.ConnectionAborted);
        await LeaveGroupsAsync(removed);
        return removed;
    }

    /// <summary>Nœuds suivis par la connexion.</summary>
    public Task<IReadOnlyList<string>> GetSubscriptions()
        => subscriptions.GetConnectionNodesAsync(Context.ConnectionId, Context.ConnectionAborted);

    /// <summary>Lecture ponctuelle (même résultat que POST /api/nodes/read).</summary>
    public Task<IReadOnlyList<NodeValueDto>> Read(string[] nodeIds)
    {
        if (nodeIds is not { Length: > 0 })
        {
            throw new HubException("Au moins un nodeId est requis.");
        }
        return opc.ReadValuesAsync(nodeIds, Context.ConnectionAborted);
    }

    /// <summary>
    /// Écriture (même résultat que POST /api/nodes/write). Refusée si la clé d'API est en lecture seule.
    /// Exemple d'élément : { nodeId: "ns=2;s=Canal1.Automate1.Consigne", value: 42 }.
    /// </summary>
    public async Task<IReadOnlyList<WriteResultDto>> Write(WriteItem[] items)
    {
        if (items is not { Length: > 0 })
        {
            throw new HubException("Au moins un élément à écrire est requis.");
        }

        var client = Context.User?.Identity?.Name ?? "anonyme";
        if (security.Value.Keys.Count > 0 && Context.User?.HasClaim(ApiKeyMiddleware.WriteClaim, "true") != true)
        {
            logger.LogWarning("Écriture SignalR refusée pour le client {Client} (clé en lecture seule).", client);
            throw new HubException("Cette clé d'API est en lecture seule.");
        }

        logger.LogInformation("Écriture SignalR par {Client} : {Nodes}.", client, string.Join(", ", items.Select(i => i.NodeId)));
        return await opc.WriteValuesAsync(items, Context.ConnectionAborted);
    }

    public override Task OnConnectedAsync()
    {
        logger.LogInformation("SignalR : connexion {Connection} ouverte (client {Client}).", Context.ConnectionId, Context.User?.Identity?.Name ?? "anonyme");
        return base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        // Libère les nœuds de la connexion (les items OPC UA sans autre client sont supprimés).
        await subscriptions.RemoveConnectionAsync(Context.ConnectionId);
        logger.LogInformation("SignalR : connexion {Connection} fermée.", Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    private async Task LeaveGroupsAsync(IEnumerable<string> nodeIds)
    {
        foreach (var nodeId in nodeIds)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, SharedSubscriptionManager.GroupName(nodeId));
        }
    }
}
