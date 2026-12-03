using Microsoft.AspNetCore.Mvc;
using Opc.Ua;
using OpcUaGateway.Api.Models;
using OpcUaGateway.Api.Opc;

namespace OpcUaGateway.Api.Controllers;

/// <summary>État de la connexion et informations sur le serveur OPC UA.</summary>
[ApiController]
[Route("api/server")]
public sealed class ServerController(OpcUaSessionManager sessions) : ControllerBase
{
    /// <summary>État de la connexion, état et horloge du serveur, espaces de noms.</summary>
    [HttpGet("status")]
    public async Task<ActionResult<ServerStatusDto>> GetStatus(CancellationToken ct)
    {
        var session = await sessions.GetSessionAsync(ct);

        var toRead = new ReadValueIdCollection(new[]
        {
            Variables.Server_ServerStatus_State,
            Variables.Server_ServerStatus_CurrentTime,
            Variables.Server_ServerStatus_BuildInfo_ProductName,
            Variables.Server_ServerStatus_BuildInfo_SoftwareVersion,
        }.Select(id => new ReadValueId { NodeId = id, AttributeId = Attributes.Value }));

        var response = await session.ReadAsync(null, 0, TimestampsToReturn.Neither, toRead, ct);
        var r = response.Results;

        var endpoint = session.Endpoint;
        return new ServerStatusDto(
            endpoint.EndpointUrl,
            sessions.IsConnected,
            sessions.IsReconnecting,
            endpoint.SecurityMode.ToString(),
            SecurityPolicies.GetDisplayName(endpoint.SecurityPolicyUri),
            r[0].Value is int state ? ((ServerState)state).ToString() : null,
            r[1].Value as DateTime?,
            r[2].Value as string,
            r[3].Value as string,
            session.NamespaceUris.ToArray());
    }
}
