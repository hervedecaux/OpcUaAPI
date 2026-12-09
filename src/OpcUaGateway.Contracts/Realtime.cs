namespace OpcUaGateway.Contracts;

/// <summary>Résultat d'abonnement d'un nœud. Status : "Good", "Pending" (serveur OPC UA indisponible, suivi dès son retour) ou code Bad.</summary>
public sealed record SubscribeResultDto(string NodeId, bool Ok, string Status, DataChangeDto? LastValue, string? Error = null);

/// <summary>Résultat de <see cref="IOpcUaHub.SubscribeEquipment"/> : variables de l'équipement et résultats d'abonnement.</summary>
public sealed record EquipmentSubscriptionDto(
    string NodeId,
    bool Truncated,
    IReadOnlyList<VariableInfoDto> Variables,
    IReadOnlyList<SubscribeResultDto> Results);

/// <summary>Nœud suivi par le hub SignalR, avec le nombre de clients abonnés.</summary>
public sealed record RealtimeNodeDto(string NodeId, int Clients, string Status, DateTime? LastSourceTimestamp);

/// <summary>État de l'abonnement partagé du hub SignalR (GET /api/subscriptions/hub).</summary>
public sealed record RealtimeStatusDto(bool SubscriptionCreated, int Connections, int NodeCount, IReadOnlyList<RealtimeNodeDto> Nodes);
