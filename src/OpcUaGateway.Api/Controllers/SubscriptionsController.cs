using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using OpcUaGateway.Api.Opc;
using OpcUaGateway.Api.Realtime;

namespace OpcUaGateway.Api.Controllers;

/// <summary>Suivi temps réel des valeurs via Server-Sent Events (text/event-stream).</summary>
[ApiController]
[Route("api/subscriptions")]
public sealed class SubscriptionsController(OpcUaSubscriptionService subscriptions) : ControllerBase
{
    /// <summary>État de l'abonnement partagé du hub SignalR /hubs/opcua : nœuds suivis et nombre de clients par nœud.</summary>
    [HttpGet("hub")]
    public Task<RealtimeStatusDto> HubStatus([FromServices] SharedSubscriptionManager shared, CancellationToken ct)
        => shared.GetStatusAsync(ct);

    /// <summary>
    /// Ouvre un flux SSE : un événement "datachange" est émis à chaque changement de valeur.
    /// Exemple : GET /api/subscriptions/stream?nodeId=ns=2;s=Temp&amp;nodeId=ns=2;s=Pression&amp;publishingIntervalMs=500
    /// Côté navigateur : new EventSource(url). L'abonnement OPC UA est supprimé à la fermeture du flux.
    /// Format des événements : voir SseStream dans OpcUaGateway.Contracts (data = DataChangeDto en JSON).
    /// </summary>
    [HttpGet("stream")]
    [Produces("text/event-stream")]
    [ProducesResponseType<Stream>(HttpStatus.Status200OK, "text/event-stream")]
    public async Task Stream(
        [FromQuery] string[] nodeId,
        [FromQuery] int? publishingIntervalMs,
        [FromQuery] int? samplingIntervalMs,
        CancellationToken ct)
    {
        if (nodeId.Length == 0)
        {
            Response.StatusCode = HttpStatus.Status400BadRequest;
            await Response.WriteAsync("Au moins un paramètre nodeId est requis.", ct);
            return;
        }

        Response.Headers.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";

        var json = HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions;

        try
        {
            await foreach (var change in subscriptions.StreamAsync(nodeId, publishingIntervalMs, samplingIntervalMs, ct))
            {
                await Response.WriteAsync($"event: {SseStream.Events.DataChange}\ndata: {JsonSerializer.Serialize(change, json)}\n\n", ct);
                await Response.Body.FlushAsync(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Client déconnecté : rien à faire.
        }
    }
}
