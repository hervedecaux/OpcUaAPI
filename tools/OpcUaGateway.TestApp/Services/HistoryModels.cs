using System.Globalization;
using System.Text.Json;

namespace OpcUaGateway.TestApp.Services;

/// <summary>Point d'historique décompressé (réponse de GET /api/acquisition/history).</summary>
public sealed record HistoryPoint(DateTime Time, double? Value, string? TextValue, string Quality, DateTime? SampleTime)
{
    /// <summary>Le point correspond à un échantillon réellement enregistré (et non à une valeur maintenue).</summary>
    public bool IsSample => SampleTime == Time;

    public static HistoryPoint From(JsonElement e) => new(
        ParseTime(e.Str("time")) ?? DateTime.MinValue,
        e.Prop("value") is { ValueKind: JsonValueKind.Number } v ? v.GetDouble() : null,
        e.Prop("textValue") is { ValueKind: JsonValueKind.String } t ? t.GetString() : null,
        e.Str("quality"),
        ParseTime(e.Str("sampleTime")));

    public static DateTime? ParseTime(string text)
        => DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : null;
}

/// <summary>Interruption du journal (réponse de GET /api/acquisition/outages).</summary>
public sealed record Outage(string Id, string Source, DateTime Start, DateTime? End, double DurationSeconds, string Cause, string? EndCause)
{
    public static Outage From(JsonElement e) => new(
        e.Str("id"),
        e.Str("source"),
        HistoryPoint.ParseTime(e.Str("startUtc")) ?? DateTime.MinValue,
        HistoryPoint.ParseTime(e.Str("endUtc")),
        e.Prop("durationSeconds") is { ValueKind: JsonValueKind.Number } d ? d.GetDouble() : 0,
        e.Str("cause"),
        e.Prop("endCause") is { ValueKind: JsonValueKind.String } c ? c.GetString() : null);

    /// <summary>Durée lisible : 42 s, 3 min 12 s, 2 h 05 min, 1 j 3 h.</summary>
    public static string FormatDuration(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalSeconds < 60 ? $"{t.TotalSeconds:0.#} s"
            : t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes} min {t.Seconds:00} s"
            : t.TotalHours < 24 ? $"{(int)t.TotalHours} h {t.Minutes:00} min"
            : $"{(int)t.TotalDays} j {t.Hours} h";
    }

    /// <summary>Libellé français de la source.</summary>
    public static string SourceLabel(string source) => source switch
    {
        "OpcUa" => "OPC UA",
        "Iris" => "IRIS",
        "Service" => "API arrêtée",
        "DataLoss" => "Échantillons perdus",
        _ => source,
    };
}
