# OpcUaGateway.Client

Client C# typé de l'API OPC UA Gateway (.NET 8 ou plus récent).

- **REST** : `NodesClient`, `ServerClient`, `AcquisitionClient`, `SubscriptionsClient` (et leurs interfaces),
  générés par NSwag depuis la spec OpenAPI ; les DTO sont ceux de `OpcUaGateway.Contracts`.
  Erreurs HTTP : `GatewayApiException` (`StatusCode`, `Response` = corps ProblemDetails).
- **SSE** : `subscriptionsClient.StreamDataChangesAsync(nodeIds)` → `IAsyncEnumerable<DataChangeDto>`.
- **SignalR** : `OpcUaHubConnection.Create(baseUrl, apiKey)` → méthodes de `IOpcUaHub` et événement `DataChange`.

```csharp
// Injection de dépendances (ASP.NET Core, Blazor, worker...)
builder.Services.AddOpcUaGatewayClient(new Uri("https://serveur/opcua-gateway/"), apiKey);

// puis, dans un service :
public sealed class MaPage(INodesClient nodes, ISubscriptionsClient subscriptions) { ... }
var valeurs = await nodes.ReadValuesAsync(new ReadValuesRequest(["ns=2;s=Canal1.Automate1.Temp"]));
await foreach (var change in subscriptions.StreamDataChangesAsync(["ns=2;s=Canal1.Automate1.Temp"], cancellationToken: ct)) { ... }

// SignalR
await using var hub = OpcUaHubConnection.Create(new Uri("https://serveur/opcua-gateway/"), apiKey);
hub.DataChange += c => Console.WriteLine($"{c.NodeId} = {c.Value}");
await hub.StartAsync();
await hub.Subscribe(["ns=2;s=Canal1.Automate1.Temp"]);
```
