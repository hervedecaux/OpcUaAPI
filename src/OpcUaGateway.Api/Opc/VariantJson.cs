using System.Text.Json;
using Opc.Ua;

namespace OpcUaGateway.Api.Opc;

/// <summary>
/// Conversions entre valeurs OPC UA (Variant) et JSON.
/// </summary>
public static class VariantJson
{
    /// <summary>
    /// Sérialise un Variant en JSON lisible (encodage JSON OPC UA "non réversible") :
    /// types simples en valeurs natives, structures en objets.
    /// </summary>
    public static JsonElement? ToJson(Variant value, IServiceMessageContext context)
    {
        if (value.Value is null)
        {
            return null;
        }

        using var encoder = new JsonEncoder(context, JsonEncodingType.NonReversible);
        encoder.WriteVariant("Value", value);
        var text = encoder.CloseAndReturnText();
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.TryGetProperty("Value", out var v) ? v.Clone() : null;
    }

    /// <summary>
    /// Convertit une valeur JSON vers le type OPC UA attendu par le nœud (DataType + ValueRank).
    /// </summary>
    public static Variant FromJson(JsonElement json, BuiltInType builtInType, int valueRank)
    {
        if (json.ValueKind == JsonValueKind.Array)
        {
            var elementType = TypeInfo.GetSystemType(builtInType, ValueRanks.Scalar)
                ?? throw new ArgumentException($"Type {builtInType} non supporté en écriture.");
            var items = json.EnumerateArray().ToList();
            var array = Array.CreateInstance(elementType, items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                array.SetValue(CastScalar(items[i], builtInType), i);
            }
            return new Variant(array);
        }

        if (valueRank >= ValueRanks.OneDimension)
        {
            throw new ArgumentException("Ce nœud attend un tableau JSON.");
        }

        return new Variant(CastScalar(json, builtInType));
    }

    private static object? CastScalar(JsonElement json, BuiltInType builtInType)
    {
        object? raw = json.ValueKind switch
        {
            JsonValueKind.String => json.GetString(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null,
            JsonValueKind.Number when json.TryGetInt64(out var l) => l,
            JsonValueKind.Number => json.GetDouble(),
            _ => throw new ArgumentException($"Valeur JSON {json.ValueKind} non supportée pour le type {builtInType}."),
        };

        if (raw is null)
        {
            return null;
        }

        return builtInType switch
        {
            BuiltInType.NodeId => NodeId.Parse((string)raw),
            BuiltInType.LocalizedText => new LocalizedText(raw.ToString()),
            BuiltInType.QualifiedName => QualifiedName.Parse(raw.ToString()),
            BuiltInType.DateTime when raw is string s => DateTime.Parse(s, null, System.Globalization.DateTimeStyles.RoundtripKind),
            BuiltInType.ByteString when raw is string b64 => Convert.FromBase64String(b64),
            BuiltInType.Guid when raw is string g => new Uuid(Guid.Parse(g)),
            _ => TypeInfo.Cast(raw, builtInType),
        };
    }
}
