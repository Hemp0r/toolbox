using System.IO.Compression;
using System.Net.Http.Json;
using System.Text.Json;
using ImageMagick;

namespace Toolbox.Tests;

/// <summary>Bilder, Dateien und Dokumente antworten in der Sprache der Anfrage, auch aus dem Prozess für schwere Aufgaben.</summary>
[Collection("Schwere Aufgaben")]
public sealed class ModuleLanguageTests(ModuleLanguageTests.Toolbox toolbox) : IClassFixture<ModuleLanguageTests.Toolbox>
{
    public sealed class Toolbox : IDisposable
    {
        public ToolboxFactory Factory { get; } = new(["good", "bilder", "dateien", "dokumente"]);

        public void Dispose() => Factory.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("en-GB", "bilder/convert?to=gif", "The target format is missing or unknown. Possible are: jpeg, png, webp.")]
    [InlineData("de-AT", "bilder/convert?to=gif", "Das Zielformat fehlt oder ist unbekannt. Möglich sind: jpeg, png, webp.")]
    [InlineData("en", "dokumente/pdf/pages?pages=x", "The range is invalid. Example: 1-3, 7")]
    [InlineData("de", "dokumente/pdf/pages?pages=x", "Der Bereich ist ungültig. Beispiel: 1-3, 7")]
    public async Task Route_refuses_in_the_language_of_the_request(string language, string route, string expected)
        => Assert.Equal(expected, await Detail(await Post(language, route, [])));

    [Theory]
    [InlineData("en", "One file may be at most 1 GB.")]
    [InlineData("de", "Eine Datei darf höchstens 1 GB groß sein.")]
    public async Task File_is_refused_in_the_language_of_the_request(string language, string expected)
    {
        using var client = await Client(language);
        Assert.Equal(expected, await Detail(
            await client.PostAsJsonAsync("/api/dateien", new { name = "film.mkv", size = 2L << 30 }, Ct)));
    }

    [Theory]
    [InlineData("en-US", "bilder/convert?to=png", "", "The file is empty.")]
    [InlineData("de-CH", "bilder/convert?to=png", "", "Die Datei ist leer.")]
    [InlineData("fr", "dokumente/pdf/split", "abc", "The file is not a PDF.")]
    [InlineData("de", "dokumente/pdf/split", "abc", "Die Datei ist kein PDF.")]
    [InlineData("en", "dokumente/pdf/merge?sizes=1-2", "abc", "File 1 is not a PDF.")]
    [InlineData("de", "dokumente/pdf/merge?sizes=1-2", "abc", "Die 1. Datei ist kein PDF.")]
    public async Task Worker_reports_in_the_language_of_the_request(string language, string route, string body, string expected)
        => Assert.Equal(expected, await Detail(await Post(language, route, System.Text.Encoding.ASCII.GetBytes(body))));

    [Theory]
    [InlineData("en", 1, "The PDF has only 1 page.")]
    [InlineData("en", 2, "The PDF has only 2 pages.")]
    [InlineData("de", 1, "Das PDF hat nur 1 Seite.")]
    [InlineData("de", 2, "Das PDF hat nur 2 Seiten.")]
    public async Task Number_of_pages_reads_well(string language, int pages, string expected)
        => Assert.Equal(expected, await Detail(
            await Post(language, "dokumente/pdf/pages?pages=9", TestPdf.Create([.. Enumerable.Repeat(100, pages)]))));

    [Theory]
    [InlineData("en", "page-001.pdf")]
    [InlineData("de", "seite-001.pdf")]
    public async Task Split_pages_are_named_in_the_language_of_the_request(string language, string expected)
    {
        using var response = await Post(language, "dokumente/pdf/split", TestPdf.Create([100]));
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync(Ct));
        Assert.Equal(expected, Assert.Single(zip.Entries).Name);
    }

    [Theory]
    [InlineData("en", 1, "Behind the picture", "1 byte")]
    [InlineData("en", 1009, "Behind the picture", "1,009 bytes")]
    [InlineData("de", 1, "Hinter dem Bild", "1 Byte")]
    [InlineData("de", 1009, "Hinter dem Bild", "1.009 Byte")]
    public async Task Metadata_is_named_in_the_language_of_the_request(string language, int behind, string name, string value)
    {
        using var image = new MagickImage("gradient:red-blue", 64, 48);
        using var response = await Post(
            language, "bilder/metadata", [.. image.ToByteArray(MagickFormat.Png), .. Enumerable.Repeat((byte)7, behind)]);

        var other = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("other").EnumerateArray();
        Assert.Contains((name, value), other.Select(v => (v.GetProperty("name").GetString()!, v.GetProperty("value").GetString()!)));
    }

    [Theory]
    [InlineData("en", "1/125 s, f/1.8")]
    [InlineData("de", "1/125 s, f/1,8")]
    public async Task Exposure_uses_the_numbers_of_the_language(string language, string expected)
    {
        using var image = new MagickImage("gradient:red-blue", 64, 48);
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.ExposureTime, new Rational(1, 125));
        exif.SetValue(ExifTag.FNumber, new Rational(18, 10));
        image.SetProfile(exif);

        using var response = await Post(language, "bilder/metadata", image.ToByteArray(MagickFormat.Jpeg));
        Assert.Equal(expected, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("exposure").GetString());
    }

    private async Task<HttpResponseMessage> Post(string language, string route, byte[] body)
    {
        using var client = await Client(language);
        return await client.PostAsync($"/api/{route}", new ByteArrayContent(body), Ct);
    }

    private async Task<HttpClient> Client(string language)
    {
        var client = await toolbox.Factory.CreateSessionClient("anna");
        client.DefaultRequestHeaders.AcceptLanguage.Clear();
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(language);
        return client;
    }

    private static async Task<string?> Detail(HttpResponseMessage response)
    {
        using (response)
            return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString();
    }
}
