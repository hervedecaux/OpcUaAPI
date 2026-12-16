namespace OpcUaGateway.Api.Acquisition;

/// <summary>Interruption du journal (état mutable côté API, persisté dans la table ConnectionLog).</summary>
public sealed class OutageRecord
{
    public required string Id { get; init; }
    public required OutageSource Source { get; init; }
    public required DateTime StartUtc { get; init; }
    public DateTime? EndUtc { get; set; }
    public required string Cause { get; init; }
    public string? EndCause { get; set; }

    public static OutageRecord Open(OutageSource source, DateTime startUtc, string cause) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Source = source,
        StartUtc = startUtc,
        Cause = Truncate(cause),
    };

    public void Close(DateTime endUtc, string endCause)
    {
        EndUtc = endUtc < StartUtc ? StartUtc : endUtc;
        EndCause = Truncate(endCause);
    }

    public double? DurationSeconds => EndUtc is { } end ? (end - StartUtc).TotalSeconds : null;

    public OutageDto ToDto(DateTime nowUtc)
        => new(Id, Source, StartUtc, EndUtc, Math.Max(0, ((EndUtc ?? nowUtc) - StartUtc).TotalSeconds), Cause, EndCause);

    public OutageRecord Clone() => new()
    {
        Id = Id, Source = Source, StartUtc = StartUtc, EndUtc = EndUtc, Cause = Cause, EndCause = EndCause,
    };

    private static string Truncate(string text) => text.Length <= 2000 ? text : text[..2000];
}
