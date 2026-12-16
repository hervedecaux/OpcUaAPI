using Microsoft.Extensions.Logging.Abstractions;

namespace OpcUaGateway.Api.Tests;

public class OutageJournalTests
{
    private sealed class FakeStore : IOutageStore
    {
        public Dictionary<string, OutageRecord> Rows { get; } = [];
        public (DateTime, bool)? State { get; set; }
        public bool Fail { get; set; }

        private void Check()
        {
            if (Fail)
            {
                throw new InvalidOperationException("IRIS injoignable");
            }
        }

        public Task SaveOutageAsync(OutageRecord outage, CancellationToken ct) { Check(); Rows[outage.Id] = outage.Clone(); return Task.CompletedTask; }

        public Task<IReadOnlyList<OutageRecord>> QueryOutagesAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct)
        {
            Check();
            return Task.FromResult<IReadOnlyList<OutageRecord>>(Rows.Values.Where(o => o.StartUtc < toUtc && (o.EndUtc is null || o.EndUtc >= fromUtc)).Select(o => o.Clone()).ToList());
        }

        public Task<IReadOnlyList<OutageRecord>> GetOpenOutagesAsync(CancellationToken ct)
        {
            Check();
            return Task.FromResult<IReadOnlyList<OutageRecord>>(Rows.Values.Where(o => o.EndUtc is null).Select(o => o.Clone()).ToList());
        }

        public Task<(DateTime LastAliveUtc, bool CleanShutdown)?> ReadServiceStateAsync(CancellationToken ct) { Check(); return Task.FromResult<(DateTime, bool)?>(State); }

        public Task WriteServiceStateAsync(DateTime aliveUtc, bool cleanShutdown, CancellationToken ct) { Check(); State = (aliveUtc, cleanShutdown); return Task.CompletedTask; }
    }

    private static OutageJournal Create(FakeStore store) => new(
        store,
        Microsoft.Extensions.Options.Options.Create(new AcquisitionOptions { ConnectionString = "fake", HeartbeatIntervalMs = 1_000 }),
        NullLogger<OutageJournal>.Instance);

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(50);
        }
        Assert.True(condition());
    }

    [Fact]
    public async Task Down_then_up_is_saved_with_duration()
    {
        var store = new FakeStore();
        var journal = Create(store);
        journal.MarkStoreReady();
        await journal.StartAsync(CancellationToken.None);

        journal.ReportDown(OutageSource.OpcUa, "Keep-alive en échec");
        journal.ReportDown(OutageSource.OpcUa, "répété : ignoré");
        Assert.Single(journal.GetActive());
        await Task.Delay(20);
        journal.ReportUp(OutageSource.OpcUa, "Reconnexion");

        await WaitUntil(() => store.Rows.Values.Any(o => o.EndUtc is not null));
        var row = Assert.Single(store.Rows.Values);
        Assert.Equal(OutageSource.OpcUa, row.Source);
        Assert.Equal("Keep-alive en échec", row.Cause);
        Assert.Equal("Reconnexion", row.EndCause);
        Assert.True(row.DurationSeconds > 0);
        Assert.Empty(journal.GetActive());

        await journal.StopAsync(CancellationToken.None);
        Assert.True(store.State?.Item2); // Arrêt propre enregistré.
    }

    [Fact]
    public async Task Iris_outage_is_written_when_the_database_is_back()
    {
        var store = new FakeStore { Fail = true };
        var journal = Create(store);
        journal.MarkStoreReady();
        await journal.StartAsync(CancellationToken.None);

        await WaitUntil(() => journal.GetActive().Any(o => o.Source == OutageSource.Iris));
        Assert.Empty(store.Rows);

        store.Fail = false;
        await WaitUntil(() => store.Rows.Values.Any(o => o.Source == OutageSource.Iris && o.EndUtc is not null));
        await journal.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Restart_records_service_outage_from_last_heartbeat_and_closes_stale_rows()
    {
        var lastAlive = DateTime.UtcNow.AddMinutes(-10);
        var store = new FakeStore { State = (lastAlive, false) };
        var stale = OutageRecord.Open(OutageSource.OpcUa, lastAlive.AddMinutes(-1), "coupure avant plantage");
        store.Rows[stale.Id] = stale;

        var journal = Create(store);
        journal.MarkStoreReady();
        await journal.StartAsync(CancellationToken.None);

        await WaitUntil(() => store.Rows.Values.Any(o => o.Source == OutageSource.Service));
        var service = store.Rows.Values.Single(o => o.Source == OutageSource.Service);
        Assert.Equal(lastAlive, service.StartUtc);
        Assert.NotNull(service.EndUtc);
        Assert.Contains("inattendu", service.Cause);
        await WaitUntil(() => store.Rows[stale.Id].EndUtc == lastAlive);

        await journal.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Lost_samples_become_one_DataLoss_outage()
    {
        var store = new FakeStore();
        var journal = Create(store);
        journal.MarkStoreReady();
        await journal.StartAsync(CancellationToken.None);

        var t = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        journal.ReportSampleLost(t.AddSeconds(30));
        journal.ReportSampleLost(t);
        journal.ReportSampleLost(t.AddSeconds(10));
        journal.FlushSampleLoss("tampon plein");
        journal.FlushSampleLoss("rien de plus");

        await WaitUntil(() => store.Rows.Count == 1);
        var row = store.Rows.Values.Single();
        Assert.Equal(OutageSource.DataLoss, row.Source);
        Assert.Equal(t, row.StartUtc);
        Assert.Equal(t.AddSeconds(30), row.EndUtc);
        Assert.StartsWith("3 échantillon(s)", row.Cause);

        var listed = await journal.QueryAsync(t.AddMinutes(-1), t.AddMinutes(1), CancellationToken.None);
        Assert.Single(listed);
        await journal.StopAsync(CancellationToken.None);
    }
}
