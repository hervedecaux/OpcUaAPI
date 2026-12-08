namespace OpcUaGateway.Api.Acquisition;

/// <summary>
/// Stockage des nœuds monitorés et des échantillons. Implémentation fournie : InterSystems IRIS.
/// </summary>
public interface ISampleStore
{
    /// <summary>Cible de connexion lisible pour les journaux (sans mot de passe), ex. "10.0.1.50:1972 / USER (utilisateur api)".</summary>
    string Target { get; }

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
}
