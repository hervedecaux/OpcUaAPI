using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using InterSystems.Data.IRISClient;
using Microsoft.Extensions.Options;
using OpcUaGateway.Api.Opc;

namespace OpcUaGateway.Api.Acquisition;

/// <summary>
/// Stockage dans InterSystems IRIS via le provider ADO.NET officiel (InterSystems.Data.IRISClient).
///
/// Tables (schéma configurable, "OpcUa" par défaut) :
///   AcqNode : liste des nœuds monitorés et leurs paramètres.
///   Sample  : un échantillon par ligne (NodeKey, SourceTime, ServerTime, NumValue, TextValue, StatusCode, IsGood).
///             Index (NodeKey, SourceTime) pour les extractions par tag et par période.
///   ConnectionLog : journal des interruptions (perte OPC UA, perte IRIS, arrêt de l'API, échantillons perdus) :
///             début, fin, durée, source, cause. Une ligne sans EndTime est une interruption en cours.
///   ServiceState : signe de vie de l'API (une ligne), pour journaliser les périodes où l'API était arrêtée.
/// Horodatages en UTC, précision microseconde (type POSIXTIME).
/// Valeurs numériques et booléennes dans NumValue (DOUBLE) : directement exploitables en SQL, Python, IntegratedML.
/// Autres types (texte, tableaux, structures) dans TextValue en JSON.
/// </summary>
public sealed class IrisSampleStore(IOptions<AcquisitionOptions> options) : ISampleStore, IOutageStore
{
    private readonly AcquisitionOptions _options = options.Value;

    private string S => _options.Schema;

    private async Task<DbConnection> OpenAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_options.ConnectionString))
        {
            throw new InvalidOperationException("Acquisition:ConnectionString n'est pas configurée.");
        }
        var connection = new IRISConnection(_options.ConnectionString);
        await connection.OpenAsync(ct);
        return connection;
    }

    public async Task EnsureSchemaAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);

        if (!await TableExistsAsync(connection, "AcqNode", ct))
        {
            await ExecAsync(connection, $"""
                CREATE TABLE {S}.AcqNode (
                    NodeKey            INTEGER IDENTITY,
                    NodeId             VARCHAR(1024) COLLATE EXACT NOT NULL, -- NodeId sensibles à la casse
                    DisplayName        VARCHAR(256),
                    SamplingIntervalMs INTEGER NOT NULL,
                    DeadbandType       VARCHAR(16) NOT NULL,
                    DeadbandValue      DOUBLE NOT NULL,
                    Enabled            BIT NOT NULL,
                    CreatedUtc         POSIXTIME NOT NULL,
                    RemovedUtc         POSIXTIME,                            -- retrait de l'acquisition (suppression logique)
                    CONSTRAINT AcqNodeNodeIdUnique UNIQUE (NodeId)
                )
                """, ct);
        }
        else if (!await ColumnExistsAsync(connection, "AcqNode", "RemovedUtc", ct))
        {
            // Base créée par une version précédente.
            await ExecAsync(connection, $"ALTER TABLE {S}.AcqNode ADD RemovedUtc POSIXTIME", ct);
        }

        if (!await TableExistsAsync(connection, "Sample", ct))
        {
            await ExecAsync(connection, $"""
                CREATE TABLE {S}.Sample (
                    NodeKey    INTEGER NOT NULL,
                    SourceTime POSIXTIME NOT NULL,
                    ServerTime POSIXTIME,
                    NumValue   DOUBLE,
                    TextValue  VARCHAR(32000),
                    StatusCode BIGINT NOT NULL,
                    IsGood     BIT NOT NULL
                )
                """, ct);
            await ExecAsync(connection, $"CREATE INDEX SampleNodeTimeIdx ON {S}.Sample (NodeKey, SourceTime)", ct);
        }

        if (!await TableExistsAsync(connection, "ConnectionLog", ct))
        {
            await ExecAsync(connection, $"""
                CREATE TABLE {S}.ConnectionLog (
                    EventId     VARCHAR(36) NOT NULL,
                    SourceName  VARCHAR(16) NOT NULL,   -- OpcUa, Iris, Service, DataLoss
                    StartTime   POSIXTIME NOT NULL,
                    EndTime     POSIXTIME,              -- NULL : interruption en cours
                    DurationSec DOUBLE,
                    Cause       VARCHAR(2000),
                    EndCause    VARCHAR(2000),
                    CONSTRAINT ConnectionLogEventIdUnique UNIQUE (EventId)
                )
                """, ct);
            await ExecAsync(connection, $"CREATE INDEX ConnectionLogStartIdx ON {S}.ConnectionLog (StartTime)", ct);
        }

        if (!await TableExistsAsync(connection, "ServiceState", ct))
        {
            await ExecAsync(connection, $"""
                CREATE TABLE {S}.ServiceState (
                    StateKey      INTEGER NOT NULL,
                    LastAliveTime POSIXTIME NOT NULL,
                    CleanShutdown BIT NOT NULL,
                    CONSTRAINT ServiceStateKeyUnique UNIQUE (StateKey)
                )
                """, ct);
        }
    }

    private const string NodeColumns = "NodeKey, NodeId, DisplayName, SamplingIntervalMs, DeadbandType, DeadbandValue, Enabled, RemovedUtc";

    public async Task<IReadOnlyList<AcquisitionNode>> GetNodesAsync(bool includeRemoved, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {NodeColumns} FROM {S}.AcqNode {(includeRemoved ? "" : "WHERE RemovedUtc IS NULL ")}ORDER BY NodeKey";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<AcquisitionNode>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(ReadNode(reader));
        }
        return list;
    }

    public async Task<AcquisitionNode> UpsertNodeAsync(AcquisitionNode node, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);

        await using (var update = connection.CreateCommand())
        {
            update.CommandText = $"UPDATE {S}.AcqNode SET DisplayName = ?, SamplingIntervalMs = ?, DeadbandType = ?, DeadbandValue = ?, Enabled = ?, RemovedUtc = NULL WHERE NodeId = ?";
            AddParams(update, node.DisplayName, node.SamplingIntervalMs, node.DeadbandType.ToString(), node.DeadbandValue, node.Enabled, node.NodeId);
            if (await update.ExecuteNonQueryAsync(ct) == 0)
            {
                await using var insert = connection.CreateCommand();
                insert.CommandText = $"INSERT INTO {S}.AcqNode (NodeId, DisplayName, SamplingIntervalMs, DeadbandType, DeadbandValue, Enabled, CreatedUtc) VALUES (?, ?, ?, ?, ?, ?, ?)";
                AddParams(insert, node.NodeId, node.DisplayName, node.SamplingIntervalMs, node.DeadbandType.ToString(), node.DeadbandValue, node.Enabled, DateTime.UtcNow);
                await insert.ExecuteNonQueryAsync(ct);
            }
        }

        await using var select = connection.CreateCommand();
        select.CommandText = $"SELECT {NodeColumns} FROM {S}.AcqNode WHERE NodeId = ?";
        AddParams(select, node.NodeId);
        await using var reader = await select.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            throw new InvalidOperationException($"Nœud {node.NodeId} introuvable après enregistrement.");
        }
        return ReadNode(reader);
    }

    public async Task<bool> RemoveNodeAsync(string nodeId, bool purge, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        if (!purge)
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = $"UPDATE {S}.AcqNode SET Enabled = 0, RemovedUtc = ? WHERE NodeId = ? AND RemovedUtc IS NULL";
            AddParams(cmd, DateTime.UtcNow, nodeId);
            return await cmd.ExecuteNonQueryAsync(ct) > 0;
        }

        // Purge : échantillons puis nœud, dans une transaction.
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var samples = connection.CreateCommand())
        {
            samples.Transaction = transaction;
            samples.CommandText = $"DELETE FROM {S}.Sample WHERE NodeKey IN (SELECT NodeKey FROM {S}.AcqNode WHERE NodeId = ?)";
            AddParams(samples, nodeId);
            await samples.ExecuteNonQueryAsync(ct);
        }
        int deleted;
        await using (var node = connection.CreateCommand())
        {
            node.Transaction = transaction;
            node.CommandText = $"DELETE FROM {S}.AcqNode WHERE NodeId = ?";
            AddParams(node, nodeId);
            deleted = await node.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return deleted > 0;
    }

    public async Task<IReadOnlyList<OrphanSamplesDto>> GetOrphanSamplesAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT s.NodeKey, COUNT(*), MIN(s.SourceTime), MAX(s.SourceTime)
            FROM {S}.Sample s
            WHERE NOT EXISTS (SELECT 1 FROM {S}.AcqNode n WHERE n.NodeKey = s.NodeKey)
            GROUP BY s.NodeKey
            ORDER BY s.NodeKey
            """;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<OrphanSamplesDto>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(new OrphanSamplesDto(
                Convert.ToInt32(reader.GetValue(0)),
                Convert.ToInt64(reader.GetValue(1)),
                AsUtc(reader.GetDateTime(2)),
                AsUtc(reader.GetDateTime(3))));
        }
        return list;
    }

    public async Task<long> ReattachOrphanSamplesAsync(int orphanNodeKey, string nodeId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);

        await using (var check = connection.CreateCommand())
        {
            check.CommandText = $"SELECT COUNT(*) FROM {S}.AcqNode WHERE NodeKey = ?";
            AddParams(check, orphanNodeKey);
            if (Convert.ToInt32(await check.ExecuteScalarAsync(ct)) > 0)
            {
                throw new ArgumentException($"La clé {orphanNodeKey} appartient à un nœud existant : ses échantillons ne sont pas orphelins.");
            }
        }

        int target;
        await using (var find = connection.CreateCommand())
        {
            find.CommandText = $"SELECT NodeKey FROM {S}.AcqNode WHERE NodeId = ?";
            AddParams(find, nodeId);
            var key = await find.ExecuteScalarAsync(ct);
            if (key is null or DBNull)
            {
                throw new KeyNotFoundException($"Nœud {nodeId} inconnu : l'ajouter d'abord (PUT /api/acquisition/nodes, enabled: false pour ne pas l'acquérir).");
            }
            target = Convert.ToInt32(key);
        }

        await using var move = connection.CreateCommand();
        move.CommandText = $"UPDATE {S}.Sample SET NodeKey = ? WHERE NodeKey = ?";
        AddParams(move, target, orphanNodeKey);
        return await move.ExecuteNonQueryAsync(ct);
    }

    public async Task WriteBatchAsync(IReadOnlyList<Sample> samples, CancellationToken ct)
    {
        if (samples.Count == 0)
        {
            return;
        }

        await using var connection = await OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = $"INSERT INTO {S}.Sample (NodeKey, SourceTime, ServerTime, NumValue, TextValue, StatusCode, IsGood) VALUES (?, ?, ?, ?, ?, ?, ?)";

        var p = new DbParameter[7];
        DbType[] types = [DbType.Int32, DbType.DateTime, DbType.DateTime, DbType.Double, DbType.String, DbType.Int64, DbType.Boolean];
        for (var i = 0; i < p.Length; i++)
        {
            p[i] = cmd.CreateParameter();
            p[i].DbType = types[i];
            cmd.Parameters.Add(p[i]);
        }
        cmd.Prepare();

        foreach (var s in samples)
        {
            p[0].Value = s.NodeKey;
            p[1].Value = s.SourceTime;
            p[2].Value = s.ServerTime;
            p[3].Value = (object?)s.NumValue ?? DBNull.Value;
            p[4].Value = (object?)s.TextValue ?? DBNull.Value;
            p[5].Value = (long)s.StatusCode;
            p[6].Value = s.IsGood;
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await transaction.CommitAsync(ct);
    }

    public async IAsyncEnumerable<SampleDto> QuerySamplesAsync(string nodeId, DateTime fromUtc, DateTime toUtc, int limit, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT TOP {Math.Clamp(limit, 1, 1_000_000)} s.SourceTime, s.ServerTime, s.NumValue, s.TextValue, s.StatusCode, s.IsGood
            FROM {S}.Sample s JOIN {S}.AcqNode n ON n.NodeKey = s.NodeKey
            WHERE n.NodeId = ? AND s.SourceTime >= ? AND s.SourceTime < ?
            ORDER BY s.SourceTime
            """;
        AddParams(cmd, nodeId, fromUtc, toUtc);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            yield return ReadSample(reader, nodeId);
        }
    }

    public async Task<SampleDto?> GetLastSampleBeforeAsync(string nodeId, DateTime beforeUtc, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT TOP 1 s.SourceTime, s.ServerTime, s.NumValue, s.TextValue, s.StatusCode, s.IsGood
            FROM {S}.Sample s JOIN {S}.AcqNode n ON n.NodeKey = s.NodeKey
            WHERE n.NodeId = ? AND s.SourceTime < ?
            ORDER BY s.SourceTime DESC
            """;
        AddParams(cmd, nodeId, beforeUtc);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadSample(reader, nodeId) : null;
    }

    // ---------- Journal des interruptions ----------

    public async Task SaveOutageAsync(OutageRecord outage, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var update = connection.CreateCommand();
        update.CommandText = $"UPDATE {S}.ConnectionLog SET EndTime = ?, DurationSec = ?, EndCause = ? WHERE EventId = ?";
        AddParams(update, outage.EndUtc, outage.DurationSeconds, outage.EndCause, outage.Id);
        if (await update.ExecuteNonQueryAsync(ct) == 0)
        {
            await using var insert = connection.CreateCommand();
            insert.CommandText = $"INSERT INTO {S}.ConnectionLog (EventId, SourceName, StartTime, EndTime, DurationSec, Cause, EndCause) VALUES (?, ?, ?, ?, ?, ?, ?)";
            AddParams(insert, outage.Id, outage.Source.ToString(), outage.StartUtc, outage.EndUtc, outage.DurationSeconds, outage.Cause, outage.EndCause);
            await insert.ExecuteNonQueryAsync(ct);
        }
    }

    public async Task<IReadOnlyList<OutageRecord>> QueryOutagesAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct)
        => await ReadOutagesAsync("StartTime < ? AND (EndTime IS NULL OR EndTime >= ?)", [toUtc, fromUtc], ct);

    public async Task<IReadOnlyList<OutageRecord>> GetOpenOutagesAsync(CancellationToken ct)
        => await ReadOutagesAsync("EndTime IS NULL", [], ct);

    private async Task<IReadOnlyList<OutageRecord>> ReadOutagesAsync(string where, object?[] parameters, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT EventId, SourceName, StartTime, EndTime, Cause, EndCause FROM {S}.ConnectionLog WHERE {where} ORDER BY StartTime";
        AddParams(cmd, parameters);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<OutageRecord>();
        while (await reader.ReadAsync(ct))
        {
            list.Add(new OutageRecord
            {
                Id = reader.GetString(0),
                Source = Enum.TryParse<OutageSource>(reader.GetString(1), out var source) ? source : OutageSource.OpcUa,
                StartUtc = AsUtc(reader.GetDateTime(2)),
                EndUtc = reader.IsDBNull(3) ? null : AsUtc(reader.GetDateTime(3)),
                Cause = reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                EndCause = reader.IsDBNull(5) ? null : reader.GetString(5),
            });
        }
        return list;
    }

    public async Task<(DateTime LastAliveUtc, bool CleanShutdown)?> ReadServiceStateAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT LastAliveTime, CleanShutdown FROM {S}.ServiceState WHERE StateKey = 1";
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }
        return (AsUtc(reader.GetDateTime(0)), Convert.ToBoolean(reader.GetValue(1)));
    }

    public async Task WriteServiceStateAsync(DateTime aliveUtc, bool cleanShutdown, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var update = connection.CreateCommand();
        update.CommandText = $"UPDATE {S}.ServiceState SET LastAliveTime = ?, CleanShutdown = ? WHERE StateKey = 1";
        AddParams(update, aliveUtc, cleanShutdown);
        if (await update.ExecuteNonQueryAsync(ct) == 0)
        {
            await using var insert = connection.CreateCommand();
            insert.CommandText = $"INSERT INTO {S}.ServiceState (StateKey, LastAliveTime, CleanShutdown) VALUES (1, ?, ?)";
            AddParams(insert, aliveUtc, cleanShutdown);
            await insert.ExecuteNonQueryAsync(ct);
        }
    }

    // ---------- Helpers ----------

    private static SampleDto ReadSample(DbDataReader reader, string nodeId)
    {
        var status = (uint)Convert.ToInt64(reader.GetValue(4));
        return new SampleDto(
            nodeId,
            AsUtc(reader.GetDateTime(0)),
            reader.IsDBNull(1) ? default : AsUtc(reader.GetDateTime(1)),
            reader.IsDBNull(2) ? null : reader.GetDouble(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            OpcUaClientService.StatusCodeName(status),
            Convert.ToBoolean(reader.GetValue(5)));
    }

    private async Task<bool> ColumnExistsAsync(DbConnection connection, string table, string column, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = ? AND TABLE_NAME = ? AND COLUMN_NAME = ?";
        AddParams(cmd, S, table, column);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0;
    }

    private async Task<bool> TableExistsAsync(DbConnection connection, string table, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = ? AND TABLE_NAME = ?";
        AddParams(cmd, S, table);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)) > 0;
    }

    private static async Task ExecAsync(DbConnection connection, string sql, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static void AddParams(DbCommand cmd, params object?[] values)
    {
        foreach (var v in values)
        {
            var p = cmd.CreateParameter();
            p.Value = v ?? DBNull.Value;
            cmd.Parameters.Add(p);
        }
    }

    private static AcquisitionNode ReadNode(DbDataReader r) => new()
    {
        NodeKey = Convert.ToInt32(r.GetValue(0)),
        NodeId = r.GetString(1),
        DisplayName = r.IsDBNull(2) ? null : r.GetString(2),
        SamplingIntervalMs = Convert.ToInt32(r.GetValue(3)),
        DeadbandType = Enum.TryParse<DeadbandKind>(r.GetString(4), out var d) ? d : DeadbandKind.None,
        DeadbandValue = Convert.ToDouble(r.GetValue(5)),
        Enabled = Convert.ToBoolean(r.GetValue(6)),
        RemovedUtc = r.IsDBNull(7) ? null : AsUtc(r.GetDateTime(7)),
    };

    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
