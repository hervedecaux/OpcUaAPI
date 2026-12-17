using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using Opc.Ua;
using Opc.Ua.Client;
using OpcUaGateway.Api.Opc;

namespace OpcUaGateway.Api.Acquisition;

/// <summary>
/// Service d'acquisition en tâche de fond :
///  1. lit la liste des nœuds à monitorer dans IRIS ;
///  2. crée un abonnement OPC UA dédié (période d'échantillonnage et deadband par nœud) ;
///  3. met chaque changement de valeur dans un tampon mémoire ;
///  4. écrit le tampon dans IRIS par lots (transaction), avec nouvelle tentative si la base est indisponible.
/// L'abonnement est vérifié périodiquement et recréé après une perte de session OPC UA.
/// </summary>
public sealed class AcquisitionService : BackgroundService
{
    private readonly OpcUaSessionManager _sessions;
    private readonly ISampleStore _store;
    private readonly AcquisitionOptions _options;
    private readonly ILogger<AcquisitionService> _logger;
    private readonly OutageJournal _journal;
    private readonly Channel<Sample> _buffer;
    private readonly SemaphoreSlim _subscriptionLock = new(1, 1);
    private readonly ConcurrentDictionary<string, NodeState> _nodes = new(StringComparer.Ordinal);

    private const string SubscriptionName = "opcua-gateway-acquisition";

    private Subscription? _subscription;
    private ISession? _subscriptionSession;
    private long _received;
    private long _written;
    private long _dropped;
    private DateTime? _lastWriteUtc;
    private string? _lastError;
    private bool _storeReady;
    private int _pendingBatch;

    public AcquisitionService(OpcUaSessionManager sessions, ISampleStore store, IOptions<AcquisitionOptions> options, OutageJournal journal, ILogger<AcquisitionService> logger)
    {
        _journal = journal;
        _sessions = sessions;
        _store = store;
        _options = options.Value;
        _logger = logger;
        _buffer = Channel.CreateBounded<Sample>(
            new BoundedChannelOptions(Math.Max(1_000, _options.MaxBufferSize))
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
            },
            lost =>
            {
                // Échantillon le plus ancien écrasé (tampon plein) : journalisé comme perte de données.
                Interlocked.Increment(ref _dropped);
                journal.ReportSampleLost(lost.SourceTime);
            });
    }

    private sealed class NodeState(AcquisitionNode node)
    {
        public AcquisitionNode Node { get; set; } = node;
        public MonitoredItem? Item { get; set; }
        public long Received;
        public DateTime? LastSampleUtc { get; set; }

        // Respect de la période d'échantillonnage côté API (voir OnSample).
        public readonly object Gate = new();
        public DateTime? LastWrittenUtc;
        public Sample? Pending;
        public bool LastWrittenGood;
    }

    // ---------- API publique (utilisée par le contrôleur) ----------

    public async Task<AcquisitionNode> AddOrUpdateNodeAsync(AcquisitionNode node, CancellationToken ct)
    {
        EnsureStoreReady();
        var wasAcquiring = _nodes.TryGetValue(node.NodeId, out var previous) && previous.Node.Enabled;
        var saved = await _store.UpsertNodeAsync(node, ct);
        var state = _nodes.AddOrUpdate(saved.NodeId, _ => new NodeState(saved), (_, existing) => { existing.Node = saved; return existing; });

        await _subscriptionLock.WaitAsync(ct);
        try
        {
            if (_subscription is { Created: true })
            {
                if (state.Item is not null)
                {
                    _subscription.RemoveItem(state.Item);
                    state.Item = null;
                }
                ResetPacing(state);
                if (saved.Enabled)
                {
                    state.Item = CreateItem(_subscriptionSession!, state);
                    if (state.Item is not null)
                    {
                        _subscription.AddItem(state.Item);
                    }
                }
                await _subscription.ApplyChangesAsync(ct);
                if (state.Item is { Created: true } added && !ServiceResult.IsBad(added.Status.Error))
                {
                    LogRevision(added);
                }
            }
        }
        finally
        {
            _subscriptionLock.Release();
        }

        if (_subscription is null && saved.Enabled)
        {
            // Premier nœud : crée l'abonnement tout de suite (sinon à la prochaine supervision).
            try
            {
                await SuperviseSubscriptionAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning("Acquisition : abonnement non créé pour l'instant ({Message}).", ex.Message);
            }
        }

        if (wasAcquiring && !saved.Enabled)
        {
            MarkOutOfService(state);
        }

        _logger.LogInformation("Acquisition : nœud {NodeId} enregistré (échantillonnage {Interval} ms, deadband {Type} {Value}, actif : {Enabled}).",
            saved.NodeId, saved.SamplingIntervalMs, saved.DeadbandType, saved.DeadbandValue, saved.Enabled);
        return saved;
    }

    /// <summary>
    /// Retire un nœud de l'acquisition. Par défaut suppression logique : le nœud et son historique restent en base
    /// (consultables par NodeId, réactivables par PUT). <paramref name="purge"/> supprime aussi ses échantillons.
    /// </summary>
    public async Task<bool> RemoveNodeAsync(string nodeId, bool purge, CancellationToken ct)
    {
        EnsureStoreReady();
        var deleted = await _store.RemoveNodeAsync(nodeId, purge, ct);
        if (_nodes.TryRemove(nodeId, out var state) && !purge && state.Node.Enabled)
        {
            MarkOutOfService(state);
        }
        if (state?.Item is not null)
        {
            await _subscriptionLock.WaitAsync(ct);
            try
            {
                if (_subscription is { Created: true })
                {
                    _subscription.RemoveItem(state.Item);
                    await _subscription.ApplyChangesAsync(ct);
                }
            }
            finally
            {
                _subscriptionLock.Release();
            }
        }
        return deleted;
    }

    public IReadOnlyList<AcquisitionNode> GetNodes() => _nodes.Values.Select(s => s.Node).OrderBy(n => n.NodeKey).ToList();

    public AcquisitionStatusDto GetStatus()
    {
        var states = _nodes.Values.OrderBy(s => s.Node.NodeKey).ToList();
        var nodeDtos = states.Select(s => new NodeStateDto(
            s.Node.NodeId,
            s.Item is { Created: true } && !ServiceResult.IsBad(s.Item.Status.Error),
            s.Item is null ? (s.Node.Enabled ? "En attente" : "Désactivé")
                : s.Item.Status.Error is { } err && ServiceResult.IsBad(err) ? OpcUaClientService.StatusCodeName(err.StatusCode) : "Good",
            Interlocked.Read(ref s.Received),
            s.LastSampleUtc,
            s.Item is { Created: true } item ? item.Status.SamplingInterval : null)).ToList();

        return new AcquisitionStatusDto(
            _options.Enabled,
            _subscription is { Created: true },
            nodeDtos.Count(n => n.Monitored),
            nodeDtos.Count(n => n.Status is not null && n.Status.StartsWith("Bad", StringComparison.Ordinal)),
            Interlocked.Read(ref _received),
            Interlocked.Read(ref _written),
            Interlocked.Read(ref _dropped),
            _buffer.Reader.Count + Volatile.Read(ref _pendingBatch),
            _lastWriteUtc,
            _lastError,
            nodeDtos);
    }

    // ---------- Boucles de fond ----------

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Service d'acquisition désactivé (Acquisition:Enabled = false).");
            return;
        }

        if (string.IsNullOrWhiteSpace(_options.ConnectionString))
        {
            _lastError = "Acquisition:ConnectionString n'est pas configurée.";
            _logger.LogWarning("Service d'acquisition inactif : Acquisition:ConnectionString n'est pas configurée.");
            return;
        }

        await InitializeStoreAsync(stoppingToken);
        var writer = Task.Run(() => WriterLoopAsync(stoppingToken), CancellationToken.None);
        var pacer = Task.Run(() => PendingLoopAsync(stoppingToken), CancellationToken.None);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SuperviseSubscriptionAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Acquisition : abonnement OPC UA indisponible ({Message}), nouvel essai dans {Delay} ms.", ex.Message, _options.SupervisionIntervalMs);
            }

            try
            {
                await Task.Delay(_options.SupervisionIntervalMs, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        await DeleteSubscriptionAsync();
        await pacer;
        FlushPending(force: true); // Dernières valeurs retenues : enregistrées avant l'arrêt.
        _buffer.Writer.TryComplete();
        await writer; // Vide le tampon avant l'arrêt.
    }

    private async Task InitializeStoreAsync(CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(2);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _store.EnsureSchemaAsync(ct);
                foreach (var node in await _store.GetNodesAsync(includeRemoved: false, ct))
                {
                    _nodes[node.NodeId] = new NodeState(node);
                }
                _storeReady = true;
                _lastError = null;
                _journal.ReportUp(OutageSource.Iris, "Base accessible");
                _journal.MarkStoreReady();
                _logger.LogInformation("Acquisition : base prête, {Count} nœud(s) à monitorer.", _nodes.Count);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _lastError = $"Base de données : {ex.Message}";
                _journal.ReportDown(OutageSource.Iris, $"Connexion à la base : {ex.Message}");
                _logger.LogError("Acquisition : base indisponible ({Message}), nouvel essai dans {Delay}.", ex.Message, delay);
                await Task.Delay(delay, ct);
                delay = TimeSpan.FromSeconds(Math.Min(60, delay.TotalSeconds * 2));
            }
        }
    }

    /// <summary>Crée l'abonnement s'il n'existe pas ou s'il appartient à une session OPC UA qui n'est plus la session courante.</summary>
    private async Task SuperviseSubscriptionAsync(CancellationToken ct)
    {
        if (!_nodes.Values.Any(n => n.Node.Enabled))
        {
            return; // Rien à monitorer : pas d'abonnement.
        }

        var session = await _sessions.GetSessionAsync(ct);
        if (_subscription is { Created: true } && ReferenceEquals(_subscription.Session, session))
        {
            return;
        }

        await _subscriptionLock.WaitAsync(ct);
        try
        {
            await DeleteSubscriptionCoreAsync();

            // Après une reconnexion, le SDK peut avoir recopié l'ancien abonnement sur la nouvelle session :
            // on supprime ces copies pour ne pas enregistrer chaque échantillon en double.
            foreach (var stray in session.Subscriptions.Where(x => x.DisplayName == SubscriptionName).ToList())
            {
                try
                {
                    await session.RemoveSubscriptionAsync(stray, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "Suppression d'une copie d'abonnement d'acquisition.");
                }
            }

            var subscription = new Subscription(_sessions.Telemetry, new SubscriptionOptions
            {
                DisplayName = SubscriptionName,
                PublishingEnabled = true,
                PublishingInterval = _options.PublishingIntervalMs,
                KeepAliveCount = 10,
                LifetimeCount = 100,
                MaxNotificationsPerPublish = 0,
                TimestampsToReturn = TimestampsToReturn.Both,
            });

            foreach (var state in _nodes.Values)
            {
                ResetPacing(state); // La valeur initiale envoyée à la création est enregistrée tout de suite.
                state.Item = state.Node.Enabled ? CreateItem(session, state) : null;
                if (state.Item is not null)
                {
                    subscription.AddItem(state.Item);
                }
            }

            session.AddSubscription(subscription);
            await subscription.CreateAsync(ct);
            _subscription = subscription;
            _subscriptionSession = session;

            var rejected = subscription.MonitoredItems.Where(i => ServiceResult.IsBad(i.Status.Error)).ToList();
            foreach (var item in subscription.MonitoredItems.Except(rejected))
            {
                LogRevision(item);
            }
            foreach (var item in rejected)
            {
                _logger.LogWarning("Acquisition : nœud {NodeId} refusé par le serveur ({Status}).", item.DisplayName, item.Status.Error);
            }
            _logger.LogInformation("Acquisition : abonnement créé, {Count} nœud(s) monitoré(s), {Rejected} refusé(s).",
                subscription.MonitoredItemCount - rejected.Count, rejected.Count);
        }
        finally
        {
            _subscriptionLock.Release();
        }
    }

    private MonitoredItem? CreateItem(ISession session, NodeState state)
    {
        var node = state.Node;
        NodeId nodeId;
        try
        {
            nodeId = OpcUaClientService.ParseNodeId(session, node.NodeId);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning("Acquisition : {Message}", ex.Message);
            return null;
        }

        var item = new MonitoredItem(_sessions.Telemetry, new MonitoredItemOptions
        {
            DisplayName = node.NodeId,
            StartNodeId = nodeId,
            AttributeId = Attributes.Value,
            SamplingInterval = node.SamplingIntervalMs,
            QueueSize = _options.QueueSize,
            DiscardOldest = true,
            MonitoringMode = MonitoringMode.Reporting,
            Filter = node.DeadbandType == DeadbandKind.None
                ? null
                : new DataChangeFilter
                {
                    Trigger = DataChangeTrigger.StatusValue,
                    DeadbandType = (uint)(node.DeadbandType == DeadbandKind.Absolute ? DeadbandType.Absolute : DeadbandType.Percent),
                    DeadbandValue = node.DeadbandValue,
                },
        });

        item.Notification += (monitoredItem, e) =>
        {
            if (e.NotificationValue is not MonitoredItemNotification n || !_nodes.TryGetValue(node.NodeId, out var current))
            {
                return;
            }
            // Contexte de la session qui porte l'abonnement au moment de la notification (elle change après une reconnexion).
            var context = monitoredItem.Subscription?.Session?.MessageContext ?? _sessions.CurrentSession?.MessageContext;
            OnSample(current, n.Value, context);
        };
        return item;
    }

    private void OnSample(NodeState state, DataValue dv, IServiceMessageContext? context)
    {
        var now = DateTime.UtcNow;
        var serverTime = dv.ServerTimestamp == DateTime.MinValue ? now : dv.ServerTimestamp;
        var sourceTime = dv.SourceTimestamp == DateTime.MinValue ? serverTime : dv.SourceTimestamp;

        double? num = null;
        string? text = null;
        if (StatusCode.IsNotBad(dv.StatusCode) && dv.Value is not null)
        {
            num = dv.Value switch
            {
                bool b => b ? 1 : 0,
                sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal => Convert.ToDouble(dv.Value),
                _ => null,
            };
            if (num is null)
            {
                text = dv.Value is string s ? s : ToText(dv, context);
            }
        }

        Interlocked.Increment(ref _received);
        Interlocked.Increment(ref state.Received);
        state.LastSampleUtc = now;
        var sample = new Sample(state.Node.NodeKey, sourceTime, serverTime, num, text, dv.StatusCode.Code, StatusCode.IsGood(dv.StatusCode));

        // Période d'échantillonnage respectée côté API : un serveur OPC UA peut notifier plus souvent que la
        // période demandée (Kepware transmet chaque nouvelle valeur lue sur l'équipement, dont la cadence de scrutation
        // peut être plus rapide : autre client sur le même tag, mode de scrutation de l'équipement...).
        // On enregistre au plus une valeur par période ; une valeur arrivée trop tôt est retenue et la plus récente
        // est enregistrée en fin de période, avec son horodatage d'origine. Un changement de qualité passe tout de suite.
        var interval = state.Node.SamplingIntervalMs;
        if (_options.EnforceSamplingInterval && interval > 0)
        {
            lock (state.Gate)
            {
                if (state.LastWrittenUtc is { } last && sample.IsGood == state.LastWrittenGood
                    && (now - last).TotalMilliseconds < interval - PacingToleranceMs)
                {
                    state.Pending = sample;
                    return;
                }
                state.Pending = null;
                state.LastWrittenUtc = now;
                state.LastWrittenGood = sample.IsGood;
            }
        }
        _buffer.Writer.TryWrite(sample);
    }

    /// <summary>
    /// Fin d'acquisition d'un nœud (retrait ou désactivation) : enregistre la dernière valeur retenue puis un échantillon
    /// BadOutOfService. L'historique décompressé ne prolonge donc pas la dernière valeur au-delà de l'arrêt
    /// (qualité Bad jusqu'à une éventuelle réactivation, qui enregistre la valeur courante).
    /// </summary>
    private void MarkOutOfService(NodeState state)
    {
        Sample? pending;
        lock (state.Gate)
        {
            pending = state.Pending;
            state.Pending = null;
            state.LastWrittenUtc = null;
        }
        if (pending is not null)
        {
            _buffer.Writer.TryWrite(pending);
        }
        var now = DateTime.UtcNow;
        _buffer.Writer.TryWrite(new Sample(state.Node.NodeKey, now, now, null, null, StatusCodes.BadOutOfService, false));
    }

    /// <summary>Tolérance sur la période (gigue de publication du serveur).</summary>
    private const int PacingToleranceMs = 250;

    private static void ResetPacing(NodeState state)
    {
        lock (state.Gate)
        {
            state.LastWrittenUtc = null;
            state.Pending = null;
        }
    }

    /// <summary>Enregistre les valeurs retenues dont la période est écoulée.</summary>
    private async Task PendingLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(200, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            FlushPending(force: false);
        }
    }

    private void FlushPending(bool force)
    {
        var now = DateTime.UtcNow;
        foreach (var state in _nodes.Values)
        {
            Sample? due = null;
            lock (state.Gate)
            {
                if (state.Pending is { } pending
                    && (force || state.LastWrittenUtc is not { } last || (now - last).TotalMilliseconds >= state.Node.SamplingIntervalMs - PacingToleranceMs))
                {
                    due = pending;
                    state.Pending = null;
                    state.LastWrittenUtc = now;
                    state.LastWrittenGood = pending.IsGood;
                }
            }
            if (due is not null)
            {
                _buffer.Writer.TryWrite(due);
            }
        }
    }

    /// <summary>Signale une période d'échantillonnage ou une file révisée par le serveur.</summary>
    private void LogRevision(MonitoredItem item)
    {
        var requested = item.SamplingInterval;
        var revised = item.Status.SamplingInterval;
        if (Math.Abs(revised - requested) > 0.5 || item.Status.QueueSize != item.QueueSize)
        {
            _logger.LogWarning("Acquisition : {NodeId} : le serveur a révisé l'échantillonnage demandé ({Requested} ms) en {Revised} ms (file {Queue}).",
                item.DisplayName, requested, revised, item.Status.QueueSize);
        }
    }

    private string? ToText(DataValue dv, IServiceMessageContext? context)
    {
        try
        {
            return context is null ? dv.Value?.ToString() : VariantJson.ToJson(dv.WrappedValue, context)?.GetRawText();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Conversion JSON impossible, valeur enregistrée en texte brut.");
            return dv.Value?.ToString();
        }
    }

    /// <summary>Lit le tampon et écrit dans IRIS par lots (taille max BatchSize ou au plus tard toutes les FlushIntervalMs).</summary>
    private async Task WriterLoopAsync(CancellationToken stoppingToken)
    {
        var batch = new List<Sample>(_options.BatchSize);
        var reader = _buffer.Reader;
        var retryDelay = TimeSpan.FromSeconds(1);

        while (true)
        {
            // Attend des données (ou la fin du canal à l'arrêt).
            if (batch.Count == 0)
            {
                try
                {
                    if (!await reader.WaitToReadAsync(CancellationToken.None))
                    {
                        return;
                    }
                }
                catch (ChannelClosedException)
                {
                    return;
                }
            }

            // Complète le lot pendant au plus FlushIntervalMs.
            var deadline = DateTime.UtcNow.AddMilliseconds(_options.FlushIntervalMs);
            while (batch.Count < _options.BatchSize)
            {
                if (reader.TryRead(out var sample))
                {
                    batch.Add(sample);
                    continue;
                }
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero || reader.Completion.IsCompleted)
                {
                    break;
                }
                using var cts = new CancellationTokenSource(remaining);
                try
                {
                    if (!await reader.WaitToReadAsync(cts.Token))
                    {
                        break;
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            if (batch.Count == 0)
            {
                continue;
            }

            Volatile.Write(ref _pendingBatch, batch.Count);
            try
            {
                await _store.WriteBatchAsync(batch, CancellationToken.None);
                Interlocked.Add(ref _written, batch.Count);
                _lastWriteUtc = DateTime.UtcNow;
                _lastError = null;
                batch.Clear();
                Volatile.Write(ref _pendingBatch, 0);
                retryDelay = TimeSpan.FromSeconds(1);
                _journal.ReportUp(OutageSource.Iris, "Écriture des échantillons rétablie");
                _journal.FlushSampleLoss("tampon mémoire plein pendant l'indisponibilité de la base");
            }
            catch (Exception ex)
            {
                // Le lot est conservé et réessayé ; pendant ce temps le tampon continue de se remplir.
                _lastError = $"Écriture IRIS : {ex.Message}";
                _journal.ReportDown(OutageSource.Iris, $"Écriture des échantillons : {ex.Message}");
                _logger.LogError("Acquisition : échec d'écriture de {Count} échantillon(s) ({Message}), nouvel essai dans {Delay}.", batch.Count, ex.Message, retryDelay);
                if (stoppingToken.IsCancellationRequested && reader.Completion.IsCompleted)
                {
                    _logger.LogError("Arrêt : {Count} échantillon(s) non enregistré(s) perdus.", batch.Count + reader.Count);
                    foreach (var lost in batch)
                    {
                        _journal.ReportSampleLost(lost.SourceTime);
                    }
                    while (reader.TryRead(out var lost))
                    {
                        _journal.ReportSampleLost(lost.SourceTime);
                    }
                    _journal.FlushSampleLoss("arrêt de l'API avec la base indisponible");
                    return;
                }
                await Task.Delay(retryDelay, CancellationToken.None);
                retryDelay = TimeSpan.FromSeconds(Math.Min(30, retryDelay.TotalSeconds * 2));
            }
        }
    }

    private async Task DeleteSubscriptionAsync()
    {
        await _subscriptionLock.WaitAsync();
        try
        {
            await DeleteSubscriptionCoreAsync();
        }
        finally
        {
            _subscriptionLock.Release();
        }
    }

    private async Task DeleteSubscriptionCoreAsync()
    {
        if (_subscription is null)
        {
            return;
        }
        try
        {
            if (_subscription.Session is { } owner)
            {
                await owner.RemoveSubscriptionAsync(_subscription, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Suppression de l'ancien abonnement d'acquisition.");
        }
        _subscription.Dispose();
        _subscription = null;
        _subscriptionSession = null;
        foreach (var state in _nodes.Values)
        {
            state.Item = null;
        }
    }

    private void EnsureStoreReady()
    {
        if (!_storeReady)
        {
            throw new AcquisitionUnavailableException(_lastError ?? "Le service d'acquisition démarre ou est désactivé.");
        }
    }
}

/// <summary>Base de données d'acquisition non disponible (HTTP 503).</summary>
public sealed class AcquisitionUnavailableException(string message) : Exception(message);
