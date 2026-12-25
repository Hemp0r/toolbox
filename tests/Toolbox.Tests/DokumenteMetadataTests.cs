using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Toolbox.Tests;

/// <summary>Metadaten von PDF und DOCX im echten Kern. Gesucht wird danach in der entpackten Datei.</summary>
[Collection("Schwere Aufgaben")]
public sealed class DokumenteMetadataTests(DokumentePdfTests.Toolbox toolbox) : IClassFixture<DokumentePdfTests.Toolbox>
{
    private const string Damaged = "Das Dokument ist beschädigt.";
    private const string NeitherNor = "Die Datei ist weder ein PDF noch ein DOCX.";
    private const string TooLarge = "Das Dokument ist entpackt zu groß.";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Metadata(string Type, Entry[] Values, Rest[] Remaining)
    {
        public string? this[string name] => Values.FirstOrDefault(v => v.Name == name)?.Value;

        public string Left => string.Join(' ', Remaining.Select(r => $"{r.Kind}={r.Count}"));
    }

    private sealed record Entry(string Name, string Value);

    private sealed record Rest(string Kind, int Count);

    [Fact]
    public async Task Pdf_shows_its_metadata_from_every_place()
    {
        var metadata = await Read(TestPdf.CreateWithMetadata(earlier: false));

        Assert.Equal("pdf", metadata.Type);
        Assert.Equal("TITEL4711", metadata["Title"]);
        Assert.Equal("AUTOR4711 Größe", metadata["Author"]);
        Assert.Equal("WERT4711", metadata["KUNDE4711"]);
        Assert.Equal("True", metadata["Trapped"]);
        Assert.Equal("D:20250102030405+01'00'", metadata["CreationDate"]);
        Assert.Null(metadata["Subject"]);
        // Das Kürzel im PDF ist beliebig, gemeint ist der Namensraum.
        Assert.Equal("XMPAUTOR4711, ZWEITER4711", metadata["dc:creator"]);
        Assert.Equal("TITEL4711", metadata["dc:title"]);
        Assert.Equal("WERKZEUG4711", metadata["xmp:CreatorTool"]);
        Assert.Equal("KATALOG4711", metadata["firma:kunde"]);
        Assert.Equal(["BILDXMP4711", "EIGENXMP4711", "FORMXMP4711", "SEITENXMP4711", "WAISE4711"],
            metadata.Values.Where(v => v.Name == "firma:ort").Select(v => v.Value).Order());
        Assert.Contains(metadata.Values, v => v.Name == "PieceInfo");
        Assert.Contains(metadata.Values, v => v.Name == "Thumb");
        Assert.Contains(metadata.Values, v => v is { Name: "LastModified", Value: "D:20220101SEITE4711" });
        Assert.Null(metadata["EarlierVersions"]);
        // Was für das ganze Dokument gilt, steht vor dem, was nur zu einzelnen Seiten und Bildern gehört.
        Assert.Equal("Author", metadata.Values[0].Name);
        var names = metadata.Values.Select(v => v.Name).ToList();
        Assert.True(names.IndexOf("firma:kunde") < names.IndexOf("firma:ort"));
        Assert.Equal("annotations=2 attachments=2 signatures=1", metadata.Left);
    }

    [Fact]
    public async Task Pdf_tells_that_it_contains_earlier_versions()
    {
        var pdf = TestPdf.Create([100]);
        Assert.Empty((await Read(pdf)).Values);
        Assert.Empty((await Read(TestPdf.Linearize(pdf))).Values);

        var metadata = await Read(TestPdf.Append(TestPdf.Append(pdf, 3, "<</Type/Font/Subtype/Type1/BaseFont/Courier>>", ""),
            3, "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>", ""));

        Assert.Equal("2", metadata["EarlierVersions"]);
    }

    public static TheoryData<string, byte[]> PdfsWithMetadata => new()
    {
        { "mit früherem Stand", TestPdf.CreateWithMetadata() },
        { "ohne", TestPdf.CreateWithMetadata(earlier: false) },
        { "fürs Web", TestPdf.Linearize(TestPdf.CreateWithMetadata()) },
        { "beschädigt", TestPdf.Damage(TestPdf.CreateWithMetadata()) },
        { "gepackt", TestPdf.Pack(TestPdf.CreateWithMetadata()) },
    };

    [Theory]
    [MemberData(nameof(PdfsWithMetadata), DisableDiscoveryEnumeration = true)]
    public async Task Nothing_is_left_in_the_pdf(string name, byte[] pdf)
    {
        var clean = await Remove("pdf", pdf);

        Assert.True((await Read(clean)).Values is [], name);
        foreach (var bytes in new[] { clean, Encoding.Latin1.GetBytes(TestPdf.Unpacked(clean)) })
        {
            var text = Encoding.Latin1.GetString(bytes);
            Assert.DoesNotContain("4711", text);
            Assert.DoesNotContain(Convert.ToHexString("4711"u8), text);
            Assert.DoesNotContain("0034003700310031", text);
            Assert.DoesNotContain("\x34\0\x37\0\x31\0\x31", text);
            Assert.DoesNotContain("D:20", text);
            Assert.DoesNotContain("KENNUNG", text);
            Assert.DoesNotContain("xpacket", text);
        }
        // Alles andere ist noch da.
        Assert.Equal([200, 300], TestPdf.Widths(clean));
        Assert.Contains("name=u:Anna", TestPdf.Fields(clean));
        Assert.Equal(["/Text", "/Widget", "/Link", "/FileAttachment", "/Popup"], TestPdf.Annotations(clean));
        var unpacked = TestPdf.Unpacked(clean);
        Assert.Contains("/Metadata Do", unpacked);
        Assert.Contains("0 0 5 5 re f", unpacked);
        Assert.Contains("Eine Notiz", unpacked);
        Assert.Equal("annotations=2 attachments=2 signatures=1", (await Read(clean)).Left);
    }

    [Fact]
    public async Task Pdf_without_metadata_stays_usable()
    {
        var clean = await Remove("pdf", TestPdf.Create([101, 102]));

        Assert.Equal([101, 102], TestPdf.Widths(clean));
    }

    /// <summary>Unlesbares XMP ist trotzdem da und muss weg.</summary>
    [Fact]
    public async Task Unreadable_xmp_is_shown_and_removed()
    {
        var pdf = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(TestPdf.CreateWithMetadata(earlier: false)).Replace("</rdf:RDF>", "<!-- 4711"));

        var metadata = await Read(pdf);

        Assert.Contains(metadata.Values, v => v is { Name: "XMP", Value: "" });
        Assert.DoesNotContain("4711", TestPdf.Unpacked(await Remove("pdf", pdf)));
    }

    /// <summary>Was fremde Programme falsch machen, darf weder Reste lassen noch etwas anderes löschen.</summary>
    [Theory]
    [InlineData("/Metadata 7 0 R", "/Metadata 23 0 R", "")]
    [InlineData("/Metadata 7 0 R", "/Metadata 99 0 R", "")]
    [InlineData("/Metadata 7 0 R", "/Meta#64ata 7 0 R", "")]
    [InlineData("/Type/Metadata/Subtype/XML", "/Subtype/XML", "")]
    [InlineData("/Type/Metadata/Subtype/XML", "/Type/Metadata", "")]
    [InlineData("/Type/Metadata/Subtype/XML", "/Type/Metadata/Subtype/XML/Filter/FlateDecode", "")]
    [InlineData("/Info 22 0 R", "/Info 99 0 R", "")]
    [InlineData("/Info 22 0 R", "/Info<</Author(DIREKT4711)>>", "")]
    [InlineData("/XObject<</Metadata 12 0 R", "/Font<</Metadata 24 0 R>>/XObject<</Metadata 12 0 R", "/BaseFont /Helvetica")]
    public async Task Odd_places_are_cleaned_too(string from, string to, string stays)
    {
        var text = Encoding.Latin1.GetString(TestPdf.CreateWithMetadata(earlier: false)).Replace(from, to);
        if (stays.Length > 0)
            text = text.Replace("24 0 obj\n", "24 0 obj\n<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>\nendobj\n25 0 obj\n").Replace("/Size 25", "/Size 26");
        var pdf = Encoding.Latin1.GetBytes(text);
        Assert.NotEmpty((await Read(pdf)).Values);

        var unpacked = TestPdf.Unpacked(await Remove("pdf", pdf));

        Assert.DoesNotContain("4711", unpacked);
        Assert.DoesNotContain("xpacket", unpacked);
        Assert.Contains("0 0 5 5 re f", unpacked);
        Assert.Contains(stays, unpacked);
    }

    private const string Xmp = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'>"
        + "<rdf:Description xmlns:dc='http://purl.org/dc/elements/1.1/' dc:creator='XMP4711'/></rdf:RDF></x:xmpmeta>";

    /// <summary>Weitere Stellen, an denen Programme Namen und Zeiten ablegen: gezeigt, danach weg, der Rest bleibt.</summary>
    public static TheoryData<string, byte[], string> OtherPlaces => new()
    {
        {
            "Ebenen", TestPdf.With("/OCProperties<</OCGs[4 0 R]/D<</Creator(EINS4711)/Order[4 0 R]>>/Configs[<</Creator(ZWEI4711)/Name(Druck)>>]>>",
                objects: "<</Type/OCG/Name(Ebene)/Usage<</CreatorInfo<</Creator(Illustrator4711)/Subtype/Artwork>>>>>>"), "Ebene"
        },
        {
            "Artikel", TestPdf.With("/Threads[4 0 R]", "/B[5 0 R]", "", "<</F 5 0 R/I<</Title(TITEL4711)/Author(AUTOR4711)/CreationDate(D:20204711)>>>>",
                "<</T 4 0 R/N 5 0 R/V 5 0 R/P 3 0 R/R[0 0 9 9]>>"), "/R ["
        },
        { "Verzeichnis statt XMP", TestPdf.With("/Metadata 4 0 R", objects: "<</Type/Irgendwas/A(AUTOR4711)>>"), "" },
        { "Verzeichnis direkt", TestPdf.With("/Metadata<</A(AUTOR4711)>>"), "" },
        { "Text statt XMP", TestPdf.With("/Metadata(AUTOR4711)"), "" },
        { "XMP mit falschem Typ", TestPdf.With("/Metadata 4 0 R", objects: TestPdf.Data("/Subtype/Form", Xmp)), "" },
        { "XMP ohne Typ", TestPdf.With("/Eigenes 4 0 R", objects: TestPdf.Data("/Zweck/Test", Xmp)), "/Zweck /Test" },
        {
            "Zeiten als Verweis", TestPdf.With(page: "/LastModified 4 0 R/Annots[<</Type/Annot/Subtype/Link/Rect[0 0 5 5]/M 4 0 R>>]", objects: "(D:20204711)"),
            "/Link"
        },
        { "Autor an einem Link", TestPdf.With(page: "/Annots[<</Type/Annot/Subtype/Link/Rect[0 0 5 5]/T(AUTOR4711)>>]"), "/Link" },
        { "Autor in eigenem Verzeichnis", TestPdf.With("/Eigenes<</Author(AUTOR4711)/Title(TITEL4711)/Zahl 7>>"), "/Zahl 7" },
        { "am Ende der Datei", TestPdf.With(trailer: "/DocChecksum/SUMME4711/Producer(PROGRAMM4711)"), "" },
        {
            "Formular in Teilen", TestPdf.With("/AcroForm<</Fields[]/XFA[(datasets)4 0 R(xmpmeta)5 0 R]>>", "", "",
                TestPdf.Data("", "<xfa:datasets>Eingabe</xfa:datasets>"), TestPdf.Data("", Xmp)), "Eingabe"
        },
        {
            "Formular am Stück", TestPdf.With("/AcroForm<</Fields[]/XFA 4 0 R>>", objects: TestPdf.Data("", $"<xdp:xdp><a>Eingabe</a>{Xmp}</xdp:xdp>")), "Eingabe"
        },
    };

    [Theory]
    [MemberData(nameof(OtherPlaces), DisableDiscoveryEnumeration = true)]
    public async Task Pdf_metadata_is_found_in_other_places(string name, byte[] pdf, string stays)
    {
        foreach (var file in new[] { pdf, TestPdf.Pack(pdf) })
        {
            Assert.True((await Read(file)).Values.Any(v => v.Value.Contains("4711") || v.Value == ""), name);

            var clean = await Remove("pdf", file);

            Assert.DoesNotContain("4711", TestPdf.Unpacked(clean));
            Assert.Contains(stays, TestPdf.Unpacked(clean));
            Assert.Equal([100], TestPdf.Widths(clean));
            Assert.Empty((await Read(clean)).Values);
        }
    }

    /// <summary>Was nur so heißt oder so aussieht, gehört zum Dokument.</summary>
    [Fact]
    public async Task What_only_looks_like_metadata_stays()
    {
        var pdf = TestPdf.With("/Dests<</Metadata[3 0 R/Fit]>>/Names<</EmbeddedFiles<</Names[(r.xml)5 0 R]>>>>/AcroForm<</Fields[7 0 R]>>",
            "/Resources<</Font<</Metadata 4 0 R/PieceInfo 4 0 R>>>>/Annots[7 0 R]", "",
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            "<</Type/Filespec/F(r.xml)/EF<</F 6 0 R>>>>",
            TestPdf.Data("/Type/EmbeddedFile/Subtype/XML", $"<rechnung>{Xmp}</rechnung>"),
            "<</Type/Annot/Subtype/Widget/FT/Btn/T(Author)/Rect[0 0 5 5]/AP<</N<</Metadata 8 0 R/Off 8 0 R>>>>/AS/Metadata>>",
            TestPdf.Data("/Type/XObject/Subtype/Form/BBox[0 0 9 9]", "0 0 5 5 re f"));

        var metadata = await Read(pdf);
        var unpacked = TestPdf.Unpacked(await Remove("pdf", pdf));

        Assert.Empty(metadata.Values);
        Assert.Equal("attachments=1", metadata.Left);
        Assert.Contains($"<rechnung>{Xmp}</rechnung>", unpacked);
        Assert.Contains("/T (Author)", unpacked);
        // Ziel, zwei Schriften, Zustand des Felds und seine Darstellung.
        Assert.Equal(4, unpacked.Split("/Metadata").Length - 1);
        Assert.Equal(1, unpacked.Split("/PieceInfo").Length - 1);
    }

    /// <summary>Darauf verweist nichts mehr, kein Programm zeigt es, aber es steht in der Datei.</summary>
    [Fact]
    public async Task Leftovers_of_deleted_content_are_shown_and_removed()
    {
        var pdf = TestPdf.With(objects: ["<</Type/Annot/Subtype/Text/Rect[0 0 5 5]/Contents(NOTIZ4711)/T(NAME4711)>>", "<</Zahl 1>>"]);
        foreach (var file in new[] { pdf, TestPdf.Damage(pdf) })
        {
            var metadata = await Read(file);

            Assert.Equal("1", metadata["Leftovers"]);
            Assert.Empty(metadata.Remaining);
            Assert.DoesNotContain("4711", TestPdf.Unpacked(await Remove("pdf", file)));
        }
        Assert.Empty((await Read(TestPdf.Pack(TestPdf.Create([100])))).Values);
    }

    /// <summary>Steht ein gefundener Name auch dort, wo die Toolbox nichts entfernt, erfährt es der Nutzer.</summary>
    [Fact]
    public async Task Found_names_in_unknown_places_are_counted()
    {
        var pdf = TestPdf.With("/Firma<</Bearbeiter(von Anna Muster)>>/Outlines<</First 4 0 R/Last 4 0 R/Count 1>>", "/Eigenes 5 0 R", "/Info 6 0 R",
            "<</Title(Anna Muster)/Parent 4 0 R>>", TestPdf.Data("", "Vorlage von Anna Muster"), "<</Author(Anna Muster)>>");
        var parts = TestDocx.Parts();
        parts["word/settings.xml"] = "<e:x xmlns:e=\"urn:e\" e:wer=\"von LETZTER4711\"/>";

        Assert.Equal("other=2", (await Read(pdf)).Left);
        Assert.Equal("other=1", (await Read(TestDocx.Zip(parts))).Left);
    }

    [Fact]
    public async Task Deeply_nested_pdf_is_read()
        => Assert.Empty((await Read(TestPdf.With($"/Tief {new string('[', 200)}{new string(']', 200)}"))).Values);

    [Fact]
    public async Task Docx_shows_its_metadata()
    {
        var metadata = await Read(TestDocx.Create());

        Assert.Equal("docx", metadata.Type);
        Assert.Equal("TITEL4711", metadata["dc:title"]);
        Assert.Equal("AUTOR4711 Größe", metadata["dc:creator"]);
        Assert.Equal("LETZTER4711", metadata["cp:lastModifiedBy"]);
        Assert.Equal("2025-01-02T03:04:05Z", metadata["dcterms:created"]);
        Assert.Null(metadata["cp:keywords"]);
        Assert.Equal("FIRMA4711", metadata["Company"]);
        Assert.Equal("TEIL4711, Zwei", metadata["TitlesOfParts"]);
        Assert.Equal("WERT4711", metadata["KUNDE4711"]);
        Assert.Equal("", metadata["Thumbnail"]);
        Assert.Null(metadata["zip:modified"]);
        Assert.Empty(metadata.Remaining);
    }

    /// <summary>Andere Programme als Word schreiben Zeiten und Kommentare auch in das ZIP.</summary>
    [Fact]
    public async Task Docx_shows_what_only_the_zip_knows()
    {
        var parts = TestDocx.Parts();
        foreach (var name in parts.Keys.Where(k => k.StartsWith("docProps/", StringComparison.Ordinal)).ToList())
            parts.Remove(name);
        parts[TestDocx.Relations] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"r\" "
            + "Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"/word/document.xml\"/></Relationships>";
        // Manche Programme legen auch für Ordner einen Eintrag an.
        parts["docProps/"] = "";
        Assert.Empty((await Read(TestDocx.Zip(parts))).Values);

        var metadata = await Read(TestDocx.Zip(parts, new DateTimeOffset(2025, 6, 7, 8, 9, 10, TimeSpan.Zero), "KOMMENTAR4711"));

        Assert.Equal("2025-06-07T08:09:10", metadata["zip:modified"]);
        Assert.Equal("KOMMENTAR4711", metadata["zip:comment"]);
    }

    [Fact]
    public async Task Nothing_is_left_in_the_docx_and_the_rest_is_the_same()
    {
        var parts = TestDocx.WithRemains();
        var clean = await Remove("docx", TestDocx.Zip(parts, DateTimeOffset.UtcNow, "KOMMENTAR4711"));

        var after = TestDocx.Unzip(clean);
        Assert.DoesNotContain("4711", string.Join('\n', after.Select(p => p.Key + p.Value)) + Encoding.Latin1.GetString(clean));
        var changed = new[] { TestDocx.ContentTypes, TestDocx.Relations };
        Assert.Equal(
            parts.Where(p => !p.Key.StartsWith("docProps/", StringComparison.Ordinal) && !changed.Contains(p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal),
            after.Where(p => !changed.Contains(p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal));
        // Was weg ist, darf auch nirgends mehr angemeldet sein, sonst hält Word die Datei für beschädigt.
        Assert.DoesNotContain("docProps", after[TestDocx.ContentTypes] + after[TestDocx.Relations]);
        Assert.Contains("/word/document.xml", after[TestDocx.ContentTypes]);
        Assert.Contains("word/document.xml", after[TestDocx.Relations]);
        var metadata = await Read(clean);
        Assert.Empty(metadata.Values);
        Assert.Equal("comments=3 changes=6 people=2 attachments=1 signatures=1 variables=1 templates=1 customData=1", metadata.Left);
    }

    /// <summary>Die Namen der Teile legt jedes Programm selbst fest, verbindlich sind nur die Verweise.</summary>
    [Fact]
    public async Task Docx_metadata_is_found_under_other_names()
    {
        var parts = TestDocx.Parts();
        parts["package/services/kern.psmdcp"] = parts["docProps/core.xml"];
        parts.Remove("docProps/core.xml");
        parts["DOCPROPS/APP.XML"] = parts["docProps/app.xml"];
        parts.Remove("docProps/app.xml");
        parts[TestDocx.Relations] = parts[TestDocx.Relations].Replace("docProps/core.xml", "./word/../package/services/k%65rn.psmdcp");
        parts[TestDocx.ContentTypes] = parts[TestDocx.ContentTypes].Replace("/docProps/core.xml", "/package/services/kern.psmdcp");
        Assert.Equal("LETZTER4711", (await Read(TestDocx.Zip(parts)))["cp:lastModifiedBy"]);
        Assert.Equal("FIRMA4711", (await Read(TestDocx.Zip(parts)))["Company"]);

        var after = TestDocx.Unzip(await Remove("docx", TestDocx.Zip(parts)));

        Assert.Equal([TestDocx.ContentTypes, TestDocx.Relations, "word/document.xml", "word/styles.xml"], after.Keys.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("4711", string.Concat(after.Values));
    }

    /// <summary>Microsoft 365 legt die Kennung der Firma in einen eigenen Teil.</summary>
    [Fact]
    public async Task Docx_sensitivity_label_is_removed()
    {
        var parts = TestDocx.Parts();
        parts["docMetadata/LabelInfo.xml"] = "<clbl:labelList xmlns:clbl=\"http://schemas.microsoft.com/office/2020/mipLabelMetadata\">"
            + "<clbl:label id=\"{STUFE4711}\" enabled=\"1\" method=\"Standard\" siteId=\"{MANDANT4711}\" removed=\"0\"/></clbl:labelList>";
        parts[TestDocx.Relations] = parts[TestDocx.Relations].Replace("</Relationships>", "<Relationship Id=\"rId9\" "
            + "Type=\"http://schemas.microsoft.com/office/2020/02/relationships/classificationlabels\" Target=\"docMetadata/LabelInfo.xml\"/></Relationships>");
        parts[TestDocx.ContentTypes] = parts[TestDocx.ContentTypes].Replace("</Types>",
            "<Override PartName=\"/docMetadata/LabelInfo.xml\" ContentType=\"application/vnd.ms-office.classificationlabels+xml\"/></Types>");

        var metadata = await Read(TestDocx.Zip(parts));
        var after = TestDocx.Unzip(await Remove("docx", TestDocx.Zip(parts)));

        Assert.Equal("{MANDANT4711}", metadata["clbl:siteId"]);
        Assert.Equal("{STUFE4711}", metadata["clbl:id"]);
        Assert.Empty(metadata.Remaining);
        Assert.DoesNotContain("4711", string.Concat(after.Values));
        Assert.DoesNotContain("LabelInfo", string.Concat(after.Keys) + string.Concat(after.Values));
    }

    [Fact]
    public async Task Everything_else_that_may_contain_names_is_counted()
    {
        const string External = "TargetMode=\"External\"";
        const string Type = "Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var parts = TestDocx.Parts();
        parts["word/document.xml"] = TestDocx.Body("<w:permStart w:id=\"1\" w:ed=\"anna@example.com\"/><w:permStart w:id=\"2\" w:edGrp=\"everyone\"/><w:altChunk/>");
        parts["word/settings.xml"] = parts["word/styles.xml"].Replace("w:styles", "w:settings").Replace("/>", "><w:mailMerge/></w:settings>");
        parts["word/_rels/document.xml.rels"] = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
            + $"<Relationship Id=\"a\" {Type}/image\" Target=\"file:///C:\\Users\\anna\\bild.png\" {External}/>"
            + $"<Relationship Id=\"b\" {Type}/hyperlink\" Target=\"\\\\server\\anna\\plan.docx\" {External}/>"
            + $"<Relationship Id=\"c\" {Type}/hyperlink\" Target=\"https://example.com/\" {External}/>"
            + $"<Relationship Id=\"d\" {Type}/hyperlink\" Target=\"mailto:anna@example.com\" {External}/>"
            + $"<Relationship Id=\"e\" {Type}/styles\" Target=\"styles.xml\"/></Relationships>";
        parts["word/documentTasks/documenttasks1.xml"] = "<t:Tasks xmlns:t=\"http://schemas.microsoft.com/office/tasks/2019/documenttasks\"><t:Task id=\"1\"/><t:Task id=\"2\"/></t:Tasks>";
        parts["word/printerSettings/printerSettings1.bin"] = "Drucker";
        parts["neu/unbekannt.bin"] = "x";
        parts[TestDocx.Relations] = parts[TestDocx.Relations].Replace("</Relationships>",
            "<Relationship Id=\"rId9\" Type=\"urn:irgendwas/neues\" Target=\"neu/unbekannt.bin\"/></Relationships>");

        Assert.Equal("attachments=1 paths=2 mailMerge=1 editors=1 tasks=2 printers=1 other=1", (await Read(TestDocx.Zip(parts))).Left);
    }

    /// <summary>Der Standard erlaubt, den Typ des Hauptteils für alle XML-Dateien anzugeben.</summary>
    [Fact]
    public async Task Docx_type_may_be_the_default()
    {
        const string Main = "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
        var parts = TestDocx.Parts();
        parts[TestDocx.ContentTypes] = parts[TestDocx.ContentTypes].Replace($"<Override PartName=\"/word/document.xml\" ContentType=\"{Main}\"/>", "")
            .Replace("ContentType=\"application/xml\"", $"ContentType=\"{Main}\"");

        Assert.Equal("TITEL4711", (await Read(TestDocx.Zip(parts)))["dc:title"]);
        await Remove("docx", TestDocx.Zip(parts));
    }

    /// <summary>Ein Teil mit Metadaten, auf den nichts verweist: Die Prüfung danach findet ihn an seinem Inhalt.</summary>
    [Theory]
    [InlineData("docProps/core.xml")]
    [InlineData("docProps/app.xml")]
    [InlineData("docProps/custom.xml")]
    public async Task Whatever_is_left_is_never_called_removed(string part)
    {
        var parts = TestDocx.Parts();
        parts["word/alt.xml"] = parts[part];

        await Rejects("metadata/remove?type=docx", TestDocx.Zip(parts), HttpStatusCode.InternalServerError,
            "Die Metadaten ließen sich nicht vollständig entfernen.");
    }

    [Fact]
    public async Task Wrong_type_is_rejected()
    {
        const string NoDocx = "Die Datei ist kein DOCX.";
        var docm = TestDocx.Zip(TestDocx.Parts("application/vnd.ms-word.document.macroEnabled.main+xml"));
        var xlsx = TestDocx.Zip(TestDocx.Parts("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"));
        var zip = TestDocx.Zip([new("irgendwas.txt", "Hallo")]);
        foreach (var file in new[] { docm, xlsx, zip, "Hallo Welt"u8.ToArray(), "PK\x03\x04kaputt"u8.ToArray() })
        {
            await Rejects("metadata", file, HttpStatusCode.UnsupportedMediaType, NeitherNor);
            await Rejects("metadata/remove?type=docx", file, HttpStatusCode.UnsupportedMediaType, NoDocx);
        }
        await Rejects("metadata/remove?type=pdf", TestDocx.Create(), HttpStatusCode.UnsupportedMediaType, "Die Datei ist kein PDF.");
        await Rejects("metadata/remove?type=docx", TestPdf.Create([100]), HttpStatusCode.UnsupportedMediaType, NoDocx);
        await Rejects("metadata/remove?type=odt", TestDocx.Create(), HttpStatusCode.BadRequest, "Der Typ fehlt oder ist ungültig. Möglich sind: pdf, docx.");
        await Rejects("metadata/remove", TestDocx.Create(), HttpStatusCode.BadRequest, "Der Typ fehlt oder ist ungültig. Möglich sind: pdf, docx.");
    }

    [Theory]
    [InlineData("metadata")]
    [InlineData("metadata/remove?type=docx")]
    public async Task Protected_docx_is_rejected(string route)
    {
        // So sieht Word ein DOCX mit Passwort: ein altes Office-Format, darin verschlüsselt das eigentliche.
        var file = new byte[2048];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(file, 0);
        Encoding.Unicode.GetBytes("EncryptedPackage").CopyTo(file, 1152);

        await Rejects(route, file, HttpStatusCode.BadRequest, "Das Dokument ist geschützt.");
    }

    [Theory]
    [InlineData("metadata")]
    [InlineData("metadata/remove?type=pdf")]
    public async Task Problems_of_a_pdf_are_explained(string route)
    {
        await Rejects(route, TestPdf.Protect(TestPdf.Create([100]), ""), HttpStatusCode.BadRequest, "Das PDF ist geschützt.");
        await Rejects(route, "%PDF-1.7 kaputt"u8.ToArray(), HttpStatusCode.BadRequest, "Das PDF ist beschädigt.");
        await Rejects(route, [], HttpStatusCode.BadRequest, "Die Datei ist leer.");
        await Rejects(route, new byte[30_000_001], HttpStatusCode.RequestEntityTooLarge, "Das Dokument ist zu groß. Erlaubt sind 30 MB.");
    }

    [Theory]
    [InlineData("metadata")]
    [InlineData("metadata/remove?type=docx")]
    public async Task Zip_bomb_is_rejected(string route)
    {
        await Rejects(route, TestDocx.Bomb(201_000_000), HttpStatusCode.BadRequest, TooLarge);
        // Wer eine kleine Größe behauptet, bekäme sonst ein abgeschnittenes Dokument zurück.
        using var lying = await Send(route, TestDocx.Bomb(201_000_000, claimed: 1000));
        Assert.Equal(HttpStatusCode.BadRequest, lying.StatusCode);
        Assert.True(await Detail(lying) is TooLarge or Damaged);
        await Rejects(route, TestDocx.Zip(TestDocx.Parts().Concat(Enumerable.Range(0, 10_000).Select(i => KeyValuePair.Create($"word/{i}", "")))),
            HttpStatusCode.BadRequest, TooLarge);
        using var fits = await Send(route, TestDocx.Bomb(150_000_000));
        Assert.Equal(HttpStatusCode.OK, fits.StatusCode);
    }

    public static TheoryData<string, byte[]> BrokenDocx()
    {
        static byte[] With(string part, Func<string, string> change)
        {
            var parts = TestDocx.Parts();
            parts[part] = change(parts[part]);
            return TestDocx.Zip(parts);
        }
        var flipped = TestDocx.Create();
        flipped[flipped.AsSpan().IndexOf("word/styles.xml"u8) + 25] ^= 0x55;
        return new()
        {
            { "DTD", With("docProps/core.xml", x => $"<!DOCTYPE x [<!ENTITY e \"hoch\">]>{x.Replace("TITEL4711", "&e;")}") },
            { "externe DTD", With("docProps/core.xml", x => $"<!DOCTYPE x SYSTEM \"http://127.0.0.1:9/x.dtd\">{x}") },
            { "kein XML", With("word/document.xml", x => x[..^20]) },
            { "doppelt", TestDocx.Zip(TestDocx.Parts().Append(new("docprops/CORE.xml", "x"))) },
            { "verfälscht", flipped },
        };
    }

    [Theory]
    [MemberData(nameof(BrokenDocx), DisableDiscoveryEnumeration = true)]
    public async Task Broken_docx_is_rejected(string name, byte[] docx)
    {
        Assert.NotEmpty(name);
        await Rejects("metadata", docx, HttpStatusCode.BadRequest, Damaged);
        await Rejects("metadata/remove?type=docx", docx, HttpStatusCode.BadRequest, Damaged);
    }

    [Fact]
    public async Task Long_and_many_values_are_cut()
    {
        var parts = TestDocx.Parts();
        parts["docProps/core.xml"] = parts["docProps/core.xml"].Replace("TITEL4711", new string('a', 501));
        parts["docProps/custom.xml"] = "<Properties xmlns=\"http://schemas.openxmlformats.org/officeDocument/2006/custom-properties\">"
            + string.Concat(Enumerable.Range(0, 400).Select(i => $"<property name=\"n{i}\"><a>{i}</a></property>")) + "</Properties>";

        var metadata = await Read(TestDocx.Zip(parts));

        Assert.Equal(new string('a', 500) + "…", metadata["dc:title"]);
        Assert.Equal(300, metadata.Values.Length);
    }

    [Fact]
    public async Task Nothing_about_the_document_reaches_the_log()
    {
        await Read(TestPdf.CreateWithMetadata());
        await Remove("docx", TestDocx.Create());
        using var broken = await Send("metadata", TestDocx.Zip(TestDocx.Parts().Append(new("docprops/CORE.xml", "4711"))));

        Assert.DoesNotContain(toolbox.Factory.LogMessages, m => m.Contains("4711"));
    }

    [Theory]
    [InlineData("metadata")]
    [InlineData("metadata/remove?type=docx")]
    public async Task Requires_a_token_for_this_module(string route)
    {
        var other = await toolbox.Factory.CreateTokenClient("anna", "good");

        using var anonymous = await toolbox.Factory.CreateAnonymousClient().PostAsync(Url(route), new ByteArrayContent(TestDocx.Create()), Ct);
        using var forbidden = await other.PostAsync(Url(route), new ByteArrayContent(TestDocx.Create()), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    private static string Url(string route) => $"/api/dokumente/{route}";

    private async Task<HttpResponseMessage> Send(string route, byte[] body)
        => await (await toolbox.Factory.CreateTokenClient("anna", "dokumente")).PostAsync(Url(route), new ByteArrayContent(body), Ct);

    private async Task<Metadata> Read(byte[] document)
    {
        using var response = await Send("metadata", document);
        Assert.True(response.IsSuccessStatusCode, response.IsSuccessStatusCode ? "" : await Detail(response));
        Assert.Equal("application/json", response.Content.Headers.ContentType!.MediaType);
        return (await response.Content.ReadFromJsonAsync<Metadata>(Ct))!;
    }

    private async Task<byte[]> Remove(string type, byte[] document)
    {
        using var response = await Send($"metadata/remove?type={type}", document);
        Assert.True(response.IsSuccessStatusCode, response.IsSuccessStatusCode ? "" : await Detail(response));
        Assert.Equal(
            type == "pdf" ? "application/pdf" : "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            response.Content.Headers.ContentType!.MediaType);
        return await response.Content.ReadAsByteArrayAsync(Ct);
    }

    private async Task Rejects(string route, byte[] body, HttpStatusCode status, string message)
    {
        using var response = await Send(route, body);
        Assert.Equal((status, message), (response.StatusCode, await Detail(response)));
    }

    private static async Task<string?> Detail(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString();
}
