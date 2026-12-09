using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using OpcUaGateway.Contracts;

namespace OpcUaGateway.Client;

/// <summary>Lecture typée du flux SSE GET /api/subscriptions/stream.</summary>
public static class SubscriptionsClientExtensions
{
    /// <summary>
    /// Ouvre le flux SSE et renvoie chaque changement de valeur (événement <see cref="SseStream.Events.DataChange"/>).
    /// Le flux reste ouvert jusqu'à l'annulation du jeton ; l'abonnement OPC UA côté API est alors supprimé.
    /// </summary>
    public static async IAsyncEnumerable<DataChangeDto> StreamDataChangesAsync(
        this ISubscriptionsClient client,
        IEnumerable<string> nodeIds,
        int? publishingIntervalMs = null,
        int? samplingIntervalMs = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var response = await client.StreamAsync(nodeIds, publishingIntervalMs, samplingIntervalMs, cancellationToken).ConfigureAwait(false);

        var parser = SseParser.Create(response.Stream, (eventType, data) =>
            eventType == SseStream.Events.DataChange ? JsonSerializer.Deserialize<DataChangeDto>(data, GatewayJson.Options) : null);

        await foreach (var item in parser.EnumerateAsync(cancellationToken).ConfigureAwait(false))
        {
            if (item.Data is { } change)
            {
                yield return change;
            }
        }
    }
}
