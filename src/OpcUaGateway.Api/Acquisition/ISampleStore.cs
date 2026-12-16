namespace OpcUaGateway.Api.Acquisition;

/// <summary>
/// Stockage des nœuds monitorés et des échantillons. Implémentation fournie : InterSystems IRIS.
/// </summary>
public interface ISampleStore
{
    /// <summary>Crée les tables et index s'ils n'existent pas.</summary>
    Task EnsureSchemaAsync(CancellationToken ct);

    Task<IReadOnlyList<AcquisitionNode>> GetNodesAsync(CancellationToken ct);

    /// <summary>Ajoute ou met à jour un nœud (clé : NodeId). Retourne le nœud avec sa NodeKey.</summary>
    Task<AcquisitionNode> UpsertNodeAsync(AcquisitionNode node, CancellationToken ct);

    /// <summary>Retire un nœud de la liste. Les échantillons déjà enregistrés sont conservés.</summary>
    Task<bool> DeleteNodeAsync(string nodeId, CancellationToken ct);

    /// <summary>Insère un lot d'échantillons dans une transaction.</summary>
    Task WriteBatchAsync(IReadOnlyList<Sample> samples, CancellationToken ct);

    /// <summary>Lit les échantillons d'un nœud sur une période (bornes UTC, from inclus, to exclu).</summary>
    IAsyncEnumerable<SampleDto> QuerySamplesAsync(string nodeId, DateTime fromUtc, DateTime toUtc, int limit, CancellationToken ct);

    /// <summary>Dernier échantillon d'un nœud strictement antérieur à une date (valeur initiale d'une série décompressée).</summary>
    Task<SampleDto?> GetLastSampleBeforeAsync(string nodeId, DateTime beforeUtc, CancellationToken ct);
}

/// <summary>
/// Journal des interruptions (table ConnectionLog) et signe de vie de l'API (table ServiceState).
/// Les tables sont créées par <see cref="ISampleStore.EnsureSchemaAsync"/>.
/// </summary>
public interface IOutageStore
{
    /// <summary>Ajoute ou met à jour une interruption (clé : Id).</summary>
    Task SaveOutageAsync(OutageRecord outage, CancellationToken ct);

    /// <summary>Interruptions qui recoupent [fromUtc, toUtc], y compris celles encore ouvertes.</summary>
    Task<IReadOnlyList<OutageRecord>> QueryOutagesAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct);

    /// <summary>Interruptions restées ouvertes (EndTime NULL), par exemple après un arrêt brutal de l'API.</summary>
    Task<IReadOnlyList<OutageRecord>> GetOpenOutagesAsync(CancellationToken ct);

    /// <summary>Dernier signe de vie enregistré et indicateur d'arrêt propre, null au tout premier démarrage.</summary>
    Task<(DateTime LastAliveUtc, bool CleanShutdown)?> ReadServiceStateAsync(CancellationToken ct);

    /// <summary>Enregistre le signe de vie de l'API.</summary>
    Task WriteServiceStateAsync(DateTime aliveUtc, bool cleanShutdown, CancellationToken ct);
}
