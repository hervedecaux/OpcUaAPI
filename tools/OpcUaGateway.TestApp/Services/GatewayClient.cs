using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace OpcUaGateway.TestApp.Services;

/// <summary>Résultat d'un appel REST, affiché tel quel (requête, statut HTTP, durée, corps).</summary>
public sealed record ApiResult(
    string Method,
    string Url,
    string? RequestBody,
    int? StatusCode,
    string? Reason,
    long ElapsedMs,
    string? ContentType,
    string? Body,
    string? Error)
{
    public bool IsSuccess => StatusCode is >= 200 and < 300;

    /// <summary>Corps de la réponse en JSON, si c'en est.</summary>
    public JsonElement? Json
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Body))
            {
                return null;
            }
            try
            {
                using var doc = JsonDocument.Parse(Body);
                return doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}

/// <summary>Événement Server-Sent Events reçu.</summary>
public sealed record SseEvent(string Event, string Data);

/// <summary>Appels à l'API passerelle (REST et flux SSE) avec la clé de l'onglet en cours.</summary>
public sealed class GatewayClient(IHttpClientFactory factory, GatewaySession session)
{
    public const string HttpClientName = "gateway";
    private const string ApiKeyHeader = "X-Api-Key";

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    public Task<ApiResult> GetAsync(string relativeUrl, CancellationToken ct = default)
        => SendAsync(HttpMethod.Get, relativeUrl, null, ct);

    public Task<ApiResult> PostAsync(string relativeUrl, object body, CancellationToken ct = default)
        => SendAsync(HttpMethod.Post, relativeUrl, body, ct);

    public Task<ApiResult> PutAsync(string relativeUrl, object body, CancellationToken ct = default)
        => SendAsync(HttpMethod.Put, relativeUrl, body, ct);

    public Task<ApiResult> DeleteAsync(string relativeUrl, CancellationToken ct = default)
        => SendAsync(HttpMethod.Delete, relativeUrl, null, ct);

    public async Task<ApiResult> SendAsync(HttpMethod method, string relativeUrl, object? body, CancellationToken ct = default)
    {
        var url = BuildUrl(relativeUrl);
        string? requestBody = body is null ? null : JsonSerializer.Serialize(body, Json.Indented);
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(RequestTimeout);
            using var request = CreateRequest(method, url);
            if (body is not null)
            {
                request.Content = new StringContent(JsonSerializer.Serialize(body, Json.Web), Encoding.UTF8, "application/json");
            }

            using var response = await factory.CreateClient(HttpClientName).SendAsync(request, cts.Token);
            var text = await response.Content.ReadAsStringAsync(cts.Token);
            return new ApiResult(method.Method, url, requestBody, (int)response.StatusCode, response.ReasonPhrase, sw.ElapsedMilliseconds,
                response.Content.Headers.ContentType?.ToString(), text, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException)
        {
            return new ApiResult(method.Method, url, requestBody, null, null, sw.ElapsedMilliseconds, null, null, ex.Message);
        }
    }

    /// <summary>
    /// Ouvre un flux SSE et renvoie les événements au fil de l'eau. Lève <see cref="HttpRequestException"/> si la réponse n'est pas 200
    /// (le message contient le statut et le corps renvoyé par l'API, ex. 401).
    /// </summary>
    public async IAsyncEnumerable<SseEvent> StreamAsync(string relativeUrl, [EnumeratorCancellation] CancellationToken ct)
    {
        var url = BuildUrl(relativeUrl);
        using var request = CreateRequest(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var response = await factory.CreateClient(HttpClientName).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase} : {error}", null, response.StatusCode);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var eventName = "message";
        var data = new StringBuilder();
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null)
            {
                yield break; // Flux fermé par le serveur.
            }
            if (line.Length == 0)
            {
                if (data.Length > 0)
                {
                    yield return new SseEvent(eventName, data.ToString());
                }
                eventName = "message";
                data.Clear();
            }
            else if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                eventName = line[6..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0)
                {
                    data.Append('\n');
                }
                data.Append(line[5..].TrimStart());
            }
            // Lignes "id:", "retry:" et commentaires ":" ignorés.
        }
    }

    /// <summary>URL absolue, avec ?apiKey= si la clé passe par l'URL.</summary>
    public string BuildUrl(string relativeUrl, bool forceQueryKey = false)
    {
        var url = session.Url(relativeUrl);
        if (session.HasKey && (forceQueryKey || session.KeyTransport == KeyTransport.Query))
        {
            url += (url.Contains('?') ? "&" : "?") + "apiKey=" + Uri.EscapeDataString(session.ApiKey);
        }
        return url;
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url)
    {
        var request = new HttpRequestMessage(method, url);
        if (session.HasKey && session.KeyTransport == KeyTransport.Header)
        {
            request.Headers.Add(ApiKeyHeader, session.ApiKey);
        }
        return request;
    }

    /// <summary>Construit une chaîne de requête (valeurs encodées, valeurs nulles ou vides ignorées).</summary>
    public static string Query(params (string Name, object? Value)[] parameters)
    {
        var parts = parameters
            .Where(p => p.Value is not null && !(p.Value is string s && string.IsNullOrWhiteSpace(s)))
            .Select(p => p.Name + "=" + Uri.EscapeDataString(Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture)!));
        var query = string.Join('&', parts);
        return query.Length == 0 ? string.Empty : "?" + query;
    }

    /// <summary>Paramètre répété (ex. nodeId=...&amp;nodeId=...).</summary>
    public static IEnumerable<(string, object?)> Repeat(string name, IEnumerable<string> values)
        => values.Select(v => (name, (object?)v));
}
