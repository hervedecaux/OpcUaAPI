using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace OpcUaGateway.Api.Opc;

/// <summary>/health : Healthy si la session OPC UA est connectée.</summary>
public sealed class OpcUaHealthCheck(OpcUaSessionManager sessions) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        => Task.FromResult(sessions.IsConnected
            ? HealthCheckResult.Healthy($"Connecté à {sessions.Options.EndpointUrl}")
            : sessions.IsReconnecting
                ? HealthCheckResult.Degraded("Reconnexion en cours")
                : HealthCheckResult.Unhealthy($"Non connecté à {sessions.Options.EndpointUrl}"));
}
