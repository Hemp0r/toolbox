using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Toolbox.Host.Modules;

namespace Toolbox.Browser.Tests;

/// <summary>Die Unterseite "Konvertieren" und alles, was sie mit "Größe" teilt.</summary>
public sealed class BilderUmwandelnTests(Browsers browsers) : BilderTest(browsers)
{
    private const string Query = "convert?to=jpeg&stripMetadata=false";

    private static async Task StartAsync(IFrame frame)
    {
        await Button(frame, "Start").ClickAsync();
        await FinishedAsync(frame);
    }

    private static Task FinishedAsync(IFrame frame) => Button(frame, "Abbrechen").WaitForAsync(new() { State = WaitForSelectorState.Hidden });

    [Theory, InBoth]
    public async Task One_click_converts_all_in_order_and_a_bad_file_stops_nothing(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await AnswerAsync(new(Body: Jpeg()), new(400, "Die Datei ist beschädigt oder unvollständig."), new(Body: Jpeg()));
        await ListenAsync(frame.Page);
        await PickAsync(frame, "a.heic", "b.heic", "c.heic");
        Assert.Equal("3 Bilder ausgewählt", await Shown(frame, ".stand").TextContentAsync());

        await StartAsync(frame);

        await RowsAreAsync(frame,
            "a.heic: 4,1 MB → JPEG, 3,2 MB",
            "b.heic: Die Datei ist beschädigt oder unvollständig.",
            "c.heic: 4,1 MB → JPEG, 3,2 MB");
        Assert.Equal([Query, Query, Query], Asked);
        await EventuallyEqualAsync(["2 von 3 fertig, 1 nicht konvertiert"], async () => (await HeardAsync(frame.Page))[^1..]);
        Assert.Equal("2 von 3 fertig, 1 nicht konvertiert", await Shown(frame, ".stand").TextContentAsync());
        // Ein neuer Versuch hülfe nicht.
        Assert.False(await HasAsync(frame, "Start"));
    }

    [Theory, InBoth]
    public async Task Format_and_metadata_can_be_chosen(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await AnswerAsync(new Answer(Body: Png()));
        await PickAsync(frame, "a.heic");
        Assert.False(await Field(frame, "Metadaten entfernen?").IsCheckedAsync());

        await Field(frame, "PNG").CheckAsync();
        await Field(frame, "Metadaten entfernen?").CheckAsync();
        await StartAsync(frame);

        Assert.Equal(["convert?to=png&stripMetadata=true"], Asked);
    }

    [Theory, InBoth]
    public async Task Changing_the_format_keeps_the_choice_and_forgets_the_results(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await AnswerAsync(new(Body: Jpeg()), new(Body: WebP()));
        await PickAsync(frame, "a.heic");
        await StartAsync(frame);
        Assert.True(await HasAsync(frame, "Herunterladen"));

        await Field(frame, "WebP").CheckAsync();

        await RowsAreAsync(frame, "a.heic: 4,1 MB");
        Assert.False(await HasAsync(frame, "Herunterladen"));
        await StartAsync(frame);
        await RowsAreAsync(frame, "a.heic: 4,1 MB → WebP, 3,2 MB");
    }

    /// <summary>Mit dem echten Modul: ein HEIC hinein, ein JPEG heraus.</summary>
    [Theory, InBoth]
    public async Task Results_can_be_downloaded_one_by_one(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await PickAsync(frame, ("Mein Bild.v2.HEIC", Photo("ort.heic")));
        await StartAsync(frame);

        var (name, bytes) = await SaveAsync(frame, () => Button(frame, "Herunterladen").ClickAsync());

        Assert.Equal(SavedAs(browser, "Mein Bild.v2.jpg"), SavedAs(browser, name));
        Assert.Equal([0xFF, 0xD8, 0xFF], bytes[..3]);
        Assert.Equal([0xFF, 0xD9], bytes[^2..]);
    }

    /// <summary>Den vollen Namen nähme die Toolbox nicht an, und das Bild käme nie an.</summary>
    [Theory, InBoth]
    public async Task Very_long_names_are_cut_before_the_ending(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await AnswerAsync(new Answer(Body: Jpeg()));
        await PickAsync(frame, new string('x', 240) + ".heic");
        await StartAsync(frame);

        var (name, _) = await SaveAsync(frame, () => Button(frame, "Herunterladen").ClickAsync());

        Assert.Equal(new string('x', 196) + ".jpg", name);
    }

    [Theory, InBoth]
    public async Task Zip_contains_only_results_and_no_name_twice(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await AnswerAsync(new(Body: Jpeg(1)), new(Body: Jpeg(2)), new(400, "Kaputt."), new(Body: Jpeg(4)));
        await PickAsync(frame, "Größe.heic", "größe.png", "kaputt.heic", "Größe.tiff");
        await StartAsync(frame);

        var (name, bytes) = await SaveAsync(frame, () => Button(frame, "Alle als ZIP herunterladen").ClickAsync());

        Assert.Equal("bilder.zip", name);
        // Öffnen prüft auch die Prüfsummen.
        await using var zip = await ZipArchive.CreateAsync(new MemoryStream(bytes), ZipArchiveMode.Read, false, null, Ct);
        Assert.Equal(["Größe.jpg", "größe (2).jpg", "Größe (3).jpg"], zip.Entries.Select(entry => entry.FullName));
        byte[][] expected = [Jpeg(1), Jpeg(2), Jpeg(4)];
        foreach (var (index, entry) in zip.Entries.Index())
        {
            await using var stream = await entry.OpenAsync(Ct);
            using var content = new MemoryStream();
            await stream.CopyToAsync(content, Ct);
            Assert.Equal(expected[index], content.ToArray());
        }

        // Ein doppelter Klick speichert trotzdem nur eine Datei.
        var names = Downloads(frame.Page);
        await Button(frame, "Alle als ZIP herunterladen").EvaluateAsync("button => { button.click(); button.click(); }");
        await EventuallyAsync(() => names.Count > 0, "Beim zweiten Mal kam kein ZIP.");
        await Task.Delay(500, Ct);
        Assert.Single(names);
    }

    [Theory, InBoth]
    public async Task Too_much_for_a_zip_is_explained(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await AnswerAsync(new(Body: Jpeg()), new(Body: Jpeg()));
        await PickAsync(frame, "a.heic", "b.heic");
        await StartAsync(frame);
        await frame.EvaluateAsync("() => { Object.defineProperty(Blob.prototype, 'size', { get: () => 2_200_000_000 }); }");

        await Button(frame, "Alle als ZIP herunterladen").ClickAsync();

        await ErrorIsAsync(frame, "Zusammen sind die Bilder zu groß für ein ZIP. Lade sie einzeln herunter.");
        Assert.Equal(2, await Button(frame, "Herunterladen").CountAsync());
    }

    [Theory, InBoth]
    public async Task Refused_saving_is_explained_and_can_be_tried_again(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await AnswerAsync(new Answer(Body: Jpeg()));
        await PickAsync(frame, "a.heic");
        await StartAsync(frame);
        await frame.Page.EvaluateAsync("() => { window.old = URL.createObjectURL; URL.createObjectURL = () => { throw new Error('nein'); }; }");

        await Button(frame, "Herunterladen").ClickAsync();
        await ErrorIsAsync(frame, "Der Browser hat das nicht erlaubt.");
        await Button(frame, "Alle als ZIP herunterladen").ClickAsync();
        await ErrorIsAsync(frame, "Das ZIP ließ sich nicht erstellen. Lade die Bilder einzeln herunter.");

        await frame.Page.EvaluateAsync("() => { URL.createObjectURL = window.old; }");
        Assert.Equal("a.jpg", (await SaveAsync(frame, () => Button(frame, "Herunterladen").ClickAsync())).Name);
    }

    [Theory, InBoth]
    public async Task Too_large_file_is_never_sent(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await AnswerAsync(new Answer(Body: Jpeg()));
        await PickAsync(frame, ("gross.tiff", new byte[30_000_001]), ("a.heic", new byte[4_100_000]));

        await StartAsync(frame);

        await RowsAreAsync(frame, "gross.tiff: Zu groß: 30,0 MB, erlaubt sind 30 MB je Bild.", "a.heic: 4,1 MB → JPEG, 3,2 MB");
        Assert.Single(Asked);
    }

    /// <summary>Genau 30 MB sind erlaubt, auch dem Rahmen und dem Kern. Das echte Modul sagt dann, was mit dem Inhalt ist.</summary>
    [Theory, InBoth]
    public async Task Largest_allowed_file_arrives(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await PickAsync(frame, ("a.heic", new byte[30_000_000]));

        await StartAsync(frame);

        await RowsAreAsync(frame, "a.heic: Dieses Format geht nicht. Möglich sind: HEIC/HEIF, JPEG, PNG, WebP, AVIF, TIFF, GIF, BMP.");
    }

    [Theory, InBoth]
    public async Task Only_fifty_at_a_time(string browser)
    {
        var frame = await OpenPicturesAsync(browser);

        await PickAsync(frame, [.. Enumerable.Range(1, 52).Select(n => ($"{n}.heic", new byte[10]))]);

        await ErrorIsAsync(frame, "Mehr als 50 Bilder gehen nicht auf einmal. 2 sind nicht dabei.");
        Assert.Equal("50.heic: 0,1 MB", (await RowsAsync(frame))[49]);
        Assert.Equal(50, (await RowsAsync(frame)).Length);
        await PickAsync(frame, ("noch.heic", new byte[10]));
        await ErrorIsAsync(frame, "Mehr als 50 Bilder gehen nicht auf einmal. 1 sind nicht dabei.");
    }

    [Theory, InBoth]
    public async Task Aborting_keeps_what_is_done(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        var gate = new TaskCompletionSource();
        await AnswerAsync(new(Body: Jpeg()), new(Body: Jpeg(), Gate: gate.Task));
        await PickAsync(frame, "a.heic", "b.heic", "c.heic");
        await Button(frame, "Start").ClickAsync();
        await RowsAreAsync(frame, "a.heic: 4,1 MB → JPEG, 3,2 MB", "b.heic: Wird konvertiert …", "c.heic: Wartet");
        Assert.Equal("33", await frame.GetByRole(AriaRole.Progressbar).GetAttributeAsync("aria-valuenow"));

        await AskedAsync(2);
        // Mit der Tastatur: Safari gibt einem angeklickten Knopf keinen Fokus.
        await Button(frame, "Abbrechen").PressAsync("Enter");

        await RowsAreAsync(frame, "a.heic: 4,1 MB → JPEG, 3,2 MB", "b.heic: 4,1 MB", "c.heic: 4,1 MB");
        gate.SetResult();
        await Task.Delay(300, Ct);
        Assert.Equal("b.heic: 4,1 MB", (await RowsAsync(frame))[1]);
        Assert.Equal(2, Asked.Length);
        Assert.Equal("Start", await FocusedAsync(frame));
        await AnswerAsync(new(Body: Jpeg()), new(Body: Jpeg()));
        await StartAsync(frame);
        await RowsAreAsync(frame, [.. "abc".Select(letter => $"{letter}.heic: 4,1 MB → JPEG, 3,2 MB")]);
        // Das fertige nicht noch einmal.
        Assert.Equal(4, Asked.Length);
    }

    public static TheoryData<string, int, string?, string, bool> Failures
    {
        get
        {
            const string unreachable = "Die Toolbox ist gerade nicht erreichbar. „Start“ versucht es noch einmal.";
            var data = new TheoryData<string, int, string?, string, bool>();
            foreach (var browser in (string[])[Browsers.Chromium, Browsers.WebKit])
            {
                data.Add(browser, 0, null, unreachable, true);
                data.Add(browser, 504, null, unreachable, true);
                data.Add(browser, 524, null, unreachable, true);
                data.Add(browser, 502, "„Bilder“ ist abgestürzt. Versuch es noch einmal.", "„Bilder“ ist abgestürzt. Versuch es noch einmal.", true);
                data.Add(browser, 413, null, "Der Reverse Proxy lässt so große Dateien nicht durch (client_max_body_size).", false);
                data.Add(browser, 413, "Die Anfrage ist zu groß, erlaubt sind 30 MB.", "Die Anfrage ist zu groß, erlaubt sind 30 MB.", false);
                data.Add(browser, 500, null, "Unerwartete Antwort (Status 500).", false);
            }
            return data;
        }
    }

    [Theory, MemberData(nameof(Failures))]
    public async Task Failures_are_explained(string browser, int status, string? detail, string expected, bool canRetry)
    {
        var frame = await OpenPicturesAsync(browser);
        await AnswerAsync(new(status, detail), new(Body: Jpeg()));
        await PickAsync(frame, "a.heic");

        await StartAsync(frame);

        await RowsAreAsync(frame, $"a.heic: {expected}");
        Assert.Equal(canRetry, await HasAsync(frame, "Start"));
        if (!canRetry)
            return;
        await StartAsync(frame);
        await RowsAreAsync(frame, "a.heic: 4,1 MB → JPEG, 3,2 MB");
    }

    /// <summary>Verschoben oder gelöscht, sähe es ohne eigenen Text aus, als wäre die Toolbox nicht erreichbar.</summary>
    [Theory, InBoth]
    public async Task File_that_is_gone_is_explained(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await frame.EvaluateAsync("""
            () => { File.prototype.slice = () => ({ arrayBuffer: () => Promise.reject(new DOMException('weg', 'NotFoundError')) }); }
            """);
        await PickAsync(frame, "a.heic");

        await StartAsync(frame);

        await RowsAreAsync(frame, "a.heic: Der Browser kann diese Datei nicht mehr lesen. Wähl sie noch einmal aus.");
    }

    [Theory, InBoth]
    public async Task Ended_session_stops_but_keeps_choice_and_results(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await PickAsync(frame, ("a.heic", Photo("ort.heic")));
        await StartAsync(frame);
        await PickAsync(frame, ("b.heic", Photo("ort.heic")), ("c.heic", Photo("ort.heic")));
        await EndSessionButStayAsync(frame);

        await StartAsync(frame);

        await ErrorIsAsync(frame, "Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und klicke dann hier wieder auf „Start“.");
        await RowsAreAsync(frame, "a.heic: 0,1 MB → JPEG, 0,1 MB", "b.heic: 0,1 MB", "c.heic: 0,1 MB");
        Assert.Equal(2, Requests.Count(request => request.StartsWith("POST /api/bilder/", StringComparison.Ordinal)));
        await SignInAsync("anna");
        await StartAsync(frame);
        Assert.Equal(3, await Button(frame, "Herunterladen").CountAsync());
    }

    [Theory, InBoth]
    public async Task Start_without_a_picture_says_what_is_missing(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        Assert.Equal("Die Toolbox speichert keine Bilder.", await Shown(frame, ".stand").TextContentAsync());

        await Button(frame, "Start").ClickAsync();

        await ErrorIsAsync(frame, "Wähl zuerst mindestens ein Bild aus.");
        await PickAsync(frame, "a.heic");
        await RowsAreAsync(frame, "a.heic: 4,1 MB");
        Assert.Equal(0, await Error(frame).CountAsync());
    }

    [Theory, InBoth]
    public async Task Single_pictures_can_be_removed(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await PickAsync(frame, "a.heic", "b.heic");

        await Button(frame, "Entfernen").First.ClickAsync();

        await RowsAreAsync(frame, "b.heic: 4,1 MB");
        // Der Knopf mit dem Fokus ist weg; sonst finge die Tastatur wieder ganz oben an.
        Assert.Equal("UL", await frame.EvaluateAsync<string>("document.activeElement.tagName"));
        await Button(frame, "Entfernen").ClickAsync();
        Assert.Empty(await RowsAsync(frame));
        Assert.Equal("Bilder auswählen", await FocusedAsync(frame));
    }

    /// <summary>
    /// Hält ein anderer den Platz, sagt die Seite es und versucht es von allein weiter, so oft es sein muss. Vorgelesen wird es einmal.
    /// </summary>
    [Theory, InBoth]
    public async Task It_waits_visibly_until_it_is_its_turn(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        var gate = new TaskCompletionSource();
        await AnswerAsync(new(503, "Die Toolbox ist gerade beschäftigt.", RetryAfter: 1), new(503, "Noch immer.", RetryAfter: 1), new(Body: Jpeg(), Gate: gate.Task));
        await ListenAsync(frame.Page);
        await PickAsync(frame, "a.heic");
        Assert.True(await HasAsync(frame, "Entfernen"));

        await Button(frame, "Start").ClickAsync();

        await frame.GetByText(Waits).WaitForAsync();
        await RowsAreAsync(frame, "a.heic: Wartet");
        Assert.False(await HasAsync(frame, "Entfernen"));
        await EventuallyAsync(() => Asked.Length == 3, "Die Seite hat es nicht noch einmal versucht.");
        Assert.True(await frame.GetByText(Waits).IsVisibleAsync());
        Assert.Single(await HeardAsync(frame.Page), text => text.StartsWith(Waits, StringComparison.Ordinal));
        gate.SetResult();
        await RowsAreAsync(frame, "a.heic: 4,1 MB → JPEG, 3,2 MB");
    }

    /// <summary>Kommt die Absage immer sofort, läuft keine andere Aufgabe: Das Modul startet nicht.</summary>
    [Theory, InBoth]
    public async Task It_does_not_wait_forever(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await AnswerAsync([.. Enumerable.Repeat(new Answer(503, "Das Modul startet gerade.", RetryAfter: 1), 7)]);
        await PickAsync(frame, "a.heic");

        await Button(frame, "Start").ClickAsync();

        await RowsAreAsync(frame, "a.heic: Das Modul startet gerade.");
        Assert.Equal(6, Asked.Length);
    }

    [Theory, InBoth]
    public async Task Waiting_can_be_cancelled(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await AnswerAsync(new Answer(503, "Die Toolbox ist gerade beschäftigt.", RetryAfter: 2));
        await PickAsync(frame, "a.heic");
        await Button(frame, "Start").ClickAsync();
        await frame.GetByText(Waits).WaitForAsync();

        await Button(frame, "Abbrechen").ClickAsync();

        await RowsAreAsync(frame, "a.heic: 4,1 MB");
        await Task.Delay(2500, Ct);
        Assert.Single(Asked);
    }

    /// <summary>Mit dem echten Modul und dem echten Platz: Solange ihn jemand hat, warten beide Seiten, danach haben beide ihr Ergebnis.</summary>
    [Theory, InBoth]
    public async Task Two_users_get_their_result_without_clicking_again(string browser)
    {
        var anna = await OpenPicturesAsync(browser);
        await using var other = await Context.Browser!.NewContextAsync(new() { BaseURL = Origin, IgnoreHTTPSErrors = true, Locale = Language });
        other.SetDefaultTimeout(15_000);
        Assert.Equal(200, (await other.APIRequest.GetAsync("/test/login?name=berta&sub=sub-berta")).Status);
        var page = await other.NewPageAsync();
        await page.GotoAsync(ConvertPath);
        var berta = await PicturesAsync(page);
        IFrame[] both = [anna, berta];
        foreach (var frame in both)
            await PickAsync(frame, ("a.heic", Photo("ort.heic")));

        using (await Toolbox.Services.GetRequiredService<HeavyTurn>().EnterAsync(null, Ct))
        {
            foreach (var frame in both)
                await Button(frame, "Start").ClickAsync();
            await EventuallyAsync(() => Requests.Count(r => r.StartsWith("POST /api/bilder/convert", StringComparison.Ordinal)) == 2, "Es kamen nicht beide an.");
            await Task.Delay(500, Ct);
            // Dann gibt der Kern auf und bittet, es gleich noch einmal zu versuchen.
            Toolbox.Clock.Advance(TimeSpan.FromSeconds(30));
            foreach (var frame in both)
                await frame.GetByText(Waits).WaitForAsync();
        }

        foreach (var frame in both)
            await RowsAreAsync(frame, "a.heic: 0,1 MB → JPEG, 0,1 MB");
    }

    /// <summary>Wer inzwischen anderswo ist, findet alles so vor, wie er es verlassen hat. Der Durchgang geht dabei weiter.</summary>
    [Theory, InBoth]
    public async Task Leaving_the_page_keeps_the_pictures(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        var gate = new TaskCompletionSource();
        await AnswerAsync(new(Body: Jpeg(), Gate: gate.Task), new(Body: Jpeg()));
        await PickAsync(frame, "a.heic", "b.heic");
        // Schon nur gewählt.
        await SwitchAsync(frame.Page, "Probe");
        await frame.Page.GoBackAsync();
        Assert.Same(frame, await PicturesAsync(frame.Page));
        await Button(frame, "Start").ClickAsync();
        await RowsAreAsync(frame, "a.heic: Wird konvertiert …", "b.heic: Wartet");

        await SwitchAsync(frame.Page, "Probe");
        gate.SetResult();
        await EventuallyAsync(() => Asked.Length == 2, "Es ging unsichtbar nicht weiter.");
        await frame.Page.GoBackAsync();

        Assert.Same(frame, await PicturesAsync(frame.Page));
        await RowsAreAsync(frame, "a.heic: 4,1 MB → JPEG, 3,2 MB", "b.heic: 4,1 MB → JPEG, 3,2 MB");
    }

    /// <summary>Beschäftigt ist die Seite, bis alles geladen oder verworfen ist. Dann hält die Toolbox sie nicht länger im Speicher.</summary>
    [Theory, InBoth]
    public async Task Page_is_closed_once_everything_is_downloaded_or_discarded(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        var page = frame.Page;
        await AnswerAsync(new(Body: Jpeg()), new(Body: Jpeg()), new(400, "Kaputt."));
        await PickAsync(frame, "a.heic", "b.heic", "c.heic");
        await StartAsync(frame);
        await SaveAsync(frame, () => Button(frame, "Herunterladen").First.ClickAsync());
        await SwitchAsync(page, "Probe");
        await page.GoBackAsync();
        Assert.Same(frame, await PicturesAsync(page));

        await SaveAsync(frame, () => Button(frame, "Alle als ZIP herunterladen").ClickAsync());
        await SwitchAsync(page, "Probe");
        await ClosedAsync(page);

        await page.GoBackAsync();
        frame = await PicturesAsync(page);
        Assert.Empty(await RowsAsync(frame));
        await PickAsync(frame, "a.heic");
        await Button(frame, "Liste leeren").ClickAsync();
        Assert.Equal("Bilder auswählen", await FocusedAsync(frame));
        await SwitchAsync(page, "Probe");
        await ClosedAsync(page);
    }

    [Theory, InBoth]
    public async Task Signing_out_forgets_the_pictures(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        await PickAsync(frame, "a.heic");
        frame.Page.Dialog += async (_, dialog) => await dialog.AcceptAsync();

        await frame.Page.GetByRole(AriaRole.Button, new() { Name = "Abmelden" }).ClickAsync();

        await frame.Page.GetByRole(AriaRole.Heading, new() { Name = "Abgemeldet" }).WaitForAsync();
        await ClosedAsync(frame.Page);
    }

    /// <summary>Safari springt mit Tab nur zu Textfeldern, solange der Nutzer es nicht umstellt.</summary>
    [Fact]
    public async Task Everything_works_with_the_keyboard_alone()
    {
        var frame = await OpenPicturesAsync(Browsers.Chromium);
        await AnswerAsync(new Answer(Body: Png()));
        await PickAsync(frame, "a.heic");
        var keyboard = frame.Page.Keyboard;
        await Button(frame, "Bilder auswählen").FocusAsync();
        // Zielformat, Metadaten, "Liste leeren", "Start"
        foreach (var key in (string[])["Tab", "ArrowDown", "Tab", "Space", "Tab", "Tab"])
            await keyboard.PressAsync(key);
        Assert.Equal("Start", await FocusedAsync(frame));
        await keyboard.PressAsync("Enter");
        await RowsAreAsync(frame, "a.heic: 4,1 MB → PNG, 3,2 MB");
        Assert.Equal(["convert?to=png&stripMetadata=true"], Asked);

        // "Start" ist jetzt weg, der Fokus steht auf dem nächsten sinnvollen Knopf.
        Assert.Equal("Alle als ZIP herunterladen", await FocusedAsync(frame));
        Assert.Equal("bilder.zip", (await SaveAsync(frame, () => keyboard.PressAsync("Enter"))).Name);
        await keyboard.PressAsync("Tab");
        Assert.Equal("Herunterladen", await FocusedAsync(frame));
        Assert.Equal("a.png", (await SaveAsync(frame, () => keyboard.PressAsync("Enter"))).Name);
    }

    [Theory]
    [InlineData(Browsers.Chromium, "de-DE")]
    [InlineData(Browsers.WebKit, "en-US")]
    public async Task Everything_fits_at_390(string browser, string language)
    {
        Language = language;
        var frame = await OpenPicturesAsync(browser, width: 390);
        await AnswerAsync(new(Body: Jpeg()), new(400, new string('x', 200)));
        await PickAsync(frame, new string('w', 120) + ".heic", "b.heic");
        await FitsAsync();
        await Button(frame, "Start").ClickAsync();
        await EventuallyAsync(() => Asked.Length == 2, "Es ging nicht weiter.");
        await Shown(frame, "li .error").WaitForAsync();
        await FitsAsync();

        async Task FitsAsync() => Assert.True(await frame.EvaluateAsync<bool>("document.documentElement.scrollWidth <= document.documentElement.clientWidth"));
    }
}
