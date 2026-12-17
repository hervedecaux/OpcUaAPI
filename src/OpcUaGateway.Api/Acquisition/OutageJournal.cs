using Microsoft.Extensions.Options;

namespace OpcUaGateway.Api.Acquisition;

/// <summary>
/// Journal des interruptions de l'acquisition (table IRIS ConnectionLog).
///
/// Sources :
///  - OpcUa : keep-alive en échec ou connexion impossible, jusqu'à la reconnexion (signalé par <see cref="Opc.OpcUaSessionManager"/>) ;
///  - Iris : échec d'écriture ou de connexion à la base, jusqu'à la première écriture réussie ;
///  - Service : API arrêtée, du dernier signe de vie (table ServiceState, écrit toutes les HeartbeatIntervalMs) au redémarrage ;
///  - DataLoss : échantillons perdus (tampon plein, arrêt avec tampon non vidé), sur la plage de leurs horodatages.
///
/// Les interruptions sont gardées en mémoire et écrites dès que la base est accessible :
/// une coupure IRIS est donc enregistrée à son retour. Une interruption en cours a une fin NULL dans la table.
/// </summary>
public sealed class OutageJournal(IOutageStore store, IOptions<AcquisitionOptions> options, ILogger<OutageJournal> logger) : BackgroundService
{
    private readonly AcquisitionOptions _options = options.Value;
    private readonly object _lock = new();
    private readonly Dictionary<OutageSource, OutageRecord> _open = [];
    private readonly Dictionary<string, OutageRecord> _unsaved = new(StringComparer.Ordinal);
    private readonly DateTime _startedUtc = DateTime.UtcNow;
    private readonly TaskCompletionSource _storeReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim _wake = new(0);

    // Fenêtre des échantillons perdus non encore journalisée.
    private DateTime? _lossFrom;
    private DateTime? _lossTo;
    private long _lossCount;

    /// <summary>La base est prête (schéma créé) : le journal peut écrire.</summary>
    public void MarkStoreReady() => _storeReady.TrySetResult();

    /// <summary>Ouvre une interruption pour cette source si aucune n'est en cours.</summary>
    public void ReportDown(OutageSource source, string cause, DateTime? atUtc = null)
    {
        lock (_lock)
        {
            if (_open.ContainsKey(source))
            {
                return;
            }
            var outage = OutageRecord.Open(source, atUtc ?? DateTime.UtcNow, cause);
            _open[source] = outage;
            _unsaved[outage.Id] = outage;
        }
        logger.LogWarning("Interruption {Source} : début ({Cause}).", source, cause);
        _wake.Release();
    }

    /// <summary>Clôt l'interruption en cours pour cette source.</summary>
    public void ReportUp(OutageSource source, string endCause)
    {
        OutageRecord? outage;
        lock (_lock)
        {
            if (!_open.Remove(source, out outage))
            {
                return;
            }
            outage.Close(DateTime.UtcNow, endCause);
            _unsaved[outage.Id] = outage;
        }
        logger.LogInformation("Interruption {Source} : fin après {Duration:0.0} s ({EndCause}).", source, outage.DurationSeconds, endCause);
        _wake.Release();
    }

    /// <summary>Un échantillon a été perdu (appelé pour chaque échantillon retiré du tampon sans être écrit).</summary>
    public void ReportSampleLost(DateTime sourceTimeUtc)
    {
        lock (_lock)
        {
            _lossFrom = _lossFrom is { } f && f <= sourceTimeUtc ? f : sourceTimeUtc;
            _lossTo = _lossTo is { } t && t >= sourceTimeUtc ? t : sourceTimeUtc;
            _lossCount++;
        }
    }

    /// <summary>Journalise les échantillons perdus depuis le dernier appel (une interruption DataLoss).</summary>
    public void FlushSampleLoss(string reason)
    {
        OutageRecord outage;
        lock (_lock)
        {
            if (_lossCount == 0 || _lossFrom is null || _lossTo is null)
            {
                return;
            }
            outage = OutageRecord.Open(OutageSource.DataLoss, _lossFrom.Value, $"{_lossCount} échantillon(s) perdu(s) : {reason}");
            outage.Close(_lossTo.Value, "Plage des horodatages des échantillons perdus");
            _unsaved[outage.Id] = outage;
            _lossFrom = _lossTo = null;
            _lossCount = 0;
        }
        logger.LogError("Interruption DataLoss : {Cause} ({From:O} à {To:O}).", outage.Cause, outage.StartUtc, outage.EndUtc);
        _wake.Release();
    }

    /// <summary>Interruptions en cours (mémoire).</summary>
    public IReadOnlyList<OutageDto> GetActive()
    {
        var now = DateTime.UtcNow;
        lock (_lock)
        {
            return _open.Values.OrderBy(o => o.StartUtc).Select(o => o.ToDto(now)).ToList();
        }
    }

    /// <summary>
    /// Interruptions qui recoupent [fromUtc, toUtc] : celles de la base complétées par celles pas encore écrites
    /// (en cours ou en attente du retour de la base).
    /// </summary>
    public async Task<IReadOnlyList<OutageDto>> QueryAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        var byId = new Dictionary<string, OutageRecord>(StringComparer.Ordinal);
        if (_storeReady.Task.IsCompleted)
        {
            try
            {
                foreach (var o in await store.QueryOutagesAsync(fromUtc, toUtc, ct))
                {
                    byId[o.Id] = o;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new AcquisitionUnavailableException($"Lecture du journal des interruptions impossible : {ex.Message}");
            }
        }

        lock (_lock)
        {
            foreach (var o in _unsaved.Values.Concat(_open.Values))
            {
                if (o.StartUtc < toUtc && (o.EndUtc is null || o.EndUtc >= fromUtc))
                {
                    byId[o.Id] = o.Clone();
                }
            }
        }

        var now = DateTime.UtcNow;
        return byId.Values.OrderBy(o => o.StartUtc).Select(o => o.ToDto(now)).ToList();
    }

    // ---------- Écriture en tâche de fond ----------

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled || string.IsNullOrWhiteSpace(_options.ConnectionString))
        {
            logger.LogInformation("Journal des interruptions non persisté (acquisition désactivée ou base non configurée) : journalisation dans les logs uniquement.");
            return;
        }

        try
        {
            await _storeReady.Task.WaitAsync(stoppingToken);
            await RecordPreviousShutdownAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var nextHeartbeat = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            var ok = await FlushAsync(stoppingToken);
            if (ok && DateTime.UtcNow >= nextHeartbeat)
            {
                ok = await TryStoreAsync(ct => store.WriteServiceStateAsync(DateTime.UtcNow, false, ct), stoppingToken);
                if (ok)
                {
                    nextHeartbeat = DateTime.UtcNow.AddMilliseconds(Math.Max(1_000, _options.HeartbeatIntervalMs));
                }
            }

            try
            {
                // Réveil dès qu'une interruption est signalée, sinon au plus tard au prochain signe de vie (ou nouvel essai).
                var wait = ok ? nextHeartbeat - DateTime.UtcNow : TimeSpan.FromSeconds(5);
                await _wake.WaitAsync(wait < TimeSpan.FromMilliseconds(200) ? TimeSpan.FromMilliseconds(200) : wait, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        // Arrêt de l'API : dernières écritures et signe de vie « arrêt propre ».
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        if (await FlushAsync(timeout.Token))
        {
            await TryStoreAsync(ct => store.WriteServiceStateAsync(DateTime.UtcNow, true, ct), timeout.Token);
        }
    }

    /// <summary>Au démarrage : journalise la période d'arrêt de l'API et clôt les interruptions restées ouvertes.</summary>
    private async Task RecordPreviousShutdownAsync(CancellationToken ct)
    {
        try
        {
            var state = await store.ReadServiceStateAsync(ct);
            if (state is not { } previous)
            {
                return; // Premier démarrage.
            }

            foreach (var stale in await store.GetOpenOutagesAsync(ct))
            {
                stale.Close(previous.LastAliveUtc, "Clôturée au redémarrage de l'API (fin = dernier signe de vie)");
                lock (_lock)
                {
                    _unsaved[stale.Id] = stale;
                }
            }

            var outage = OutageRecord.Open(OutageSource.Service, previous.LastAliveUtc, previous.CleanShutdown
                ? "Arrêt de l'API"
                : "Arrêt inattendu de l'API (plantage, recyclage IIS, arrêt du serveur...) : début = dernier signe de vie");
            outage.Close(_startedUtc, "Redémarrage de l'API");
            lock (_lock)
            {
                _unsaved[outage.Id] = outage;
            }
            logger.LogWarning("Interruption Service : API arrêtée de {From:O} à {To:O} ({Cause}).", outage.StartUtc, outage.EndUtc, outage.Cause);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Journal des interruptions : lecture de l'état précédent impossible ({Message}).", ex.Message);
        }
    }

    /// <summary>Écrit les interruptions en attente. Retourne false si la base est injoignable.</summary>
    private async Task<bool> FlushAsync(CancellationToken ct)
    {
        List<OutageRecord> pending;
        lock (_lock)
        {
            pending = _unsaved.Values.Select(o => o.Clone()).ToList();
        }

        foreach (var outage in pending)
        {
            if (!await TryStoreAsync(c => store.SaveOutageAsync(outage, c), ct))
            {
                return false;
            }
            lock (_lock)
            {
                // Retire de la liste si l'interruption n'a pas changé entre-temps (sinon elle sera réécrite au prochain passage).
                if (_unsaved.TryGetValue(outage.Id, out var current) && current.EndUtc == outage.EndUtc)
                {
                    _unsaved.Remove(outage.Id);
                }
            }
        }
        return true;
    }

    private async Task<bool> TryStoreAsync(Func<CancellationToken, Task> action, CancellationToken ct)
    {
        try
        {
            await action(ct);
            ReportUp(OutageSource.Iris, "Base de nouveau accessible");
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            ReportDown(OutageSource.Iris, ex.Message);
            return false;
        }
    }
}
