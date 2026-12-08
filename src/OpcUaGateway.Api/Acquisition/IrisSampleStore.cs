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
/// Horodatages en UTC, précision microseconde (type POSIXTIME).
/// Valeurs numériques et booléennes dans NumValue (DOUBLE) : directement exploitables en SQL, Python, IntegratedML.
/// Autres types (texte, tableaux, structures) dans TextValue en JSON.
/// </summary>
public sealed class IrisSampleStore(IOptions<AcquisitionOptions> options) : ISampleStore
{
    private readonly AcquisitionOptions _options = options.Value;

    private string S => _options.Schema;

    public string Target
    {
        get
        {
            try
            {
                var b = new DbConnectionStringBuilder { ConnectionString = _options.ConnectionString };
                string Get(string key) => b.TryGetValue(key, out var v) ? v?.ToString() ?? "?" : "?";
                return $"{Get("Server")}:{Get("Port")} / {Get("Namespace")} (utilisateur {Get("User ID")})";
            }
            catch (ArgumentException)
            {
                return "chaîne de connexion illisible";
            }
        }
    }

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
                    CONSTRAINT AcqNodeNodeIdUnique UNIQUE (NodeId)
                )
                """, ct);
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
    }

    public async Task<IReadOnlyList<AcquisitionNode>> GetNodesAsync(CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT NodeKey, NodeId, DisplayName, SamplingIntervalMs, DeadbandType, DeadbandValue, Enabled FROM {S}.AcqNode ORDER BY NodeKey";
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
            update.CommandText = $"UPDATE {S}.AcqNode SET DisplayName = ?, SamplingIntervalMs = ?, DeadbandType = ?, DeadbandValue = ?, Enabled = ? WHERE NodeId = ?";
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
        select.CommandText = $"SELECT NodeKey, NodeId, DisplayName, SamplingIntervalMs, DeadbandType, DeadbandValue, Enabled FROM {S}.AcqNode WHERE NodeId = ?";
        AddParams(select, node.NodeId);
        await using var reader = await select.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            throw new InvalidOperationException($"Nœud {node.NodeId} introuvable après enregistrement.");
        }
        return ReadNode(reader);
    }

    public async Task<bool> DeleteNodeAsync(string nodeId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"DELETE FROM {S}.AcqNode WHERE NodeId = ?";
        AddParams(cmd, nodeId);
        return await cmd.ExecuteNonQueryAsync(ct) > 0;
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
            var status = (uint)Convert.ToInt64(reader.GetValue(4));
            yield return new SampleDto(
                nodeId,
                AsUtc(reader.GetDateTime(0)),
                reader.IsDBNull(1) ? default : AsUtc(reader.GetDateTime(1)),
                reader.IsDBNull(2) ? null : reader.GetDouble(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                OpcUaClientService.StatusCodeName(status),
                Convert.ToBoolean(reader.GetValue(5)));
        }
    }

    // ---------- Helpers ----------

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
    };

    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
