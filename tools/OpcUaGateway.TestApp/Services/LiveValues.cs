using System.Text.Json;

namespace OpcUaGateway.TestApp.Services;

/// <summary>Notification de changement de valeur (identique pour SSE "datachange" et SignalR "DataChange").</summary>
public sealed record DataChange(string NodeId, JsonElement? Value, string StatusCode, bool IsGood, DateTime? SourceTimestamp);

public sealed record LiveRow(string NodeId, string Value, string StatusCode, bool IsGood, DateTime? SourceTimestamp, DateTime ReceivedAt, long Count);

public sealed record LogLine(DateTime At, string Kind, string Text);

/// <summary>
/// Dernière valeur par nœud et journal des événements, alimentés depuis un thread de fond (flux SSE, callbacks SignalR).
/// La page relit l'état à intervalle régulier (<see cref="Dirty"/>) plutôt qu'à chaque notification.
/// </summary>
public sealed class LiveValues
{
    private const int MaxLog = 300;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, LiveRow> _rows = new(StringComparer.Ordinal);
    private readonly LinkedList<LogLine> _log = new();

    public long Total { get; private set; }

    public bool Dirty { get; set; }

    public void Apply(DataChange change, bool log = true)
    {
        lock (_lock)
        {
            var count = _rows.TryGetValue(change.NodeId, out var row) ? row.Count + 1 : 1;
            _rows[change.NodeId] = new LiveRow(change.NodeId, Json.Compact(change.Value), change.StatusCode, change.IsGood,
                change.SourceTimestamp, DateTime.Now, count);
            Total++;
            if (log)
            {
                AddLog("data", $"{change.NodeId} = {Json.Compact(change.Value)} ({change.StatusCode})");
            }
            Dirty = true;
        }
    }

    /// <summary>Ajoute un nœud sans valeur (abonnement accepté, en attente de la première notification).</summary>
    public void Ensure(string nodeId, string status)
    {
        lock (_lock)
        {
            if (!_rows.ContainsKey(nodeId))
            {
                _rows[nodeId] = new LiveRow(nodeId, "", status, status == "Good", null, DateTime.Now, 0);
                Dirty = true;
            }
        }
    }

    public void Remove(IEnumerable<string> nodeIds)
    {
        lock (_lock)
        {
            foreach (var n in nodeIds)
            {
                _rows.Remove(n);
            }
            Dirty = true;
        }
    }

    public void Log(string kind, string text)
    {
        lock (_lock)
        {
            AddLog(kind, text);
            Dirty = true;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _rows.Clear();
            _log.Clear();
            Total = 0;
            Dirty = true;
        }
    }

    public IReadOnlyList<LiveRow> Rows()
    {
        lock (_lock)
        {
            return _rows.Values.OrderBy(r => r.NodeId, StringComparer.Ordinal).ToList();
        }
    }

    public IReadOnlyList<LogLine> LogLines()
    {
        lock (_lock)
        {
            return _log.ToList();
        }
    }

    private void AddLog(string kind, string text)
    {
        _log.AddFirst(new LogLine(DateTime.Now, kind, text));
        while (_log.Count > MaxLog)
        {
            _log.RemoveLast();
        }
    }
}
