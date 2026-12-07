using Opc.Ua;
using Microsoft.AspNetCore.SignalR;
using OpcUaGateway.Api.Models;
using OpcUaGateway.Api.Opc;

namespace OpcUaGateway.Api.Realtime;

/// <summary>Configuration du hub SignalR (section "Realtime").</summary>
public sealed class RealtimeOptions
{
    public const string SectionName = "Realtime";

    /// <summary>Intervalle de publication de l'abonnement partagé (défaut : OpcUa:DefaultPublishingIntervalMs).</summary>
    public int? PublishingIntervalMs { get; set; }

    /// <summary>Intervalle d'échantillonnage des nœuds (défaut : l'intervalle de publication).</summary>
    public int? SamplingIntervalMs { get; set; }

    /// <summary>Nombre maximal de nœuds suivis par une connexion.</summary>
    public int MaxNodesPerConnection { get; set; } = 5_000;

    /// <summary>Période de vérification de l'abonnement (recréation après une perte de session OPC UA).</summary>
    public int SupervisionIntervalMs { get; set; } = 5_000;
}

/// <summary>Résultat d'abonnement d'un nœud. Status : "Good", "Pending" (serveur OPC UA indisponible, suivi dès son retour) ou code Bad.</summary>
public sealed record SubscribeResultDto(string NodeId, bool Ok, string Status, DataChangeDto? LastValue, string? Error = null);

public sealed record EquipmentSubscriptionDto(
    string NodeId,
    bool Truncated,
    IReadOnlyList<VariableInfoDto> Variables,
    IReadOnlyList<SubscribeResultDto> Results);

public sealed record RealtimeNodeDto(string NodeId, int Clients, string Status, DateTime? LastSourceTimestamp);

public sealed record RealtimeStatusDto(bool SubscriptionCreated, int Connections, int NodeCount, IReadOnlyList<RealtimeNodeDto> Nodes);

/// <summary>Traduit les erreurs OPC UA en HubException (message lisible côté client au lieu d'une erreur générique).</summary>
public sealed class OpcUaHubFilter(ILogger<OpcUaHubFilter> logger) : IHubFilter
{
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext context, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        try
        {
            return await next(context);
        }
        catch (OpcUaUnavailableException ex)
        {
            logger.LogWarning("SignalR {Method} : {Message}", context.HubMethodName, ex.Message);
            throw new HubException($"Serveur OPC UA indisponible : {ex.Message}");
        }
        catch (ServiceResultException ex)
        {
            throw new HubException($"Erreur OPC UA {OpcUaClientService.StatusCodeName(ex.StatusCode)} : {ex.Message}");
        }
        catch (ArgumentException ex)
        {
            throw new HubException($"Requête invalide : {ex.Message}");
        }
    }
}
