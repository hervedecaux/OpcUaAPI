using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using OpcUaGateway.Api.Acquisition;

namespace OpcUaGateway.Api.Controllers;

/// <summary>
/// Acquisition de données : liste des nœuds à enregistrer dans IRIS, état du service, export des échantillons.
/// </summary>
[ApiController]
[Route("api/acquisition")]
public sealed class AcquisitionController(AcquisitionService acquisition, ISampleStore store) : ControllerBase
{
    /// <summary>État du service : abonnement, compteurs (reçus, écrits, perdus), tampon, dernière erreur, état par nœud.</summary>
    [HttpGet("status")]
    public ActionResult<AcquisitionStatusDto> Status() => acquisition.GetStatus();

    /// <summary>Liste des nœuds monitorés.</summary>
    [HttpGet("nodes")]
    public ActionResult<IReadOnlyList<AcquisitionNode>> GetNodes() => Ok(acquisition.GetNodes());

    /// <summary>
    /// Ajoute un nœud à monitorer, ou met à jour ses paramètres (clé : nodeId). Pris en compte immédiatement.
    /// Exemple : { "nodeId": "ns=2;s=Channel1.Device1.Temperature", "samplingIntervalMs": 500, "deadbandType": "Absolute", "deadbandValue": 0.1 }
    /// </summary>
    [HttpPut("nodes")]
    public async Task<ActionResult<AcquisitionNode>> Upsert([FromBody] AcquisitionNode node, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(node.NodeId))
        {
            return ValidationProblem("nodeId est obligatoire.");
        }
        if (node.SamplingIntervalMs < 0 || node.DeadbandValue < 0 || (node.DeadbandType == DeadbandKind.Percent && node.DeadbandValue > 100))
        {
            return ValidationProblem("samplingIntervalMs et deadbandValue doivent être positifs (deadband en % : 0 à 100).");
        }
        return Ok(await acquisition.AddOrUpdateNodeAsync(node, ct));
    }

    /// <summary>Ajoute ou met à jour plusieurs nœuds en un appel.</summary>
    [HttpPut("nodes/batch")]
    public async Task<ActionResult<IReadOnlyList<AcquisitionNode>>> UpsertMany([FromBody] IReadOnlyList<AcquisitionNode> nodes, CancellationToken ct)
    {
        var result = new List<AcquisitionNode>(nodes.Count);
        foreach (var node in nodes)
        {
            result.Add(await acquisition.AddOrUpdateNodeAsync(node, ct));
        }
        return Ok(result);
    }

    /// <summary>Arrête le monitoring d'un nœud. Les échantillons déjà enregistrés sont conservés.</summary>
    [HttpDelete("nodes")]
    [ProducesResponseType(HttpStatus.Status204NoContent)]
    [ProducesResponseType(HttpStatus.Status404NotFound)]
    public async Task<IActionResult> Delete([FromQuery] string nodeId, CancellationToken ct)
        => await acquisition.RemoveNodeAsync(nodeId, ct) ? NoContent() : NotFound();

    /// <summary>
    /// Export des échantillons d'un nœud sur une période (UTC). format=json (défaut) ou csv.
    /// Exemple : /api/acquisition/samples?nodeId=ns=2;s=Temp&amp;from=2026-12-01T00:00:00Z&amp;to=2026-12-02T00:00:00Z&amp;format=csv
    /// </summary>
    [HttpGet("samples")]
    [Produces("application/json", "text/csv")]
    [ProducesResponseType<IReadOnlyList<SampleDto>>(HttpStatus.Status200OK, "application/json")]
    public async Task Samples(
        [FromQuery] string nodeId,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] int limit = 100_000,
        [FromQuery] string format = "json",
        CancellationToken ct = default)
    {
        var toUtc = (to ?? DateTime.UtcNow).ToUniversalTime();
        var fromUtc = (from ?? toUtc.AddHours(-1)).ToUniversalTime();
        var rows = store.QuerySamplesAsync(nodeId, fromUtc, toUtc, limit, ct);

        if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            Response.ContentType = "text/csv; charset=utf-8";
            Response.Headers.ContentDisposition = "attachment; filename=samples.csv";
            await Response.WriteAsync("nodeId;sourceTime;serverTime;numValue;textValue;statusCode;isGood\n", ct);
            await foreach (var s in rows)
            {
                var line = string.Join(';',
                    Csv(s.NodeId),
                    s.SourceTime.ToString("O", CultureInfo.InvariantCulture),
                    s.ServerTime.ToString("O", CultureInfo.InvariantCulture),
                    s.NumValue?.ToString("R", CultureInfo.InvariantCulture) ?? string.Empty,
                    Csv(s.TextValue),
                    s.StatusCode,
                    s.IsGood ? "1" : "0");
                await Response.WriteAsync(line + "\n", ct);
            }
            return;
        }

        Response.ContentType = "application/json; charset=utf-8";
        await System.Text.Json.JsonSerializer.SerializeAsync(Response.Body, rows,
            HttpContext.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>().Value.SerializerOptions, ct);
    }

    private static string Csv(string? value)
        => string.IsNullOrEmpty(value) ? string.Empty : "\"" + value.Replace("\"", "\"\"") + "\"";
}
