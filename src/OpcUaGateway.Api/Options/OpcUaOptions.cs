namespace OpcUaGateway.Api.Options;

/// <summary>
/// Paramètres de connexion au serveur OPC UA (section "OpcUa" de appsettings.json).
/// </summary>
public sealed class OpcUaOptions
{
    public const string SectionName = "OpcUa";

    /// <summary>URL du serveur. Kepware écoute par défaut sur opc.tcp://&lt;hôte&gt;:49320</summary>
    public string EndpointUrl { get; set; } = "opc.tcp://localhost:49320";

    /// <summary>Nom d'application OPC UA du client (apparaît dans le certificat).</summary>
    public string ApplicationName { get; set; } = "OpcUaGateway";

    /// <summary>True : choisit l'endpoint le plus sécurisé (Sign / SignAndEncrypt). False : SecurityMode None.</summary>
    public bool UseSecurity { get; set; } = true;

    /// <summary>Accepte automatiquement le certificat du serveur s'il n'est pas encore approuvé. À éviter en production.</summary>
    public bool AutoAcceptUntrustedCertificates { get; set; }

    /// <summary>
    /// Refuse les certificats serveur signés en SHA1 (défaut : true, recommandé).
    /// Certains Kepware anciens ont un certificat SHA1 : mettre false le temps de régénérer le certificat en SHA256.
    /// </summary>
    public bool RejectSha1SignedCertificates { get; set; } = true;

    /// <summary>Taille de clé minimale acceptée pour le certificat serveur (bits). Abaisser à 1024 pour un certificat Kepware ancien.</summary>
    public ushort MinimumCertificateKeySize { get; set; } = 2048;

    /// <summary>Dossier racine des magasins de certificats (own, trusted, issuer, rejected).</summary>
    public string PkiRoot { get; set; } = "pki";

    /// <summary>Utilisateur OPC UA (laisser vide pour une session anonyme).</summary>
    public string? UserName { get; set; }

    public string? Password { get; set; }

    public uint SessionTimeoutMs { get; set; } = 60_000;

    public int OperationTimeoutMs { get; set; } = 15_000;

    /// <summary>Délai entre deux tentatives de reconnexion.</summary>
    public int ReconnectPeriodMs { get; set; } = 5_000;

    /// <summary>Intervalle de publication par défaut des abonnements.</summary>
    public int DefaultPublishingIntervalMs { get; set; } = 1_000;
}

/// <summary>
/// Protection de l'API REST par clés (en-tête X-Api-Key). Désactivée si aucune clé n'est configurée.
/// </summary>
public sealed class ApiSecurityOptions
{
    public const string SectionName = "ApiSecurity";

    public List<ApiKeyEntry> Keys { get; set; } = [];
}

/// <summary>Une clé d'API attribuée à un client (appli web, classeur Excel...).</summary>
public sealed class ApiKeyEntry
{
    /// <summary>Nom du client, repris dans les journaux.</summary>
    public string Name { get; set; } = string.Empty;

    public string Key { get; set; } = string.Empty;

    /// <summary>False : lecture seule (écriture et appel de méthodes refusés, HTTP 403).</summary>
    public bool CanWrite { get; set; }
}
