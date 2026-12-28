using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using Toolbox.Worker;

namespace Toolbox.Dokumente;

/// <summary>
/// Metadaten eines DOCX. Es ist ein ZIP aus Teilen; welcher Teil was ist, sagen Verweise und nicht die Namen.
/// </summary>
internal sealed class DocxMetadata : IDisposable
{
    public const string MediaType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    public static Text NoDocx => T($"The file is not a DOCX.");

    private const string ContentTypes = "[Content_Types].xml", Relations = "_rels/.rels";
    private const int MaxEntries = 10_000;
    private const long MaxUnpacked = 200_000_000;

    // Verzeichnisse und Metadaten lädt die Toolbox ganz. Echte haben ein paar KB.
    private const long MaxLoaded = 10_000_000;

    /// <summary>So schreibt Word die Zeit jeder Datei im ZIP. Früher geht es nicht.</summary>
    private static readonly DateTime NoTime = new(1980, 1, 1);

    // Jeweils die übliche und die strenge Fassung von Office Open XML.
    private static readonly string[] MetadataRelations =
        ["/core-properties", "/extended-properties", "/extendedProperties", "/custom-properties", "/customProperties", "/metadata/thumbnail",
            // Vertraulichkeitsstufe von Microsoft 365, darin steht die Kennung der Firma.
            "/classificationlabels"];

    private static readonly string[] MetadataRoots =
    [
        "{http://schemas.openxmlformats.org/package/2006/metadata/core-properties}coreProperties",
        "{http://schemas.openxmlformats.org/officeDocument/2006/extended-properties}Properties",
        "{http://purl.oclc.org/ooxml/officeDocument/extendedProperties}Properties",
        "{http://schemas.openxmlformats.org/officeDocument/2006/custom-properties}Properties",
        "{http://purl.oclc.org/ooxml/officeDocument/customProperties}Properties",
        "{http://schemas.microsoft.com/office/2020/mipLabelMetadata}labelList",
    ];

    /// <summary>Was sonst ganz oben verwiesen sein darf. Alles andere kennt die Toolbox nicht.</summary>
    private static readonly string[] KnownRelations = ["/officeDocument", "/digital-signature/origin", "/customXml"];

    private static readonly string[] WordNamespaces =
        ["http://schemas.openxmlformats.org/wordprocessingml/2006/main", "http://purl.oclc.org/ooxml/wordprocessingml/main"];

    private readonly ZipArchive _zip;
    private readonly Dictionary<string, ZipArchiveEntry> _parts = new(StringComparer.OrdinalIgnoreCase);
    private readonly XDocument _types;
    private readonly XDocument _relations;

    private DocxMetadata(ArraySegment<byte> data)
    {
        try
        {
            _zip = new ZipArchive(new MemoryStream(data.Array!, data.Offset, data.Count, writable: false));
            if (_zip.Entries.Count > MaxEntries)
                throw TooLarge();
        }
        catch (InvalidDataException)
        {
            throw new WorkerException(NoDocx, 415);
        }
        foreach (var entry in _zip.Entries)
        {
            // Gleiche Namen läse jedes Programm anders, und eines davon bliebe womöglich unentdeckt.
            if (!_parts.TryAdd(Normalize(entry.FullName), entry))
                throw Damaged();
        }
        if (!_parts.ContainsKey(ContentTypes) || !_parts.ContainsKey(Relations))
            throw new WorkerException(NoDocx, 415);
        _types = Load(ContentTypes);
        _relations = Load(Relations);
        if (!IsDocx())
            throw new WorkerException(NoDocx, 415);
        CheckContent();
    }

    /// <summary>Ein DOCX mit Passwort ist kein ZIP, sondern liegt verschlüsselt im Format der alten Office-Dateien.</summary>
    public static bool IsProtected(ReadOnlySpan<byte> data)
        => data.StartsWith((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1])
            && data.IndexOf("E\0n\0c\0r\0y\0p\0t\0e\0d\0P\0a\0c\0k\0a\0g\0e\0"u8) >= 0;

    public static DocumentMetadata Read(ArraySegment<byte> data)
    {
        using var docx = new DocxMetadata(data);
        return docx.Read();
    }

    /// <returns>null, wenn danach noch etwas da ist oder etwas anderes fehlt.</returns>
    public static ArraySegment<byte>? Remove(ArraySegment<byte> data)
    {
        using var docx = new DocxMetadata(data);
        // Lehnt ab, was sich nicht lesen lässt. Sonst bliebe unbemerkt, was noch darin steht.
        docx.Read();
        var result = new MemoryStream(data.Count);
        docx.Write(result);
        var clean = new ArraySegment<byte>(result.GetBuffer(), 0, (int)result.Length);
        try
        {
            using var check = new DocxMetadata(clean);
            return check.IsClean() && docx.HasSameContent(check) ? clean : default(ArraySegment<byte>?);
        }
        catch (WorkerException)
        {
            // Dann ist beim Entfernen etwas kaputtgegangen, und nicht der Nutzer hat etwas Falsches geschickt.
            return null;
        }
    }

    private DocumentMetadata Read()
    {
        var values = Values();
        var remaining = new Counts();
        Count(remaining, Needles(values));
        return DocumentMetadata.Create("docx", values, remaining);
    }

    public void Dispose() => _zip.Dispose();

    private static WorkerException Damaged() => new(T($"The document is damaged."));

    private static WorkerException TooLarge() => new(T($"The document is too large when unpacked."));

    private static string Normalize(string name) => name.Replace('\\', '/').TrimStart('/');

    /// <summary>Entscheidend ist der Typ des Hauptteils: DOCM, Vorlagen und Tabellen sehen sonst genauso aus.</summary>
    private bool IsDocx()
    {
        var main = RelationElements().FirstOrDefault(r => HasType(r, "/officeDocument")) is { } relation ? Target(relation) : null;
        if (main is null || !_parts.ContainsKey(main))
            return false;
        var types = _types.Root!.Elements().ToList();
        var type = types.Find(t => t.Name.LocalName == "Override"
                && string.Equals(Normalize((string?)t.Attribute("PartName") ?? ""), main, StringComparison.OrdinalIgnoreCase))
            ?? types.Find(t => t.Name.LocalName == "Default"
                && string.Equals($".{(string?)t.Attribute("Extension")}", Path.GetExtension(main), StringComparison.OrdinalIgnoreCase));
        return (string?)type?.Attribute("ContentType") == $"{MediaType}.main+xml";
    }

    private IEnumerable<XElement> RelationElements() => _relations.Root!.Elements().Where(e => e.Name.LocalName == "Relationship");

    private static bool HasType(XElement relation, params string[] endings)
        => (string?)relation.Attribute("Type") is { } type && endings.Any(e => type.EndsWith(e, StringComparison.Ordinal));

    /// <returns>Der Name des Teils, auch bei Schreibweisen wie "./word/../docProps/core.xml".</returns>
    private static string Target(XElement relation)
        => Uri.TryCreate(new Uri("part:/"), (string?)relation.Attribute("Target"), out var target)
            ? Normalize(Uri.UnescapeDataString(target.AbsolutePath)) : "";

    /// <summary>
    /// Packt alles einmal aus: Was das ZIP über Größe und Inhalt behauptet, muss nicht stimmen, und nach dem ersten Byte
    /// des Ergebnisses ließe es sich nicht mehr ablehnen.
    /// </summary>
    private void CheckContent()
    {
        var buffer = new byte[81920];
        long total = 0;
        foreach (var entry in _zip.Entries)
        {
            var sum = uint.MaxValue;
            long length = 0;
            try
            {
                using var content = entry.Open();
                for (int read; (read = content.Read(buffer)) > 0; length += read)
                {
                    if ((total += read) > MaxUnpacked)
                        throw TooLarge();
                    foreach (var b in buffer.AsSpan(0, read))
                        sum = Crc[(byte)sum ^ b] ^ (sum >> 8);
                }
            }
            catch (InvalidDataException)
            {
                throw Damaged();
            }
            if (length != entry.Length || ~sum != entry.Crc32)
                throw Damaged();
        }
    }

    private static readonly uint[] Crc = [.. Enumerable.Range(0, 256).Select(n =>
        Enumerable.Range(0, 8).Aggregate((uint)n, (c, _) => (c & 1) == 0 ? c >> 1 : 0xEDB88320 ^ (c >> 1)))];

    private XDocument Load(string part)
    {
        var entry = _parts[part];
        if (entry.Length > MaxLoaded)
            throw TooLarge();
        try
        {
            using var content = entry.Open();
            return MetadataXml.Load(content);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException)
        {
            throw Damaged();
        }
    }

    /// <summary>Die Teile, die nur aus Metadaten bestehen, samt ihren eigenen Verweisen.</summary>
    private HashSet<string> MetadataParts()
    {
        var parts = RelationElements().Where(r => HasType(r, MetadataRelations)).Select(Target)
            .Concat(_parts.Keys.Where(IsMetadataFolder)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var part in parts.ToList())
        {
            var folder = part.LastIndexOf('/') + 1;
            parts.Add($"{part[..folder]}_rels/{part[folder..]}.rels");
        }
        parts.IntersectWith(_parts.Keys);
        return parts;
    }

    private static bool IsMetadataFolder(string part)
        => part.StartsWith("docProps/", StringComparison.OrdinalIgnoreCase) || part.StartsWith("docMetadata/", StringComparison.OrdinalIgnoreCase);

    private List<MetadataValue> Values()
    {
        var values = new List<MetadataValue>();
        foreach (var part in MetadataParts().Where(p => !p.EndsWith('/') && !p.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).OrderBy(Rank))
        {
            if (!IsXml(part))
            {
                values.Add(new MetadataValue(part.Contains("thumbnail", StringComparison.OrdinalIgnoreCase) ? "Thumbnail" : part, ""));
                continue;
            }
            var root = Load(part).Root!;
            if (root.Name.LocalName == "coreProperties")
                values.AddRange(root.Elements().Select(e => new MetadataValue(MetadataXml.Name(e), MetadataXml.Text(e))).Where(HasText));
            else if (root.Name.LocalName == "labelList")
                values.AddRange(root.Elements().SelectMany(e => e.Attributes().Where(a => !a.IsNamespaceDeclaration)
                    .Select(a => new MetadataValue($"clbl:{a.Name.LocalName}", a.Value))).Where(HasText));
            else if (root.Elements().Any(e => e.Name.LocalName == "property"))
                values.AddRange(root.Elements().Select(e => new MetadataValue((string?)e.Attribute("name") ?? "", MetadataXml.Text(e))));
            else
                values.AddRange(root.Elements().Select(e => new MetadataValue(e.Name.LocalName, MetadataXml.Text(e))).Where(HasText));
        }
        if (_zip.Entries.Max(e => e.LastWriteTime.DateTime) is var newest && newest > NoTime)
            values.Add(new MetadataValue("zip:modified", newest.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)));
        foreach (var comment in _zip.Entries.Select(e => e.Comment).Prepend(_zip.Comment).Where(c => c.Length > 0).Distinct())
            values.Add(new MetadataValue("zip:comment", comment));
        return values;
    }

    private static bool HasText(MetadataValue value) => value.Value.Length > 0;

    /// <summary>Titel und Autor zuerst, eigene Felder zuletzt.</summary>
    private static int Rank(string part)
        => part.EndsWith("custom.xml", StringComparison.OrdinalIgnoreCase) ? 3
            : part.EndsWith("app.xml", StringComparison.OrdinalIgnoreCase) ? 2
            : IsXml(part) ? 1 : 4;

    private static bool IsXml(string part)
        => part.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || part.EndsWith(".psmdcp", StringComparison.OrdinalIgnoreCase);

    /// <summary>Wonach es sich im übrigen Dokument zu suchen lohnt. Kürzeres fände sich zufällig auch in anderem.</summary>
    private static string[] Needles(List<MetadataValue> values)
        => [.. values.Where(v => v.Name is "dc:creator" or "cp:lastModifiedBy" or "Company" or "Manager" && v.Value.Length >= 5).Select(v => v.Value).Distinct()];

    private void Count(Counts remaining, string[] needles)
    {
        foreach (var _ in RelationElements().Where(r => !HasType(r, KnownRelations) && !HasType(r, MetadataRelations) && !IsMetadataFolder(Target(r))))
            remaining.Add(Counts.Other);
        foreach (var part in _parts.Keys.Except(MetadataParts(), StringComparer.OrdinalIgnoreCase))
        {
            if (part.StartsWith("word/embeddings/", StringComparison.OrdinalIgnoreCase) && !part.EndsWith('/') && !part.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
                remaining.Add(Counts.Attachments);
            else if (part.Contains("/printerSettings", StringComparison.OrdinalIgnoreCase))
                remaining.Add(Counts.Printers);
            else if (IsXml(part) || part.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
                CountElements(part, remaining, needles);
        }
    }

    private void CountElements(string part, Counts remaining, string[] needles)
    {
        try
        {
            using var content = _parts[part].Open();
            using var reader = MetadataXml.Reader(content);
            // Mit jedem Programm dabei und fast immer leer: die Quellen für das Literaturverzeichnis.
            var isEmpty = true;
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                    continue;
                isEmpty &= reader.Depth == 0 && reader.LocalName == "Sources";
                if (KindOf(reader) is { } kind)
                    remaining.Add(kind);
                else if (needles.Length > 0 && HasNeedle(reader, needles))
                    remaining.Add(Counts.Other);
            }
            if (!isEmpty && part.StartsWith("customXml/item", StringComparison.OrdinalIgnoreCase)
                && !part.StartsWith("customXml/itemProps", StringComparison.OrdinalIgnoreCase))
                remaining.Add(Counts.CustomData);
        }
        catch (XmlException)
        {
            throw Damaged();
        }
    }

    /// <summary>Ob ein gefundener Name in einem Attribut steht, wo ihn niemand sieht.</summary>
    private static bool HasNeedle(XmlReader element, string[] needles)
    {
        // Ziele von Links gehören zum Text.
        if (element.LocalName == "Relationship")
            return false;
        var found = false;
        while (element.MoveToNextAttribute())
            found |= needles.Any(n => element.Value.Contains(n, StringComparison.OrdinalIgnoreCase));
        element.MoveToElement();
        return found;
    }

    private static string? KindOf(XmlReader element)
    {
        if (WordNamespaces.Contains(element.NamespaceURI))
        {
            return element.LocalName switch
            {
                "comment" => Counts.Comments,
                "docVar" => Counts.Variables,
                // Ein ganzes Dokument, mit eigenen Metadaten.
                "altChunk" => Counts.Attachments,
                "mailMerge" => Counts.MailMerge,
                "permStart" when element.GetAttribute("ed", element.NamespaceURI) is { Length: > 0 } => Counts.Editors,
                // Eine Verschiebung zählt einmal, am Ziel.
                "moveFrom" => null,
                var name when name.EndsWith("RangeStart", StringComparison.Ordinal) => null,
                _ => element.GetAttribute("author", element.NamespaceURI) is null ? null : Counts.Changes,
            };
        }
        return element.LocalName switch
        {
            "person" when element.NamespaceURI == "http://schemas.microsoft.com/office/word/2012/wordml" => Counts.People,
            "Signature" when element.NamespaceURI == "http://www.w3.org/2000/09/xmldsig#" => Counts.Signatures,
            "Task" when element.NamespaceURI == "http://schemas.microsoft.com/office/tasks/2019/documenttasks" => Counts.Tasks,
            "Relationship" when element.GetAttribute("TargetMode") == "External"
                => KindOfPath(element.GetAttribute("Type") ?? "", element.GetAttribute("Target") ?? ""),
            _ => null,
        };
    }

    /// <summary>Pfade nennen oft den Benutzer oder den Server. Links ins Netz stehen dagegen sichtbar im Text.</summary>
    private static string? KindOfPath(string type, string target)
        => type.EndsWith("/attachedTemplate", StringComparison.Ordinal) ? Counts.Templates
            : !type.EndsWith("/hyperlink", StringComparison.Ordinal) ? Counts.Paths
            : target.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || target.StartsWith(@"\\", StringComparison.Ordinal)
                || target is [_, ':', '\\' or '/', ..] ? Counts.Paths
            : null;

    private void Write(Stream result)
    {
        var remove = MetadataParts();
        var types = new XDocument(_types);
        types.Root!.Elements().Where(t => t.Name.LocalName == "Override"
            && Normalize(Uri.UnescapeDataString((string?)t.Attribute("PartName") ?? "")) is var part
            && (remove.Contains(part) || IsMetadataFolder(part))).Remove();
        var relations = new XDocument(_relations);
        relations.Root!.Elements().Where(r => HasType(r, MetadataRelations) || IsMetadataFolder(Target(r))).Remove();

        using var zip = new ZipArchive(result, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var entry in _zip.Entries)
        {
            var name = Normalize(entry.FullName);
            if (remove.Contains(name))
                continue;
            // Kommentar, Rechte und Zeiten des alten Eintrags bleiben dabei zurück.
            var copy = zip.CreateEntry(entry.FullName);
            copy.LastWriteTime = new DateTimeOffset(NoTime, TimeSpan.Zero);
            using var target = copy.Open();
            if (name.Equals(ContentTypes, StringComparison.OrdinalIgnoreCase))
                Save(types, target);
            else if (name.Equals(Relations, StringComparison.OrdinalIgnoreCase))
                Save(relations, target);
            else
            {
                using var source = entry.Open();
                source.CopyTo(target);
            }
        }
    }

    private static void Save(XDocument document, Stream target)
    {
        document.Declaration = new XDeclaration("1.0", "UTF-8", "yes");
        document.Save(target, SaveOptions.DisableFormatting);
    }

    private bool IsClean()
        => MetadataParts().Count == 0 && !RelationElements().Any(r => HasType(r, MetadataRelations))
            && _zip.Comment.Length == 0 && _zip.Entries.All(e => e.Comment.Length == 0 && e.LastWriteTime.DateTime == NoTime)
            // Auch was unter anderem Namen und ohne Verweis noch dabei ist.
            && !_parts.Keys.Any(HasMetadataRoot);

    private bool HasMetadataRoot(string part)
    {
        try
        {
            using var content = _parts[part].Open();
            using var reader = MetadataXml.Reader(content);
            return reader.MoveToContent() == XmlNodeType.Element
                && MetadataRoots.Contains($"{{{reader.NamespaceURI}}}{reader.LocalName}");
        }
        catch (XmlException)
        {
            // Ein Bild oder anderes, was kein XML ist.
            return false;
        }
    }

    /// <summary>Ob jeder Teil außer den Metadaten und den beiden Verzeichnissen noch genauso da ist.</summary>
    private bool HasSameContent(DocxMetadata clean)
    {
        string[] changed = [.. MetadataParts(), ContentTypes, Relations];
        var expected = _parts.Keys.Except(changed, StringComparer.OrdinalIgnoreCase).ToList();
        return expected.Count + 2 == clean._parts.Count
            && expected.All(p => clean._parts.TryGetValue(p, out var copy) && copy.Crc32 == _parts[p].Crc32 && copy.Length == _parts[p].Length);
    }
}
