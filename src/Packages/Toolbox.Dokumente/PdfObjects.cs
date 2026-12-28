using System.Text.Json;
using System.Text.RegularExpressions;

namespace Toolbox.Dokumente;

/// <summary>
/// Einzelne Objekte eines PDFs, von qpdf als JSON. Nur die gebrauchten: Alle zusammen wären bei großen PDFs zu viel für
/// den Arbeitsspeicher.
/// </summary>
internal sealed partial class PdfObjects(string file)
{
    private readonly Dictionary<string, JsonElement> _values = [];
    private readonly Dictionary<string, JsonElement> _streams = [];

    /// <summary>Die Seiten in ihrer Reihenfolge.</summary>
    public List<string> PageIds()
        => [.. Load(["trailer"], "--json-key=pages").Get("pages").Items().Select(p => p.Text("object")!)];

    /// <returns>Die ganze Antwort, samt dem, was <paramref name="arguments"/> noch verlangt.</returns>
    public JsonElement Load(IEnumerable<string> ids, params string[] arguments)
    {
        var missing = ids.Where(id => !_values.ContainsKey(id)).Distinct().ToList();
        if (missing.Count == 0)
            return default;
        // Über eine Datei: Bei großen Formularen wären es für die Befehlszeile zu viele.
        // ".json", obwohl es keines ist: Auf Ubuntu darf qpdf in /tmp nur Dateien mit bestimmten Endungen öffnen (AppArmor).
        var list = $"{file}.liste.json";
        File.WriteAllLines(list, missing.Select(id => $"--json-object={id.Replace(" R", "").Replace(' ', ',')}"));
        var answer = Qpdf.AskJson(file, ["--json-key=qpdf", .. arguments, $"@{list}"]);
        File.Delete(list);
        foreach (var item in answer.Get("qpdf").Items().LastOrDefault().Members())
        {
            var id = item.Name.StartsWith("obj:", StringComparison.Ordinal) ? item.Name[4..] : item.Name;
            if (item.Value.TryGet("stream", out var stream))
                _values[id] = (_streams[id] = stream).Get("dict");
            else
                _values[id] = item.Value.Get("value");
        }
        // Verweise ins Leere sind erlaubt und bedeuten "nichts".
        foreach (var id in missing)
            _values.TryAdd(id, default);
        return answer;
    }

    /// <summary>Lädt, worauf diese Werte direkt verweisen.</summary>
    public void LoadFrom(IEnumerable<JsonElement> values) => Load(values.Where(IsReference).Select(v => v.GetString()!));

    public JsonElement Get(string id) => _values.GetValueOrDefault(id);

    /// <summary>Der Wert selbst, auch wenn nur ein schon geladener Verweis dasteht.</summary>
    public JsonElement Resolve(JsonElement value) => IsReference(value) ? Get(value.GetString()!) : value;

    /// <summary>Folgt den Schlüsseln nacheinander und lädt dabei nach.</summary>
    public JsonElement Follow(JsonElement value, params string[] keys)
    {
        foreach (var key in keys)
        {
            value = value.Get(key);
            LoadFrom([value]);
            value = Resolve(value);
        }
        return value;
    }

    public bool IsStream(JsonElement value) => IsReference(value) && _streams.ContainsKey(value.GetString()!);

    /// <summary>Verzeichnis und ausgepackter Inhalt eines Streams.</summary>
    public (JsonElement Dictionary, byte[] Data) Stream(string id)
    {
        if (!_streams.TryGetValue(id, out var stream) || !stream.TryGet("data", out _))
        {
            // Gleich alle: Einzeln läse qpdf für jedes Feld wieder das ganze PDF.
            var ids = _streams.Keys.ToList();
            ids.ForEach(i => _values.Remove(i));
            Load(ids, "--json-stream-data=inline", "--decode-level=generalized");
            stream = _streams[id];
        }
        return (stream.Get("dict"), stream.Get("data").TryGetBytesFromBase64(out var data) ? data : []);
    }

    /// <summary>Verzeichnis und ausgepackter Inhalt dieser Streams; was keiner ist, fehlt.</summary>
    public static IEnumerable<(string Id, JsonElement Dictionary, byte[] Data)> ReadStreams(string file, List<string> ids)
    {
        var objects = new PdfObjects(file);
        objects.Load(ids, "--json-stream-data=inline", "--decode-level=generalized");
        return ids.Where(objects._streams.ContainsKey).Select(id => (id, objects.Stream(id).Dictionary, objects.Stream(id).Data));
    }

    private static bool IsReference(JsonElement value)
        => value.ValueKind == JsonValueKind.String && Reference().IsMatch(value.GetString()!);

    // Text beginnt mit "u:" oder "b:", ein Name mit "/".
    [GeneratedRegex("^[0-9]+ [0-9]+ R$")]
    private static partial Regex Reference();
}

/// <summary>Fremde PDFs halten sich nicht an ihre Regeln: Was nicht passt, ist hier leer statt ein Fehler.</summary>
internal static class JsonElementExtensions
{
    public static bool TryGet(this JsonElement value, string name, out JsonElement found)
    {
        found = default;
        return value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out found);
    }

    public static JsonElement Get(this JsonElement value, string name) => value.TryGet(name, out var found) ? found : default;

    public static string? Text(this JsonElement value, string name)
        => value.Get(name) is { ValueKind: JsonValueKind.String } text && text.GetString() is { Length: > 0 } found ? found : null;

    public static int Int(this JsonElement value, string name)
        => value.Get(name) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var found) ? found : 0;

    public static IEnumerable<JsonElement> Items(this JsonElement value)
        => value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    public static IEnumerable<JsonProperty> Members(this JsonElement value)
        => value.ValueKind == JsonValueKind.Object ? value.EnumerateObject() : [];

    public static IEnumerable<JsonElement> Values(this JsonElement value) => value.Members().Select(m => m.Value);
}
