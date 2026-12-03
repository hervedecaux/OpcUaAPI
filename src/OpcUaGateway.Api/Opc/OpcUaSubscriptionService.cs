using System.Threading.Channels;
using Opc.Ua;
using Opc.Ua.Client;
using OpcUaGateway.Api.Models;

namespace OpcUaGateway.Api.Opc;

/// <summary>
/// Crée des abonnements OPC UA (monitored items) dont les changements de valeur
/// sont poussés dans un canal, consommé par le flux Server-Sent Events.
/// </summary>
public sealed class OpcUaSubscriptionService(OpcUaSessionManager sessions, ILogger<OpcUaSubscriptionService> logger)
{
    public async IAsyncEnumerable<DataChangeDto> StreamAsync(
        IReadOnlyList<string> nodeIds,
        int? publishingIntervalMs,
        int? samplingIntervalMs,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var session = await sessions.GetSessionAsync(ct);
        var channel = Channel.CreateBounded<DataChangeDto>(new BoundedChannelOptions(1_000)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });

        var interval = publishingIntervalMs ?? sessions.Options.DefaultPublishingIntervalMs;
        var subscription = new Subscription(sessions.Telemetry, new SubscriptionOptions
        {
            DisplayName = $"api-stream-{Guid.NewGuid():N}",
            PublishingEnabled = true,
            PublishingInterval = interval,
            KeepAliveCount = 10,
            LifetimeCount = 100,
            TimestampsToReturn = TimestampsToReturn.Both,
        });

        foreach (var text in nodeIds)
        {
            var nodeId = OpcUaClientService.ParseNodeId(session, text);
            var item = new MonitoredItem(sessions.Telemetry, new MonitoredItemOptions
            {
                DisplayName = text,
                StartNodeId = nodeId,
                AttributeId = Attributes.Value,
                SamplingInterval = samplingIntervalMs ?? interval,
                QueueSize = 10,
                DiscardOldest = true,
                MonitoringMode = MonitoringMode.Reporting,
            });
            item.Notification += (monitoredItem, e) =>
            {
                if (e.NotificationValue is MonitoredItemNotification n)
                {
                    var context = monitoredItem.Subscription?.Session?.MessageContext ?? sessions.CurrentSession?.MessageContext ?? session.MessageContext;
                    var dto = OpcUaClientService.ToDto(monitoredItem.DisplayName, n.Value, context);
                    channel.Writer.TryWrite(new DataChangeDto(dto.NodeId, dto.Value, dto.StatusCode, dto.IsGood, dto.SourceTimestamp));
                }
            };
            subscription.AddItem(item);
        }

        session.AddSubscription(subscription);
        try
        {
            await subscription.CreateAsync(ct);
            logger.LogInformation("Abonnement {Id} créé ({Count} nœud(s), {Interval} ms).", subscription.Id, nodeIds.Count, interval);

            // Signale les nœuds refusés par le serveur (NodeId inconnu, etc.).
            foreach (var item in subscription.MonitoredItems.Where(i => ServiceResult.IsBad(i.Status.Error)))
            {
                yield return new DataChangeDto(item.DisplayName, null, OpcUaClientService.StatusCodeName(item.Status.Error!.StatusCode), false, null);
            }

            await foreach (var change in channel.Reader.ReadAllAsync(ct))
            {
                yield return change;
            }
        }
        finally
        {
            channel.Writer.TryComplete();
            var subscriptionId = subscription.Id;
            try
            {
                var current = sessions.CurrentSession ?? session;
                await current.RemoveSubscriptionAsync(subscription, CancellationToken.None);
                logger.LogInformation("Abonnement {Id} supprimé.", subscriptionId);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Erreur à la suppression de l'abonnement.");
            }
            subscription.Dispose();
        }
    }
}
