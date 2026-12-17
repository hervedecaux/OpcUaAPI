using System.Text.Json.Serialization;

namespace OpcUaGateway.Contracts;

/// <summary>Type de bande morte appliqué à un nœud d'acquisition (sérialisé en texte : "None", "Absolute", "Percent").</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DeadbandKind>))]
public enum DeadbandKind
{
    /// <summary>Chaque changement de valeur est enregistré.</summary>
    None = 0,

    /// <summary>Enregistré si |nouvelle - dernière| > DeadbandValue (unité du tag).</summary>
    Absolute = 1,

    /// <summary>Enregistré si la variation dépasse DeadbandValue % de la plage EURange du tag (si le serveur la fournit).</summary>
    Percent = 2,
}

/// <summary>Nœud à monitorer par le service d'acquisition (persisté dans la table AcqNode).</summary>
public sealed record AcquisitionNode
{
    /// <summary>Clé technique, utilisée dans la table des échantillons.</summary>
    public int NodeKey { get; init; }

    /// <summary>NodeId OPC UA. La forme "nsu=..." est recommandée car stable entre redémarrages du serveur.</summary>
    public required string NodeId { get; init; }

    /// <summary>Libellé libre.</summary>
    public string? DisplayName { get; init; }

    /// <summary>Période d'échantillonnage demandée au serveur OPC UA (ms).</summary>
    public int SamplingIntervalMs { get; init; } = 1_000;

    /// <summary>Type de bande morte.</summary>
    public DeadbandKind DeadbandType { get; init; } = DeadbandKind.None;

    /// <summary>Valeur de la bande morte (unité du tag, ou % si <see cref="DeadbandKind.Percent"/>).</summary>
    public double DeadbandValue { get; init; }

    /// <summary>Acquisition active pour ce nœud.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Date de retrait de l'acquisition (null si le nœud est dans la liste). Renseignée par l'API, ignorée en écriture :
    /// un nœud retiré garde sa clé et son historique, et le ré-ajouter (PUT) le réactive avec la même clé.</summary>
    public DateTime? RemovedUtc { get; init; }
}

/// <summary>Échantillons orphelins : leur NodeKey ne correspond plus à aucun nœud (nœud supprimé physiquement).</summary>
/// <param name="NodeKey">Ancienne clé du nœud.</param>
/// <param name="SampleCount">Nombre d'échantillons.</param>
/// <param name="FirstSourceTime">Premier horodatage.</param>
/// <param name="LastSourceTime">Dernier horodatage.</param>
public sealed record OrphanSamplesDto(int NodeKey, long SampleCount, DateTime FirstSourceTime, DateTime LastSourceTime);

/// <summary>Échantillon renvoyé par l'API d'export.</summary>
public sealed record SampleDto(
    string NodeId,
    DateTime SourceTime,
    DateTime ServerTime,
    double? NumValue,
    string? TextValue,
    string StatusCode,
    bool IsGood);

/// <summary>État du service d'acquisition.</summary>
public sealed record AcquisitionStatusDto(
    bool Enabled,
    bool SubscriptionActive,
    int MonitoredNodes,
    int RejectedNodes,
    long SamplesReceived,
    long SamplesWritten,
    long SamplesDropped,
    int BufferedSamples,
    DateTime? LastWriteUtc,
    string? LastError,
    IReadOnlyList<NodeStateDto> Nodes);

/// <summary>État d'un nœud d'acquisition.</summary>
/// <param name="NodeId">NodeId du nœud.</param>
/// <param name="Monitored">Accepté par le serveur et suivi.</param>
/// <param name="Status">Good, code OPC UA de refus, "En attente" ou "Désactivé".</param>
/// <param name="SamplesReceived">Notifications reçues du serveur (avant application de la période côté API).</param>
/// <param name="LastSampleUtc">Réception de la dernière notification.</param>
/// <param name="RevisedSamplingIntervalMs">Période d'échantillonnage retenue par le serveur OPC UA (peut différer de la demande).</param>
public sealed record NodeStateDto(string NodeId, bool Monitored, string? Status, long SamplesReceived, DateTime? LastSampleUtc, double? RevisedSamplingIntervalMs = null);
