using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using Opc.Ua;
using Opc.Ua.Client;
using OpcUaGateway.Api.Models;
using OpcUaGateway.Api.Opc;

namespace OpcUaGateway.Api.Realtime;

/// <summary>
/// Abonnement OPC UA partagé entre tous les clients SignalR :
///  - un seul monitored item par nœud, quel que soit le nombre de clients qui l'écoutent (compteur de références) ;
///  - l'item est supprimé quand plus aucun client ne l'écoute ;
///  - chaque changement de valeur est envoyé au groupe SignalR du nœud ("node:{nodeId}") ;
///  - la dernière valeur reçue est gardée en mémoire et renvoyée à un client qui rejoint un nœud déjà suivi ;
///  - l'abonnement est vérifié périodiquement et recréé après une perte de session OPC UA.
/// </summary>
public sealed class SharedSubscriptionManager : BackgroundService
{
    private const string SubscriptionName = "opcua-gateway-signalr";

    private readonly OpcUaSessionManager _sessions;
    private readonly IHubContext<OpcUaHub, IOpcUaHubClient> _hub;
    private readonly RealtimeOptions _options;
    private readonly ILogger<SharedSubscriptionManager> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);

    // Protégés par _lock.
    private readonly Dictionary<string, NodeEntry> _nodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _connections = new(StringComparer.Ordinal);
    private Subscription? _subscription;

    public SharedSubscriptionManager(
        OpcUaSessionManager sessions,
        IHubContext<OpcUaHub, IOpcUaHubClient> hub,
        IOptions<RealtimeOptions> options,
        ILogger<SharedSubscriptionManager> logger)
    {
        _sessions = sessions;
        _hub = hub;
        _options = options.Value;
        _logger = logger;
    }

    public static string GroupName(string nodeId) => "node:" + nodeId;

    private sealed class NodeEntry(string nodeId)
    {
        public string NodeId { get; } = nodeId;
        public HashSet<string> Connections { get; } = new(StringComparer.Ordinal);
        public MonitoredItem? Item { get; set; }
        public volatile DataChangeDto? Last;

        /// <summary>NodeId illisible (syntaxe incorrecte, espace de noms inconnu).</summary>
        public string? InvalidReason { get; set; }
    }

    // ---------- API utilisée par le hub ----------

    /// <summary>
    /// Ajoute les nœuds aux abonnements de la connexion. Les nœuds déjà suivis par d'autres clients
    /// réutilisent le même monitored item et renvoient la dernière valeur connue.
    /// Un nœud refusé par le serveur (NodeId inconnu...) n'est pas conservé.
    /// </summary>
    public async Task<IReadOnlyList<SubscribeResultDto>> SubscribeAsync(string connectionId, IReadOnlyList<string> nodeIds, CancellationToken ct)
    {
        var requested = nodeIds.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.Ordinal).ToList();
        var results = new List<SubscribeResultDto>(requested.Count);

        await _lock.WaitAsync(ct);
        try
        {
            if (!_connections.TryGetValue(connectionId, out var mine))
            {
                mine = new HashSet<string>(StringComparer.Ordinal);
                _connections[connectionId] = mine;
            }

            var newOnes = requested.Where(n => !mine.Contains(n)).ToList();
            if (mine.Count + newOnes.Count > _options.MaxNodesPerConnection)
            {
                throw new ArgumentException($"Trop de nœuds pour cette connexion (maximum {_options.MaxNodesPerConnection}).");
            }

            foreach (var nodeId in requested)
            {
                if (!_nodes.TryGetValue(nodeId, out var entry))
                {
                    entry = new NodeEntry(nodeId);
                    _nodes[nodeId] = entry;
                }
                entry.Connections.Add(connectionId);
                mine.Add(nodeId);
            }

            // Crée les monitored items manquants (ou tout l'abonnement si nécessaire).
            string? pendingReason = null;
            try
            {
                await ReconcileCoreAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Serveur OPC UA indisponible : les nœuds restent enregistrés et seront suivis dès le retour de la connexion.
                pendingReason = ex.Message;
                _logger.LogWarning("SignalR : abonnement OPC UA en attente ({Message}).", ex.Message);
            }

            foreach (var nodeId in requested)
            {
                var entry = _nodes[nodeId];
                var error = ItemError(entry);
                if (error is not null)
                {
                    // Refusé par le serveur : on ne garde ni l'item ni l'abonnement de la connexion.
                    RemoveConnectionFromNode(connectionId, entry, force: true);
                    mine.Remove(nodeId);
                    results.Add(new SubscribeResultDto(nodeId, false, error, null));
                }
                else if (entry.Item is { Created: true })
                {
                    results.Add(new SubscribeResultDto(nodeId, true, "Good", entry.Last));
                }
                else
                {
                    results.Add(new SubscribeResultDto(nodeId, true, "Pending", entry.Last, pendingReason));
                }
            }

            await ApplyRemovalsAsync(ct);
        }
        finally
        {
            _lock.Release();
        }

        _logger.LogInformation("SignalR : connexion {Connection} abonnée à {Count} nœud(s) ({Failed} refusé(s)), {Total} nœud(s) suivi(s) au total.",
            connectionId, results.Count(r => r.Ok), results.Count(r => !r.Ok), _nodes.Count);
        return results;
    }

    /// <summary>Retire des nœuds des abonnements de la connexion. Retourne les nœuds réellement retirés.</summary>
    public async Task<IReadOnlyList<string>> UnsubscribeAsync(string connectionId, IReadOnlyList<string>? nodeIds, CancellationToken ct)
    {
        var removed = new List<string>();
        await _lock.WaitAsync(ct);
        try
        {
            if (!_connections.TryGetValue(connectionId, out var mine))
            {
                return removed;
            }

            var targets = nodeIds is null ? mine.ToList() : nodeIds.Select(n => n.Trim()).Where(mine.Contains).Distinct(StringComparer.Ordinal).ToList();
            foreach (var nodeId in targets)
            {
                mine.Remove(nodeId);
                if (_nodes.TryGetValue(nodeId, out var entry))
                {
                    RemoveConnectionFromNode(connectionId, entry, force: false);
                }
                removed.Add(nodeId);
            }
            if (mine.Count == 0)
            {
                _connections.Remove(connectionId);
            }

            await ApplyRemovalsAsync(CancellationToken.None);
        }
        finally
        {
            _lock.Release();
        }
        return removed;
    }

    /// <summary>Appelé à la déconnexion d'un client : libère tous ses nœuds.</summary>
    public Task RemoveConnectionAsync(string connectionId) => UnsubscribeAsync(connectionId, null, CancellationToken.None);

    public async Task<IReadOnlyList<string>> GetConnectionNodesAsync(string connectionId, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            return _connections.TryGetValue(connectionId, out var mine) ? mine.Order(StringComparer.Ordinal).ToList() : [];
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>État de l'abonnement partagé (pour le diagnostic).</summary>
    public async Task<RealtimeStatusDto> GetStatusAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var nodes = _nodes.Values
                .OrderBy(e => e.NodeId, StringComparer.Ordinal)
                .Select(e => new RealtimeNodeDto(
                    e.NodeId,
                    e.Connections.Count,
                    ItemError(e) ?? (e.Item is { Created: true } ? "Good" : "Pending"),
                    e.Last?.SourceTimestamp))
                .ToList();
            return new RealtimeStatusDto(_subscription is { Created: true }, _connections.Count, nodes.Count, nodes);
        }
        finally
        {
            _lock.Release();
        }
    }

    // ---------- Supervision ----------

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_options.SupervisionIntervalMs, stoppingToken);
                await _lock.WaitAsync(stoppingToken);
                try
                {
                    await ReconcileCoreAsync(stoppingToken);
                }
                finally
                {
                    _lock.Release();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("SignalR : abonnement OPC UA indisponible ({Message}), nouvel essai dans {Delay} ms.", ex.Message, _options.SupervisionIntervalMs);
            }
        }

        await _lock.WaitAsync(CancellationToken.None);
        try
        {
            await DeleteSubscriptionAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Met l'abonnement OPC UA en accord avec les nœuds demandés (appelé sous _lock) :
    /// le recrée s'il n'existe pas ou s'il appartient à une ancienne session, sinon ajoute les items manquants.
    /// </summary>
    private async Task ReconcileCoreAsync(CancellationToken ct)
    {
        if (_nodes.Count == 0)
        {
            await DeleteSubscriptionAsync();
            return;
        }

        var session = await _sessions.GetSessionAsync(ct);
        if (_subscription is { Created: true } && ReferenceEquals(_subscription.Session, session))
        {
            var missing = _nodes.Values.Where(e => e.Item is null && e.InvalidReason is null).ToList();
            if (missing.Count == 0)
            {
                return;
            }
            foreach (var entry in missing)
            {
                entry.Item = CreateItem(session, entry);
                if (entry.Item is not null)
                {
                    _subscription.AddItem(entry.Item);
                }
            }
            await _subscription.ApplyChangesAsync(ct);
            return;
        }

        // (Re)création complète : première utilisation ou nouvelle session après une reconnexion.
        var recreated = _subscription is not null;
        await DeleteSubscriptionAsync();

        // Après une reconnexion, le SDK peut avoir recopié l'ancien abonnement sur la nouvelle session : on supprime ces copies.
        foreach (var stray in session.Subscriptions.Where(x => x.DisplayName == SubscriptionName).ToList())
        {
            try
            {
                await session.RemoveSubscriptionAsync(stray, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Suppression d'une copie d'abonnement SignalR.");
            }
        }

        var subscription = new Subscription(_sessions.Telemetry, new SubscriptionOptions
        {
            DisplayName = SubscriptionName,
            PublishingEnabled = true,
            PublishingInterval = _options.PublishingIntervalMs ?? _sessions.Options.DefaultPublishingIntervalMs,
            KeepAliveCount = 10,
            LifetimeCount = 100,
            MaxNotificationsPerPublish = 0,
            TimestampsToReturn = TimestampsToReturn.Both,
        });

        foreach (var entry in _nodes.Values)
        {
            entry.Item = CreateItem(session, entry);
            if (entry.Item is not null)
            {
                subscription.AddItem(entry.Item);
            }
        }

        session.AddSubscription(subscription);
        await subscription.CreateAsync(ct);
        _subscription = subscription;

        var rejected = _nodes.Values.Where(e => ItemError(e) is not null).ToList();
        _logger.LogInformation("SignalR : abonnement partagé {Action}, {Count} nœud(s) suivi(s), {Rejected} refusé(s).",
            recreated ? "recréé" : "créé", _nodes.Count - rejected.Count, rejected.Count);

        // Après une recréation, les clients sont prévenus des nœuds devenus invalides
        // (à la première création, c'est le résultat de Subscribe qui les signale).
        foreach (var entry in recreated ? rejected : [])
        {
            var dto = new DataChangeDto(entry.NodeId, null, ItemError(entry)!, false, null);
            entry.Last = dto;
            Send(dto);
        }
    }

    private MonitoredItem? CreateItem(ISession session, NodeEntry entry)
    {
        NodeId nodeId;
        try
        {
            nodeId = OpcUaClientService.ParseNodeId(session, entry.NodeId);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning("SignalR : {Message}", ex.Message);
            entry.InvalidReason = "BadNodeIdInvalid";
            return null;
        }

        var item = new MonitoredItem(_sessions.Telemetry, new MonitoredItemOptions
        {
            DisplayName = entry.NodeId,
            StartNodeId = nodeId,
            AttributeId = Attributes.Value,
            SamplingInterval = _options.SamplingIntervalMs ?? _options.PublishingIntervalMs ?? _sessions.Options.DefaultPublishingIntervalMs,
            QueueSize = 1,
            DiscardOldest = true,
            MonitoringMode = MonitoringMode.Reporting,
        });

        item.Notification += (monitoredItem, e) =>
        {
            if (e.NotificationValue is not MonitoredItemNotification n)
            {
                return;
            }
            var context = monitoredItem.Subscription?.Session?.MessageContext ?? _sessions.CurrentSession?.MessageContext;
            if (context is null)
            {
                return;
            }
            var value = OpcUaClientService.ToDto(entry.NodeId, n.Value, context);
            var dto = new DataChangeDto(entry.NodeId, value.Value, value.StatusCode, value.IsGood, value.SourceTimestamp);
            entry.Last = dto;
            Send(dto);
        };
        return item;
    }

    private void Send(DataChangeDto dto)
    {
        // Ne bloque pas le thread de notification du SDK OPC UA.
        _ = _hub.Clients.Group(GroupName(dto.NodeId)).DataChange(dto).ContinueWith(
            t => _logger.LogDebug(t.Exception, "SignalR : envoi de la valeur de {NodeId} impossible.", dto.NodeId),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    /// <summary>Erreur renvoyée par le serveur pour l'item (null si l'item est valide ou pas encore créé).</summary>
    private static string? ItemError(NodeEntry entry)
    {
        if (entry.Item is null)
        {
            return entry.InvalidReason;
        }
        // Un item refusé par le serveur n'est pas "Created" mais porte l'erreur dans Status.Error.
        return entry.Item.Status.Error is { } err && ServiceResult.IsBad(err)
            ? OpcUaClientService.StatusCodeName(err.StatusCode)
            : null;
    }

    private readonly List<MonitoredItem> _pendingRemovals = [];

    private void RemoveConnectionFromNode(string connectionId, NodeEntry entry, bool force)
    {
        entry.Connections.Remove(connectionId);
        if (entry.Connections.Count > 0 && !force)
        {
            return;
        }

        // Plus personne n'écoute (ou nœud refusé) : l'item OPC UA est supprimé.
        foreach (var other in entry.Connections)
        {
            if (_connections.TryGetValue(other, out var set))
            {
                set.Remove(entry.NodeId);
            }
        }
        entry.Connections.Clear();
        _nodes.Remove(entry.NodeId);
        if (entry.Item is not null)
        {
            _pendingRemovals.Add(entry.Item);
            entry.Item = null;
        }
    }

    private async Task ApplyRemovalsAsync(CancellationToken ct)
    {
        if (_pendingRemovals.Count == 0)
        {
            return;
        }

        var subscription = _subscription;
        var items = _pendingRemovals.ToList();
        _pendingRemovals.Clear();
        if (subscription is null)
        {
            return;
        }

        try
        {
            foreach (var item in items.Where(i => ReferenceEquals(i.Subscription, subscription)))
            {
                subscription.RemoveItem(item);
            }

            if (_nodes.Count == 0)
            {
                await DeleteSubscriptionAsync();
            }
            else if (subscription.Created)
            {
                await subscription.ApplyChangesAsync(ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Session perdue : la supervision recréera un abonnement propre.
            _logger.LogDebug(ex, "SignalR : suppression d'items OPC UA impossible.");
        }
    }

    private async Task DeleteSubscriptionAsync()
    {
        var subscription = _subscription;
        if (subscription is null)
        {
            return;
        }
        _subscription = null;
        try
        {
            if (subscription.Session is { } session)
            {
                await session.RemoveSubscriptionAsync(subscription, CancellationToken.None);
            }
            _logger.LogInformation("SignalR : abonnement partagé supprimé.");
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "SignalR : erreur à la suppression de l'abonnement.");
        }
        finally
        {
            subscription.Dispose();
        }
    }

    public override void Dispose()
    {
        _lock.Dispose();
        base.Dispose();
    }
}
