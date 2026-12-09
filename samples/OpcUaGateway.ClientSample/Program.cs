// Exemple de consommation de l'API OPC UA Gateway avec le client généré.
// Usage : dotnet run --project samples/OpcUaGateway.ClientSample -- [urlApi] [cléApi] [nodeId...]
// Par défaut : http://localhost:5145, sans clé, nœuds du serveur de démo (tools/OpcUaDemoServer).

using OpcUaGateway.Client;
using OpcUaGateway.Contracts;

var baseUrl = new Uri(args.ElementAtOrDefault(0) ?? "http://localhost:5145/");
var apiKey = args.ElementAtOrDefault(1) is { Length: > 0 } k and not "-" ? k : null;
string[] nodeIds = args.Length > 2 ? args[2..] : ["ns=2;s=Demo.Temperature", "ns=2;s=Demo.Counter"];

// ---------------------------------------------------------------- REST (client NSwag)
// Dans une application ASP.NET Core : services.AddOpcUaGatewayClient(baseUrl, apiKey) puis injecter INodesClient, etc.
using var http = new HttpClient { BaseAddress = baseUrl, Timeout = Timeout.InfiniteTimeSpan };
if (apiKey is not null)
{
    http.DefaultRequestHeaders.Add(ApiKey.HeaderName, apiKey);
}

var server = new ServerClient(http);
var nodes = new NodesClient(http);
var subscriptions = new SubscriptionsClient(http);

try
{
    ServerStatusDto status = await server.GetStatusAsync();
    Console.WriteLine($"Serveur {status.ProductName} {status.SoftwareVersion} ({status.EndpointUrl}) : connecté={status.Connected}");

    IReadOnlyList<NodeValueDto> values = await nodes.ReadValuesAsync(new ReadValuesRequest(nodeIds));
    foreach (var v in values)
    {
        Console.WriteLine($"  {v.NodeId} = {v.Value} ({v.DataType}, {v.StatusCode})");
    }
}
catch (GatewayApiException ex)
{
    // Erreurs HTTP (401 clé invalide, 404 nœud inconnu, 503 serveur OPC UA indisponible...) : corps ProblemDetails dans ex.Response.
    Console.WriteLine($"Erreur API {ex.StatusCode} : {ex.Response}");
    return 1;
}

// ---------------------------------------------------------------- SSE
Console.WriteLine("\nSSE : 5 changements de valeur...");
using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
{
    var count = 0;
    await foreach (DataChangeDto change in subscriptions.StreamDataChangesAsync(nodeIds, publishingIntervalMs: 500, cancellationToken: cts.Token))
    {
        Console.WriteLine($"  [SSE] {change.NodeId} = {change.Value} ({change.StatusCode}) à {change.SourceTimestamp:HH:mm:ss.fff}");
        if (++count == 5)
        {
            break; // Sortir de la boucle ferme le flux et libère l'abonnement côté API.
        }
    }
}

// ---------------------------------------------------------------- SignalR (contrat IOpcUaHub)
Console.WriteLine("\nSignalR : 5 changements de valeur...");
await using var hub = OpcUaHubConnection.Create(baseUrl, apiKey);
var received = new TaskCompletionSource();
var hubCount = 0;
hub.DataChange += change =>
{
    Console.WriteLine($"  [SignalR] {change.NodeId} = {change.Value} ({change.StatusCode}) à {change.SourceTimestamp:HH:mm:ss.fff}");
    if (Interlocked.Increment(ref hubCount) == 5)
    {
        received.TrySetResult();
    }
};

await hub.StartAsync();
IReadOnlyList<SubscribeResultDto> results = await hub.Subscribe(nodeIds);
foreach (var r in results)
{
    Console.WriteLine($"  Abonnement {r.NodeId} : {(r.Ok ? "OK" : "refusé")} ({r.Status}{(r.Error is null ? "" : ", " + r.Error)})");
}

await Task.WhenAny(received.Task, Task.Delay(TimeSpan.FromSeconds(30)));
await hub.UnsubscribeAll();
await hub.StopAsync();
return 0;
