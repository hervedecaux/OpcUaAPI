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

    /// <summary>
    /// Enregistre au plus une valeur par période d'échantillonnage du nœud, même si le serveur OPC UA notifie plus souvent
    /// (la valeur la plus récente de la période est gardée, avec son horodatage). false : chaque notification est enregistrée.
    /// </summary>
    public bool EnforceSamplingInterval { get; set; } = true;

    /// <summary>Période d'écriture du signe de vie de l'API dans IRIS (table ServiceState). Au redémarrage, la période
    /// entre le dernier signe de vie et le démarrage est journalisée comme interruption (source Service).
    /// Sert aussi à détecter une perte de la base IRIS même quand aucun échantillon n'est écrit.</summary>
    public int HeartbeatIntervalMs { get; set; } = 15_000;

    /// <summary>Nombre maximal d'échantillons lus pour une requête d'historique décompressé.</summary>
    public int MaxHistorySamples { get; set; } = 500_000;

    /// <summary>Nombre maximal de points renvoyés en mode « pas fixe » (stepMs).</summary>
    public int MaxHistoryPoints { get; set; } = 100_000;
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
