using Opc.Ua;

namespace OpcUaGateway.Api.Opc;

/// <summary>
/// Branche les journaux du SDK OPC UA sur le logging ASP.NET Core.
/// </summary>
public sealed class OpcUaTelemetry(ILoggerFactory loggerFactory) : TelemetryContextBase(loggerFactory);
