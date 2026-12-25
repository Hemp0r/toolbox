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
    /// <summary>Kürzere Namen fänden sich zufällig auch in anderem Text.</summary>
    private const int MinNeedle = 5;

    /// <param name="original">Die Datei, wie sie kam: Beim Reparieren kann ein früherer Stand schon verschwunden sein.</param>
    /// <param name="leftovers">So viele Reste gab es vor dem Reparieren.</param>
    public static DocumentMetadata Read(string file, ReadOnlySpan<byte> original, int leftovers)
    {
        var earlier = CountVersions(original) - 1;
        var scan = PdfScan.Run(file);
        var packets = Packets(file, scan);
        var values = Values(file, scan, packets);
        if (earlier > 0)
            values.Add(new MetadataValue("EarlierVersions", earlier.ToString(CultureInfo.InvariantCulture)));
        leftovers = Math.Max(leftovers, scan.Leftovers);
        if (leftovers > 0)
            values.Add(new MetadataValue("Leftovers", leftovers.ToString(CultureInfo.InvariantCulture)));

        // Was bleibt, zeigt nur die bereinigte Datei. Dabei fällt auch auf, wenn ein Name noch an einer Stelle steht, die
        // die Toolbox nicht kennt.
        Clean(file, scan, packets);
        var needles = Needles(values);
        var clean = PdfScan.Run(file, needles);
        if (needles.Length > 0)
        {
            foreach (var _ in PdfObjects.ReadStreams(file, clean.UnknownStreams).Where(s => clean.HasNeedle(Encoding.UTF8.GetString(s.Data))))
                clean.Remaining.Add(Counts.Other);
        }
        return DocumentMetadata.Create("pdf", values, clean.Remaining);
    }

    /// <returns>false, wenn danach noch etwas da ist.</returns>
    public static bool Remove(string file, int pages)
    {
        var scan = PdfScan.Run(file);
        Clean(file, scan, Packets(file, scan));
        var clean = PdfScan.Run(file);
        return clean.IsClean && Packets(file, clean).Count == 0 && CountVersions(File.ReadAllBytes(file)) == 1
            && Qpdf.Ask("--show-npages", file) is (0, var count, _) && count.Trim() == pages.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Streams, die nebenbei auch XMP enthalten.</summary>
    private static List<(string Id, JsonElement Dictionary, string Text)> Packets(string file, PdfScan scan)
        => [.. PdfObjects.ReadStreams(file, scan.UnknownStreams).Select(s => (s.Id, s.Dictionary, Text: Encoding.Latin1.GetString(s.Data)))
            .Where(s => XmpMetadata.IsIn(s.Text))];

    private static List<MetadataValue> Values(string file, PdfScan scan, List<(string Id, JsonElement Dictionary, string Text)> packets)
    {
        var values = new List<MetadataValue>();
        var objects = new PdfObjects(file);
        var info = objects.Follow(scan.Trailer, "/Info");
        objects.LoadFrom(info.Values());
        foreach (var member in info.Members().Select(m => (m.Name, Value: objects.Resolve(m.Value))).Concat(scan.TrailerExtras.Select(m => (m.Name, m.Value))))
        {
            var text = Text(scan, member.Value);
            if (!string.IsNullOrWhiteSpace(text))
                values.Add(new MetadataValue(member.Name.TrimStart('/'), text));
        }

        var members = scan.Suspects.SelectMany(s => scan.Metadata(s.Id, s.Value)).ToList();
        // Zuerst das XMP des ganzen Dokuments, das übrige gehört nur zu einzelnen Teilen.
        var catalog = objects.Follow(scan.Trailer, "/Root").Text("/Metadata");
        var xmp = members.Where(m => m.Name == "/Metadata" && scan.IsStream(m.Value)).Select(m => m.Value.GetString()!)
            .Concat(scan.TypedXmp).Distinct().OrderBy(id => id != catalog).ToList();
        foreach (var stream in PdfObjects.ReadStreams(file, xmp))
            values.AddRange(XmpMetadata.Read(stream.Data));
        foreach (var packet in packets.Where(p => !xmp.Contains(p.Id)))
            values.AddRange(XmpMetadata.FindIn(packet.Text).SelectMany(found => XmpMetadata.Read(Encoding.Latin1.GetBytes(found))));

        foreach (var member in members.Where(m => m.Name != "/Metadata" || !scan.IsStream(m.Value)))
        {
            if (member.Name is "/CreatorInfo" or "/I" && member.Value.ValueKind == JsonValueKind.Object)
                values.AddRange(member.Value.EnumerateObject().Where(m => scan.TextOf(m.Value) is { Length: > 0 })
                    .Select(m => new MetadataValue(m.Name.TrimStart('/'), scan.TextOf(m.Value)!)));
            else
                values.Add(new MetadataValue(member.Name.TrimStart('/'), scan.TextOf(member.Value) ?? ""));
        }
        return values;
    }

    private static string Text(PdfScan scan, JsonElement value) => scan.TextOf(value) ?? value.ValueKind switch
    {
        JsonValueKind.String => value.GetString()!.TrimStart('/'),
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        _ => value.GetRawText(),
    };

    /// <summary>Wonach es sich in der bereinigten Datei zu suchen lohnt: Personen, Firmen und Programme.</summary>
    private static string[] Needles(List<MetadataValue> values)
        => [.. values.Where(v => new[] { "author", "creator", "producer", "company", "manager" }.Any(n => v.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(v => v.Value.Split(", ")).Where(v => v.Length >= MinNeedle).Distinct()];

    /// <summary>
    /// Schreibt immer neu, auch ohne Fund. Nur so fallen frühere Stände weg und alles, woran nichts mehr hängt.
    /// </summary>
    private static void Clean(string file, PdfScan scan, List<(string Id, JsonElement Dictionary, string Text)> packets)
        => Qpdf.Update(file, Changes(scan, packets));

    /// <summary>Eine nach der anderen: Alle zusammen wären bei PDFs aus vielen kleinen Objekten zu viel für den Arbeitsspeicher.</summary>
    private static IEnumerable<KeyValuePair<string, JsonObject>> Changes(
        PdfScan scan, List<(string Id, JsonElement Dictionary, string Text)> packets)
    {
        static KeyValuePair<string, JsonObject> Stream(string id, JsonNode? dictionary, string? data = null)
        {
            var stream = new JsonObject { ["dict"] = dictionary };
            if (data is not null)
                stream["data"] = Convert.ToBase64String(Encoding.Latin1.GetBytes(data));
            return new($"obj:{id}", new JsonObject { ["stream"] = stream });
        }

        // Leeren und nicht nur den Verweis entfernen: Vielleicht zeigt noch etwas anderes darauf.
        var done = new HashSet<string>();
        foreach (var id in scan.TypedXmp.Where(done.Add))
            yield return Stream(id, new JsonObject(), "");
        foreach (var (id, dictionary, text) in packets.Where(p => done.Add(p.Id)))
        {
            var clean = (JsonObject)scan.Clean(id, dictionary)!;
            foreach (var key in new[] { "/Filter", "/DecodeParms", "/Length" })
                clean.Remove(key);
            yield return Stream(id, clean, XmpMetadata.CutFrom(text));
        }
        foreach (var (id, isStream, value) in scan.Suspects.Where(s => !done.Contains(s.Id)))
        {
            var clean = scan.Clean(id, value);
            yield return isStream ? Stream(id, clean) : new($"obj:{id}", new JsonObject { ["value"] = clean });
        }
        if (scan.Trailer.Text("/Info") is { } info)
            yield return new($"obj:{info}", new JsonObject { ["value"] = new JsonObject() });

        // Ohne "/Size" schriebe qpdf ein beschädigtes PDF. Die Kennung verriete, aus welcher Datei diese hier entstand;
        // qpdf macht eine neue.
        var trailer = new JsonObject();
        foreach (var key in new[] { "/Root", "/Size" })
        {
            if (scan.Trailer.TryGet(key, out var value))
                trailer[key] = JsonNode.Parse(value.GetRawText());
        }
        yield return new("trailer", new JsonObject { ["value"] = trailer });
    }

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
}
