using Microsoft.Extensions.Options;

namespace OpcUaGateway.TestApp.Services;

/// <summary>
/// Paramètres de connexion de l'onglet en cours (un par circuit Blazor) : URL de l'API, clé, transport de la clé.
/// Deux onglets peuvent ainsi tester en parallèle une clé lecture seule et une clé lecture/écriture.
/// </summary>
public sealed class GatewaySession
{
    public GatewaySession(IOptions<GatewayOptions> options)
    {
        Options = options.Value;
        BaseUrl = Options.BaseUrl;
        ApiKey = Options.ApiKeys.FirstOrDefault()?.Key ?? string.Empty;
    }

    public GatewayOptions Options { get; }

    public string BaseUrl { get; set; }

    public string ApiKey { get; set; }

    public KeyTransport KeyTransport { get; set; } = KeyTransport.Header;

    public bool HasKey => !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>Nom de la clé sélectionnée (si elle vient de la configuration).</summary>
    public string KeyLabel => Options.ApiKeys.FirstOrDefault(k => k.Key == ApiKey)?.Name ?? (HasKey ? "clé saisie" : "aucune clé");

    /// <summary>Construit l'URL absolue d'une route de l'API.</summary>
    public string Url(string relative) => BaseUrl.TrimEnd('/') + "/" + relative.TrimStart('/');

    /// <summary>Signalé quand l'URL ou la clé changent (rafraîchit le bandeau).</summary>
    public event Action? Changed;

    public void NotifyChanged() => Changed?.Invoke();

    /// <summary>Liste de NodeId par défaut, une par ligne.</summary>
    public string DefaultNodeIdsText => string.Join('\n', Options.DefaultNodeIds);
}
