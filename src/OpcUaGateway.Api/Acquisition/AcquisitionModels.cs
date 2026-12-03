using System.Text.Json.Serialization;

namespace OpcUaGateway.Api.Acquisition;

/// <summary>Paramètres du service d'acquisition (section "Acquisition" de appsettings.json).</summary>
public sealed class AcquisitionOptions
{
    public const string SectionName = "Acquisition";

    /// <summary>Active le service d'acquisition en tâche de fond.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Chaîne de connexion IRIS, ex. "Server=localhost;Port=1972;Namespace=USER;User ID=...;Password=..."</summary>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>Schéma SQL IRIS des tables créées par l'API.</summary>
    public string Schema { get; set; } = "OpcUa";

    /// <summary>Nombre maximal d'échantillons par transaction d'écriture.</summary>
    public int BatchSize { get; set; } = 500;

    /// <summary>Délai maximal avant écriture d'un lot incomplet.</summary>
    public int FlushIntervalMs { get; set; } = 1_000;

    /// <summary>Taille du tampon mémoire. Si IRIS est indisponible trop longtemps, les plus anciens échantillons sont perdus (compteur "dropped").</summary>
    public int MaxBufferSize { get; set; } = 200_000;

    /// <summary>Intervalle de publication de l'abonnement OPC UA d'acquisition.</summary>
    public int PublishingIntervalMs { get; set; } = 1_000;

    /// <summary>Taille de file par nœud côté serveur OPC UA (évite de perdre des échantillons entre deux publications).</summary>
    public uint QueueSize { get; set; } = 100;

    /// <summary>Période de vérification de l'abonnement (recréé si la session OPC UA a été reconstruite).</summary>
    public int SupervisionIntervalMs { get; set; } = 5_000;
}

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

/// <summary>Nœud à monitorer (persisté dans la table AcqNode).</summary>
public sealed record AcquisitionNode
{
    /// <summary>Clé technique, utilisée dans la table des échantillons.</summary>
    public int NodeKey { get; init; }

    /// <summary>NodeId OPC UA. La forme "nsu=..." est recommandée car stable entre redémarrages du serveur.</summary>
    public required string NodeId { get; init; }

    public string? DisplayName { get; init; }

    /// <summary>Période d'échantillonnage demandée au serveur OPC UA (ms).</summary>
    public int SamplingIntervalMs { get; init; } = 1_000;

    public DeadbandKind DeadbandType { get; init; } = DeadbandKind.None;

    public double DeadbandValue { get; init; }

    public bool Enabled { get; init; } = true;
}

/// <summary>Un échantillon enregistré.</summary>
public sealed record Sample(
    int NodeKey,
    DateTime SourceTime,
    DateTime ServerTime,
    double? NumValue,
    string? TextValue,
    uint StatusCode,
    bool IsGood);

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

public sealed record NodeStateDto(string NodeId, bool Monitored, string? Status, long SamplesReceived, DateTime? LastSampleUtc);
