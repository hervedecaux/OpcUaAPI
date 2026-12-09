namespace OpcUaGateway.Contracts;

/// <summary>Transport de la clé d'API (identique pour REST, SSE et SignalR).</summary>
public static class ApiKey
{
    /// <summary>En-tête HTTP portant la clé (moyen recommandé).</summary>
    public const string HeaderName = "X-Api-Key";

    /// <summary>Paramètre de requête accepté pour les clients qui ne peuvent pas poser d'en-tête (EventSource du navigateur).</summary>
    public const string QueryParameter = "apiKey";

    /// <summary>Paramètre de requête utilisé par SignalR (accessTokenFactory) pour les WebSockets ; l'en-tête "Authorization: Bearer" est aussi accepté.</summary>
    public const string AccessTokenQueryParameter = "access_token";
}
