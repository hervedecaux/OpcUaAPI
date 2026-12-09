using Microsoft.Extensions.DependencyInjection;
using OpcUaGateway.Contracts;

namespace OpcUaGateway.Client;

/// <summary>Enregistrement des clients REST typés dans l'injection de dépendances (IHttpClientFactory).</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Enregistre <see cref="INodesClient"/>, <see cref="IServerClient"/>, <see cref="IAcquisitionClient"/> et
    /// <see cref="ISubscriptionsClient"/>, configurés avec l'URL de l'API et la clé d'API (en-tête X-Api-Key).
    /// </summary>
    public static IServiceCollection AddOpcUaGatewayClient(this IServiceCollection services, Uri baseUrl, string? apiKey = null)
    {
        void Configure(HttpClient http)
        {
            http.BaseAddress = GatewayUrl.Normalize(baseUrl);
            if (!string.IsNullOrEmpty(apiKey))
            {
                http.DefaultRequestHeaders.Add(ApiKey.HeaderName, apiKey);
            }
        }

        services.AddHttpClient<INodesClient, NodesClient>(Configure);
        services.AddHttpClient<IServerClient, ServerClient>(Configure);
        services.AddHttpClient<IAcquisitionClient, AcquisitionClient>(Configure);
        // Flux SSE : pas de délai global (la connexion reste ouverte tant que l'appelant lit le flux).
        services.AddHttpClient<ISubscriptionsClient, SubscriptionsClient>(http =>
        {
            Configure(http);
            http.Timeout = Timeout.InfiniteTimeSpan;
        });
        return services;
    }
}
