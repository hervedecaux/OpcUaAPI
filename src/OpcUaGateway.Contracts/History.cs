using System.Text.Json.Serialization;

namespace OpcUaGateway.Contracts;

/// <summary>Origine d'une interruption enregistrée dans le journal des connexions (sérialisée en texte).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OutageSource>))]
public enum OutageSource
{
    /// <summary>Perte de la session OPC UA (keep-alive en échec, connexion impossible). Aucune valeur n'est reçue pendant l'interruption.</summary>
    OpcUa = 0,

    /// <summary>Base IRIS injoignable. Les échantillons restent en tampon mémoire et sont écrits au retour de la base :
    /// pas de perte de données tant que le tampon ne déborde pas (voir <see cref="DataLoss"/>).</summary>
    Iris = 1,

    /// <summary>API arrêtée (arrêt normal, redémarrage IIS, plantage) : période entre le dernier signe de vie et le redémarrage.</summary>
    Service = 2,

    /// <summary>Échantillons perdus (tampon mémoire plein pendant une longue coupure IRIS, arrêt avec tampon non vidé).
    /// La période couvre les horodatages des échantillons perdus.</summary>
    DataLoss = 3,
}

/// <summary>Une interruption du journal des connexions (table ConnectionLog).</summary>
/// <param name="Id">Identifiant de l'interruption.</param>
/// <param name="Source">Origine de l'interruption.</param>
/// <param name="StartUtc">Début de l'interruption (UTC).</param>
/// <param name="EndUtc">Fin de l'interruption (UTC), null si elle est toujours en cours.</param>
/// <param name="DurationSeconds">Durée en secondes (jusqu'à maintenant si l'interruption est en cours).</param>
/// <param name="Cause">Cause constatée au début (message d'erreur, code OPC UA...).</param>
/// <param name="EndCause">Comment l'interruption s'est terminée (reconnexion, redémarrage...).</param>
public sealed record OutageDto(
    string Id,
    OutageSource Source,
    DateTime StartUtc,
    DateTime? EndUtc,
    double DurationSeconds,
    string Cause,
    string? EndCause);

/// <summary>Qualité d'un point d'historique décompressé (sérialisée en texte).</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HistoryQuality>))]
public enum HistoryQuality
{
    /// <summary>Valeur connue : dernier échantillon de bonne qualité, maintenu jusqu'au changement suivant (principe du deadband).</summary>
    Good = 0,

    /// <summary>Dernier échantillon de qualité incertaine (StatusCode Uncertain) : valeur fournie et maintenue, à interpréter avec prudence.</summary>
    Uncertain = 1,

    /// <summary>Le dernier échantillon reçu est de mauvaise qualité (StatusCode Bad) : valeur inconnue.</summary>
    Bad = 2,

    /// <summary>Interruption de l'acquisition (OPC UA, arrêt de l'API, perte d'échantillons) : la valeur n'est PAS maintenue,
    /// elle est inconnue jusqu'au prochain échantillon.</summary>
    Gap = 3,

    /// <summary>Aucun échantillon avant ce point (nœud pas encore acquis).</summary>
    NoData = 4,
}

/// <summary>Point d'une série décompressée.</summary>
/// <param name="Time">Instant du point (UTC).</param>
/// <param name="Value">Valeur numérique (booléens en 0/1), null si la qualité n'est pas Good/Uncertain ou si la valeur n'est pas numérique.</param>
/// <param name="TextValue">Valeur non numérique (texte, JSON), null sinon.</param>
/// <param name="Quality">Qualité du point.</param>
/// <param name="SampleTime">Horodatage source de l'échantillon enregistré qui donne la valeur (différent de Time si la valeur est maintenue).</param>
public sealed record HistoryPointDto(
    DateTime Time,
    double? Value,
    string? TextValue,
    HistoryQuality Quality,
    DateTime? SampleTime);

/// <summary>Historique décompressé d'un nœud entre deux dates, prêt pour un graphe.</summary>
/// <param name="NodeId">NodeId demandé.</param>
/// <param name="FromUtc">Début de la période (inclus).</param>
/// <param name="ToUtc">Fin de la période.</param>
/// <param name="StepMs">Pas d'échantillonnage demandé, null en mode « changements » (un point par changement d'état, à tracer en escalier).</param>
/// <param name="SampleCount">Nombre d'échantillons enregistrés lus sur la période.</param>
/// <param name="Truncated">true si la période contient plus d'échantillons que la limite : la série s'arrête au dernier échantillon lu.</param>
/// <param name="Points">Points de la série, par ordre chronologique.</param>
/// <param name="Outages">Interruptions qui recoupent la période (pour les afficher en zones grisées).</param>
public sealed record NodeHistoryDto(
    string NodeId,
    DateTime FromUtc,
    DateTime ToUtc,
    int? StepMs,
    int SampleCount,
    bool Truncated,
    IReadOnlyList<HistoryPointDto> Points,
    IReadOnlyList<OutageDto> Outages);
