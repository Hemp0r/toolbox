using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Protocol;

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

    /// <summary>
    /// Wer Seiten weitergibt, will nichts über die übrigen verraten. Eine Ausnahme nennt die Seite: Formularfelder mit
    /// gemeinsamem Oberfeld nimmt qpdf zusammen mit.
    /// </summary>
    [Fact]
    public async Task Bookmarks_of_the_other_pages_are_not_in_the_extract()
    {
        Assert.Contains("Nur zu Seite 2", TestPdf.Unpacked(TestPdf.CreateForm()));

        var pdf = await Pdf("pages?pages=1", TestPdf.CreateForm());

        Assert.DoesNotContain("Nur zu Seite 2", TestPdf.Unpacked(pdf));
        Assert.Equal(["name=u:Anna"], TestPdf.Fields(pdf));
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
            "Das ist zu viel auf einmal. Erlaubt sind zusammen 30 MB.");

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
        // Der Platz ist wieder frei.
        await Pdf("compress", Five);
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
        Assert.Equal(30_000_000, json.RootElement.GetProperty("maxBytes").GetInt32());
        Assert.Equal(50, json.RootElement.GetProperty("maxFiles").GetInt32());
        Assert.Equal(500, json.RootElement.GetProperty("maxSplitPages").GetInt32());
    }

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
