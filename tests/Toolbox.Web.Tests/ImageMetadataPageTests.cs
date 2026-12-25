using Bunit;
using Microsoft.JSInterop;
using Toolbox.Client;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

/// <summary>Die Seite ohne Browser: Was ImageMetadata.razor.js täte, ist nachgestellt.</summary>
public sealed class ImageMetadataPageTests : WebTest
{
    private static readonly MetadataInfo Nothing = new("PNG", 800, 600);

    private static readonly MetadataInfo Photo = new(
        "HEIC", 4032, 3024, "2026-08-14T18:42:00+02:00", "Apple iPhone 17", "iPhone 17 back camera",
        "1/120 s, f/1,8, ISO 64, 24 mm", 52.5163, 13.3777, "27.1", "Anna", "Am Tor",
        [new("SubsecTimeOriginal", "123"), new("MakerNote", "1.234 Byte")]);

    private readonly BunitJSModuleInterop _script;

    public ImageMetadataPageTests()
    {
        Api.OtherModules.Add(new ModuleInfo("bilder", true));
        _script = JSInterop.SetupModule("./Pages/ImageMetadata.razor.js");
        foreach (var function in new[] { "attach", "detach", "save" })
            _script.SetupVoid(function, _ => true).SetVoidResult();
    }

    private IRenderedComponent<ImageMetadata> Open()
    {
        var page = Render<ImageMetadata>();
        page.WaitForAssertion(() => Assert.Contains("GET /api/modules", Api.Requests));
        return page;
    }

    private static Task Pick(IRenderedComponent<ImageMetadata> page, string name = "tor.HEIC", long size = 4_100_000, int count = 1)
        => page.InvokeAsync(() => page.Instance.PickAsync(name, size, count));

    private void Reads(MetadataInfo? metadata, int status = 200, string? detail = null)
        => _script.Setup<MetadataResult>("read", _ => true).SetResult(new MetadataResult(status, detail, metadata));

    private void Strips(string? format, int status = 200, string? detail = null)
        => _script.Setup<ConvertResult>("strip", _ => true).SetResult(new ConvertResult(status, 1, detail, format));

    private static string[] Rows(IRenderedComponent<ImageMetadata> page)
        => [.. page.FindAll("ul .zeile-text").Select(row => $"{row.QuerySelector("strong")!.TextContent}: {row.QuerySelector("div")!.TextContent}")];

    private static string Error(IRenderedComponent<ImageMetadata> page) => page.Find("[role=alert]").TextContent;

    [Fact]
    public async Task Location_comes_first_and_the_known_fields_have_names()
    {
        Reads(Photo);
        var said = Announcements();
        var page = Open();

        await Pick(page);

        Assert.Equal(
            [
                "GPS-Ort: 52.51630, 13.37770",
                "Aufnahmedatum: 14.08.2026, 18:42 (UTC+02:00)",
                "Kamera: Apple iPhone 17",
                "Objektiv: iPhone 17 back camera",
                "Belichtung: 1/120 s, f/1,8, ISO 64, 24 mm",
                "Software: 27.1",
                "Urheber: Anna",
                "Beschreibung: Am Tor",
            ],
            Rows(page));
        Assert.Contains("tor.HEIC", page.Markup);
        Assert.Contains("HEIC, 4032 × 3024, 4,1 MB", page.Markup);
        Assert.Equal("api/bilder/metadata", Assert.Single(_script.Invocations["read"]).Arguments[0]);
        Assert.Equal(["Metadaten gelesen"], said);
        // Der Ort geht niemanden etwas an, auch keinen Kartendienst.
        Assert.Empty(page.FindAll("a"));
    }

    [Fact]
    public async Task Location_can_be_copied()
    {
        Reads(Photo with { Latitude = -33.8568, Longitude = -70.5 });
        var copy = JSInterop.SetupVoid("toolbox.copy", _ => true);
        var page = Open();
        await Pick(page);
        Assert.Equal("GPS-Ort: -33.85680, -70.50000", Rows(page)[0]);

        Button(page, "Kopieren").Click();

        var source = ((DotNetObjectReference<ClipboardSource>)copy.Invocations.Single().Arguments[0]!).Value;
        Assert.Equal("-33.85680, -70.50000", await source.ReadAsync());
        copy.SetVoidResult();
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Kopiert")));
    }

    [Fact]
    public async Task Everything_else_can_be_opened()
    {
        Reads(Photo);
        var page = Open();

        await Pick(page);

        Assert.False(page.Find("details").HasAttribute("open"));
        Assert.Equal("Alles Übrige (2)", page.Find("details summary").TextContent);
        Assert.Equal(["SubsecTimeOriginal", "MakerNote"], page.FindAll("details dt").Select(name => name.TextContent));
        Assert.Equal(["123", "1.234 Byte"], page.FindAll("details dd").Select(value => value.TextContent));
    }

    [Fact]
    public async Task Empty_fields_are_left_out()
    {
        Reads(Nothing with { Taken = "2026-08-14T18:42:00" });
        var page = Open();

        await Pick(page);

        Assert.Equal(["Aufnahmedatum: 14.08.2026, 18:42"], Rows(page));
        Assert.Empty(page.FindAll("details"));
        Assert.DoesNotContain("keine Metadaten", page.Markup);
    }

    [Fact]
    public async Task Only_other_values_are_metadata_too()
    {
        Reads(Nothing with { Other = [new("photoshop:City", "Berlin")] });
        var page = Open();

        await Pick(page);

        Assert.DoesNotContain("keine Metadaten", page.Markup);
        Assert.Equal("Alles Übrige (1)", page.Find("details summary").TextContent);
        Assert.True(HasButton(page, "Ohne Metadaten herunterladen"));
    }

    [Fact]
    public async Task Picture_without_metadata_says_so()
    {
        Reads(Nothing);
        var said = Announcements();
        var page = Open();
        Assert.DoesNotContain("keine Metadaten", page.Markup);

        await Pick(page);

        Assert.Contains("Dieses Bild enthält keine Metadaten.", page.Markup);
        Assert.Equal(["Dieses Bild enthält keine Metadaten"], said);
        Assert.False(HasButton(page, "Ohne Metadaten herunterladen"));
    }

    [Theory]
    [InlineData(400, "Die Datei ist beschädigt oder unvollständig.", "Die Datei ist beschädigt oder unvollständig.", false)]
    [InlineData(403, null, "Dafür fehlt die Berechtigung.", false)]
    [InlineData(413, null, "Der Reverse Proxy lässt so große Dateien nicht durch (client_max_body_size).", false)]
    [InlineData(0, null, "Die Toolbox ist gerade nicht erreichbar. „Erneut lesen“ versucht es noch einmal.", true)]
    [InlineData(503, "Die Toolbox ist gerade beschäftigt.", "Die Toolbox ist gerade beschäftigt.", true)]
    [InlineData(401, null, "Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und klicke dann hier wieder auf „Erneut lesen“.", true)]
    public async Task Errors_keep_the_choice(int status, string? detail, string expected, bool again)
    {
        Reads(null, status, detail);
        var page = Open();

        await Pick(page);

        Assert.Equal(expected, Error(page));
        Assert.Contains("tor.HEIC", page.Markup);
        Assert.Equal(again, HasButton(page, "Erneut lesen"));
        Assert.DoesNotContain("keine Metadaten", page.Markup);
    }

    [Fact]
    public async Task Second_try_can_work()
    {
        Reads(null, 0);
        var page = Open();
        await Pick(page);
        Reads(Photo);

        await Button(page, "Erneut lesen").ClickAsync(new());

        Assert.Empty(page.FindAll("[role=alert]"));
        Assert.Equal(8, Rows(page).Length);
    }

    [Fact]
    public async Task Too_large_files_are_not_sent()
    {
        var page = Open();

        await Pick(page, size: 30_000_001);

        Assert.Equal("Zu groß: 30,0 MB, erlaubt sind 30 MB je Bild.", Error(page));
        Assert.Empty(_script.Invocations["read"]);
        Assert.False(HasButton(page, "Erneut lesen"));
    }

    [Fact]
    public async Task Of_several_files_only_the_first_counts()
    {
        Reads(Photo);
        var said = Announcements();
        var page = Open();

        await Pick(page, count: 3);

        Assert.Equal(["Metadaten gelesen. Hier geht nur ein Bild auf einmal, gezeigt wird das erste."], said);
        Assert.Contains("Hier geht nur ein Bild auf einmal, gezeigt wird das erste.", page.Markup);
        Assert.Equal(8, Rows(page).Length);
    }

    /// <summary>Sonst stünde der Ort des einen Bildes unter dem Namen des anderen.</summary>
    [Fact]
    public async Task Late_answer_for_the_old_picture_is_ignored()
    {
        var old = _script.Setup<MetadataResult>("read", _ => true);
        var page = Open();
        var first = Pick(page, "alt.jpg");
        page.WaitForAssertion(() => Assert.Contains("Wird gelesen", page.Markup));
        Reads(Nothing with { Camera = "Neu" });

        await Pick(page, "neu.jpg");
        old.SetResult(new MetadataResult(200, null, Photo));
        await first;

        Assert.Equal(["Kamera: Neu"], Rows(page));
        Assert.Contains("neu.jpg", page.Markup);
        Assert.DoesNotContain("alt.jpg", page.Markup);
    }

    [Fact]
    public async Task New_picture_replaces_the_old_one_at_once()
    {
        Reads(Photo);
        var page = Open();
        await Pick(page);
        var late = _script.Setup<MetadataResult>("read", _ => true);

        var next = Pick(page, "neu.jpg");

        page.WaitForAssertion(() => Assert.Contains("neu.jpg", page.Markup));
        Assert.Empty(Rows(page));
        late.SetResult(new MetadataResult(200, null, Nothing));
        await next;
    }

    [Theory]
    [InlineData("tor.HEIC", "jpeg", "tor.jpg")]
    [InlineData("a.b.PNG", "png", "a.b.png")]
    [InlineData("a.webp", "webp", "a.webp")]
    public async Task Picture_can_be_saved_without_metadata(string name, string format, string expected)
    {
        Reads(Photo);
        Strips(format);
        var page = Open();
        await Pick(page, name);
        Assert.Contains("Das Bild wird dabei neu gespeichert.", page.Markup);
        var said = Announcements();

        await Button(page, "Ohne Metadaten herunterladen").ClickAsync(new());

        Assert.Equal(
            "api/bilder/convert?to=keep&stripMetadata=true", Assert.Single(_script.Invocations["strip"]).Arguments[0]);
        Assert.Equal(expected, Assert.Single(_script.Invocations["save"]).Arguments[0]);
        Assert.Equal(["Heruntergeladen"], said);
        Assert.Empty(page.FindAll("[role=alert]"));
        Assert.Equal(8, Rows(page).Length);
    }

    [Fact]
    public async Task Animation_warns_about_the_lost_pictures()
    {
        Reads(Photo with { OnlyFirstStays = true });
        var page = Open();

        await Pick(page);

        Assert.Equal(
            "Das Bild wird dabei neu gespeichert. Die Datei enthält mehrere Bilder, nur das erste bleibt.",
            page.Find($"#{Button(page, "Ohne Metadaten herunterladen").GetAttribute("aria-describedby")}").TextContent);
    }

    [Theory]
    [InlineData(400, "Das Bild braucht zu viel Speicher.", "Das Bild braucht zu viel Speicher.")]
    [InlineData(0, null, "Die Toolbox ist gerade nicht erreichbar. „Ohne Metadaten herunterladen“ versucht es noch einmal.")]
    public async Task Failed_download_keeps_everything(int status, string? detail, string expected)
    {
        Reads(Photo);
        Strips(null, status, detail);
        var page = Open();
        await Pick(page);

        await Button(page, "Ohne Metadaten herunterladen").ClickAsync(new());

        Assert.Equal(expected, Error(page));
        Assert.Equal(8, Rows(page).Length);
        Assert.Empty(_script.Invocations["save"]);
        Assert.Equal("false", Button(page, "Ohne Metadaten herunterladen").GetAttribute("aria-disabled"));
    }

    [Fact]
    public async Task Late_download_of_the_old_picture_is_not_saved()
    {
        Reads(Photo);
        var strip = _script.Setup<ConvertResult>("strip", _ => true);
        var page = Open();
        await Pick(page, "alt.jpg");
        var click = Button(page, "Ohne Metadaten herunterladen").ClickAsync(new());
        // Gesperrt verlöre der Knopf den Fokus, und die Tastatur finge wieder oben an.
        Assert.Equal("true", Button(page, "Wird gespeichert …").GetAttribute("aria-disabled"));
        Assert.False(Button(page, "Wird gespeichert …").HasAttribute("disabled"));
        Button(page, "Wird gespeichert …").Click();
        Assert.Single(_script.Invocations["strip"]);

        await Pick(page, "neu.jpg");
        strip.SetResult(new ConvertResult(200, 1, null, "jpeg"));
        await click;

        Assert.Empty(_script.Invocations["save"]);
        Assert.Equal("false", Button(page, "Ohne Metadaten herunterladen").GetAttribute("aria-disabled"));
    }

    [Fact]
    public async Task Picture_is_gone_after_leaving_the_page()
    {
        Reads(Photo);
        var page = Open();
        await Pick(page);

        await DisposeComponentsAsync();

        Assert.Single(_script.Invocations["detach"]);
        Assert.Empty(Rows(Open()));
    }

    [Fact]
    public void Inactive_module_is_explained()
    {
        Api.OtherModules.Clear();

        var page = Render<ImageMetadata>();

        page.WaitForAssertion(() => Assert.Contains("Das Modul „bilder“ ist nicht verfügbar.", page.Markup));
    }
}
