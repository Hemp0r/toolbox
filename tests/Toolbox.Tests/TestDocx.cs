using System.IO.Compression;
using System.Text;

namespace Toolbox.Tests;

/// <summary>Baut kleine DOCX-Dateien und packt sie wieder aus.</summary>
internal static class TestDocx
{
    private const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"";
    private const string Office = "http://schemas.openxmlformats.org/officeDocument/2006";
    private const string Package = "http://schemas.openxmlformats.org/package/2006";
    private const string Word = "application/vnd.openxmlformats-officedocument.wordprocessingml";

    public const string ContentTypes = "[Content_Types].xml", Relations = "_rels/.rels";

    /// <summary>So schreibt Word die Zeit jeder Datei im ZIP: gar nicht.</summary>
    public static readonly DateTimeOffset NoTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Alle Teile eines Dokuments mit Metadaten, zum Ändern vor <see cref="Zip"/>.</summary>
    public static Dictionary<string, string> Parts(string main = $"{Word}.document.main+xml") => new()
    {
        [ContentTypes] = $"<Types xmlns=\"{Package}/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
            + "<Default Extension=\"xml\" ContentType=\"application/xml\"/><Default Extension=\"jpeg\" ContentType=\"image/jpeg\"/>"
            + $"<Override PartName=\"/word/document.xml\" ContentType=\"{main}\"/>"
            + "<Override PartName=\"/docProps/core.xml\" ContentType=\"application/vnd.openxmlformats-package.core-properties+xml\"/>"
            + "<Override PartName=\"/docProps/app.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.extended-properties+xml\"/>"
            + "<Override PartName=\"/docProps/custom.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.custom-properties+xml\"/></Types>",
        [Relations] = $"<Relationships xmlns=\"{Package}/relationships\">"
            + $"<Relationship Id=\"rId1\" Type=\"{Office}/relationships/officeDocument\" Target=\"word/document.xml\"/>"
            + $"<Relationship Id=\"rId2\" Type=\"{Package}/relationships/metadata/core-properties\" Target=\"docProps/core.xml\"/>"
            + $"<Relationship Id=\"rId3\" Type=\"{Office}/relationships/extended-properties\" Target=\"docProps/app.xml\"/>"
            + $"<Relationship Id=\"rId4\" Type=\"{Office}/relationships/custom-properties\" Target=\"docProps/custom.xml\"/>"
            + $"<Relationship Id=\"rId5\" Type=\"{Package}/relationships/metadata/thumbnail\" Target=\"docProps/thumbnail.jpeg\"/></Relationships>",
        ["word/document.xml"] = Body("<w:p><w:r><w:t>Hallo Größe</w:t></w:r></w:p>"),
        ["word/styles.xml"] = $"<w:styles {W}/>",
        ["docProps/core.xml"] = $"<cp:coreProperties xmlns:cp=\"{Package}/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:dcterms=\"http://purl.org/dc/terms/\">"
            + "<dc:title>TITEL4711</dc:title><dc:creator>AUTOR4711 Größe</dc:creator><cp:lastModifiedBy>LETZTER4711</cp:lastModifiedBy>"
            + "<dcterms:created>2025-01-02T03:04:05Z</dcterms:created><dcterms:modified>2025-06-07T08:09:10Z</dcterms:modified><cp:keywords/></cp:coreProperties>",
        ["docProps/app.xml"] = $"<Properties xmlns=\"{Office}/extended-properties\" xmlns:vt=\"{Office}/docPropsVTypes\"><Application>PROGRAMM4711</Application><Company>FIRMA4711</Company>"
            + "<TitlesOfParts><vt:vector size=\"2\" baseType=\"lpstr\"><vt:lpstr>TEIL4711</vt:lpstr><vt:lpstr>Zwei</vt:lpstr></vt:vector></TitlesOfParts></Properties>",
        ["docProps/custom.xml"] = $"<Properties xmlns=\"{Office}/custom-properties\" xmlns:vt=\"{Office}/docPropsVTypes\">"
            + "<property fmtid=\"{D5CDD505-2E9C-101B-9397-08002B2CF9AE}\" pid=\"2\" name=\"KUNDE4711\"><vt:lpwstr>WERT4711</vt:lpwstr></property></Properties>",
        ["docProps/thumbnail.jpeg"] = "BILD4711",
    };

    /// <summary>Alles, was die Toolbox nicht entfernt, je mit anderer Anzahl.</summary>
    public static Dictionary<string, string> WithRemains()
    {
        var parts = Parts();
        parts["word/document.xml"] = Body(
            "<w:p><w:ins w:id=\"1\" w:author=\"Anna\" w:date=\"2025-01-01T00:00:00Z\"><w:r><w:t>neu</w:t></w:r></w:ins>"
            + "<w:del w:id=\"2\" w:author=\"Anna\"><w:r><w:delText>alt</w:delText></w:r></w:del>"
            + "<w:moveFromRangeStart w:id=\"3\" w:author=\"Anna\" w:name=\"m\"/><w:moveFrom w:id=\"4\" w:author=\"Anna\"/><w:moveTo w:id=\"8\" w:author=\"Anna\"/><w:moveFromRangeEnd w:id=\"3\"/>"
            + "<w:r><w:rPr><w:rPrChange w:id=\"5\" w:author=\"Bert\"><w:rPr/></w:rPrChange></w:rPr></w:r></w:p>");
        parts["word/header1.xml"] = $"<w:hdr {W}><w:p><w:ins w:id=\"6\" w:author=\"Anna\"/></w:p></w:hdr>";
        parts["word/footer1.xml"] = $"<w:ftr {W}><w:p><w:del w:id=\"7\" w:author=\"Anna\"/></w:p></w:ftr>";
        parts["word/comments.xml"] = $"<w:comments {W}>" + string.Concat(Enumerable.Range(0, 3).Select(i =>
            $"<w:comment w:id=\"{i}\" w:author=\"Carla\" w:initials=\"C\"><w:p/></w:comment>")) + "</w:comments>";
        parts["word/people.xml"] = "<w15:people xmlns:w15=\"http://schemas.microsoft.com/office/word/2012/wordml\">"
            + "<w15:person w15:author=\"Anna\"/><w15:person w15:author=\"Carla\"/></w15:people>";
        parts["word/settings.xml"] = $"<w:settings {W}><w:docVars><w:docVar w:name=\"a\" w:val=\"b\"/></w:docVars></w:settings>";
        parts["word/_rels/settings.xml.rels"] = $"<Relationships xmlns=\"{Package}/relationships\"><Relationship Id=\"rId1\" "
            + $"Type=\"{Office}/relationships/attachedTemplate\" Target=\"file:///C:/Users/anna/Vorlage.dotx\" TargetMode=\"External\"/></Relationships>";
        parts["word/embeddings/tabelle.xlsx"] = "x";
        parts["customXml/item1.xml"] = "<b:Sources xmlns:b=\"http://schemas.openxmlformats.org/officeDocument/2006/bibliography\"/>";
        parts["customXml/item2.xml"] = "<p:properties xmlns:p=\"urn:p\"><Freigabe>Dora</Freigabe></p:properties>";
        parts["_xmlsignatures/sig1.xml"] = "<Signature xmlns=\"http://www.w3.org/2000/09/xmldsig#\"/>";
        return parts;
    }

    public static byte[] Create() => Zip(Parts());

    public static string Body(string content) => $"<w:document {W}><w:body>{content}</w:body></w:document>";

    /// <param name="time">Steht an jeder Datei im ZIP; ohne so, wie Word es schreibt.</param>
    public static byte[] Zip(IEnumerable<KeyValuePair<string, string>> parts, DateTimeOffset? time = null, string comment = "")
    {
        var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true) { Comment = comment })
        {
            foreach (var (name, content) in parts)
            {
                var entry = zip.CreateEntry(name);
                entry.LastWriteTime = time ?? NoTime;
                entry.Comment = comment;
                using var target = entry.Open();
                target.Write(Encoding.UTF8.GetBytes(content));
            }
        }
        return file.ToArray();
    }

    public static Dictionary<string, string> Unzip(byte[] docx)
    {
        using var zip = new ZipArchive(new MemoryStream(docx));
        return zip.Entries.ToDictionary(e => e.FullName, e => new StreamReader(e.Open(), Encoding.UTF8).ReadToEnd());
    }

    /// <summary>Ein Dokument mit einem Teil, der ausgepackt so groß ist.</summary>
    /// <param name="claimed">Diese Größe behauptet das ZIP; ohne die wahre.</param>
    public static byte[] Bomb(int size, int? claimed = null)
    {
        var file = new MemoryStream();
        file.Write(Create());
        using (var zip = new ZipArchive(file, ZipArchiveMode.Update, leaveOpen: true))
        {
            using var target = zip.CreateEntry("word/media/leer.bin").Open();
            var block = new byte[1_000_000];
            for (var written = 0; written < size; written += block.Length)
                target.Write(block, 0, Math.Min(block.Length, size - written));
        }
        var bytes = file.ToArray();
        if (claimed is { } small)
        {
            var (real, fake) = (BitConverter.GetBytes(size), BitConverter.GetBytes(small));
            for (int at; (at = bytes.AsSpan().IndexOf(real)) >= 0;)
                fake.CopyTo(bytes, at);
        }
        return bytes;
    }
}
