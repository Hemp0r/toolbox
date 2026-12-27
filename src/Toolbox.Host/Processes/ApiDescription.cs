using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Toolbox.Abstractions;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Processes;

/// <summary>
/// Was ein Modul über seine API sagt, geprüft. "/docs" zeigt es mit der Sitzung des Nutzers, deshalb bleibt nur, was hier ausdrücklich
/// steht: eigene Routen, Felder und Texte ohne HTML und Links. Alles andere fällt weg, auch Unbekanntes.
/// </summary>
public static partial class ApiDescription
{
    private const int MaxBytes = 1_000_000;
    private const string SchemaPrefix = "#/components/schemas/";

    private static readonly TimeSpan Within = TimeSpan.FromSeconds(10);

    private static readonly string[] Methods = ["get", "put", "post", "delete", "options", "head", "patch"];

    /// <summary>Fragt ein laufendes Modul.</summary>
    /// <returns>null, wenn es keine brauchbare Beschreibung hat. Es läuft trotzdem.</returns>
    public static async Task<byte[]?> FetchAsync(
        HttpMessageInvoker http, InstalledModule module, TimeProvider time, ILogger logger, CancellationToken ct)
    {
        using var limit = new CancellationTokenSource(Within, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, ct);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost" + ModuleProtocol.OpenApiPath);
            using var response = await http.SendAsync(request, either.Token);
            // Freiwillig.
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                return null;
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(MaxBytes, either.Token);
            return Check(await response.Content.ReadAsByteArrayAsync(either.Token), module.Id, module.Name.In(Languages.English), module.Manifest!.Version.ToString());
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Module {ModuleId} does not describe its API in a usable way, it is missing in /docs", module.Id);
            return null;
        }
    }

    /// <returns>null, wenn keine Route übrig bleibt.</returns>
    /// <exception cref="JsonException">Es ist kein gültiges JSON.</exception>
    public static byte[]? Check(byte[] json, string id, string name, string version)
    {
        var root = JsonNode.Parse(json, documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject;
        if (Text(root?["openapi"]) is not { } format || !Format().IsMatch(format))
            return null;

        var schemas = (root!["components"] as JsonObject)?["schemas"] as JsonObject ?? [];
        var known = schemas.Select(schema => schema.Key).Where(key => SchemaName().IsMatch(key)).ToHashSet();
        var paths = new JsonObject();
        foreach (var (path, item) in root["paths"] as JsonObject ?? [])
            if (IsOwn(path, id) && item is JsonObject operations && PathItem(operations, known) is { Count: > 0 } kept)
                paths[Plain(path)] = kept;
        if (paths.Count == 0)
            return null;

        var clean = new JsonObject
        {
            ["openapi"] = format,
            ["info"] = new JsonObject { ["title"] = Prose(name), ["version"] = version },
            ["paths"] = paths,
        };
        var components = new JsonObject();
        foreach (var key in known)
            Add(components, key, Schema(schemas[key], known));
        if (components.Count > 0)
            clean["components"] = new JsonObject { ["schemas"] = components };
        return JsonSerializer.SerializeToUtf8Bytes(clean);
    }

    /// <summary>
    /// Ein Klick auf „Senden“ läuft mit der Sitzung des Nutzers und darf deshalb nur zu diesem Modul führen. Erlaubt ist nur, was
    /// der Browser nicht umdeutet: Einen Tab etwa entfernt er, und aus zwei Punkten drumherum würde "..".
    /// </summary>
    private static bool IsOwn(string path, string id)
    {
        if (path == $"/api/{id}")
            return true;
        if (!path.StartsWith($"/api/{id}/", StringComparison.Ordinal))
            return false;
        var rest = path[$"/api/{id}/".Length..];
        // Auch ohne die Werte der Parameter darf kein Teil "." oder ".." sein.
        return rest.Length == 0
            || PathRest().IsMatch(rest) && !rest.Split('/').Any(part => PathValue().Replace(part, "") is "." or "..");
    }

    private static JsonObject PathItem(JsonObject item, HashSet<string> known)
    {
        var clean = new JsonObject();
        foreach (var method in Methods)
            if (item[method] is JsonObject operation)
                clean[method] = Operation(operation, known);
        if (clean.Count > 0)
            Add(clean, "parameters", Parameters(item["parameters"], known));
        return clean;
    }

    private static JsonObject Operation(JsonObject operation, HashSet<string> known)
    {
        var clean = Texts(operation, "summary", "description");
        AddFlag(clean, operation, "deprecated");
        Add(clean, "parameters", Parameters(operation["parameters"], known));
        if (operation["requestBody"] is JsonObject body && Content(body["content"], known) is { } content)
        {
            var kept = Texts(body, "description");
            AddFlag(kept, body, "required");
            kept["content"] = content;
            clean["requestBody"] = kept;
        }

        var responses = new JsonObject();
        foreach (var (status, answer) in operation["responses"] as JsonObject ?? [])
            if (Status().IsMatch(status) && answer is JsonObject response && !response.ContainsKey("$ref"))
            {
                // Die Beschreibung ist Pflicht.
                var kept = new JsonObject { ["description"] = Prose(Text(response["description"]) ?? "") };
                Add(kept, "content", Content(response["content"], known));
                responses[status] = kept;
            }
        clean["responses"] = responses;
        return clean;
    }

    private static JsonArray? Parameters(JsonNode? parameters, HashSet<string> known)
    {
        var clean = new JsonArray();
        foreach (var parameter in (parameters as JsonArray ?? []).OfType<JsonObject>())
        {
            // Cookies gehören der Anmeldung.
            if (Text(parameter["name"]) is not { } name || Text(parameter["in"]) is not { } place
                || place is not ("path" or "query" or "header"))
                continue;
            var kept = Texts(parameter, "description");
            kept["name"] = Plain(name);
            kept["in"] = place;
            AddFlag(kept, parameter, "deprecated");
            if (place == "path")
            {
                // Vorgaben landeten in der Adresse. Mit ".." darin führte sie zu einem anderen Teil der Toolbox.
                kept["required"] = true;
                var type = Text((parameter["schema"] as JsonObject)?["type"]);
                kept["schema"] = new JsonObject { ["type"] = type is "integer" or "number" or "boolean" ? type : "string" };
            }
            else
            {
                AddFlag(kept, parameter, "required");
                AddFlag(kept, parameter, "explode");
                Add(kept, "schema", Schema(parameter["schema"], known));
                Add(kept, "example", Data(parameter["example"]));
            }
            clean.Add(kept);
        }
        return clean.Count > 0 ? clean : null;
    }

    private static JsonObject? Content(JsonNode? content, HashSet<string> known)
    {
        var clean = new JsonObject();
        foreach (var (type, value) in content as JsonObject ?? [])
            if (value is JsonObject media)
            {
                var kept = new JsonObject();
                Add(kept, "schema", Schema(media["schema"], known));
                Add(kept, "example", Data(media["example"]));
                var examples = new JsonObject();
                foreach (var (name, example) in media["examples"] as JsonObject ?? [])
                    if (example is JsonObject described && described.ContainsKey("value"))
                    {
                        var shown = Texts(described, "summary", "description");
                        shown["value"] = Data(described["value"]);
                        examples[Plain(name)] = shown;
                    }
                if (examples.Count > 0)
                    kept["examples"] = examples;
                clean[Plain(type)] = kept;
            }
        return clean.Count > 0 ? clean : null;
    }

    /// <returns>null, wenn es kein Schema ist.</returns>
    private static JsonNode? Schema(JsonNode? node, HashSet<string> known)
    {
        if (node?.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
            return node.DeepClone();
        if (node is not JsonObject schema)
            return null;

        var clean = Texts(schema, "title", "description");
        foreach (var (key, value) in schema)
            switch (key)
            {
                case "$ref":
                    if (Text(value) is { } target && Reference().Match(target) is { Success: true } match
                        && known.Contains(match.Groups["name"].Value))
                        clean[key] = target;
                    break;
                case "properties" when value is JsonObject properties:
                    var kept = new JsonObject();
                    foreach (var (name, property) in properties)
                        Add(kept, Plain(name), Schema(property, known));
                    clean[key] = kept;
                    break;
                case "items" or "additionalProperties" or "not":
                    Add(clean, key, Schema(value, known));
                    break;
                case "allOf" or "anyOf" or "oneOf" or "prefixItems" when value is JsonArray choices:
                    clean[key] = new JsonArray([.. choices.Select(choice => Schema(choice, known)).Where(choice => choice is not null)]);
                    break;
                case "required" or "enum" when value is JsonArray:
                case "type" when value is JsonArray || Text(value) is not null:
                case "format" or "pattern" or "contentEncoding" or "contentMediaType" when Text(value) is not null:
                case "default" or "const" or "example":
                case "examples" when value is JsonArray:
                    clean[key] = Data(value);
                    break;
                case "nullable" or "deprecated" or "readOnly" or "writeOnly" or "uniqueItems":
                    AddFlag(clean, schema, key);
                    break;
                case "minimum" or "maximum" or "exclusiveMinimum" or "exclusiveMaximum" or "multipleOf" or "minLength" or "maxLength"
                    or "minItems" or "maxItems" or "minProperties" or "maxProperties"
                    when value?.GetValueKind() is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False:
                    clean[key] = value.DeepClone();
                    break;
            }
        return clean;
    }

    /// <summary>Beispiele und Vorgaben. Auch hier löste die Testseite "$ref" auf und läse "x-…".</summary>
    private static JsonNode? Data(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject values:
                var clean = new JsonObject();
                foreach (var (name, value) in values)
                    if (!name.StartsWith('$') && !name.StartsWith("x-", StringComparison.OrdinalIgnoreCase))
                        clean[Plain(name)] = Data(value);
                return clean;
            case JsonArray items:
                return new JsonArray([.. items.Select(Data)]);
            default:
                return Text(node) is { } text ? Plain(text) : node?.DeepClone();
        }
    }

    private static JsonObject Texts(JsonObject from, params string[] keys)
    {
        var clean = new JsonObject();
        foreach (var key in keys)
            if (Text(from[key]) is { } text)
                clean[key] = Prose(text);
        return clean;
    }

    private static void AddFlag(JsonObject to, JsonObject from, string key)
    {
        if (from[key]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
            to[key] = from[key]!.DeepClone();
    }

    private static void Add(JsonObject to, string key, JsonNode? value)
    {
        if (value is not null)
            to[key] = value;
    }

    private static string? Text(JsonNode? node)
        => node?.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;

    /// <summary>Kein HTML und kein Link in Markdown.</summary>
    private static string Plain(string text)
        => text.Replace('<', '‹').Replace('>', '›').Replace("](", "] (", StringComparison.Ordinal);

    /// <summary>
    /// Texte zeigt die Testseite als Markdown. Dort wird sonst auch eine nackte Adresse zum Link, selbst wenn Teile davon als
    /// "&amp;#58;" oder mit "\" geschrieben sind.
    /// </summary>
    internal static string Prose(string text)
        => LinkStart().Replace(Escape().Replace(Plain(text), "$0 "), "$0 ")
            .Replace("]:", "] :", StringComparison.Ordinal).Replace("://", ": //", StringComparison.Ordinal)
            .Replace("@", " @", StringComparison.Ordinal);

    [GeneratedRegex(@"^3\.[0-9]\.[0-9]{1,3}$")]
    private static partial Regex Format();

    [GeneratedRegex("^([1-5][0-9X]{2}|default)$")]
    private static partial Regex Status();

    // So verlangt es OpenAPI.
    [GeneratedRegex(@"^[A-Za-z0-9._-]+\z")]
    private static partial Regex SchemaName();

    [GeneratedRegex($@"^{SchemaPrefix}(?<name>[A-Za-z0-9._-]+)(/[A-Za-z0-9._~-]+)*\z")]
    private static partial Regex Reference();

    // Was ein Pfad laut RFC 3986 ohne Kodierung enthalten darf, und Parameter in Klammern.
    [GeneratedRegex(@"^([A-Za-z0-9._~!$&'()*+,;=:@-]|\{[A-Za-z0-9_.-]+\})+(/([A-Za-z0-9._~!$&'()*+,;=:@-]|\{[A-Za-z0-9_.-]+\})+)*/?\z")]
    private static partial Regex PathRest();

    [GeneratedRegex(@"\{[^}]*\}")]
    private static partial Regex PathValue();

    // Der Anfang von "&#58;" oder "&colon;" und jeder Schrägstrich, der in Markdown das nächste Zeichen schützt.
    [GeneratedRegex(@"&(?=#?[A-Za-z0-9]+;)|\\(?=[!-/:-@\[-`{-~])")]
    private static partial Regex Escape();

    [GeneratedRegex(@"www\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkStart();
}
