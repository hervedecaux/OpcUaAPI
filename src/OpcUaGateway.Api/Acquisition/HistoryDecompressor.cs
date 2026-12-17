namespace OpcUaGateway.Api.Acquisition;

/// <summary>
/// Décompression d'une série acquise en deadband : entre deux échantillons, la valeur n'a pas varié de plus que la bande morte,
/// on la maintient donc jusqu'au changement suivant (interpolation « en escalier »).
///
/// Règle de maintien : une valeur est maintenue depuis l'horodatage de son échantillon jusqu'au prochain échantillon,
/// SAUF si une interruption commence entre les deux (perte OPC UA, arrêt de l'API, échantillons perdus) :
/// à partir du début de l'interruption la valeur est inconnue (<see cref="HistoryQuality.Gap"/>) jusqu'au prochain échantillon.
/// Un échantillon reçu pendant une interruption (valeurs mises en file par le serveur puis transmises à la reconnexion)
/// reste valable : un échantillon enregistré fait toujours foi.
/// À la création (ou recréation après reconnexion) de l'abonnement OPC UA, le serveur envoie la valeur courante :
/// la série redevient donc connue dès le retour de la connexion.
/// </summary>
public static class HistoryDecompressor
{
    /// <summary>État de la série à partir d'un instant donné.</summary>
    public readonly record struct Segment(DateTime Start, double? Value, string? TextValue, HistoryQuality Quality, DateTime? SampleTime);

    /// <summary>
    /// Construit les segments à valeur constante sur [from, end).
    /// </summary>
    /// <param name="initial">Dernier échantillon strictement antérieur à <paramref name="from"/> (valeur initiale), ou null.</param>
    /// <param name="samples">Échantillons de [from, end), triés par SourceTime.</param>
    /// <param name="outages">Interruptions à prendre en compte (seul leur début compte).</param>
    /// <param name="from">Début de la période (inclus).</param>
    /// <param name="end">Fin de la période (exclue).</param>
    public static List<Segment> BuildSegments(SampleDto? initial, IReadOnlyList<SampleDto> samples, IEnumerable<OutageDto> outages, DateTime from, DateTime end)
    {
        var breaks = outages.Select(o => o.StartUtc).Order().ToList();

        // État au début de la période.
        Segment first;
        if (initial is null)
        {
            first = new Segment(from, null, null, HistoryQuality.NoData, null);
        }
        else if (breaks.Any(b => b > initial.SourceTime && b <= from))
        {
            first = new Segment(from, null, null, HistoryQuality.Gap, null);
        }
        else
        {
            first = FromSample(initial) with { Start = from };
        }

        var segments = new List<Segment> { first };

        // Événements de la période : débuts d'interruption puis échantillons (à instant égal, l'échantillon l'emporte).
        var events = breaks.Where(b => b > from && b < end).Select(b => (Time: b, Order: 0, Sample: (SampleDto?)null))
            .Concat(samples.Where(s => s.SourceTime >= from && s.SourceTime < end).Select(s => (Time: s.SourceTime, Order: 1, Sample: (SampleDto?)s)))
            .OrderBy(e => e.Time).ThenBy(e => e.Order);

        foreach (var (time, _, sample) in events)
        {
            var next = sample is null
                ? new Segment(time, null, null, HistoryQuality.Gap, null)
                : FromSample(sample);

            var last = segments[^1];
            if (next.Start == last.Start)
            {
                segments[^1] = next; // Plusieurs événements au même instant : le dernier l'emporte.
            }
            else if (!SameState(last, next))
            {
                segments.Add(next);
            }
        }

        // Fusionne d'éventuels segments devenus identiques après remplacement.
        for (var i = segments.Count - 1; i > 0; i--)
        {
            if (SameState(segments[i - 1], segments[i]))
            {
                segments.RemoveAt(i);
            }
        }

        return segments;
    }

    /// <summary>Mode « changements » : un point au début de chaque segment, plus un point final à <paramref name="end"/>
    /// qui prolonge le dernier état (à tracer en escalier, « step-after »).</summary>
    public static List<HistoryPointDto> ToChangePoints(IReadOnlyList<Segment> segments, DateTime end)
    {
        var points = segments.Select(ToPoint).ToList();
        if (segments.Count > 0 && segments[^1].Start < end)
        {
            points.Add(ToPoint(segments[^1] with { Start = end }));
        }
        return points;
    }

    /// <summary>Mode « pas fixe » : un point tous les <paramref name="step"/> à partir de <paramref name="from"/> (inclus) jusqu'à <paramref name="end"/> (exclu).</summary>
    public static List<HistoryPointDto> ToSteppedPoints(IReadOnlyList<Segment> segments, DateTime from, DateTime end, TimeSpan step)
    {
        var points = new List<HistoryPointDto>();
        var index = 0;
        for (var t = from; t < end; t += step)
        {
            while (index + 1 < segments.Count && segments[index + 1].Start <= t)
            {
                index++;
            }
            points.Add(ToPoint(segments[index] with { Start = t }));
        }
        return points;
    }

    /// <summary>Nombre de points du mode « pas fixe ».</summary>
    public static long CountSteps(DateTime from, DateTime end, TimeSpan step)
        => end <= from ? 0 : (long)Math.Ceiling((end - from).Ticks / (double)step.Ticks);

    private static Segment FromSample(SampleDto s)
    {
        var hasValue = s.NumValue is not null || s.TextValue is not null;
        var quality = s.IsGood ? HistoryQuality.Good
            : hasValue && s.StatusCode.StartsWith("Uncertain", StringComparison.Ordinal) ? HistoryQuality.Uncertain
            : HistoryQuality.Bad;
        return quality == HistoryQuality.Bad
            ? new Segment(s.SourceTime, null, null, quality, s.SourceTime)
            : new Segment(s.SourceTime, s.NumValue, s.TextValue, quality, s.SourceTime);
    }

    private static bool SameState(Segment a, Segment b)
        => a.Quality == b.Quality && a.SampleTime == b.SampleTime && a.Value == b.Value && a.TextValue == b.TextValue;

    private static HistoryPointDto ToPoint(Segment s) => new(s.Start, s.Value, s.TextValue, s.Quality, s.SampleTime);
}
