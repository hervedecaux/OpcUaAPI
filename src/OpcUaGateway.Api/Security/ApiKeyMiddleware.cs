using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using OpcUaGateway.Api.Options;

namespace OpcUaGateway.Api.Security;

/// <summary>
/// Protection de l'API par clés (en-tête X-Api-Key, ou paramètre ?apiKey= pour EventSource qui ne gère pas les en-têtes).
/// Le hub SignalR (/hubs) est protégé de la même façon ; il accepte aussi la clé passée par accessTokenFactory
/// (en-tête Authorization: Bearer, ou ?access_token= pour les WebSockets).
/// Chaque clé a un nom et un droit : lecture seule ou lecture/écriture.
/// Inactive si ApiSecurity:Keys est vide. Peut être remplacée plus tard par JWT / Entra ID sans toucher aux contrôleurs.
/// </summary>
public sealed class ApiKeyMiddleware(RequestDelegate next, IOptions<ApiSecurityOptions> options, ILogger<ApiKeyMiddleware> logger)
{
    private const string HeaderName = ApiKey.HeaderName;

    /// <summary>Revendication posée sur l'utilisateur quand la clé autorise l'écriture (vérifiée par le hub SignalR).</summary>
    public const string WriteClaim = "opcua:write";

    /// <summary>Préfixes protégés : API REST et hubs SignalR.</summary>
    private static readonly PathString[] ProtectedPrefixes = ["/api", "/hubs"];

    private readonly (ApiKeyEntry Entry, byte[] Bytes)[] _keys = options.Value.Keys
        .Where(k => !string.IsNullOrWhiteSpace(k.Key))
        .Select(k => (k, Encoding.UTF8.GetBytes(k.Key)))
        .ToArray();

    /// <summary>Routes qui modifient l'état du serveur OPC UA ou la configuration de l'acquisition.</summary>
    private static readonly PathString[] WriteRoutes = ["/api/nodes/write", "/api/nodes/call"];

    private static bool IsWriteRequest(HttpRequest request)
        => WriteRoutes.Any(r => request.Path.StartsWithSegments(r))
           || (request.Path.StartsWithSegments("/api/acquisition") && !HttpMethods.IsGet(request.Method));

    public async Task InvokeAsync(HttpContext context)
    {
        if (_keys.Length == 0 || !ProtectedPrefixes.Any(p => context.Request.Path.StartsWithSegments(p)))
        {
            await next(context);
            return;
        }

        var provided = context.Request.Headers[HeaderName].FirstOrDefault() ?? context.Request.Query[ApiKey.QueryParameter].FirstOrDefault();
        if (provided is null && context.Request.Path.StartsWithSegments("/hubs"))
        {
            provided = BearerToken(context.Request) ?? context.Request.Query[ApiKey.AccessTokenQueryParameter].FirstOrDefault();
        }
        var entry = provided is null ? null : Find(Encoding.UTF8.GetBytes(provided));
        if (entry is null)
        {
            await Reject(context, HttpStatus.Status401Unauthorized, "Clé d'API manquante ou invalide.");
            return;
        }

        if (!entry.CanWrite && IsWriteRequest(context.Request))
        {
            logger.LogWarning("Écriture refusée pour le client {Client} (clé en lecture seule) : {Path}", entry.Name, context.Request.Path);
            await Reject(context, HttpStatus.Status403Forbidden, "Cette clé d'API est en lecture seule.");
            return;
        }

        context.Items["ApiClient"] = entry.Name;
        // Identité du client : reprise par SignalR (Context.User) pour toute la durée de la connexion.
        List<Claim> claims = [new(ClaimTypes.Name, entry.Name)];
        if (entry.CanWrite)
        {
            claims.Add(new Claim(WriteClaim, "true"));
        }
        context.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "ApiKey"));

        using (logger.BeginScope(new Dictionary<string, object> { ["ApiClient"] = entry.Name }))
        {
            await next(context);
        }
    }

    private static string? BearerToken(HttpRequest request)
    {
        var header = request.Headers.Authorization.FirstOrDefault();
        return header is not null && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header["Bearer ".Length..].Trim() : null;
    }

    private ApiKeyEntry? Find(byte[] provided)
    {
        ApiKeyEntry? match = null;
        foreach (var (entry, bytes) in _keys)
        {
            // Comparaison à temps constant, sans sortie anticipée.
            if (CryptographicOperations.FixedTimeEquals(provided, bytes))
            {
                match ??= entry;
            }
        }
        return match;
    }

    private static Task Reject(HttpContext context, int status, string title)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new { title, status });
    }
}
