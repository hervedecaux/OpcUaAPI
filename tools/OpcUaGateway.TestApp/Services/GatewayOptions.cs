namespace OpcUaGateway.TestApp.Services;

/// <summary>Configuration de l'application de test (section "Gateway" de appsettings.json).</summary>
public sealed class GatewayOptions
{
    public const string SectionName = "Gateway";

    /// <summary>URL de base de l'API passerelle, ex. http://localhost:5145.</summary>
    public string BaseUrl { get; set; } = "http://localhost:5145";

    /// <summary>Clés d'API proposées dans la liste déroulante (une clé lecture seule et une clé lecture/écriture, par exemple).</summary>
    public List<NamedApiKey> ApiKeys { get; set; } = [];

    /// <summary>NodeId proposés par défaut dans les formulaires (serveur de démo : ns=2;s=Demo.*).</summary>
    public List<string> DefaultNodeIds { get; set; } = [];

    /// <summary>Nœud d'équipement proposé par défaut (abonnement SignalR par équipement, exploration).</summary>
    public string DefaultEquipmentNodeId { get; set; } = "ns=2;s=Channel1.Device1";

    /// <summary>Méthode OPC UA proposée par défaut.</summary>
    public string DefaultMethodObjectId { get; set; } = "ns=2;s=Demo";
    public string DefaultMethodId { get; set; } = "ns=2;s=Demo.Add";
    public string DefaultMethodArguments { get; set; } = "[2, 3]";

    /// <summary>Accepte un certificat HTTPS non approuvé (certificat de développement, certificat auto-signé). Jamais en production.</summary>
    public bool AcceptAnyServerCertificate { get; set; }
}

public sealed class NamedApiKey
{
    public string Name { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
}

/// <summary>Façon de transmettre la clé d'API aux routes REST.</summary>
public enum KeyTransport
{
    /// <summary>En-tête X-Api-Key (cas normal).</summary>
    Header,

    /// <summary>Paramètre ?apiKey= (comme EventSource dans un navigateur).</summary>
    Query,

    /// <summary>Aucune clé (pour vérifier le refus 401).</summary>
    None,
}

/// <summary>Façon de transmettre la clé d'API au hub SignalR.</summary>
public enum HubKeyTransport
{
    /// <summary>En-tête X-Api-Key (clients .NET).</summary>
    Header,

    /// <summary>Paramètre ?apiKey= dans l'URL du hub.</summary>
    Query,

    /// <summary>accessTokenFactory : Authorization: Bearer, ou ?access_token= pour les WebSockets (clients JavaScript).</summary>
    AccessToken,

    /// <summary>Aucune clé (pour vérifier le refus 401).</summary>
    None,
}
