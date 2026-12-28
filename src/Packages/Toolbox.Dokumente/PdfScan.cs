using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Toolbox.Dokumente;

/// <summary>Ein Durchlauf durch alle Objekte eines PDFs: wo Metadaten stehen, was sonst Namen enthält und woran nichts mehr hängt.</summary>
internal sealed class PdfScan
{
    /// <summary>Wie die Schlüssel eines Verzeichnisses zu verstehen sind. Das hängt davon ab, wo es steht.</summary>
    private enum Place
    {
        Dictionary,

        /// <summary>Die Schlüssel hat das Programm frei gewählt, etwa für Schriften und Bilder. "/Metadata" kann hier ein Bild sein.</summary>
        Names,

        /// <summary>Das Aussehen eines Formularfelds; eine Ebene tiefer stehen die Namen seiner Zustände.</summary>
        Appearance,
    }

    private static readonly string[] NameKeys =
        ["/XObject", "/Font", "/ColorSpace", "/Pattern", "/Shading", "/ExtGState", "/Properties", "/Dests", "/CharProcs", "/RoleMap", "/ClassMap", "/Colorants"];

    /// <summary>Anmerkungen, die zur Seite gehören oder schon anders zählen.</summary>
    private static readonly string[] NotCounted = ["/Link", "/Widget", "/Popup", "/FileAttachment"];

    /// <summary>Text, den man sieht oder der zu etwas gehört, was schon zählt.</summary>
    private static readonly HashSet<string> ContentKeys =
    [
        "/Title", "/Alt", "/ActualText", "/E", "/T", "/TU", "/TM", "/V", "/DV", "/RV", "/Contents", "/Subj", "/Name", "/F", "/UF", "/Desc", "/DA", "/DS",
        "/CA", "/RC", "/AC", "/JS", "/URI", "/Lang", "/Reason", "/Location", "/ContactInfo",
    ];

    /// <summary>Was am Ende jeder Datei steht. "/Info" und "/ID" gehören zu den Metadaten.</summary>
    private static readonly string[] TrailerKeys =
        ["/Root", "/Size", "/Info", "/ID", "/Prev", "/XRefStm", "/Encrypt", "/Type", "/W", "/Index", "/Length", "/Filter", "/DecodeParms"];

    private readonly string[] _needles;
    private readonly Dictionary<string, Place> _places = [];
    /// <summary>Objekte, die nur aus einem Text bestehen.</summary>
    private readonly Dictionary<string, string> _texts = [];
    private readonly HashSet<string> _embedded = [];
    private readonly HashSet<string> _drawn = [];
    private readonly HashSet<string> _streams = [];
    private readonly List<string> _typedXmp = [];
    private readonly List<string> _unknownStreams = [];
    private readonly Dictionary<int, int[]> _references = [];
    /// <summary>Objekte mit Inhalt, also Text oder Daten.</summary>
    private readonly List<int> _content = [];
    private bool _isForWeb;
    private int? _webHints;

    private PdfScan(string[] needles) => _needles = needles;

    public JsonElement Trailer { get; private set; }

    /// <summary>Objekte, in denen Metadaten stehen.</summary>
    public List<(string Id, bool IsStream, JsonElement Value)> Suspects { get; } = [];

    public Counts Remaining { get; } = new();

    /// <summary>Streams, die sich selbst Metadaten nennen.</summary>
    public IEnumerable<string> TypedXmp => _typedXmp.Where(id => !_embedded.Contains(id));

    /// <summary>
    /// Streams, deren Zweck dieser Durchlauf nicht kennt. Darin kann XMP stecken, etwa in Formularen (XFA). Nicht dabei
    /// ist, was auf der Seite zu sehen ist, und der Inhalt von Anhängen.
    /// </summary>
    public List<string> UnknownStreams => [.. _unknownStreams.Where(id => !_embedded.Contains(id) && !_drawn.Contains(id))];

    /// <summary>So viele Objekte stehen noch in der Datei, obwohl nichts mehr darauf verweist.</summary>
    public int Leftovers { get; private set; }

    public bool IsClean => !TypedXmp.Any() && Suspects.Count == 0 && Leftovers == 0
        && !Trailer.TryGet("/Info", out _) && !TrailerExtras.Any();

    /// <summary>Was ein Programm am Ende der Datei selbst dazugeschrieben hat.</summary>
    public IEnumerable<JsonProperty> TrailerExtras => Trailer.Members().Where(m => !TrailerKeys.Contains(m.Name));

    /// <param name="needles">Texte, die an unbekannten Stellen auffallen sollen.</param>
    public static PdfScan Run(string file, params string[] needles)
    {
        var scan = new PdfScan(needles);
        Qpdf.ReadObjects(file, scan.Add);
        scan.Finish();
        return scan;
    }

    public bool IsStream(JsonElement value) => value.ValueKind == JsonValueKind.String && _streams.Contains(value.GetString()!);

    /// <returns>null, wenn es kein Text ist.</returns>
    public string? TextOf(JsonElement value) => value.ValueKind != JsonValueKind.String ? null
        : value.GetString()! is var text && _texts.TryGetValue(text, out var found) ? found
        : Decode(text);

    /// <summary>Die Einträge mit Metadaten.</summary>
    public IEnumerable<JsonProperty> Metadata(string id, JsonElement value) => Metadata(value, _places.GetValueOrDefault(id));

    /// <summary>Dasselbe ohne diese Einträge.</summary>
    public JsonNode? Clean(string id, JsonElement value) => Clean(value, _places.GetValueOrDefault(id));

    private static string? Decode(string text) => text switch
    {
        ['u', ':', .. var plain] => plain,
        ['b', ':', .. var hex] => Encoding.Latin1.GetString(Convert.FromHexString(hex)),
        _ => null,
    };

    private void Add(string id, JsonElement item)
    {
        if (id == "trailer")
        {
            Trailer = item.Get("value").Clone();
            return;
        }
        var isStream = item.TryGet("stream", out var stream);
        var value = isStream ? stream.Get("dict") : item.Get("value");
        var type = value.Text("/Type");
        if (type is "/XRef" or "/ObjStm")
            return;

        var number = Number(id);
        var references = new List<int>();
        var hasText = false;
        if (Look(value, Place.Dictionary, references, ref hasText))
            Suspects.Add((id, isStream, value.Clone()));
        if (references.Count > 0)
            _references[number] = [.. references];
        if (isStream)
        {
            _streams.Add(id);
            Classify(id, value, type);
        }
        else if (TextOf(value) is { } text)
        {
            _texts[id] = text;
        }
        _isForWeb |= value.TryGet("/Linearized", out _);
        // Fürs Web gespeicherte haben einen Stream, auf den nur eine Position verweist.
        if (isStream && type is null && value.Get("/S").ValueKind == JsonValueKind.Number)
            _webHints = number;
        if (isStream || hasText)
            _content.Add(number);
    }

    private void Classify(string id, JsonElement dictionary, string? type)
    {
        if (type == "/Metadata")
            _typedXmp.Add(id);
        else if (type == "/EmbeddedFile")
            _embedded.Add(id);
        else if (type != "/CMap"
            && dictionary.Text("/Subtype") is not ("/Image" or "/Form" or "/Type1C" or "/CIDFontType0C" or "/OpenType")
            && !new[] { "/Length1", "/PatternType", "/ShadingType", "/FunctionType", "/N" }.Any(key => dictionary.TryGet(key, out _)))
            _unknownStreams.Add(id);
    }

    private static int Number(string reference) => int.Parse(reference.AsSpan(0, reference.IndexOf(' ')), CultureInfo.InvariantCulture);

    private static bool IsReference(string text) => text.Length > 4 && char.IsAsciiDigit(text[0]) && text.EndsWith(" R", StringComparison.Ordinal);

    private static Place Below(Place place, JsonElement parent, string key)
        => place == Place.Names ? Place.Dictionary
            : place == Place.Appearance ? key is "/N" or "/R" or "/D" ? Place.Names : Place.Dictionary
            : key == "/AP" ? Place.Appearance
            // Ein Muster verweist unter diesem Schlüssel auf genau einen Verlauf.
            : NameKeys.Contains(key) && !parent.TryGet("/PatternType", out _) ? Place.Names
            : Place.Dictionary;

    /// <returns>Ob darin Metadaten stehen könnten. Sicher ist es erst, wenn alle Objekte bekannt sind.</returns>
    private bool Look(JsonElement value, Place place, List<int> references, ref bool hasText)
    {
        var suspect = false;
        switch (value.ValueKind)
        {
            case JsonValueKind.String when value.GetString()! is var text:
                if (IsReference(text))
                    references.Add(Number(text));
                else
                    hasText |= text is ['u' or 'b', ':', _, ..];
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                    suspect |= Look(item, Place.Dictionary, references, ref hasText);
                break;
            case JsonValueKind.Object:
                Count(value);
                foreach (var member in value.EnumerateObject())
                {
                    var below = Below(place, value, member.Name);
                    Remember(member, place, below);
                    suspect |= member.Name is "/Metadata" or "/PieceInfo" or "/CreatorInfo" or "/LastModified" or "/Thumb" or "/M" or "/CreationDate"
                        or "/Author" or "/Creator" or "/Producer" or "/Keywords" || (member.Name == "/I" && IsThread(value))
                        || (member.Name == "/T" && value.Text("/Subtype") == "/Link");
                    suspect |= Look(member.Value, below, references, ref hasText);
                }
                break;
        }
        return suspect;
    }

    private void Count(JsonElement value)
    {
        if (value.TryGet("/Rect", out _) && value.Text("/Subtype") is { } type && !NotCounted.Contains(type))
            Remaining.Add(Counts.Annotations);
        if (value.TryGet("/EF", out _))
            Remaining.Add(Counts.Attachments);
        if (value.TryGet("/ByteRange", out _))
            Remaining.Add(Counts.Signatures);
    }

    private void Remember(JsonProperty member, Place place, Place below)
    {
        if (_needles.Length > 0 && place != Place.Names && !ContentKeys.Contains(member.Name)
            && member.Value.ValueKind == JsonValueKind.String && Decode(member.Value.GetString()!) is { } text && HasNeedle(text))
            Remaining.Add(Counts.Other);
        // Der Inhalt einer Seite kann auf mehrere Streams verteilt sein.
        foreach (var reference in member.Name is "/Contents" ? member.Value.Items().Append(member.Value)
            : member.Name is "/EF" ? member.Value.Values() : [member.Value])
        {
            if (reference.ValueKind != JsonValueKind.String || reference.GetString()! is var id && !IsReference(id))
                continue;
            if (member.Name == "/EF")
                _embedded.Add(id);
            else if (member.Name == "/Contents" || place == Place.Names)
                _drawn.Add(id);
            else if (below != Place.Dictionary)
                _places[id] = below;
        }
    }

    public bool HasNeedle(string text) => _needles.Any(n => text.Contains(n, StringComparison.OrdinalIgnoreCase));

    private void Finish()
    {
        // Das Verzeichnis selbst fällt als Ganzes weg.
        var info = Trailer.Text("/Info");
        Suspects.RemoveAll(s => s.Id == info || !Metadata(s.Id, s.Value).Any());

        var reached = new HashSet<int>();
        var next = new Stack<int>();
        var references = new List<int>();
        var hasText = false;
        Look(Trailer, Place.Dictionary, references, ref hasText);
        references.ForEach(next.Push);
        while (next.TryPop(out var number))
        {
            if (reached.Add(number) && _references.TryGetValue(number, out var further))
                Array.ForEach(further, next.Push);
        }
        Leftovers = _content.Count(number => !reached.Contains(number) && !(_isForWeb && number == _webHints));
    }

    /// <summary>Ein Artikel, der sich über mehrere Seiten zieht. Er hat ein eigenes Verzeichnis wie das ganze PDF.</summary>
    private static bool IsThread(JsonElement value)
        => value.TryGet("/F", out _) && !value.TryGet("/Subtype", out _) && !value.TryGet("/FT", out _)
            && (value.Get("/I").ValueKind == JsonValueKind.Object || (value.Text("/I") is { } id && IsReference(id)));

    private bool IsText(JsonElement value) => TextOf(value) is not null;

    private bool IsInfo(JsonElement value)
        => new[] { "/Author", "/Creator", "/Producer", "/Keywords" }.Any(key => IsText(value.Get(key)));

    private static bool IsLink(JsonElement value) => value.TryGet("/Rect", out _) && value.Text("/Subtype") == "/Link";

    /// <summary>Ob das selbst Metadaten sind und nicht nur so heißt.</summary>
    private bool IsMetadata(JsonElement parent, JsonProperty member, Place place) => place != Place.Names && member.Name switch
    {
        "/Metadata" or "/PieceInfo" or "/CreatorInfo" => true,
        "/LastModified" or "/Author" or "/Creator" or "/Producer" or "/Keywords" => IsText(member.Value),
        "/Title" or "/Subject" or "/ModDate" => IsText(member.Value) && IsInfo(parent),
        "/Thumb" => parent.Text("/Type") == "/Page" || parent.TryGet("/Parent", out _),
        "/I" => IsThread(parent),
        "/T" => IsText(member.Value) && IsLink(parent),
        // Bei Notizen gehört die Zeit zu dem, was bleibt und gezählt wird.
        "/M" or "/CreationDate" => IsText(member.Value)
            && (IsInfo(parent) || IsLink(parent) || (parent.TryGet("/Rect", out _) && parent.Text("/Subtype") == "/Widget")),
        _ => false,
    };

    private IEnumerable<JsonProperty> Metadata(JsonElement value, Place place) => value.ValueKind switch
    {
        JsonValueKind.Array => value.EnumerateArray().SelectMany(item => Metadata(item, Place.Dictionary)),
        JsonValueKind.Object => value.EnumerateObject().SelectMany(m =>
            IsMetadata(value, m, place) ? [m] : Metadata(m.Value, Below(place, value, m.Name))),
        _ => [],
    };

    private JsonNode? Clean(JsonElement value, Place place) => value.ValueKind switch
    {
        JsonValueKind.Array => new JsonArray([.. value.EnumerateArray().Select(item => Clean(item, Place.Dictionary))]),
        JsonValueKind.Object => new JsonObject(value.EnumerateObject().Where(m => !IsMetadata(value, m, place))
            .Select(m => KeyValuePair.Create(m.Name, Clean(m.Value, Below(place, value, m.Name))))),
        _ => JsonNode.Parse(value.GetRawText()),
    };
}
