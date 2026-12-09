namespace OpcUaGateway.Client;

internal static class GatewayUrl
{
    /// <summary>Ajoute le '/' final pour que les routes relatives ("api/...", "hubs/opcua") se combinent avec un éventuel chemin virtuel IIS.</summary>
    public static Uri Normalize(Uri baseUrl)
        => baseUrl.AbsoluteUri.EndsWith('/') ? baseUrl : new Uri(baseUrl.AbsoluteUri + "/");
}
