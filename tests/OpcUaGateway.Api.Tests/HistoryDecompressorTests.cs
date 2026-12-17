namespace OpcUaGateway.Api.Tests;

public class HistoryDecompressorTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

    private static DateTime At(int minutes) => T0.AddMinutes(minutes);

    private static SampleDto Good(int minutes, double value) => new("n", At(minutes), At(minutes), value, null, "Good", true);

    private static SampleDto Bad(int minutes) => new("n", At(minutes), At(minutes), null, null, "BadCommunicationError", false);

    private static OutageDto Outage(int fromMinutes, int? toMinutes, OutageSource source = OutageSource.OpcUa)
        => new("o" + fromMinutes, source, At(fromMinutes), toMinutes is null ? null : At(toMinutes.Value), 0, "test", null);

    [Fact]
    public void Holds_initial_value_before_from_until_next_change()
    {
        var segments = HistoryDecompressor.BuildSegments(Good(-30, 10), [Good(20, 12)], [], At(0), At(60));
        var points = HistoryDecompressor.ToChangePoints(segments, At(60));

        Assert.Collection(points,
            p => { Assert.Equal(At(0), p.Time); Assert.Equal(10, p.Value); Assert.Equal(HistoryQuality.Good, p.Quality); Assert.Equal(At(-30), p.SampleTime); },
            p => { Assert.Equal(At(20), p.Time); Assert.Equal(12, p.Value); },
            p => { Assert.Equal(At(60), p.Time); Assert.Equal(12, p.Value); Assert.Equal(At(20), p.SampleTime); });
    }

    [Fact]
    public void No_sample_before_from_gives_NoData()
    {
        var segments = HistoryDecompressor.BuildSegments(null, [Good(10, 5)], [], At(0), At(60));

        Assert.Equal(HistoryQuality.NoData, segments[0].Quality);
        Assert.Null(segments[0].Value);
        Assert.Equal(5, segments[1].Value);
    }

    [Fact]
    public void Outage_breaks_the_hold_until_next_sample()
    {
        // Valeur 10 à 5 min, perte OPC UA de 20 à 30 min, valeur courante renvoyée à 31 min à la reconnexion.
        var segments = HistoryDecompressor.BuildSegments(null, [Good(5, 10), Good(31, 11)], [Outage(20, 30)], At(0), At(60));
        var points = HistoryDecompressor.ToSteppedPoints(segments, At(0), At(60), TimeSpan.FromMinutes(10));

        Assert.Equal(
            [HistoryQuality.NoData, HistoryQuality.Good, HistoryQuality.Gap, HistoryQuality.Gap, HistoryQuality.Good, HistoryQuality.Good],
            points.Select(p => p.Quality));
        Assert.Equal([null, 10, null, null, 11, 11], points.Select(p => p.Value));
    }

    [Fact]
    public void Outage_between_initial_sample_and_from_gives_gap_at_start()
    {
        var segments = HistoryDecompressor.BuildSegments(Good(-60, 10), [Good(15, 12)], [Outage(-20, -10)], At(0), At(60));

        Assert.Equal(HistoryQuality.Gap, segments[0].Quality);
        Assert.Equal(12, segments[1].Value);
    }

    [Fact]
    public void Sample_received_during_outage_is_kept()
    {
        // Valeurs mises en file par le serveur pendant la coupure puis transmises à la reconnexion.
        var segments = HistoryDecompressor.BuildSegments(Good(-5, 1), [Good(25, 2)], [Outage(20, 30)], At(0), At(60));

        Assert.Collection(segments,
            s => Assert.Equal(1, s.Value),
            s => { Assert.Equal(At(20), s.Start); Assert.Equal(HistoryQuality.Gap, s.Quality); },
            s => { Assert.Equal(At(25), s.Start); Assert.Equal(2, s.Value); });
    }

    [Fact]
    public void Outage_before_initial_sample_is_ignored()
    {
        var segments = HistoryDecompressor.BuildSegments(Good(-10, 7), [], [Outage(-30, -20)], At(0), At(60));

        Assert.Single(segments);
        Assert.Equal(7, segments[0].Value);
    }

    [Fact]
    public void Open_outage_runs_to_the_end()
    {
        var segments = HistoryDecompressor.BuildSegments(Good(-10, 7), [], [Outage(40, null)], At(0), At(60));
        var points = HistoryDecompressor.ToChangePoints(segments, At(60));

        Assert.Equal([HistoryQuality.Good, HistoryQuality.Gap, HistoryQuality.Gap], points.Select(p => p.Quality));
        Assert.Equal(At(60), points[^1].Time);
    }

    [Fact]
    public void Bad_sample_makes_value_unknown()
    {
        var segments = HistoryDecompressor.BuildSegments(Good(-10, 7), [Bad(10), Good(20, 8)], [], At(0), At(60));

        Assert.Equal([HistoryQuality.Good, HistoryQuality.Bad, HistoryQuality.Good], segments.Select(s => s.Quality));
        Assert.Null(segments[1].Value);
    }

    [Fact]
    public void Removal_marker_stops_the_hold()
    {
        // Nœud retiré à 30 min (échantillon BadOutOfService), réactivé à 50 min.
        var removed = new SampleDto("n", At(30), At(30), null, null, "BadOutOfService", false);
        var segments = HistoryDecompressor.BuildSegments(Good(-5, 1), [removed, Good(50, 2)], [], At(0), At(60));

        Assert.Equal([HistoryQuality.Good, HistoryQuality.Bad, HistoryQuality.Good], segments.Select(s => s.Quality));
        Assert.Null(segments[1].Value);
    }

    [Fact]
    public void Uncertain_sample_keeps_its_value()
    {
        var uncertain = new SampleDto("n", At(10), At(10), 3, null, "UncertainLastUsableValue", false);
        var segments = HistoryDecompressor.BuildSegments(null, [uncertain], [], At(0), At(60));

        Assert.Equal(HistoryQuality.Uncertain, segments[1].Quality);
        Assert.Equal(3, segments[1].Value);
    }

    [Fact]
    public void Sample_at_from_replaces_initial_value()
    {
        var segments = HistoryDecompressor.BuildSegments(Good(-10, 7), [Good(0, 8)], [], At(0), At(60));

        Assert.Single(segments);
        Assert.Equal(8, segments[0].Value);
    }

    [Fact]
    public void Text_values_are_held_too()
    {
        var text = new SampleDto("n", At(-5), At(-5), null, "Marche", "Good", true);
        var points = HistoryDecompressor.ToSteppedPoints(
            HistoryDecompressor.BuildSegments(text, [], [], At(0), At(3)), At(0), At(3), TimeSpan.FromMinutes(1));

        Assert.All(points, p => Assert.Equal("Marche", p.TextValue));
        Assert.Equal(3, points.Count);
    }

    [Fact]
    public void Step_count_rounds_up()
    {
        Assert.Equal(7, HistoryDecompressor.CountSteps(At(0), At(61), TimeSpan.FromMinutes(10)));
        Assert.Equal(6, HistoryDecompressor.CountSteps(At(0), At(60), TimeSpan.FromMinutes(10)));
    }
}
