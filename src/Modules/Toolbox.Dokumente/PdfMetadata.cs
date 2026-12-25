using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Toolbox.Dokumente;

/// <summary>
/// Metadaten eines PDFs. Sie stehen nicht nur im Verzeichnis "Info": XMP kann an jedem Objekt hängen, Programme legen
/// eigene Daten ab, und beim schnellen Speichern bleibt der frühere Stand in der Datei.
/// </summary>
internal static class PdfMetadata
{
    /// <summary>Anmerkungen, die zur Seite gehören oder schon anders zählen.</summary>
    private static readonly string[] NotCounted = ["/Link", "/Widget", "/Popup", "/FileAttachment"];

    /// <param name="original">Die Datei, wie sie kam: Beim Reparieren kann ein früherer Stand schon verschwunden sein.</param>
    public static DocumentMetadata Read(string file, ReadOnlySpan<byte> original)
    {
        var earlier = CountVersions(original) - 1;
        var found = Scan(file);
        var values = Values(file, found);
        if (earlier > 0)
            values.Add(new MetadataValue("EarlierVersions", earlier.ToString(CultureInfo.InvariantCulture)));
        // Was an nichts mehr hängt, ist beim Entfernen auch weg und zählt nicht als übrig.
        Qpdf.Rewrite(file);
        return DocumentMetadata.Create("pdf", values, Scan(file).Remaining);
    }

    /// <returns>false, wenn danach noch etwas da ist.</returns>
    public static bool Remove(string file, int pages)
    {
        // Schreibt immer neu, auch ohne Fund. Nur so fallen frühere Stände weg und alles, was an nichts mehr hängt.
        Qpdf.Update(file, Changes(Scan(file)));
        return Scan(file).IsClean && CountVersions(File.ReadAllBytes(file)) == 1
            && Qpdf.Ask("--show-npages", file) is (0, var count, _) && count.Trim() == pages.ToString(CultureInfo.InvariantCulture);
    }

    private static Found Scan(string file)
    {
        var found = new Found();
        Qpdf.ReadObjects(file, (id, item) =>
        {
            if (id == "trailer")
            {
                found.Trailer = item.Get("value").Clone();
                return;
            }
            var isStream = item.TryGet("stream", out var stream);
            var value = isStream ? stream.Get("dict") : item.Get("value");
            if (isStream)
                found.Streams.Add(id);
            if (isStream && (value.Text("/Type") == "/Metadata" || value.Text("/Subtype") == "/XML"))
                found.Xmp.Add(id);
            if (IsUsed(value, isStream))
                found.Used.Add(id);
            if (Look(value, found))
                found.Suspects.Add((id, isStream, value.Clone()));
        });
        found.Suspects.RemoveAll(s => !Contains(s.Value, found));
        return found;
    }

    /// <summary>Zählt, was bleibt.</summary>
    /// <returns>Ob irgendwo darin Metadaten stehen könnten.</returns>
    private static bool Look(JsonElement value, Found found)
    {
        if (value.ValueKind == JsonValueKind.Array)
            return value.EnumerateArray().Aggregate(false, (any, item) => Look(item, found) | any);
        if (value.ValueKind != JsonValueKind.Object)
            return false;
        if (value.TryGet("/Rect", out _) && value.Text("/Subtype") is { } type && !NotCounted.Contains(type))
            found.Remaining.Add(Counts.Annotations);
        if (value.TryGet("/EF", out _))
            found.Remaining.Add(Counts.Attachments);
        if (value.TryGet("/ByteRange", out _))
            found.Remaining.Add(Counts.Signatures);
        var suspect = false;
        foreach (var member in value.EnumerateObject())
        {
            suspect |= member.Name is "/Metadata" or "/PieceInfo" or "/LastModified" or "/Thumb" or "/M" or "/CreationDate";
            suspect |= Look(member.Value, found);
        }
        return suspect;
    }

    /// <summary>Ob das selbst Metadaten sind und nicht nur so heißt.</summary>
    private static bool IsMetadata(JsonElement parent, JsonProperty member, Found found) => member.Name switch
    {
        // Seiten dürfen auch ihre Bilder so nennen.
        "/Metadata" => member.Value.ValueKind == JsonValueKind.String && !found.Used.Contains(member.Value.GetString()!),
        "/PieceInfo" => true,
        "/LastModified" => IsText(member.Value),
        "/Thumb" => parent.Text("/Type") == "/Page",
        // Bei Notizen gehört die Zeit zu dem, was bleibt und gezählt wird.
        "/M" or "/CreationDate" => IsText(member.Value) && parent.TryGet("/Rect", out _) && parent.Text("/Subtype") is "/Link" or "/Widget",
        _ => false,
    };

    private static bool IsText(JsonElement value)
        => value.ValueKind == JsonValueKind.String && value.GetString() is ['u' or 'b', ':', ..];

    /// <summary>Ob es zum Zeichnen einer Seite gehört, etwa ein Bild, eine Schrift oder ein Farbraum.</summary>
    private static bool IsUsed(JsonElement value, bool isStream)
        => value.Text("/Subtype") is "/Image" or "/Form" || value.ValueKind == JsonValueKind.Array
            || value.TryGet("/PatternType", out _) || value.TryGet("/ShadingType", out _)
            || (!isStream && value.TryGet("/Type", out _));

    private static bool Contains(JsonElement value, Found found) => value.ValueKind switch
    {
        JsonValueKind.Array => value.EnumerateArray().Any(item => Contains(item, found)),
        JsonValueKind.Object => value.EnumerateObject().Any(m => IsMetadata(value, m, found) || Contains(m.Value, found)),
        _ => false,
    };

    private static IEnumerable<(JsonElement Parent, JsonProperty Member)> Members(JsonElement value, Found found)
        => value.ValueKind switch
        {
            JsonValueKind.Array => value.EnumerateArray().SelectMany(item => Members(item, found)),
            JsonValueKind.Object => value.EnumerateObject().SelectMany(m =>
                IsMetadata(value, m, found) ? [(value, m)] : Members(m.Value, found)),
            _ => [],
        };

    private static List<MetadataValue> Values(string file, Found found)
    {
        var values = new List<MetadataValue>();
        var objects = new PdfObjects(file);
        var info = objects.Follow(found.Trailer, "/Info");
        objects.LoadFrom(info.Values());
        foreach (var member in info.Members())
        {
            var text = Text(objects.Resolve(member.Value));
            if (!string.IsNullOrWhiteSpace(text))
                values.Add(new MetadataValue(member.Name.TrimStart('/'), text));
        }

        var members = found.Suspects.SelectMany(s => Members(s.Value, found)).ToList();
        // Zuerst das XMP des ganzen Dokuments, das übrige gehört nur zu einzelnen Teilen.
        var catalog = objects.Follow(found.Trailer, "/Root").Text("/Metadata");
        var xmp = members.Where(m => m.Member.Name == "/Metadata").Select(m => m.Member.Value.GetString()!)
            .Concat(found.Xmp).Distinct().OrderBy(id => id != catalog).ToList();
        foreach (var content in PdfObjects.ReadStreams(file, xmp))
            values.AddRange(XmpMetadata.Read(content));
        foreach (var (_, member) in members.Where(m => m.Member.Name != "/Metadata"))
            values.Add(new MetadataValue(member.Name.TrimStart('/'), IsText(member.Value) ? Text(member.Value) : ""));
        return values;
    }

    /// <summary>Text aus der Schreibweise von qpdf: "u:Text", "b:Hex" oder "/Name".</summary>
    private static string Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() switch
        {
            ['u', ':', .. var text] => text,
            ['b', ':', .. var hex] => Encoding.Latin1.GetString(Convert.FromHexString(hex)),
            ['/', .. var name] => name,
            var other => other!,
        },
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        _ => value.GetRawText(),
    };

    private static Dictionary<string, JsonObject> Changes(Found found)
    {
        var changes = new Dictionary<string, JsonObject>();
        foreach (var (id, isStream, value) in found.Suspects)
        {
            var clean = new JsonObject();
            foreach (var target in Members(value, found).Where(m => m.Member.Name == "/Metadata"))
            {
                var reference = target.Member.Value.GetString()!;
                changes[$"obj:{reference}"] = Nothing(found.Streams.Contains(reference));
            }
            clean[isStream ? "stream" : "value"] = isStream ? new JsonObject { ["dict"] = Clean(value, found) } : Clean(value, found);
            changes.TryAdd($"obj:{id}", clean);
        }
        // Auch leeren, nicht nur den Verweis entfernen: Vielleicht zeigt noch etwas anderes darauf.
        foreach (var id in found.Xmp)
            changes[$"obj:{id}"] = Nothing(isStream: true);
        if (found.Trailer.Text("/Info") is { } info)
            changes[$"obj:{info}"] = Nothing(isStream: false);
        if (found.Trailer.ValueKind == JsonValueKind.Object)
        {
            // Alles Übrige muss stehen bleiben, ohne "/Size" schriebe qpdf ein beschädigtes PDF. Die Kennung verriete,
            // aus welcher Datei diese hier entstand; qpdf macht eine neue.
            var trailer = JsonObject.Create(found.Trailer)!;
            trailer.Remove("/Info");
            trailer.Remove("/ID");
            changes["trailer"] = new JsonObject { ["value"] = trailer };
        }
        return changes;
    }

    private static JsonObject Nothing(bool isStream) => isStream
        ? new JsonObject { ["stream"] = new JsonObject { ["dict"] = new JsonObject(), ["data"] = "" } }
        : new JsonObject { ["value"] = new JsonObject() };

    private static JsonNode? Clean(JsonElement value, Found found) => value.ValueKind switch
    {
        JsonValueKind.Array => new JsonArray([.. value.EnumerateArray().Select(item => Clean(item, found))]),
        JsonValueKind.Object => new JsonObject(value.EnumerateObject().Where(m => !IsMetadata(value, m, found))
            .Select(m => KeyValuePair.Create(m.Name, Clean(m.Value, found)))),
        _ => JsonNode.Parse(value.GetRawText()),
    };

    /// <summary>
    /// Wie oft das PDF gespeichert wurde, ohne es neu zu schreiben: So oft endet darin ein Stand. Jeder nennt vor seinem
    /// Ende, wo sein Verzeichnis steht; ein PDF im PDF fällt dadurch nicht auf.
    /// </summary>
    private static int CountVersions(ReadOnlySpan<byte> pdf)
    {
        var start = pdf[..Math.Min(pdf.Length, 1024)].IndexOf("%PDF-"u8);
        var count = 0;
        for (var at = 0; pdf[at..].IndexOf("startxref"u8) is >= 0 and var next;)
        {
            at += next + "startxref"u8.Length;
            var rest = pdf[at..Math.Min(pdf.Length, at + 40)].TrimStart(" \r\n\t"u8);
            var digits = rest.IndexOfAnyExceptInRange((byte)'0', (byte)'9');
            if (digits <= 0 || !int.TryParse(rest[..digits], NumberStyles.None, CultureInfo.InvariantCulture, out var table)
                || !rest[digits..].TrimStart(" \r\n\t"u8).StartsWith("%%EOF"u8))
                continue;
            // Fürs Web gespeicherte haben vorne ein zweites Verzeichnis, das auf 0 zeigt.
            if (table > 0 && (IsTable(pdf, table) || IsTable(pdf, table + start)))
                count++;
        }
        return Math.Max(count, 1);
    }

    private static bool IsTable(ReadOnlySpan<byte> pdf, int at)
    {
        if (at < 0 || at >= pdf.Length)
            return false;
        var text = pdf[at..Math.Min(pdf.Length, at + 40)].TrimStart(" \r\n\t"u8);
        return text.StartsWith("xref"u8) || (text.Length > 0 && char.IsAsciiDigit((char)text[0]) && text.IndexOf(" obj"u8) > 0);
    }

    private sealed class Found
    {
        public JsonElement Trailer { get; set; }
        /// <summary>Streams, die sich selbst Metadaten nennen.</summary>
        public List<string> Xmp { get; } = [];
        /// <summary>Was zum Zeichnen einer Seite gehört.</summary>
        public HashSet<string> Used { get; } = [];
        public HashSet<string> Streams { get; } = [];
        /// <summary>Objekte, in denen Metadaten stehen oder auf welche verweisen.</summary>
        public List<(string Id, bool IsStream, JsonElement Value)> Suspects { get; } = [];
        public Counts Remaining { get; } = new();

        public bool IsClean => Xmp.Count == 0 && Suspects.Count == 0 && !Trailer.TryGet("/Info", out _);
    }
}
