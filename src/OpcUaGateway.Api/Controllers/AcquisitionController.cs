using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using OpcUaGateway.Api.Acquisition;

namespace OpcUaGateway.Api.Controllers;

/// <summary>
/// Acquisition de données : liste des nœuds à enregistrer dans IRIS, état du service, export des échantillons,
/// historique décompressé et journal des interruptions.
/// </summary>
[ApiController]
[Route("api/acquisition")]
public sealed class AcquisitionController(
    AcquisitionService acquisition,
    ISampleStore store,
    OutageJournal journal,
    IOptions<AcquisitionOptions> options) : ControllerBase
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

    /// <summary>
    /// Historique décompressé d'un nœud entre deux dates (UTC), prêt pour un graphe.
    /// L'acquisition en deadband n'enregistre que les changements significatifs : la valeur est maintenue jusqu'au changement suivant,
    /// en partant de la dernière valeur connue avant <c>from</c>. Les interruptions du journal (perte OPC UA, arrêt de l'API,
    /// échantillons perdus) ne sont pas comblées : la valeur y est inconnue (qualité <c>Gap</c>, valeur null) jusqu'au prochain échantillon.
    /// Sans <c>stepMs</c> : un point par changement d'état plus un point final à <c>to</c> (tracé en escalier, « step-after »).
    /// Avec <c>stepMs</c> : un point tous les stepMs de <c>from</c> (inclus) à <c>to</c> (exclu).
    /// Exemple : /api/acquisition/history?nodeId=ns=2;s=Temp&amp;from=2026-12-01T00:00:00Z&amp;to=2026-12-02T00:00:00Z&amp;stepMs=60000
    /// </summary>
    /// <param name="nodeId">NodeId du nœud acquis.</param>
    /// <param name="from">Début (UTC), par défaut <c>to</c> - 1 h.</param>
    /// <param name="to">Fin (UTC), par défaut maintenant.</param>
    /// <param name="stepMs">Pas d'échantillonnage en ms (optionnel).</param>
    /// <param name="includeIrisOutages">Traiter aussi les coupures IRIS comme des trous. Par défaut non : pendant une coupure IRIS
    /// les échantillons sont gardés en mémoire puis écrits, seules les pertes effectives (source DataLoss) créent un trou.</param>
    /// <param name="ct">Annulation.</param>
    [HttpGet("history")]
    public async Task<ActionResult<NodeHistoryDto>> History(
        [FromQuery] string nodeId,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] int? stepMs,
        [FromQuery] bool includeIrisOutages = false,
        CancellationToken ct = default)
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(nodeId))
        {
            return ValidationProblem("nodeId est obligatoire.");
        }
        var toUtc = (to ?? DateTime.UtcNow).ToUniversalTime();
        var fromUtc = (from ?? toUtc.AddHours(-1)).ToUniversalTime();
        if (fromUtc >= toUtc)
        {
            return ValidationProblem("from doit être antérieur à to.");
        }
        TimeSpan? step = null;
        if (stepMs is not null)
        {
            if (stepMs <= 0)
            {
                return ValidationProblem("stepMs doit être strictement positif.");
            }
            step = TimeSpan.FromMilliseconds(stepMs.Value);
            var count = HistoryDecompressor.CountSteps(fromUtc, toUtc, step.Value);
            if (count > o.MaxHistoryPoints)
            {
                return ValidationProblem($"La période demande {count} points avec ce pas (maximum {o.MaxHistoryPoints}) : augmentez stepMs ou réduisez la période.");
            }
        }

        SampleDto? initial;
        var samples = new List<SampleDto>();
        try
        {
            initial = await store.GetLastSampleBeforeAsync(nodeId, fromUtc, ct);
            await foreach (var s in store.QuerySamplesAsync(nodeId, fromUtc, toUtc, o.MaxHistorySamples + 1, ct))
            {
                samples.Add(s);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new AcquisitionUnavailableException($"Lecture des échantillons impossible : {ex.Message}");
        }

        // Trop d'échantillons : la série s'arrête au premier échantillon non lu (il sera le premier de la requête suivante).
        var end = toUtc;
        var truncated = samples.Count > o.MaxHistorySamples;
        if (truncated)
        {
            end = samples[^1].SourceTime;
            samples.RemoveAt(samples.Count - 1);
        }

        var outages = await journal.QueryAsync(initial?.SourceTime ?? fromUtc, end, ct);
        var breaking = outages.Where(x => includeIrisOutages || x.Source != OutageSource.Iris);
        var segments = HistoryDecompressor.BuildSegments(initial, samples, breaking, fromUtc, end);
        var points = step is null
            ? HistoryDecompressor.ToChangePoints(segments, end)
            : HistoryDecompressor.ToSteppedPoints(segments, fromUtc, end, step.Value);

        return new NodeHistoryDto(
            nodeId,
            fromUtc,
            end,
            stepMs,
            samples.Count,
            truncated,
            points,
            outages.Where(x => x.EndUtc is null || x.EndUtc >= fromUtc).ToList());
    }

    /// <summary>
    /// Journal des interruptions qui recoupent une période (UTC, 7 derniers jours par défaut) :
    /// pertes OPC UA, coupures IRIS, arrêts de l'API, échantillons perdus. Début, fin (null si en cours), durée, source, cause.
    /// </summary>
    /// <param name="from">Début (UTC), par défaut <c>to</c> - 7 jours.</param>
    /// <param name="to">Fin (UTC), par défaut maintenant.</param>
    /// <param name="source">Filtre optionnel sur une ou plusieurs sources (OpcUa, Iris, Service, DataLoss).</param>
    /// <param name="ct">Annulation.</param>
    [HttpGet("outages")]
    public async Task<ActionResult<IReadOnlyList<OutageDto>>> Outages(
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] OutageSource[]? source,
        CancellationToken ct = default)
    {
        var toUtc = (to ?? DateTime.UtcNow).ToUniversalTime();
        var fromUtc = (from ?? toUtc.AddDays(-7)).ToUniversalTime();
        var outages = await journal.QueryAsync(fromUtc, toUtc, ct);
        return Ok(source is { Length: > 0 } ? outages.Where(x => source.Contains(x.Source)).ToList() : outages);
    }

    /// <summary>Interruptions en cours (connexion OPC UA ou IRIS perdue en ce moment).</summary>
    [HttpGet("outages/active")]
    public ActionResult<IReadOnlyList<OutageDto>> ActiveOutages() => Ok(journal.GetActive());

    private static string Csv(string? value)
        => string.IsNullOrEmpty(value) ? string.Empty : "\"" + value.Replace("\"", "\"\"") + "\"";
}
