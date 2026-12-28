using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModelContextProtocol.Protocol;
using Toolbox.Abstractions;
using Toolbox.Module;

namespace Toolbox.Tests;

/// <summary>Die PDF-Funktionen des Moduls "dokumente" im echten Kern, nachgezählt mit qpdf.</summary>
[Collection("Schwere Aufgaben")]
public sealed class DokumentePdfTests(DokumentePdfTests.Toolbox toolbox) : IClassFixture<DokumentePdfTests.Toolbox>
{
    private const string BadRange = "Der Bereich ist ungültig. Beispiel: 1-3, 7";

    public sealed class Toolbox : IDisposable
    {
        public ToolboxFactory Factory { get; } = new(["good", "dokumente"]);

        public void Dispose() => Factory.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static byte[] Five => TestPdf.Create([101, 102, 103, 104, 105]);

    [Fact]
    public async Task Merge_keeps_the_order_of_files_and_pages()
    {
        var pdf = await Pdf("merge", TestPdf.Create([301, 302, 303]), TestPdf.Create([201, 202]));

        Assert.Equal([301, 302, 303, 201, 202], TestPdf.Widths(pdf));
    }

    [Fact]
    public async Task Fifty_files_can_be_merged()
    {
        var pdf = await Pdf("merge", [.. Enumerable.Range(1, 50).Select(n => TestPdf.Create([100 + n]))]);

        Assert.Equal(Enumerable.Range(101, 50), TestPdf.Widths(pdf));
    }

    [Fact]
    public async Task Merge_keeps_form_fields_even_with_the_same_name()
    {
        var pdf = await Pdf("merge", TestPdf.Create([100]), TestPdf.CreateForm(), TestPdf.CreateForm());

        Assert.Equal([100, 200, 300, 200, 300], TestPdf.Widths(pdf));
        Assert.Equal(["name=u:Anna", "name+1=u:Anna"], TestPdf.Fields(pdf));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?sizes=")]
    [InlineData("?sizes=100")]
    [InlineData("?sizes=100-")]
    [InlineData("?sizes=100--100")]
    [InlineData("?sizes=100-abc")]
    [InlineData("?sizes=100-99999999999999999999")]
    public async Task Merge_needs_two_to_fifty_sizes(string query)
        => await Rejects($"merge{query}", Five, HttpStatusCode.BadRequest,
            "Zum Zusammenfügen braucht es 2 bis 50 PDFs und in „sizes“ ihre Größen, etwa 180000-240000.");

    [Fact]
    public async Task Merge_takes_no_more_than_fifty()
        => await Rejects($"merge?sizes={string.Join('-', Enumerable.Repeat(10, 51))}", new byte[510], HttpStatusCode.BadRequest,
            "Zum Zusammenfügen braucht es 2 bis 50 PDFs und in „sizes“ ihre Größen, etwa 180000-240000.");

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public async Task Sizes_have_to_fit_the_body(int difference)
        => await Rejects($"merge?sizes={Five.Length}-{Five.Length + difference}", [.. Five, .. Five],
            HttpStatusCode.BadRequest, "Die Größen in „sizes“ passen nicht zum Inhalt der Anfrage.");

    [Theory]
    [InlineData("1-3,7", new[] { 101, 102, 103, 107 })]
    [InlineData("7,1", new[] { 107, 101 })]
    [InlineData(" 1 - 3, 7 ", new[] { 101, 102, 103, 107 })]
    [InlineData("2-2", new[] { 102 })]
    public async Task Pages_come_in_the_order_asked_for(string pages, int[] expected)
    {
        var pdf = await Pdf($"pages?pages={Uri.EscapeDataString(pages)}", TestPdf.Create([101, 102, 103, 104, 105, 106, 107]));

        Assert.Equal(expected, TestPdf.Widths(pdf));
    }

    /// <summary>Wer Seiten weitergibt, will nichts über die übrigen verraten.</summary>
    [Fact]
    public async Task Bookmarks_of_the_other_pages_are_not_in_the_extract()
    {
        Assert.Contains("Nur zu Seite 2", TestPdf.Unpacked(TestPdf.CreateForm()));

        var pdf = await Pdf("pages?pages=1", TestPdf.CreateForm());

        Assert.DoesNotContain("Nur zu Seite 2", TestPdf.Unpacked(pdf));
    }

    private const string Draw = "/NeedAppearances true";

    /// <summary>Felder, wie Programme sie speichern, und was danach fest auf der Seite steht.</summary>
    public static TheoryData<string, byte[], string?> Forms => new()
    {
        { "fertig gezeichnet", TestPdf.CreateSharedForm(new("BERLIN", "/FT/Tx/V(BERLIN)")), "(BERLIN) Tj" },
        { "veraltet gezeichnet", TestPdf.CreateSharedForm(new("ALT", "/FT/Tx/V(BERLIN)"), Draw), "(BERLIN) Tj" },
        { "nicht gezeichnet", TestPdf.CreateSharedForm(new(null, "/FT/Tx/V(BERLIN)"), Draw), "(BERLIN) Tj" },
        { "Umlaute", TestPdf.CreateSharedForm(new(null, "/FT/Tx/V(Ärger \\(groß\\))"), Draw), @"(Ärger \(groß\)) Tj" },
        { "Euro", TestPdf.CreateSharedForm(new(null, "/FT/Tx/V<FEFF0035002020AC>"), Draw), "<352080> Tj" },
        { "Auswahl", TestPdf.CreateSharedForm(new(null, "/FT/Ch/Ff 131072/Opt[(ROT)(BLAU)]/V(BLAU)"), Draw), "(BLAU) Tj" },
        { "Liste", TestPdf.CreateSharedForm(new(null, "/FT/Ch/Opt[(ROT)(BLAU)]/V(BLAU)"), Draw), "(BLAU) Tj" },
        { "Kästchen", TestPdf.CreateSharedForm(new("X", "/FT/Btn/V/Ja/AS/Ja/AP<</N<</Ja 9 0 R/Off 12 0 R>>>>")), "(X) Tj" },
        { "Kästchen, neu zu zeichnen", TestPdf.CreateSharedForm(new("X", "/FT/Btn/V/Ja/AS/Ja/AP<</N<</Ja 9 0 R/Off 12 0 R>>>>"), Draw), "(X) Tj" },
        { "leer", TestPdf.CreateSharedForm(new(null, "/FT/Tx")), null },
        { "leer, neu zu zeichnen", TestPdf.CreateSharedForm(new(null, "/FT/Tx"), Draw), null },
        { "unsichtbar", TestPdf.CreateSharedForm(new("BERLIN", "/FT/Tx/V(BERLIN)/F 2")), null },
        { "unsichtbare Unterschrift", TestPdf.CreateSharedForm(new(null, "/FT/Sig/V<</Type/Sig>>")), null },
        { "ohne Verzeichnis", TestPdf.CreateSharedForm(new("BERLIN", "/FT/Tx/V(BERLIN)"), acroForm: "Weg"), "(BERLIN) Tj" },
        { "ohne Verzeichnis, nicht gezeichnet", TestPdf.CreateSharedForm(new(null, "/FT/Tx"), acroForm: "Weg"), null },
        { "XFA", TestPdf.CreateSharedForm(new("BERLIN", "/FT/Tx/V(BERLIN)"), "/XFA(<a>GEHEIM4711</a>)"), "(BERLIN) Tj" },
        { "beschädigt", TestPdf.Damage(TestPdf.CreateSharedForm(new("BERLIN", "/FT/Tx/V(BERLIN)"))), "(BERLIN) Tj" },
    };

    /// <summary>
    /// Felder verschiedener Seiten hängen oft an einem gemeinsamen Oberfeld. Darüber kämen mit einer Seite auch die
    /// Eingaben aller anderen mit, ohne dass man es sieht.
    /// </summary>
    [Theory]
    [MemberData(nameof(Forms), DisableDiscoveryEnumeration = true)]
    public async Task Extract_shows_its_own_form_values_and_has_none_of_other_pages(string name, byte[] form, string? visible)
    {
        Assert.Contains("GEHEIM4711", Encoding.Latin1.GetString(form));
        using var split = await Send("split", form);
        Assert.True(split.IsSuccessStatusCode, name);
        using var zip = new ZipArchive(await split.Content.ReadAsStreamAsync(Ct));

        foreach (var pdf in new[] { await Pdf("pages?pages=1", form), Read(zip.Entries[0]) })
        {
            var text = TestPdf.Unpacked(pdf);
            Assert.DoesNotContain("GEHEIM4711", text);
            Assert.DoesNotContain("(ALT) Tj", text);
            if (visible is not null)
                Assert.Contains(visible, text);
            else
                Assert.DoesNotContain("BERLIN", text);
            Assert.Equal([200], TestPdf.Widths(pdf));
            Assert.Empty(TestPdf.Fields(pdf));
            Assert.Equal(["/Text", "/Link"], TestPdf.Annotations(pdf));
            Assert.Contains("Eine Notiz", text);
        }
        Assert.Contains("GEHEIM4711", TestPdf.Unpacked(Read(zip.Entries[1])));
    }

    /// <summary>Was qpdf falsch, nur halb oder gar nicht zeichnet. Ohne Meldung fiele es erst dem Empfänger auf.</summary>
    public static TheoryData<string, byte[]> UnclearForms => new()
    {
        { "nicht gezeichnet", TestPdf.CreateSharedForm(new(null, "/FT/Tx/V(BERLIN)")) },
        { "nicht gezeichnet, ohne Verzeichnis", TestPdf.CreateSharedForm(new(null, "/FT/Tx/V(BERLIN)"), acroForm: "Weg") },
        { "Kästchen ohne Zustand, ohne Verzeichnis",
            TestPdf.CreateSharedForm(new("X", "/FT/Btn/V/Ja/AP<</N<</Ja 9 0 R/Off 12 0 R>>>>"), acroForm: "Weg") },
        { "fremde Zeichen", TestPdf.CreateSharedForm(new(null, "/FT/Tx/V<FEFF0141006F0064017A>"), Draw) },
        { "Umlaut, eigene Kodierung", TestPdf.CreateSharedForm(new(null, "/FT/Tx/V(Ärger)"), Draw,
            "/Subtype/Type1/BaseFont/Helvetica/Encoding<</Type/Encoding/Differences[196/Adieresis]>>") },
        { "Schrift nur mit einem Teil der Zeichen", TestPdf.CreateSharedForm(new(null, "/FT/Tx/V(BERLIN)"), Draw,
            "/Subtype/TrueType/BaseFont/ABCDEF+Arial/Encoding/WinAnsiEncoding") },
        { "mehrere Zeilen", TestPdf.CreateSharedForm(new(null, @"/FT/Tx/Ff 4096/V(Eins\nZwei)"), Draw) },
        { "zu lang", TestPdf.CreateSharedForm(new(null, "/FT/Tx/V(Ein ziemlich langer Text, der nicht in das Feld passt)"), Draw) },
        { "Passwort", TestPdf.CreateSharedForm(new(null, "/FT/Tx/Ff 8192/V(BERLIN)"), Draw) },
        { "Auswahl mit anderem Text", TestPdf.CreateSharedForm(new(null, "/FT/Ch/Ff 131072/Opt[[(b)(BLAU)]]/V(b)"), Draw) },
        { "mehrere ausgewählt", TestPdf.CreateSharedForm(new(null, "/FT/Ch/Ff 2097152/Opt[(ROT)(BLAU)]/V[(ROT)(BLAU)]"), Draw) },
        { "Kästchen nicht gezeichnet", TestPdf.CreateSharedForm(new(null, "/FT/Btn/V/Ja/AS/Ja"), Draw) },
        { "Kästchen ohne Zustand", TestPdf.CreateSharedForm(new("X", "/FT/Btn/V/Ja/AP<</N<</Ja 9 0 R/Off 12 0 R>>>>")) },
        { "XFA, erst beim Öffnen aufgebaut", TestPdf.CreateSharedForm(new("BERLIN", "/FT/Tx/V(BERLIN)"), "/XFA(<a/>)", catalog: "/NeedsRendering true") },
    };

    private const string UnclearForm = "Das Formular lässt sich nicht trennen, ohne dass Eingaben verloren gehen."
        + " Speichere es vorher über „Drucken“ als neues PDF.";

    [Theory]
    [MemberData(nameof(UnclearForms), DisableDiscoveryEnumeration = true)]
    public async Task Form_that_would_lose_values_is_rejected(string name, byte[] form)
    {
        Assert.NotEmpty(name);
        await Rejects("pages?pages=1", form, HttpStatusCode.BadRequest, UnclearForm);
        await Rejects("split", form, HttpStatusCode.BadRequest, UnclearForm);
    }

    /// <summary>Auch ein Link kann auf Felder zeigen, um sie abzusenden, zu leeren oder zu verstecken.</summary>
    [Theory]
    [InlineData("/S/SubmitForm/F(http://link.example)/Fields[6 0 R]", 1)]
    [InlineData("/S/ResetForm/Fields[8 0 R]", 1)]
    [InlineData("/S/Hide/T 8 0 R", 1)]
    [InlineData("/S/URI/URI(http://andere.example)", 2)]
    public async Task Links_do_not_bring_the_fields_back(string action, int kept)
    {
        var form = Encoding.Latin1.GetString(TestPdf.CreateSharedForm(new("BERLIN", "/FT/Tx/V(BERLIN)")));
        form = form.Replace("/S/URI/URI(http://link.example)", action).Replace("/Resources<<>>/Annots[7", "/AA<</O<</S/Hide/T 8 0 R>>>>/Resources<<>>/Annots[7");

        var pdf = await Pdf("pages?pages=1", Repaired(form));

        Assert.DoesNotContain("GEHEIM4711", TestPdf.Unpacked(pdf));
        Assert.Equal(kept, TestPdf.Annotations(pdf).Length);
    }

    /// <summary>Statt als Verweis steht das Feld gleich in der Liste der Seite; qpdf ordnet es dann nicht zu.</summary>
    [Fact]
    public async Task Field_without_a_reference_is_never_lost()
    {
        var form = Encoding.Latin1.GetString(TestPdf.CreateSharedForm(new("BERLIN", "/FT/Tx/V(BERLIN)")));
        const string Direct = "<</Type/Annot/Subtype/Widget/FT/Tx/T(x)/V(DIREKT)/Parent 6 0 R/F 4/Rect[10 20 170 40]";

        var drawn = await Pdf("pages?pages=1", Repaired(form.Replace("/Annots[7 0 R", $"/Annots[{Direct}/AP<</N 9 0 R>>>>")));

        Assert.Contains("(BERLIN) Tj", TestPdf.Unpacked(drawn));
        Assert.DoesNotContain("GEHEIM4711", TestPdf.Unpacked(drawn));
        await Rejects("pages?pages=1", Repaired(form.Replace("/Annots[7 0 R", $"/Annots[{Direct}>>")), HttpStatusCode.BadRequest, UnclearForm);
    }

    [Fact]
    public async Task Without_a_form_annotations_stay_as_they_are()
    {
        var text = Encoding.Latin1.GetString(TestPdf.CreateSharedForm(new("BERLIN", ""), acroForm: "Weg"));

        var pdf = await Pdf("pages?pages=1", Encoding.Latin1.GetBytes(text.Replace("/Subtype/Widget", "/Subtype/Square")));

        Assert.Equal(["/Square", "/Text", "/Link"], TestPdf.Annotations(pdf));
    }

    /// <summary>Nach einer Änderung am Text stimmen die Querverweise nicht mehr; die Toolbox baut sie neu.</summary>
    private static byte[] Repaired(string pdf) => TestPdf.Damage(Encoding.Latin1.GetBytes(pdf));

    [Fact]
    public async Task Only_the_pages_asked_for_have_to_be_clear()
    {
        var form = TestPdf.CreateSharedForm(new("BERLIN", "/FT/Tx/V(BERLIN)"), secret: new(null, "/FT/Tx/V(GEHEIM4711)"));

        Assert.DoesNotContain("GEHEIM4711", TestPdf.Unpacked(await Pdf("pages?pages=1", form)));
        await Rejects("pages?pages=2", form, HttpStatusCode.BadRequest, UnclearForm);
        await Rejects("split", form, HttpStatusCode.BadRequest, UnclearForm);
    }

    [Theory]
    [InlineData("rotate?angle=90")]
    [InlineData("compress")]
    [InlineData("merge")]
    public async Task Elsewhere_a_form_stays_a_form(string route)
    {
        var form = TestPdf.CreateSharedForm(new(null, "/FT/Tx/V(BERLIN)"));

        var pdf = route == "merge" ? await Pdf(route, form, Five) : await Pdf(route, form);

        Assert.Equal(["oben.feld1=u:BERLIN", "oben.feld2=u:GEHEIM4711"], TestPdf.Fields(pdf));
    }

    [Theory]
    [InlineData("3-1")]
    [InlineData("0")]
    [InlineData("0-2")]
    [InlineData("1-")]
    [InlineData("-1")]
    [InlineData("1,,2")]
    [InlineData("1,")]
    [InlineData("1-2-3")]
    [InlineData("1 2")]
    [InlineData("z")]
    [InlineData("r1")]
    [InlineData("1-3:even")]
    [InlineData("٣")]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Bad_range_is_explained(string pages)
    {
        await Rejects($"pages?pages={Uri.EscapeDataString(pages)}", Five, HttpStatusCode.BadRequest, BadRange);
        await Rejects($"rotate?angle=90&pages={Uri.EscapeDataString(pages)}", Five, HttpStatusCode.BadRequest, BadRange);
    }

    [Fact]
    public async Task Missing_range_is_explained()
        => await Rejects("pages", Five, HttpStatusCode.BadRequest, BadRange);

    [Theory]
    [InlineData("6")]
    [InlineData("1-6")]
    [InlineData("99999999999")]
    [InlineData("1-99999999999999999999999999")]
    public async Task Range_beyond_the_end_is_explained(string pages)
    {
        await Rejects($"pages?pages={pages}", Five, HttpStatusCode.BadRequest, "Das PDF hat nur 5 Seiten.");
        await Rejects($"rotate?angle=90&pages={pages}", Five, HttpStatusCode.BadRequest, "Das PDF hat nur 5 Seiten.");
    }

    [Fact]
    public async Task One_page_is_singular()
        => await Rejects("pages?pages=2", TestPdf.Create([100]), HttpStatusCode.BadRequest, "Das PDF hat nur 1 Seite.");

    [Theory]
    [InlineData(1)]
    [InlineData(25)]
    [InlineData(51)]
    public async Task Split_keeps_the_order_of_many_pages(int count)
    {
        var widths = Enumerable.Range(101, count).ToArray();
        using var response = await Send("split", TestPdf.Create(widths));
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync(Ct));

        Assert.Equal(widths, zip.Entries.Select(e => Assert.Single(TestPdf.Widths(Read(e)))));
        Assert.Equal($"seite-{count:000}.pdf", zip.Entries[^1].Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Split_gives_one_valid_pdf_per_page(bool damaged)
    {
        using var response = await Send("split", damaged ? TestPdf.Damage(Five) : Five);

        Assert.Equal("application/zip", response.Content.Headers.ContentType!.MediaType);
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync(Ct));
        Assert.Equal(
            ["seite-001.pdf", "seite-002.pdf", "seite-003.pdf", "seite-004.pdf", "seite-005.pdf"],
            zip.Entries.Select(e => e.FullName));
        Assert.Equal([101, 102, 103, 104, 105], zip.Entries.Select(e => Assert.Single(TestPdf.Widths(Read(e)))));
    }

    [Fact]
    public async Task More_than_500_pages_cannot_be_split()
        => await Rejects("split", TestPdf.Create([.. Enumerable.Repeat(100, 501)]), HttpStatusCode.BadRequest,
            "Mehr als 500 Seiten lassen sich nicht einzeln trennen.");

    [Theory]
    [InlineData("rotate?angle=90", new[] { 180, 180, 180 })]
    [InlineData("rotate?angle=180&pages=2", new[] { 90, 270, 90 })]
    [InlineData("rotate?angle=270&pages=1,3", new[] { 0, 90, 0 })]
    [InlineData("rotate?angle=90&pages=1,1-2", new[] { 180, 180, 90 })]
    public async Task Rotation_adds_to_what_is_there_and_hits_only_the_pages_named(string route, int[] expected)
    {
        var pdf = await Pdf(route, TestPdf.Create([101, 102, 103], rotate: 90));

        Assert.Equal([101, 102, 103], TestPdf.Widths(pdf));
        Assert.Equal(expected, TestPdf.Pages(pdf).Select(p => p.Rotate));
    }

    [Theory]
    [InlineData("")]
    [InlineData("?angle=45")]
    [InlineData("?angle=-90")]
    [InlineData("?angle=links")]
    public async Task Other_angles_are_rejected(string query)
        => await Rejects($"rotate{query}", Five, HttpStatusCode.BadRequest,
            "Der Winkel fehlt oder ist ungültig. Möglich sind: 90, 180, 270.");

    [Fact]
    public async Task Compressing_makes_it_smaller_and_keeps_every_page()
    {
        var source = TestPdf.Create([101, 102, 103], textLines: 200);

        var pdf = await Pdf("compress", source);

        Assert.True(pdf.Length < source.Length / 2, $"{source.Length} -> {pdf.Length}");
        Assert.Equal([101, 102, 103], TestPdf.Widths(pdf));
        Assert.Contains("(Breite 103) Tj", TestPdf.Unpacked(pdf));
    }

    /// <summary>JPEG speichert Farben gröber; an dünner farbiger Schrift sieht man das bei jeder Qualität.</summary>
    [Fact]
    public async Task Compressing_leaves_images_as_they_are()
    {
        var pixels = TestPdf.Gradient();

        var pdf = await Pdf("compress", TestPdf.Image(pixels, 300, "DeviceRGB"));

        Assert.True(pdf.Length < pixels.Length, $"{pixels.Length} -> {pdf.Length}");
        Assert.True(TestPdf.Unpacked(pdf).Contains(Encoding.Latin1.GetString(pixels), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("pages?pages=1", "geheim")]
    [InlineData("pages?pages=1", "")]
    [InlineData("split", "geheim")]
    [InlineData("split", "")]
    [InlineData("rotate?angle=90", "geheim")]
    [InlineData("rotate?angle=90", "")]
    [InlineData("compress", "geheim")]
    [InlineData("compress", "")]
    public async Task Protected_pdf_is_rejected_and_not_unlocked(string route, string password)
        => await Rejects(route, TestPdf.Protect(Five, password), HttpStatusCode.BadRequest, "Das PDF ist geschützt.");

    [Theory]
    [InlineData("geheim")]
    [InlineData("")]
    public async Task Merge_names_the_protected_pdf(string password)
        => await RejectsMerge("Das 2. PDF ist geschützt.", HttpStatusCode.BadRequest, Five, TestPdf.Protect(Five, password), Five);

    /// <summary>Verschlüsselt für den Besitzer eines Zertifikats; qpdf kann das gar nicht lesen.</summary>
    [Fact]
    public async Task Pdf_protected_by_a_certificate_is_called_protected()
    {
        var text = Encoding.Latin1.GetString(Five).Replace(
            "/Root 1 0 R>>", "/Root 1 0 R/ID[(a)(b)]/Encrypt<</Filter/Adobe.PubSec/SubFilter/adbe.pkcs7.s5/V 4/R 4/Length 128>>>>");

        await Rejects("compress", Encoding.Latin1.GetBytes(text), HttpStatusCode.BadRequest, "Das PDF ist geschützt.");
    }

    [Theory]
    [InlineData("hallo")]
    [InlineData("PK\u0003\u0004 ist ein ZIP")]
    public async Task Other_files_are_rejected(string content)
    {
        var file = Encoding.Latin1.GetBytes(content);

        await Rejects("compress", file, HttpStatusCode.UnsupportedMediaType, "Die Datei ist kein PDF.");
        await RejectsMerge("Die 2. Datei ist kein PDF.", HttpStatusCode.UnsupportedMediaType, Five, file);
    }

    [Fact]
    public async Task Empty_file_is_rejected()
    {
        await Rejects("compress", [], HttpStatusCode.BadRequest, "Die Datei ist leer.");
        await RejectsMerge("Die 1. Datei ist leer.", HttpStatusCode.BadRequest, [], Five);
    }

    [Fact]
    public async Task Hopeless_pdf_is_rejected()
    {
        var file = "%PDF-1.7\nhallo"u8.ToArray();

        await Rejects("split", file, HttpStatusCode.BadRequest, "Das PDF ist beschädigt.");
        await RejectsMerge("Das 2. PDF ist beschädigt.", HttpStatusCode.BadRequest, Five, file);
    }

    [Fact]
    public async Task Pdf_without_pages_is_rejected()
        => await Rejects("compress", TestPdf.Create([]), HttpStatusCode.BadRequest, "Das PDF ist beschädigt.");

    [Theory]
    [InlineData("pages?pages=1-5")]
    [InlineData("rotate?angle=180")]
    [InlineData("compress")]
    public async Task Slightly_damaged_pdf_is_repaired(string route)
    {
        var pdf = await Pdf(route, TestPdf.Damage(Five));

        Assert.Equal([101, 102, 103, 104, 105], TestPdf.Widths(pdf));
    }

    /// <summary>Lieber gar kein Ergebnis als eines, dem etwas fehlt oder das niemand öffnen kann.</summary>
    [Theory]
    [InlineData("compress")]
    [InlineData("rotate?angle=90")]
    [InlineData("pages?pages=1")]
    [InlineData("split")]
    public async Task Pdf_that_cannot_be_repaired_completely_is_rejected(string route)
    {
        byte[][] files =
        [
            TestPdf.Truncate(Five, 95), TestPdf.Truncate(Five, 50), TestPdf.Truncate(TestPdf.Linearize(Five), 95),
            TestPdf.LosePage(Five), TestPdf.LosePage(TestPdf.Damage(Five)), TestPdf.LoseSize(Five),
        ];
        foreach (var file in files)
            await Rejects(route, file, HttpStatusCode.BadRequest, "Das PDF ist beschädigt.");
        if (route == "compress")
            await RejectsMerge("Das 1. PDF ist beschädigt.", HttpStatusCode.BadRequest, files[0], Five);
    }

    [Fact]
    public async Task Merge_repairs_too()
    {
        var damaged = TestPdf.Damage(Five);

        var pdf = await Pdf($"merge?sizes={damaged.Length}-{damaged.Length}", [.. damaged, .. damaged]);

        Assert.Equal([101, 102, 103, 104, 105, 101, 102, 103, 104, 105], TestPdf.Widths(pdf));
    }

    /// <summary>Manche Programme setzen vor den Anfang noch etwas; Betrachter öffnen das trotzdem.</summary>
    [Fact]
    public async Task Something_before_the_start_does_not_matter()
    {
        var pdf = await Pdf("compress", [.. "\n\n"u8.ToArray(), .. Five]);

        Assert.Equal([101, 102, 103, 104, 105], TestPdf.Widths(pdf));
    }

    [Theory]
    [InlineData("compress")]
    [InlineData("merge?sizes=15000000-15000001")]
    public async Task More_than_30_megabytes_are_rejected(string route)
        => await Rejects(route, new byte[30_000_001], HttpStatusCode.RequestEntityTooLarge,
            "Die Anfrage ist zu groß, erlaubt sind 30 MB.");

    /// <summary>Während die Antwort schon läuft, wird qpdf beendet, wie wenn der Speicher ausgeht.</summary>
    [Theory]
    [InlineData("rotate?angle=90")]
    [InlineData("split")]
    public async Task Half_a_result_never_counts_as_finished(string route)
    {
        // So groß, dass qpdf warten muss, bis jemand weiterliest.
        var source = TestPdf.CreateLarge(20_000_000);
        using var request = new HttpRequestMessage(HttpMethod.Post, Url(route))
        {
            Content = new ByteArrayContent(source),
        };
        using var response = await (await Client()).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        // Nur das eigene: Auf dem Rechner kann noch ein anderes qpdf laufen.
        var running = Children(Environment.ProcessId).SelectMany(Children)
            .Select(Process.GetProcessById).Where(p => p.ProcessName == "qpdf").ToList();
        Assert.NotEmpty(running);
        running.ForEach(p => p.Kill());

        await Assert.ThrowsAsync<HttpRequestException>(() => response.Content.ReadAsByteArrayAsync(Ct));
        // Der Platz ist wieder frei, zwei Sekunden nach dem Abbruch. Wann er zu zählen beginnt, sieht man von außen nicht.
        var next = Pdf("compress", Five);
        for (var second = 0; second < 25 && !next.IsCompleted; second++)
        {
            toolbox.Factory.Clock.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(next, Task.Delay(200, Ct));
        }
        await next;
    }

    private static int[] Children(int process)
    {
        using var search = Process.Start(new ProcessStartInfo("pgrep", ["-P", $"{process}"]) { RedirectStandardOutput = true })!;
        return [.. search.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)];
    }

    [Fact]
    public async Task Nothing_about_the_document_reaches_the_log()
    {
        await Rejects("pages?pages=4711", Five, HttpStatusCode.BadRequest, "Das PDF hat nur 5 Seiten.");
        await Rejects("compress", "%PDF-1.7\nGeheimwort"u8.ToArray(), HttpStatusCode.BadRequest, "Das PDF ist beschädigt.");

        Assert.DoesNotContain(toolbox.Factory.LogMessages, m => m.Contains("4711") || m.Contains("Geheimwort"));
    }

    [Fact]
    public async Task Agent_learns_formats_and_limits()
    {
        await using var agent = await toolbox.Factory.CreateMcpClient("anna", "dokumente", write: false);

        var tools = await agent.ListToolsAsync(cancellationToken: Ct);
        var result = await agent.CallToolAsync("dokumente_formats", cancellationToken: Ct);

        Assert.Equal("dokumente_formats", Assert.Single(tools).Name);
        using var json = JsonDocument.Parse(Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
        Assert.Equal(["PDF"], json.RootElement.GetProperty("input").EnumerateArray().Select(o => o.GetString()));
        Assert.Equal(["PDF", "DOCX"], json.RootElement.GetProperty("metadataInput").EnumerateArray().Select(o => o.GetString()));
        Assert.Equal(30_000_000, json.RootElement.GetProperty("maxBytes").GetInt32());
        Assert.Equal(50, json.RootElement.GetProperty("maxFiles").GetInt32());
        Assert.Equal(500, json.RootElement.GetProperty("maxSplitPages").GetInt32());
    }

    /// <summary>Fehlt eine Route unter "heavy", rechnet sie neben anderen, und die Anfrage scheitert mit 500.</summary>
    [Fact]
    public async Task Every_route_that_computes_waits_for_its_turn()
    {
        using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "package-modules", "dokumente", "module.json"), Ct));
        await using var app = Build(PackageModules.Create("dokumente"), ShortTemp.Create());

        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(route => route.RoutePattern.RawText!.StartsWith("/api/dokumente/", StringComparison.Ordinal))
            .Select(route => $"{Assert.Single(route.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods)} "
                + route.RoutePattern.RawText!["/api/dokumente".Length..])
            .Order().ToList();

        Assert.Equal(7, routes.Count);
        Assert.All(routes, route => Assert.StartsWith("POST ", route));
        var heavy = manifest.RootElement.TryGetProperty("heavy", out var named) ? named.EnumerateArray().Select(h => h.GetString()) : [];
        Assert.Equal(routes, heavy.Order());
    }

    /// <summary>Ohne die Meldung hieße jedes PDF beschädigt.</summary>
    [Fact]
    public async Task Missing_program_is_named()
    {
        var folder = ShortTemp.Create();
        var module = (IModule)Activator.CreateInstance(PackageModules.Create("dokumente").GetType(), [false])!;
        await using var app = Build(module, folder);
        await app.StartAsync(Ct);
        using var http = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = async (_, ct) =>
            {
                var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await connection.ConnectAsync(new UnixDomainSocketEndPoint(Path.Combine(folder, "s")), ct);
                return new NetworkStream(connection, ownsSocket: true);
            },
        }) { BaseAddress = new Uri("http://localhost") };
        http.DefaultRequestHeaders.Add("Toolbox-Secret", "geheim");
        http.DefaultRequestHeaders.Add("Toolbox-User", Guid.NewGuid().ToString("D"));
        http.DefaultRequestHeaders.Add("Toolbox-User-Name", "berta");
        http.DefaultRequestHeaders.Add("Toolbox-Caller", "session");
        http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("de");

        foreach (var route in new[] { "pdf/compress", "metadata" })
        {
            using var response = await http.PostAsync($"/api/dokumente/{route}", new ByteArrayContent(Five), Ct);
            Assert.Equal((HttpStatusCode.ServiceUnavailable,
                "qpdf fehlt. Am Mac: brew install qpdf. Unter Ubuntu und Debian: apt install qpdf"), (response.StatusCode, await Detail(response)));
        }
        await app.StopAsync(Ct);
    }

    private static WebApplication Build(IModule module, string folder)
        => ModuleHost.Build(module, new ModuleSettings(
            "dokumente", "1.0.0", null, ModuleProtocol.ModeServe, Path.Combine(folder, "s"), "geheim", folder, folder));

    [Theory]
    [InlineData("merge?sizes=1-1")]
    [InlineData("pages?pages=1")]
    [InlineData("split")]
    [InlineData("rotate?angle=90")]
    [InlineData("compress")]
    public async Task Requires_a_token_for_this_module(string route)
    {
        var other = await toolbox.Factory.CreateTokenClient("anna", "good");

        using var anonymous = await toolbox.Factory.CreateAnonymousClient().PostAsync(Url(route), new ByteArrayContent(Five), Ct);
        using var forbidden = await other.PostAsync(Url(route), new ByteArrayContent(Five), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
    }

    private static string Url(string route) => $"/api/dokumente/pdf/{route}";

    private Task<HttpClient> Client() => toolbox.Factory.CreateTokenClient("anna", "dokumente");

    private async Task<HttpResponseMessage> Send(string route, byte[] body)
        => await (await Client()).PostAsync(Url(route), new ByteArrayContent(body), Ct);

    private static string Merge(byte[][] files) => $"merge?sizes={string.Join('-', files.Select(f => f.Length))}";

    /// <summary>Bei mehreren Dateien kommen ihre Größen von selbst dazu.</summary>
    private async Task<byte[]> Pdf(string route, params byte[][] files)
    {
        using var response = await Send(route == "merge" ? Merge(files) : route, [.. files.SelectMany(f => f)]);
        Assert.True(response.IsSuccessStatusCode, response.IsSuccessStatusCode ? "" : await Detail(response));
        Assert.Equal("application/pdf", response.Content.Headers.ContentType!.MediaType);
        return await response.Content.ReadAsByteArrayAsync(Ct);
    }

    private Task RejectsMerge(string message, HttpStatusCode status, params byte[][] files)
        => Rejects(Merge(files), [.. files.SelectMany(f => f)], status, message);

    private async Task Rejects(string route, byte[] body, HttpStatusCode status, string message)
    {
        using var response = await Send(route, body);
        Assert.Equal((status, message), (response.StatusCode, await Detail(response)));
    }

    private static async Task<string?> Detail(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString();

    private static byte[] Read(ZipArchiveEntry entry)
    {
        using var content = entry.Open();
        var copy = new MemoryStream();
        content.CopyTo(copy);
        return copy.ToArray();
    }
}
