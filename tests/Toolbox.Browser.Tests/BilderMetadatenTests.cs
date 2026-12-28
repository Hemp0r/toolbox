using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

public sealed class BilderMetadatenTests(Browsers browsers) : BilderTest(browsers)
{
    private const string Download = "Ohne Metadaten herunterladen";
    private const string OnlyFirst = "Hier geht nur ein Bild auf einmal, gezeigt wird das erste.";
    private const string Resaved = "Das Bild wird dabei neu gespeichert.";
    private const string None = "Dieses Bild enthält keine Metadaten";

    /// <summary>So antwortet das Modul. Was null ist, fehlt im Bild.</summary>
    private sealed record Metadata(
        string Format, int Width, int Height, string? Taken = null, string? Camera = null, string? Lens = null, string? Exposure = null,
        double? Latitude = null, double? Longitude = null, string? Software = null, string? Artist = null, string? Description = null,
        Entry[]? Other = null, bool OnlyFirstStays = false);

    private sealed record Entry(string Name, string Value);

    private static readonly Metadata Nothing = new("PNG", 800, 600);

    private static readonly Metadata Full = new(
        "HEIC", 4032, 3024, "2026-08-14T18:42:00+02:00", "Apple iPhone 17", "iPhone 17 back camera", "1/120 s, f/1,8, ISO 64, 24 mm",
        52.5163, 13.3777, "27.1", "Anna", "Am Tor", [new("SubsecTimeOriginal", "123"), new("MakerNote", "1.234 Byte")]);

    private static Answer Found(Metadata metadata, Task? gate = null)
        => new(Body: JsonSerializer.SerializeToUtf8Bytes(metadata, JsonSerializerOptions.Web), Gate: gate);

    private async Task<IFrame> OpenAsync(string browser, params Answer[] answers)
    {
        var frame = await OpenPicturesAsync(browser, MetadataPath);
        await AnswerAsync(answers);
        return frame;
    }

    /// <summary>Die Seite mit einem gelesenen Bild.</summary>
    private async Task<IFrame> OpenWithPictureAsync(string browser, Metadata metadata, string name = "tor.HEIC", params Answer[] next)
    {
        var frame = await OpenAsync(browser, [Found(metadata), .. next]);
        await PickAsync(frame, name);
        await frame.GetByText($"{metadata.Format}, {metadata.Width} × {metadata.Height}").WaitForAsync();
        return frame;
    }

    private static ILocator Empty(IFrame frame) => frame.GetByText(None).Filter(new() { Visible = true });

    [Theory, InBoth]
    public async Task Location_comes_first_and_the_known_fields_have_names(string browser)
    {
        var frame = await OpenAsync(browser, Found(Full));
        await ListenAsync(frame.Page);

        await PickAsync(frame, "tor.HEIC");

        await RowsAreAsync(frame,
            "GPS-Ort: 52.51630, 13.37770",
            "Aufnahmedatum: 14.08.2026, 18:42 (UTC+02:00)",
            "Kamera: Apple iPhone 17",
            "Objektiv: iPhone 17 back camera",
            "Belichtung: 1/120 s, f/1,8, ISO 64, 24 mm",
            "Software: 27.1",
            "Urheber: Anna",
            "Beschreibung: Am Tor");
        Assert.Equal("tor.HEICHEIC, 4032 × 3024, 4,1 MB", await frame.Locator("#metadata .kopf").TextContentAsync());
        Assert.Equal(["metadata"], Asked);
        await EventuallyEqualAsync(["Metadaten gelesen"], async () => [.. (await HeardAsync(frame.Page)).TakeLast(1)]);
        // Der Ort geht niemanden etwas an, auch keinen Kartendienst.
        Assert.Equal(0, await frame.Locator("a").CountAsync());
    }

    /// <summary>Mit dem echten Modul und einem Bild, in dem ein Ort steht. Die bereinigte Datei enthält ihn nicht mehr.</summary>
    [Theory, InBoth]
    public async Task Real_picture_loses_its_location(string browser)
    {
        var frame = await OpenPicturesAsync(browser, MetadataPath);
        await PickAsync(frame, ("ort.heic", Photo("ort.heic")));
        await Shown(frame, "#location").WaitForAsync();

        var (name, bytes) = await SaveAsync(frame, () => Button(frame, Download).ClickAsync());
        Assert.Equal("ort.jpg", name);
        await PickAsync(frame, (name, bytes));
        await frame.GetByText(new Regex("^JPEG, \\d")).WaitForAsync();

        Assert.Equal(0, await Shown(frame, "#location").CountAsync());
        Assert.DoesNotContain("ort", await KeptAsync(frame));
    }

    [Theory, InBoth]
    public async Task Location_can_be_copied(string browser)
    {
        var frame = await OpenWithPictureAsync(browser, Full with { Latitude = -33.8568, Longitude = -70.5 });
        Assert.Equal("GPS-Ort: -33.85680, -70.50000", (await RowsAsync(frame))[0]);
        await frame.EvaluateAsync("""
            () => { navigator.clipboard.write = async ([item]) => { window.copied = await (await item.getType('text/plain')).text(); }; }
            """);

        await Button(frame, "Kopieren").ClickAsync();

        await Button(frame, "Kopiert").WaitForAsync();
        Assert.Equal("-33.85680, -70.50000", await frame.EvaluateAsync<string>("window.copied"));
    }

    [Theory, InBoth]
    public async Task Everything_else_can_be_opened(string browser)
    {
        var frame = await OpenWithPictureAsync(browser, Full);
        Assert.False(await frame.Locator("details").EvaluateAsync<bool>("details => details.open"));
        Assert.False(await frame.GetByText("SubsecTimeOriginal").IsVisibleAsync());

        await frame.GetByText("Alles Übrige (2)").ClickAsync();

        Assert.True(await frame.GetByText("SubsecTimeOriginal").IsVisibleAsync());
        Assert.Equal(["SubsecTimeOriginal", "MakerNote"], await frame.Locator("details dt").AllTextContentsAsync());
        Assert.Equal(["123", "1.234 Byte"], await frame.Locator("details dd").AllTextContentsAsync());
    }

    [Theory, InBoth]
    public async Task Empty_fields_are_left_out(string browser)
    {
        var frame = await OpenWithPictureAsync(browser, Nothing with { Taken = "2026-08-14T18:42:00" });

        await RowsAreAsync(frame, "Aufnahmedatum: 14.08.2026, 18:42");
        Assert.Equal(0, await frame.Locator("details").CountAsync());
        Assert.Equal(0, await Empty(frame).CountAsync());
    }

    /// <summary>In London steht der Tag vor dem Monat, in New York danach.</summary>
    [Theory]
    [InlineData("en-GB", "Date taken: 14 Aug 2026, 18:42 (UTC+02:00)")]
    [InlineData("en-US", "Date taken: Aug 14, 2026, 6:42 PM (UTC+02:00)")]
    public async Task Date_is_written_as_the_user_does(string language, string expected)
    {
        Language = language;
        var frame = await OpenWithPictureAsync(Browsers.Chromium, Nothing with { Taken = "2026-08-14T18:42:00+02:00" });

        // Je nach Browser steht vor "PM" ein schmales Leerzeichen.
        Assert.Equal(expected, (await RowsAsync(frame)).Single().Replace('\u202F', ' '));
    }

    [Theory, InBoth]
    public async Task Only_other_values_are_metadata_too(string browser)
    {
        var frame = await OpenWithPictureAsync(browser, Nothing with { Other = [new("photoshop:City", "Berlin")] });

        await frame.GetByText("Alles Übrige (1)").WaitForAsync();
        Assert.Equal(0, await Empty(frame).CountAsync());
        Assert.True(await HasAsync(frame, Download));
    }

    [Theory, InBoth]
    public async Task Picture_without_metadata_says_so(string browser)
    {
        var frame = await OpenAsync(browser, Found(Nothing));
        await ListenAsync(frame.Page);
        Assert.Equal(0, await Empty(frame).CountAsync());

        await PickAsync(frame, "leer.png");

        await Empty(frame).WaitForAsync();
        Assert.Equal($"{None}.", await Empty(frame).TextContentAsync());
        await EventuallyEqualAsync([None], async () => [.. (await HeardAsync(frame.Page)).TakeLast(1)]);
        Assert.False(await HasAsync(frame, Download));
    }

    [Theory]
    [InlineData(Browsers.Chromium, 400, "Die Datei ist beschädigt oder unvollständig.", "Die Datei ist beschädigt oder unvollständig.", false)]
    [InlineData(Browsers.WebKit, 400, "Die Datei ist beschädigt oder unvollständig.", "Die Datei ist beschädigt oder unvollständig.", false)]
    [InlineData(Browsers.Chromium, 403, null, "Dafür fehlt die Berechtigung.", false)]
    [InlineData(Browsers.Chromium, 413, null, "Der Reverse Proxy lässt so große Dateien nicht durch (client_max_body_size).", false)]
    [InlineData(Browsers.Chromium, 0, null, "Die Toolbox ist gerade nicht erreichbar. „Erneut lesen“ versucht es noch einmal.", true)]
    [InlineData(Browsers.WebKit, 0, null, "Die Toolbox ist gerade nicht erreichbar. „Erneut lesen“ versucht es noch einmal.", true)]
    [InlineData(Browsers.Chromium, 503, "Die Toolbox ist gerade beschäftigt.", "Die Toolbox ist gerade beschäftigt.", true)]
    public async Task Errors_keep_the_choice(string browser, int status, string? detail, string expected, bool again)
    {
        var frame = await OpenAsync(browser, new Answer(status, detail));

        await PickAsync(frame, "tor.HEIC");

        await ErrorIsAsync(frame, expected);
        Assert.Equal("tor.HEIC4,1 MB", await frame.Locator("#metadata .kopf").TextContentAsync());
        Assert.Equal(again, await HasAsync(frame, "Erneut lesen"));
        Assert.Equal(0, await Empty(frame).CountAsync());
        Assert.False(await HasAsync(frame, Download));
    }

    [Theory, InBoth]
    public async Task Ended_session_can_read_again(string browser)
    {
        var frame = await OpenPicturesAsync(browser, MetadataPath);
        await EndSessionButStayAsync(frame);

        await PickAsync(frame, ("ort.heic", Photo("ort.heic")));

        await ErrorIsAsync(frame, "Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und klicke dann hier wieder auf „Erneut lesen“.");
        await SignInAsync("anna");
        await Button(frame, "Erneut lesen").ClickAsync();
        await Shown(frame, "#location").WaitForAsync();
    }

    /// <summary>Verschoben oder gelöscht, sähe es ohne eigenen Text aus, als wäre die Toolbox nicht erreichbar.</summary>
    [Theory, InBoth]
    public async Task File_that_is_gone_is_explained(string browser)
    {
        var frame = await OpenPicturesAsync(browser, MetadataPath);
        await frame.EvaluateAsync("""
            () => { File.prototype.slice = () => ({ arrayBuffer: () => Promise.reject(new DOMException('weg', 'NotFoundError')) }); }
            """);

        await PickAsync(frame, "a.heic");

        await ErrorIsAsync(frame, "Der Browser kann diese Datei nicht mehr lesen. Wähl sie noch einmal aus.");
        Assert.DoesNotContain(Requests, request => request.StartsWith("POST /api/bilder/", StringComparison.Ordinal));
    }

    [Theory, InBoth]
    public async Task Second_try_can_work(string browser)
    {
        var frame = await OpenAsync(browser, Answer.None, Found(Full));
        await PickAsync(frame, "tor.HEIC");
        await Button(frame, "Erneut lesen").FocusAsync();

        await frame.Page.Keyboard.PressAsync("Enter");

        await Button(frame, Download).WaitForAsync();
        Assert.Equal(0, await Error(frame).CountAsync());
        Assert.Equal(8, (await RowsAsync(frame)).Length);
        // Der Knopf ist weg; sonst finge die Tastatur wieder ganz oben an.
        Assert.Equal("SECTION", await frame.EvaluateAsync<string>("document.activeElement.tagName"));
    }

    [Theory, InBoth]
    public async Task Too_large_files_are_not_sent(string browser)
    {
        var frame = await OpenAsync(browser);

        await PickAsync(frame, ("riesig.jpg", new byte[30_000_001]));

        await ErrorIsAsync(frame, "Zu groß: 30,0 MB, erlaubt sind 30 MB je Bild.");
        Assert.Empty(Asked);
        Assert.False(await HasAsync(frame, "Erneut lesen"));
    }

    [Theory, InBoth]
    public async Task Of_several_files_only_the_first_counts(string browser)
    {
        var frame = await OpenAsync(browser, Found(Full));
        await ListenAsync(frame.Page);

        await DropAsync(frame, "eins.jpg", "zwei.jpg", "drei.jpg");

        await Button(frame, Download).WaitForAsync();
        Assert.True(await Shown(frame, $"p:text-is('{OnlyFirst}')").IsVisibleAsync());
        Assert.StartsWith("eins.jpg", await frame.Locator("#metadata .kopf").TextContentAsync(), StringComparison.Ordinal);
        await EventuallyEqualAsync([$"Metadaten gelesen. {OnlyFirst}"], async () => [.. (await HeardAsync(frame.Page)).TakeLast(1)]);
        Assert.Single(Asked);
    }

    /// <summary>Sonst stünde der Ort des einen Bildes unter dem Namen des anderen.</summary>
    [Theory, InBoth]
    public async Task Late_answer_for_the_old_picture_is_ignored(string browser)
    {
        var late = new TaskCompletionSource();
        var next = new TaskCompletionSource();
        var frame = await OpenAsync(browser, Found(Full, late.Task), Found(Nothing with { Camera = "Neu" }, next.Task));
        await PickAsync(frame, "alt.jpg");
        await frame.GetByText("Liest …").WaitForAsync();
        await AskedAsync(1);

        await PickAsync(frame, "neu.jpg");
        await AskedAsync(2);
        await Task.Delay(300, Ct);
        // Das Ende des alten räumt nicht auf, was schon zum neuen gehört.
        Assert.True(await frame.GetByText("Liest …").IsVisibleAsync());
        Assert.True(await HasAsync(frame, "Abbrechen"));
        next.SetResult();
        late.SetResult();

        await RowsAreAsync(frame, "Kamera: Neu");
        await Task.Delay(300, Ct);
        await RowsAreAsync(frame, "Kamera: Neu");
        var text = await frame.Locator("#metadata").TextContentAsync();
        Assert.Contains("neu.jpg", text);
        Assert.DoesNotContain("alt.jpg", text);
    }

    [Theory, InBoth]
    public async Task New_picture_replaces_the_old_one_at_once(string browser)
    {
        var late = new TaskCompletionSource();
        var frame = await OpenWithPictureAsync(browser, Full, next: Found(Nothing, late.Task));

        await PickAsync(frame, "neu.jpg");

        await frame.GetByText("Liest …").WaitForAsync();
        Assert.Equal("neu.jpg4,1 MB", await frame.Locator("#metadata .kopf").TextContentAsync());
        Assert.Empty(await RowsAsync(frame));
        Assert.False(await HasAsync(frame, Download));
        late.SetResult();
        await Empty(frame).WaitForAsync();
    }

    [Theory]
    [InlineData(Browsers.Chromium, "tor.HEIC", "jpeg", "tor.jpg")]
    [InlineData(Browsers.WebKit, "tor.HEIC", "jpeg", "tor.jpg")]
    [InlineData(Browsers.Chromium, "a.b.PNG", "png", "a.b.png")]
    [InlineData(Browsers.Chromium, "a.webp", "webp", "a.webp")]
    public async Task Picture_can_be_saved_without_metadata(string browser, string name, string format, string expected)
    {
        var picture = format switch { "png" => Png(), "webp" => WebP(), _ => Jpeg() };
        var frame = await OpenAsync(browser, Found(Full), new Answer(Body: Jpeg()));
        await PickAsync(frame, (name, format == "jpeg" ? new byte[1000] : picture));
        await Button(frame, Download).WaitForAsync();
        Assert.Equal(Resaved, await frame.Locator("#saved").TextContentAsync());
        await ListenAsync(frame.Page);

        var (saved, _) = await SaveAsync(frame, () => Button(frame, Download).ClickAsync());

        Assert.Equal(expected, saved);
        Assert.Equal(["metadata", $"convert?to={format}&stripMetadata=true"], Asked);
        await EventuallyEqualAsync(["Heruntergeladen"], async () => [.. (await HeardAsync(frame.Page)).TakeLast(1)]);
        Assert.Equal(0, await Error(frame).CountAsync());
        Assert.Equal(8, (await RowsAsync(frame)).Length);
    }

    [Theory, InBoth]
    public async Task Animation_warns_about_the_lost_pictures(string browser)
    {
        var frame = await OpenWithPictureAsync(browser, Full with { OnlyFirstStays = true });

        var note = await Button(frame, Download).GetAttributeAsync("aria-describedby");
        Assert.Equal($"{Resaved} Die Datei enthält mehrere Bilder, nur das erste bleibt.", await frame.Locator($"#{note}").TextContentAsync());
    }

    [Theory]
    [InlineData(Browsers.Chromium, 400, "Das Bild braucht zu viel Speicher.", "Das Bild braucht zu viel Speicher.")]
    [InlineData(Browsers.WebKit, 400, "Das Bild braucht zu viel Speicher.", "Das Bild braucht zu viel Speicher.")]
    [InlineData(Browsers.Chromium, 0, null, "Die Toolbox ist gerade nicht erreichbar. „Ohne Metadaten herunterladen“ versucht es noch einmal.")]
    public async Task Failed_download_keeps_everything(string browser, int status, string? detail, string expected)
    {
        var frame = await OpenWithPictureAsync(browser, Full, next: new Answer(status, detail));
        var downloads = Downloads(frame.Page);

        await Button(frame, Download).ClickAsync();

        await ErrorIsAsync(frame, expected);
        Assert.Equal(8, (await RowsAsync(frame)).Length);
        Assert.Empty(downloads);
        Assert.Equal("false", await Button(frame, Download).GetAttributeAsync("aria-disabled"));
        Assert.False(await HasAsync(frame, "Erneut lesen"));
    }

    [Theory, InBoth]
    public async Task Late_download_of_the_old_picture_is_not_saved(string browser)
    {
        var late = new TaskCompletionSource();
        var frame = await OpenWithPictureAsync(browser, Full, "alt.jpg", new Answer(Body: Jpeg(), Gate: late.Task), Found(Full));
        var downloads = Downloads(frame.Page);
        // Mit der Tastatur: Safari gibt einem angeklickten Knopf keinen Fokus.
        await Button(frame, Download).PressAsync("Enter");
        // Gesperrt verlöre der Knopf den Fokus, und die Tastatur finge wieder oben an.
        Assert.Equal("true", await Button(frame, "Wird gespeichert …").GetAttributeAsync("aria-disabled"));
        Assert.Equal("Wird gespeichert …", await FocusedAsync(frame));
        await Button(frame, "Wird gespeichert …").ClickAsync(new() { Force = true });
        await AskedAsync(2);

        await PickAsync(frame, "neu.jpg");
        late.SetResult();
        await Button(frame, Download).WaitForAsync();
        await Task.Delay(300, Ct);

        Assert.Empty(downloads);
        Assert.Equal(3, Asked.Length);
        Assert.Equal("false", await Button(frame, Download).GetAttributeAsync("aria-disabled"));
    }

    [Theory, InBoth]
    public async Task Waiting_is_visible_and_ends_by_itself(string browser)
    {
        var frame = await OpenAsync(browser, new Answer(503, "Die Toolbox ist gerade beschäftigt.", RetryAfter: 1), Found(Full));

        await PickAsync(frame, "tor.HEIC");

        await frame.GetByText(Waits).WaitForAsync();
        await Button(frame, Download).WaitForAsync();
        Assert.Equal(0, await frame.GetByText(Waits).CountAsync());
        Assert.Equal(["metadata", "metadata"], Asked);
    }

    [Theory, InBoth]
    public async Task Picture_is_gone_after_leaving_the_page(string browser)
    {
        var frame = await OpenWithPictureAsync(browser, Full);

        await Button(frame, "Größe").ClickAsync();
        await frame.Locator("#resize").WaitForAsync();

        Assert.DoesNotContain("52.51630", await frame.EvaluateAsync<string>("document.documentElement.outerHTML"));
        Assert.DoesNotContain("tor.HEIC", await frame.EvaluateAsync<string>("document.documentElement.outerHTML"));
        await Button(frame, "Metadaten").ClickAsync();
        await frame.Locator("#metadata").WaitForAsync();
        Assert.Empty(await RowsAsync(frame));
        Assert.False(await HasAsync(frame, Download));
    }

    [Theory]
    [InlineData(Browsers.Chromium, "de-DE")]
    [InlineData(Browsers.WebKit, "en-US")]
    public async Task Everything_fits_at_390(string browser, string language)
    {
        Language = language;
        var frame = await OpenPicturesAsync(browser, MetadataPath, 390);
        var word = new string('w', 200);
        await AnswerAsync(Found(Full with { Description = word, Other = [new(word, word)] }));

        await PickAsync(frame, word + ".heic");
        await frame.Locator("summary").ClickAsync();

        Assert.True(await frame.EvaluateAsync<bool>("document.documentElement.scrollWidth <= document.documentElement.clientWidth"));
    }
}
