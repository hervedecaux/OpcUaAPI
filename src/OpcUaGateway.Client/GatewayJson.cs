using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpcUaGateway.Client;

/// <summary>Options JSON alignées sur celles de l'API (camelCase, propriétés nulles omises, enums en texte).</summary>
public static class GatewayJson
{
    /// <summary>Options partagées (REST, SSE).</summary>
    public static JsonSerializerOptions Options { get; } = Configure(new JsonSerializerOptions());

    /// <summary>Appelé par le client généré pour configurer son sérialiseur.</summary>
    public static JsonSerializerOptions Configure(JsonSerializerOptions options)
    {
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.PropertyNameCaseInsensitive = true;
        options.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        return options;
    }
}
