# OpcUaGateway.Contracts

Contrats de l'API OPC UA Gateway, partagés entre l'API et les applications consommatrices :

- **DTO REST** : `NodeValueDto`, `WriteValuesRequest`, `BrowseResultDto`, `AcquisitionNode`,
  `NodeHistoryDto` (historique décompressé), `OutageDto` (journal des interruptions), etc. (JSON camelCase) ;
- **Hub SignalR** `/hubs/opcua` : `OpcUaHubContract` (route, noms des méthodes et des messages),
  `IOpcUaHub` (méthodes appelables) et `IOpcUaHubClient` (message `DataChange`) ;
- **Flux SSE** `GET /api/subscriptions/stream` : `SseStream` (route, paramètres, événement `datachange`, `BuildUrl`) ;
- **Clé d'API** : `ApiKey` (en-tête `X-Api-Key`, paramètres `apiKey` et `access_token`).

Aucune dépendance hors du framework (.NET 8 ou plus récent).

```csharp
connection.On<DataChangeDto>(OpcUaHubContract.Events.DataChange, c => Console.WriteLine($"{c.NodeId} = {c.Value}"));
var results = await connection.InvokeAsync<IReadOnlyList<SubscribeResultDto>>(OpcUaHubContract.Methods.Subscribe, (object)nodeIds);
```

Pour un client prêt à l'emploi (REST généré, SSE, SignalR typé), voir le package `OpcUaGateway.Client`.
