using System.Text.Encodings.Web;
using System.Text.Json;

namespace OpcUaGateway.TestApp.Services;

/// <summary>Outils JSON : options de sérialisation, mise en forme, saisie de valeurs.</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static readonly JsonSerializerOptions Indented = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Met en forme un texte JSON (renvoyé tel quel si ce n'est pas du JSON).</summary>
    public static string Pretty(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }
        try
        {
            using var doc = JsonDocument.Parse(text);
            return JsonSerializer.Serialize(doc.RootElement, Indented);
        }
        catch (JsonException)
        {
            return text;
        }
    }

    public static string Pretty(object? value) => value is null ? "null" : JsonSerializer.Serialize(value, Indented);

    /// <summary>Texte compact d'une valeur (cellule de tableau).</summary>
    public static string Compact(JsonElement? value)
        => value is null ? "null" : value.Value.ValueKind == JsonValueKind.String ? value.Value.GetString()! : value.Value.GetRawText();

    /// <summary>
    /// Valeur saisie par l'utilisateur : du JSON (42, 12.5, true, [1,2,3], "texte") ;
    /// sinon le texte est envoyé comme chaîne (Bonjour équivaut à "Bonjour").
    /// </summary>
    public static JsonElement ParseValue(string? text)
    {
        text ??= string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(text);
        }
    }

    /// <summary>Tableau JSON d'arguments (méthodes OPC UA). Lève JsonException si la saisie n'est pas un tableau JSON.</summary>
    public static List<JsonElement> ParseArray(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }
        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("Un tableau JSON est attendu, ex. [2, 3].");
        }
        return doc.RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
    }

    /// <summary>Liste de NodeId saisie une par ligne (lignes vides ignorées).</summary>
    public static string[] Lines(string? text)
        => (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Propriété d'un élément JSON (insensible à la casse), ou null.</summary>
    public static JsonElement? Prop(this JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        foreach (var p in element.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return p.Value;
            }
        }
        return null;
    }

    public static string Str(this JsonElement element, string name)
        => element.Prop(name) is { } v ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : v.ValueKind == JsonValueKind.Null ? string.Empty : v.GetRawText()) : string.Empty;

    public static bool Bool(this JsonElement element, string name)
        => element.Prop(name) is { ValueKind: JsonValueKind.True };

    public static IEnumerable<JsonElement> Items(this JsonElement? element)
        => element is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray() : [];
}
