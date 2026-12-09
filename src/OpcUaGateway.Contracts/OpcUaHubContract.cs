namespace OpcUaGateway.Contracts;

/// <summary>
/// Contrat du hub SignalR temps réel. Les noms ci-dessous sont ceux à passer à
/// <c>HubConnection.InvokeAsync</c> / <c>HubConnection.On</c> côté client.
/// </summary>
public static class OpcUaHubContract
{
    /// <summary>Route relative du hub.</summary>
    public const string Route = "hubs/opcua";

    /// <summary>Méthodes du hub appelables par le client (voir <see cref="IOpcUaHub"/>).</summary>
    public static class Methods
    {
        public const string Subscribe = nameof(IOpcUaHub.Subscribe);
        public const string SubscribeEquipment = nameof(IOpcUaHub.SubscribeEquipment);
        public const string Unsubscribe = nameof(IOpcUaHub.Unsubscribe);
        public const string UnsubscribeAll = nameof(IOpcUaHub.UnsubscribeAll);
        public const string GetSubscriptions = nameof(IOpcUaHub.GetSubscriptions);
        public const string Read = nameof(IOpcUaHub.Read);
        public const string Write = nameof(IOpcUaHub.Write);
    }

    /// <summary>Messages envoyés par le serveur aux clients (voir <see cref="IOpcUaHubClient"/>).</summary>
    public static class Events
    {
        /// <summary>Changement de valeur d'un nœud suivi ; argument : <see cref="DataChangeDto"/>.</summary>
        public const string DataChange = nameof(IOpcUaHubClient.DataChange);
    }
}

/// <summary>Méthodes du hub /hubs/opcua appelables par un client. Implémentée par le hub côté serveur.</summary>
public interface IOpcUaHub
{
    /// <summary>
    /// S'abonne à une liste de nœuds. Retourne, pour chaque nœud, s'il est accepté et la dernière valeur connue
    /// (si le nœud était déjà suivi par un autre client) ; les valeurs suivantes arrivent par "DataChange".
    /// </summary>
    Task<IReadOnlyList<SubscribeResultDto>> Subscribe(string[] nodeIds);

    /// <summary>S'abonne à toutes les variables d'un équipement (exploration récursive sous le nœud).</summary>
    Task<EquipmentSubscriptionDto> SubscribeEquipment(string nodeId, int? maxVariables = null);

    /// <summary>Se désabonne de certains nœuds. Retourne les nœuds retirés.</summary>
    Task<IReadOnlyList<string>> Unsubscribe(string[] nodeIds);

    /// <summary>Se désabonne de tous les nœuds de la connexion. Retourne les nœuds retirés.</summary>
    Task<IReadOnlyList<string>> UnsubscribeAll();

    /// <summary>Nœuds suivis par la connexion.</summary>
    Task<IReadOnlyList<string>> GetSubscriptions();

    /// <summary>Lecture ponctuelle (même résultat que POST /api/nodes/read).</summary>
    Task<IReadOnlyList<NodeValueDto>> Read(string[] nodeIds);

    /// <summary>Écriture (même résultat que POST /api/nodes/write). Refusée si la clé d'API est en lecture seule.</summary>
    Task<IReadOnlyList<WriteResultDto>> Write(WriteItem[] items);
}

/// <summary>Messages envoyés par le hub aux clients connectés.</summary>
public interface IOpcUaHubClient
{
    /// <summary>Changement de valeur d'un nœud suivi (message "DataChange").</summary>
    Task DataChange(DataChangeDto change);
}
