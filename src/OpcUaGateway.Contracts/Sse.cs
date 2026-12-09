namespace OpcUaGateway.Contracts;

/// <summary>
/// Flux Server-Sent Events GET /api/subscriptions/stream.
/// Chaque changement de valeur est émis sous la forme :
/// <code>
/// event: datachange
/// data: {"nodeId":"ns=2;s=Demo.Temperature","value":21.5,"statusCode":"Good","isGood":true,"sourceTimestamp":"..."}
/// </code>
/// Le champ data est un <see cref="DataChangeDto"/> sérialisé en JSON camelCase (propriétés nulles omises).
/// </summary>
public static class SseStream
{
    /// <summary>Route relative du flux.</summary>
    public const string Route = "api/subscriptions/stream";

    /// <summary>Type MIME du flux.</summary>
    public const string ContentType = "text/event-stream";

    /// <summary>Paramètre de requête répétable : un NodeId par occurrence.</summary>
    public const string NodeIdParameter = "nodeId";

    /// <summary>Paramètre facultatif : intervalle de publication OPC UA (ms).</summary>
    public const string PublishingIntervalParameter = "publishingIntervalMs";

    /// <summary>Paramètre facultatif : intervalle d'échantillonnage OPC UA (ms).</summary>
    public const string SamplingIntervalParameter = "samplingIntervalMs";

    /// <summary>Événements émis sur le flux.</summary>
    public static class Events
    {
        /// <summary>Changement de valeur ; data = <see cref="DataChangeDto"/>.</summary>
        public const string DataChange = "datachange";
    }

    /// <summary>
    /// Construit l'URL relative du flux, ex. <c>api/subscriptions/stream?nodeId=ns%3D2%3Bs%3DTemp&amp;publishingIntervalMs=500</c>.
    /// </summary>
    public static string BuildUrl(IEnumerable<string> nodeIds, int? publishingIntervalMs = null, int? samplingIntervalMs = null)
    {
        var query = nodeIds.Select(n => $"{NodeIdParameter}={Uri.EscapeDataString(n)}").ToList();
        if (query.Count == 0)
        {
            throw new ArgumentException("Au moins un NodeId est requis.", nameof(nodeIds));
        }
        if (publishingIntervalMs is { } p)
        {
            query.Add($"{PublishingIntervalParameter}={p}");
        }
        if (samplingIntervalMs is { } s)
        {
            query.Add($"{SamplingIntervalParameter}={s}");
        }
        return $"{Route}?{string.Join('&', query)}";
    }
}
