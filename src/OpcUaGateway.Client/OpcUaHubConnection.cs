using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using OpcUaGateway.Contracts;

namespace OpcUaGateway.Client;

/// <summary>
/// Connexion typée au hub SignalR /hubs/opcua : méthodes de <see cref="IOpcUaHub"/> et événement <see cref="DataChange"/>.
/// Les noms de méthodes et de messages viennent de <see cref="OpcUaHubContract"/> (OpcUaGateway.Contracts).
/// </summary>
public sealed class OpcUaHubConnection : IOpcUaHub, IAsyncDisposable
{
    private readonly IDisposable _dataChangeHandler;

    public OpcUaHubConnection(HubConnection connection)
    {
        Connection = connection;
        _dataChangeHandler = connection.On<DataChangeDto>(OpcUaHubContract.Events.DataChange, change => DataChange?.Invoke(change));
    }

    /// <summary>
    /// Crée la connexion (non démarrée) vers <paramref name="baseUrl"/>/hubs/opcua, avec reconnexion automatique.
    /// La clé d'API est transmise par accessTokenFactory (en-tête Authorization: Bearer, ou ?access_token= en WebSocket).
    /// </summary>
    public static OpcUaHubConnection Create(Uri baseUrl, string? apiKey = null, Action<IHubConnectionBuilder>? configure = null)
    {
        var builder = new HubConnectionBuilder()
            .WithUrl(new Uri(GatewayUrl.Normalize(baseUrl), OpcUaHubContract.Route), options =>
            {
                if (!string.IsNullOrEmpty(apiKey))
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(apiKey);
                }
            })
            .WithAutomaticReconnect();
        configure?.Invoke(builder);
        return new OpcUaHubConnection(builder.Build());
    }

    /// <summary>Connexion SignalR sous-jacente (état, événements Reconnecting / Reconnected / Closed...).</summary>
    public HubConnection Connection { get; }

    /// <summary>Changement de valeur d'un nœud suivi (message "DataChange"). Appelé sur un thread du client SignalR.</summary>
    public event Action<DataChangeDto>? DataChange;

    /// <summary>Démarre la connexion.</summary>
    public Task StartAsync(CancellationToken cancellationToken = default) => Connection.StartAsync(cancellationToken);

    /// <summary>Arrête la connexion (les abonnements de la connexion sont libérés côté API).</summary>
    public Task StopAsync(CancellationToken cancellationToken = default) => Connection.StopAsync(cancellationToken);

    public Task<IReadOnlyList<SubscribeResultDto>> Subscribe(string[] nodeIds)
        => Connection.InvokeAsync<IReadOnlyList<SubscribeResultDto>>(OpcUaHubContract.Methods.Subscribe, (object)nodeIds);

    public Task<EquipmentSubscriptionDto> SubscribeEquipment(string nodeId, int? maxVariables = null)
        => Connection.InvokeAsync<EquipmentSubscriptionDto>(OpcUaHubContract.Methods.SubscribeEquipment, nodeId, maxVariables);

    public Task<IReadOnlyList<string>> Unsubscribe(string[] nodeIds)
        => Connection.InvokeAsync<IReadOnlyList<string>>(OpcUaHubContract.Methods.Unsubscribe, (object)nodeIds);

    public Task<IReadOnlyList<string>> UnsubscribeAll()
        => Connection.InvokeAsync<IReadOnlyList<string>>(OpcUaHubContract.Methods.UnsubscribeAll);

    public Task<IReadOnlyList<string>> GetSubscriptions()
        => Connection.InvokeAsync<IReadOnlyList<string>>(OpcUaHubContract.Methods.GetSubscriptions);

    public Task<IReadOnlyList<NodeValueDto>> Read(string[] nodeIds)
        => Connection.InvokeAsync<IReadOnlyList<NodeValueDto>>(OpcUaHubContract.Methods.Read, (object)nodeIds);

    public Task<IReadOnlyList<WriteResultDto>> Write(WriteItem[] items)
        => Connection.InvokeAsync<IReadOnlyList<WriteResultDto>>(OpcUaHubContract.Methods.Write, (object)items);

    public async ValueTask DisposeAsync()
    {
        _dataChangeHandler.Dispose();
        await Connection.DisposeAsync().ConfigureAwait(false);
    }
}
