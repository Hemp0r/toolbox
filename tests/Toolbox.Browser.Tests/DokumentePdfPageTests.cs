using System.IO.Compression;
using Microsoft.AspNetCore.Http;
using Microsoft.Playwright;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

public sealed class DokumentePdfPageTests(Browsers browsers) : DokumenteTest(browsers)
{
    private const string Unreachable = "Die Toolbox ist gerade nicht erreichbar. „Start“ versucht es noch einmal.";

    /// <summary>Je Name ein PDF mit 100 KB, das zweite mit 200 KB und so weiter. Woraus es besteht, sagt sein erstes Byte.</summary>
    private static Task AddAsync(IFrame frame, params string[] names)
        => PickAsync(frame, [.. names.Select((name, index) => Pdf(name, [.. Enumerable.Repeat((byte)(index + 1), 100_000 * (index + 1))]))]);

    private static Task PickAsync(IFrame frame, params FilePayload[] files) => frame.Locator("#pdf input[type=file]").SetInputFilesAsync(files);

    private static Task ChooseAsync(IFrame frame, string label) => frame.GetByLabel(label, new() { Exact = true }).CheckAsync();

    private static ILocator Pages(IFrame frame) => frame.Locator("[name=range]");

    private static ILocator Rows(IFrame frame) => frame.Locator("#pdf li");

    private static async Task<string[]> NamesAsync(IFrame frame) => [.. await frame.Locator("#pdf li strong").AllTextContentsAsync()];

    private static async Task<string?> FooterAsync(IFrame frame) => await frame.Locator(".neu-fuss > .kit-note").TextContentAsync();

    private static async Task StartAsync(IFrame frame)
    {
        await Button(frame, "Start").ClickAsync();
        await frame.WaitForFunctionAsync("() => document.querySelector('#abbrechen').hidden");
    }

    /// <summary>Welcher Knopf in welcher Zeile den Fokus hat.</summary>
    private static Task<string> FocusedAsync(IFrame frame) => frame.EvaluateAsync<string>(
        "() => { const { activeElement: a } = document; return `${a.closest('li')?.querySelector('strong').textContent ?? ''}|${a.ariaLabel ?? a.textContent}`; }");

    /// <summary>Alle vier Aufgaben mit dem echten Modul, bis zur Datei auf der Platte.</summary>
    [Theory, InBoth]
    public async Task Every_task_works(string browser)
    {
        var frame = await OpenDocumentsAsync(browser);
        await PickAsync(frame, Pdf("a.pdf", TestPdf.Create([200, 201])), Pdf("b.pdf", TestPdf.Create([300])));
        await StartAsync(frame);
        var (name, content) = await DownloadAsync(frame, () => Button(frame, "Herunterladen").ClickAsync());
        Assert.Equal("zusammengefuegt.pdf", name);
        Assert.Equal([200, 201, 300], TestPdf.Widths(content));

        await Button(frame, "Liste leeren").ClickAsync();
        Assert.Equal("PDFs auswählen", await FocusAsync(frame));
        await PickAsync(frame, Pdf("Mein Scan.v2.PDF", TestPdf.Create([200, 201, 202], textLines: 3000)));
        await ChooseAsync(frame, "Trennen");
        await StartAsync(frame);
        (name, content) = await DownloadAsync(frame, () => Button(frame, "Herunterladen").ClickAsync());
        Assert.Equal(SavedAs(browser, "Mein Scan.v2-seiten.zip"), SavedAs(browser, name));
        using (var zip = new ZipArchive(new MemoryStream(content)))
            Assert.Equal(3, zip.Entries.Count);

        await ChooseAsync(frame, "Nur bestimmte Seiten");
        await Pages(frame).FillAsync("3; 1");
        await StartAsync(frame);
        (name, content) = await DownloadAsync(frame, () => Button(frame, "Herunterladen").ClickAsync());
        Assert.Equal(SavedAs(browser, "Mein Scan.v2-seiten.pdf"), SavedAs(browser, name));
        Assert.Equal([202, 200], TestPdf.Widths(content));

        await ChooseAsync(frame, "Drehen");
        await ChooseAsync(frame, "Nach links");
        await Pages(frame).FillAsync("2");
        await StartAsync(frame);
        (name, content) = await DownloadAsync(frame, () => Button(frame, "Herunterladen").ClickAsync());
        Assert.Equal(SavedAs(browser, "Mein Scan.v2-gedreht.pdf"), SavedAs(browser, name));
        Assert.Equal([0, 270, 0], TestPdf.Pages(content).Select(p => p.Rotate));

        await ChooseAsync(frame, "Komprimieren");
        await StartAsync(frame);
        (name, content) = await DownloadAsync(frame, () => Button(frame, "Herunterladen").ClickAsync());
        Assert.Equal(SavedAs(browser, "Mein Scan.v2-komprimiert.pdf"), SavedAs(browser, name));
        Assert.Equal([200, 201, 202], TestPdf.Widths(content));
    }

    [Theory, InBoth]
    public async Task Merging_is_the_default_and_follows_the_list(string browser)
    {
        Answer();
        var frame = await OpenDocumentsAsync(browser);
        Assert.Equal("Die Toolbox speichert keine PDFs.", await FooterAsync(frame));
        await AddAsync(frame, "a.pdf", "b.pdf", "c.pdf");
        Assert.True(await frame.GetByLabel("Zusammenfügen").IsCheckedAsync());
        Assert.Equal("3 PDFs, 600 KB. Reihenfolge wie in der Liste.", await FooterAsync(frame));

        await StartAsync(frame);

        Assert.Equal("zusammengefuegt.pdf2,1 MBHerunterladen", await Result(frame).TextContentAsync());
        await HeardAsync(frame.Page, "Fertig: zusammengefuegt.pdf, 2,1 MB");
        var (url, body) = Assert.Single(Sent);
        Assert.Equal("pdf/merge?sizes=100000-200000-300000", url);
        Assert.Equal([1, 2, 3], body.Distinct());
        Assert.Equal(600_000, body.Length);
    }

    [Theory, InBoth]
    public async Task Order_can_be_changed_with_buttons_and_the_focus_follows(string browser)
    {
        Answer();
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf", "rechnung.pdf", "c.pdf");

        await Button(Rows(frame).Nth(2), "Nach oben").ClickAsync();
        Assert.Equal(["a.pdf", "c.pdf", "rechnung.pdf"], await NamesAsync(frame));
        Assert.Equal("c.pdf|Nach oben", await FocusedAsync(frame));
        await HeardAsync(frame.Page, "c.pdf ist jetzt 2 von 3");
        // Ganz oben geht es nicht weiter, ein gesperrter Knopf verlöre den Fokus.
        await Button(Rows(frame).Nth(1), "Nach oben").ClickAsync();
        Assert.Equal(["c.pdf", "a.pdf", "rechnung.pdf"], await NamesAsync(frame));
        Assert.Equal("c.pdf|Nach unten", await FocusedAsync(frame));
        await Button(Rows(frame).Nth(1), "Nach unten").ClickAsync();
        Assert.Equal("a.pdf|Nach oben", await FocusedAsync(frame));
        await HeardAsync(frame.Page, "a.pdf ist jetzt 3 von 3");

        Assert.True(await Button(Rows(frame).Nth(0), "Nach oben").IsDisabledAsync());
        Assert.True(await Button(Rows(frame).Nth(2), "Nach unten").IsDisabledAsync());
        await StartAsync(frame);
        var (url, body) = Assert.Single(Sent);
        Assert.Equal("pdf/merge?sizes=300000-200000-100000", url);
        Assert.Equal([3, 2, 1], body.Distinct());
    }

    [Theory, InBoth]
    public async Task Order_can_be_changed_with_the_mouse(string browser)
    {
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf", "b.pdf", "c.pdf");

        await DragAsync(0, 2, after: true);
        Assert.Equal(["b.pdf", "c.pdf", "a.pdf"], await NamesAsync(frame));
        await DragAsync(0, 2, after: false);
        Assert.Equal(["c.pdf", "b.pdf", "a.pdf"], await NamesAsync(frame));
        await DragAsync(2, 0, after: false);
        Assert.Equal(["a.pdf", "c.pdf", "b.pdf"], await NamesAsync(frame));
        await DragAsync(2, 0, after: true);
        Assert.Equal(["a.pdf", "b.pdf", "c.pdf"], await NamesAsync(frame));
        await DragAsync(1, 1, after: true);
        Assert.Equal(["a.pdf", "b.pdf", "c.pdf"], await NamesAsync(frame));
        Assert.Equal(0, await frame.Locator(".gezogen, .davor, .danach").CountAsync());

        async Task DragAsync(int from, int to, bool after)
        {
            var height = (await Rows(frame).Nth(to).BoundingBoxAsync())!.Height;
            await Rows(frame).Nth(from).DragToAsync(Rows(frame).Nth(to), new()
            {
                SourcePosition = new() { X = 60, Y = 20 }, TargetPosition = new() { X = 60, Y = after ? height - 5 : 5 },
            });
        }
    }

    [Theory, InBoth]
    public async Task Order_only_matters_for_merging(string browser)
    {
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf", "b.pdf");
        Assert.Equal(2, await frame.Locator("li[draggable=true]").CountAsync());

        await ChooseAsync(frame, "Komprimieren");

        Assert.Equal(0, await Button(frame, "Nach oben").CountAsync());
        Assert.Equal(0, await frame.Locator("li[draggable=true]").CountAsync());
    }

    [Theory, InBoth]
    public async Task Wrong_number_of_files_is_explained_and_nothing_is_sent(string browser)
    {
        Answer();
        var frame = await OpenDocumentsAsync(browser);
        await RefusedAsync("Zusammenfügen", "Wähl zuerst mindestens zwei PDFs aus.");
        await RefusedAsync("Trennen", "Wähl zuerst ein PDF aus.");
        await ChooseAsync(frame, "Zusammenfügen");
        await AddAsync(frame, "1.pdf");
        await RefusedAsync("Zusammenfügen", "Zum Zusammenfügen fehlt noch ein PDF.");
        await AddAsync(frame, "2.pdf");
        await RefusedAsync("Trennen", "Trennen geht nur mit einem PDF. Entferne die übrigen.");
        await RefusedAsync("Drehen", "Drehen geht nur mit einem PDF. Entferne die übrigen.");
        await RefusedAsync("Komprimieren", "Komprimieren geht nur mit einem PDF. Entferne die übrigen.");
        Assert.Empty(Sent);

        async Task RefusedAsync(string task, string expected)
        {
            await ChooseAsync(frame, task);
            Assert.Equal(await Rows(frame).CountAsync() > 0 ? expected : "Die Toolbox speichert keine PDFs.", await FooterAsync(frame));
            await Button(frame, "Start").ClickAsync();
            await AlertsAsync(frame, expected);
            // Nicht zweimal dasselbe.
            Assert.NotEqual(expected, await FooterAsync(frame));
        }
    }

    [Theory, InBoth]
    public async Task More_than_30_megabytes_are_not_sent(string browser)
    {
        Answer();
        var frame = await OpenDocumentsAsync(browser);
        await frame.Locator("#pdf input[type=file]").SetInputFilesAsync([OwnFile("a.pdf", 29_000_000), OwnFile("b.pdf", 2_200_000)]);

        await Button(frame, "Start").ClickAsync();

        // Mit der Summe stünde knapp darüber "30 MB, erlaubt sind 30 MB" da; sie steht ohnehin daneben.
        await AlertsAsync(frame, "Mehr als 30 MB gehen nicht auf einmal.");
        Assert.StartsWith("2 PDFs, 31,2 MB", await FooterAsync(frame));
        Assert.Empty(Sent);
        await Button(Rows(frame).Nth(1), "Entfernen").ClickAsync();
        await frame.Locator("#pdf input[type=file]").SetInputFilesAsync([OwnFile("c.pdf", 1_000_000)]);
        await StartAsync(frame);
        Assert.Equal("pdf/merge?sizes=29000000-1000000", Assert.Single(Sent).Url);
    }

    [Theory, InBoth]
    public async Task Only_fifty_at_a_time(string browser)
    {
        var frame = await OpenDocumentsAsync(browser);

        await PickAsync(frame, [.. Enumerable.Range(1, 52).Select(n => Pdf($"{n}.pdf", [1]))]);

        await AlertsAsync(frame, "Mehr als 50 PDFs gehen nicht auf einmal. 2 sind nicht dabei.");
        Assert.Equal(Enumerable.Range(1, 50).Select(n => $"{n}.pdf"), await NamesAsync(frame));
    }

    [Theory, InBoth]
    public async Task Pages_and_angle_are_sent_as_typed(string browser)
    {
        Answer();
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf");
        await ChooseAsync(frame, "Trennen");
        Assert.False(await Pages(frame).IsVisibleAsync());
        await ChooseAsync(frame, "Nur bestimmte Seiten");
        await SendsAsync(" 1 - 3 ; 7 ", "pdf/pages?pages=1-3,7");
        await SendsAsync("1–3,7", "pdf/pages?pages=1-3,7");
        await SendsAsync("1 3", "pdf/pages?pages=1,3");
        await ChooseAsync(frame, "Drehen");
        await SendsAsync("", "pdf/rotate?angle=90");
        await ChooseAsync(frame, "Nach links");
        await SendsAsync("", "pdf/rotate?angle=270");
        await ChooseAsync(frame, "Um 180°");
        await SendsAsync("2; 4 - 5", "pdf/rotate?angle=180&pages=2,4-5");

        async Task SendsAsync(string pages, string expected)
        {
            Sent.Clear();
            await Pages(frame).FillAsync(pages);
            await StartAsync(frame);
            Assert.Equal(expected, Assert.Single(Sent).Url);
        }
    }

    /// <summary>Dateisysteme nehmen höchstens 255 Zeichen. Die Endung muss dabei erhalten bleiben, und kein Zeichen darf halb übrig bleiben.</summary>
    [Theory, InBoth]
    public async Task Long_name_is_cut_before_the_ending(string browser)
    {
        const string ending = "-gedreht.pdf";
        Answer();
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, new string('a', 199 - ending.Length) + "😀" + new string('b', 30) + ".pdf");
        await ChooseAsync(frame, "Drehen");
        await StartAsync(frame);

        var (name, _) = await DownloadAsync(frame, () => Button(frame, "Herunterladen").ClickAsync());

        Assert.Equal(new string('a', 199 - ending.Length) + ending, name);
    }

    [Theory, InBoth]
    public async Task Bad_range_is_never_sent(string browser)
    {
        Answer();
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf");
        await ChooseAsync(frame, "Trennen");
        await ChooseAsync(frame, "Nur bestimmte Seiten");
        foreach (var (pages, expected) in new[]
        {
            ("", "Gib die Seiten an, zum Beispiel 1-3, 7."), ("erste", Invalid), ("1,,2", Invalid), ("1-", Invalid), ("1&x=2", Invalid),
        })
        {
            await Pages(frame).FillAsync(pages);
            await Button(frame, "Start").ClickAsync();
            await AlertsAsync(frame, expected);
        }

        Assert.Empty(Sent);
        await Pages(frame).FillAsync("1");
        Assert.Equal(0, await Alert(frame).CountAsync());
    }

    private const string Invalid = "Der Bereich ist ungültig. Beispiel: 1-3, 7";

    [Theory, InBoth]
    public async Task Compressing_shows_before_and_after(string browser)
    {
        var frame = await OpenDocumentsAsync(browser);
        await PickAsync(frame, Pdf("a.pdf", new byte[3_200_000]));
        await ChooseAsync(frame, "Komprimieren");
        await frame.GetByText("Bei Scans spart das kaum etwas.").WaitForAsync();

        Answer();
        await StartAsync(frame);
        Assert.Contains("3,2 MB → 2,1 MB", await Result(frame).TextContentAsync());
        await HeardAsync(frame.Page, "Fertig: a-komprimiert.pdf, 3,2 MB → 2,1 MB");
        Assert.Equal("pdf/compress", Assert.Single(Sent).Url);

        // "3,2 MB → 3,2 MB" sähe aus wie ein Fehler.
        foreach (var size in new[] { 3_300_000, 3_200_000, 3_199_000 })
        {
            Answer(body: new byte[size]);
            await StartAsync(frame);
            Assert.Equal("Das PDF ist schon so klein wie möglich.", await Result(frame).TextContentAsync());
            Assert.Equal(0, await Button(frame, "Herunterladen").CountAsync());
        }
        await HeardAsync(frame.Page, "Das PDF ist schon so klein wie möglich.");
    }

    [Theory, InBoth]
    public async Task Error_names_the_file_and_keeps_the_list(string browser)
    {
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf", "rechnung.pdf");
        foreach (var (detail, expected) in new[]
        {
            ("Das 2. PDF ist geschützt.", "rechnung.pdf ist geschützt."), ("Die 1. Datei ist kein PDF.", "a.pdf ist kein PDF."),
            ("PDF 2 is protected.", "rechnung.pdf is protected."), ("File 1 is not a PDF.", "a.pdf is not a PDF."),
            ("Das PDF ist geschützt.", "Das PDF ist geschützt."), ("Das 7. PDF ist geschützt.", "Das 7. PDF ist geschützt."),
        })
        {
            Answer(400, detail: detail);
            await StartAsync(frame);
            await AlertsAsync(frame, expected);
        }
        Assert.Equal(["a.pdf", "rechnung.pdf"], await NamesAsync(frame));
        Assert.Equal(0, await Result(frame).CountAsync());

        // So sagt es das Modul wirklich.
        Intercept = null;
        await Button(frame, "Liste leeren").ClickAsync();
        await PickAsync(frame, Pdf("gut.pdf", TestPdf.Create([200])), Pdf("geheim.pdf", TestPdf.Protect(TestPdf.Create([200]), "geheim")));
        await StartAsync(frame);
        await AlertsAsync(frame, "geheim.pdf ist geschützt.");
    }

    [Theory, InBoth]
    public async Task Failures_are_explained(string browser)
    {
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf", "b.pdf");
        foreach (var (status, expected) in new[]
        {
            (502, Unreachable), (504, Unreachable), (524, Unreachable), (500, "Unerwartete Antwort (Status 500)."),
            (413, "Der Reverse Proxy lässt so große Dateien nicht durch (client_max_body_size)."),
        })
        {
            Answer(status);
            await StartAsync(frame);
            await AlertsAsync(frame, expected);
        }
        // Eine Anmeldeseite des Proxys ist kein PDF.
        Answer(type: "text/html");
        await StartAsync(frame);
        await AlertsAsync(frame, "Unerwartete Antwort (Status 500).");

        Intercept = async (http, _) =>
        {
            await http.Request.Body.CopyToAsync(Stream.Null, http.RequestAborted);
            http.Response.ContentType = "application/pdf";
            http.Response.ContentLength = 1000;
            await http.Response.Body.WriteAsync(new byte[10]);
            await http.Response.Body.FlushAsync();
            http.Abort();
        };
        await StartAsync(frame);
        await AlertsAsync(frame, "Das Ergebnis kam nicht vollständig an. „Start“ versucht es noch einmal.");
        Assert.Equal(["a.pdf", "b.pdf"], await NamesAsync(frame));

        Intercept = null;
        await StayAsync(frame);
        EndSession();
        await StartAsync(frame);
        await AlertsAsync(frame, "Deine Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und versuche es hier noch einmal.");
        Assert.Equal($"{Origin}/m/dokumente", frame.Page.Url);
    }

    [Theory, InBoth]
    public async Task Deleted_file_is_not_a_network_error(string browser)
    {
        Answer();
        var frame = await OpenDocumentsAsync(browser);
        var (first, second) = (OwnFile("a.pdf", 10), OwnFile("b.pdf", 10));
        await frame.Locator("#pdf input[type=file]").SetInputFilesAsync([first, second]);
        File.Delete(second);

        await StartAsync(frame);

        await AlertsAsync(frame, "Eine der Dateien lässt sich nicht mehr lesen. Entferne sie und wähl sie neu aus.");
        Assert.Empty(Sent);
    }

    [Theory, InBoth]
    public async Task Aborting_keeps_the_list(string browser)
    {
        var gate = new TaskCompletionSource();
        Answer(gate: gate.Task);
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf", "b.pdf");
        await Button(frame, "Start").ClickAsync();
        await EventuallyAsync(() => !Sent.IsEmpty, "Nichts kam an.");
        // Der Knopf bleibt da, sonst finge die Tastatur wieder ganz oben an. Er tut nur nichts mehr.
        Assert.Equal("true", await frame.Locator("#start").GetAttributeAsync("aria-disabled"));
        await frame.Locator("#start").DispatchEventAsync("click");
        Assert.Equal("Wird bearbeitet …", await FooterAsync(frame));
        Assert.Equal(0, await Button(frame, "Entfernen").CountAsync());
        Assert.True(await frame.GetByLabel("Drehen").IsDisabledAsync());

        await Button(frame, "Abbrechen").ClickAsync();

        await frame.WaitForFunctionAsync("() => document.querySelector('#abbrechen').hidden");
        Assert.Equal("start", await FocusAsync(frame));
        Assert.Equal(0, await Alert(frame).CountAsync());
        Assert.Equal(["a.pdf", "b.pdf"], await NamesAsync(frame));
        Assert.Single(Sent);
    }

    [Theory, InBoth]
    public async Task Nothing_can_be_added_or_moved_while_it_runs(string browser)
    {
        var gate = new TaskCompletionSource();
        Answer(gate: gate.Task);
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf", "b.pdf");
        await Button(frame, "Start").ClickAsync();

        await AddAsync(frame, "c.pdf");

        await AlertsAsync(frame, "Solange es läuft, kommt nichts dazu.");
        Assert.Equal(["a.pdf", "b.pdf"], await NamesAsync(frame));
        Assert.Equal(0, await frame.Locator("#pdf li[draggable=true]").CountAsync());
        gate.SetResult();
        await Button(frame, "Herunterladen").WaitForAsync();
        Assert.Equal(0, await Alert(frame).CountAsync());
    }

    /// <summary>Sonst lüde man das Ergebnis der alten Auswahl unter dem neuen Namen herunter.</summary>
    [Theory, InBoth]
    public async Task Every_change_forgets_the_result(string browser)
    {
        Answer();
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf", "b.pdf");
        foreach (var change in new Func<Task>[]
        {
            () => AddAsync(frame, "c.pdf"), () => Button(Rows(frame).Nth(0), "Entfernen").ClickAsync(),
            () => Button(Rows(frame).Nth(0), "Nach unten").ClickAsync(), () => ChooseAsync(frame, "Drehen"),
        })
        {
            await StartAsync(frame);
            await Button(frame, "Herunterladen").WaitForAsync();
            await change();
            Assert.Equal(0, await Result(frame).CountAsync());
        }
    }

    [Theory, InBoth]
    public async Task Removing_keeps_the_focus_nearby(string browser)
    {
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf", "b.pdf");

        await Button(Rows(frame).Nth(0), "Entfernen").ClickAsync();
        Assert.Equal(["b.pdf"], await NamesAsync(frame));
        Assert.Equal("Gewählte PDFs", await frame.EvaluateAsync<string>("() => document.activeElement.ariaLabel"));
        await Button(Rows(frame).Nth(0), "Entfernen").ClickAsync();

        Assert.Equal("PDFs auswählen", await FocusAsync(frame));
        Assert.False(await frame.Locator(".kasten").IsVisibleAsync());
    }

    [Theory, InBoth]
    public async Task Second_click_does_not_start_again(string browser)
    {
        var gate = new TaskCompletionSource();
        Answer(gate: gate.Task);
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf", "b.pdf");

        await frame.EvaluateAsync("() => { document.querySelector('#start').click(); document.querySelector('#start').click(); }");
        await EventuallyAsync(() => !Sent.IsEmpty, "Nichts kam an.");
        gate.SetResult();

        await Button(frame, "Herunterladen").WaitForAsync();
        Assert.Single(Sent);
    }

    [Theory, InBoth]
    public async Task Side_effects_are_mentioned(string browser)
    {
        const string fields = "Formularfelder werden dabei zu festem Text.";
        var frame = await OpenDocumentsAsync(browser);
        Assert.True(await frame.GetByText("Eine digitale Unterschrift wird durch jede Änderung ungültig.").IsVisibleAsync());
        Assert.False(await frame.GetByText(fields).IsVisibleAsync());

        await ChooseAsync(frame, "Trennen");

        Assert.True(await frame.GetByText(fields).IsVisibleAsync());
    }

    /// <summary>Gerechnet wird über alle Module nur eine Aufgabe zugleich.</summary>
    [Theory, InBoth]
    public async Task Waits_for_its_turn_and_goes_on_by_itself(string browser)
    {
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf", "b.pdf");
        var turns = 0;
        Intercept = async (http, _) =>
        {
            await http.Request.Body.CopyToAsync(Stream.Null, http.RequestAborted);
            if (++turns < 3)
            {
                http.Response.Headers.RetryAfter = "1";
                await RefuseAsync(http, 503, "Gerade läuft eine andere Aufgabe.");
                return;
            }
            http.Response.ContentType = "application/pdf";
            await http.Response.WriteAsync("%PDF");
        };

        await Button(frame, "Start").ClickAsync();

        await frame.GetByText("Wartet, eine andere Aufgabe läuft gerade").WaitForAsync();
        Assert.Equal("", await FooterAsync(frame));
        await Button(frame, "Herunterladen").WaitForAsync();
        Assert.Equal(3, turns);
        Assert.Equal(0, await frame.GetByText("Wartet, eine andere Aufgabe läuft gerade").CountAsync());
        Assert.Equal(0, await Alert(frame).CountAsync());
    }

    /// <summary>Kommt die Absage immer sofort, läuft keine andere Aufgabe: Das Modul startet nicht.</summary>
    [Theory, InBoth]
    public async Task Does_not_wait_forever(string browser)
    {
        var frame = await OpenDocumentsAsync(browser);
        await HurryAsync(frame);
        await AddAsync(frame, "a.pdf", "b.pdf");
        var turns = 0;
        Intercept = async (http, _) =>
        {
            turns++;
            await http.Request.Body.CopyToAsync(Stream.Null, http.RequestAborted);
            http.Response.Headers.RetryAfter = "2";
            await RefuseAsync(http, 503, "Das Modul startet gerade.");
        };

        await StartAsync(frame);

        await AlertsAsync(frame, "Das Modul startet gerade.");
        Assert.Equal(6, turns);
    }

    /// <summary>Wer die Seite wechselt, bekommt das Ergebnis bei der Rückkehr. Danach hält sie nichts mehr offen.</summary>
    [Theory, InBoth]
    public async Task Work_goes_on_while_the_user_is_elsewhere(string browser)
    {
        var gate = new TaskCompletionSource();
        Answer(gate: gate.Task);
        var frame = await OpenDocumentsAsync(browser);
        var page = frame.Page;
        await AddAsync(frame, "a.pdf", "b.pdf");
        await Button(frame, "Start").ClickAsync();
        await EventuallyAsync(() => !Sent.IsEmpty, "Nichts kam an.");

        await LeaveAsync(page);
        gate.SetResult();
        await frame.WaitForFunctionAsync("() => !document.querySelector('#pdf > .ergebnis').hidden", null, new() { PollingInterval = 50 });
        await page.GetByRole(AriaRole.Link, new() { Name = "Dokumente" }).ClickAsync();

        Assert.Same(frame, await DocumentsAsync(page));
        await DownloadAsync(frame, () => Button(frame, "Herunterladen").ClickAsync());
        await LeaveAsync(page);
        await page.WaitForFunctionAsync("() => !document.querySelector('iframe[title=Dokumente]')");
    }

    [Theory, InBoth]
    public async Task Changing_the_tool_keeps_the_files(string browser)
    {
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf");

        await Button(frame, "Metadaten").ClickAsync();
        await frame.GetByRole(AriaRole.Heading, new() { Name = "Metadaten" }).WaitForAsync();
        Assert.Equal($"{Origin}/m/dokumente/metadaten", frame.Page.Url);
        await Button(frame, "PDF").ClickAsync();
        await frame.GetByRole(AriaRole.Heading, new() { Name = "PDF" }).WaitForAsync();

        Assert.Equal(["a.pdf"], await NamesAsync(frame));
    }

    /// <summary>Der Kern rechnet nur eine Aufgabe zugleich. Schickte die Seite zwei, stünde sie sich selbst im Weg.</summary>
    [Theory, InBoth]
    public async Task Both_tools_never_send_at_the_same_time(string browser)
    {
        var gate = new TaskCompletionSource();
        Answer(gate: gate.Task);
        var frame = await OpenDocumentsAsync(browser);
        await AddAsync(frame, "a.pdf", "b.pdf");
        await Button(frame, "Start").ClickAsync();
        await EventuallyAsync(() => !Sent.IsEmpty, "Die erste Aufgabe wurde nie geschickt.");
        await Button(frame, "Metadaten").ClickAsync();

        await frame.Locator("#metadaten input[type=file]").SetInputFilesAsync(Pdf("c.pdf", [1, 2, 3]));

        await frame.Locator("#metadaten").GetByText("Wartet, eine andere Aufgabe läuft gerade").WaitForAsync();
        Assert.StartsWith("pdf/merge", Assert.Single(Sent).Url, StringComparison.Ordinal);
        Answer(body: """{"type":"pdf","values":[],"remaining":[]}"""u8.ToArray(), type: "application/json");
        gate.SetResult();
        await frame.Locator("#leer").WaitForAsync();
        Assert.Equal("metadata", Sent.Last().Url);
        Assert.Equal(0, await frame.GetByText("Wartet, eine andere Aufgabe läuft gerade").CountAsync());
    }

    [Theory, InBoth]
    public async Task Unknown_address_leads_to_the_first_tool(string browser)
    {
        var frame = await OpenDocumentsAsync(browser, "/gibtsnicht");

        await frame.GetByRole(AriaRole.Heading, new() { Name = "PDF" }).WaitForAsync();
        await frame.Page.WaitForURLAsync($"{Origin}/m/dokumente/");
    }

    [Theory, InBoth]
    public async Task Nothing_overflows_on_a_phone(string browser)
    {
        Answer();
        var frame = await OpenDocumentsAsync(browser, "", 390);
        await AddAsync(frame, $"{new string('x', 120)}.pdf", "Anhang mit einem recht langen Namen, der am Handy umbricht.pdf");

        await StartAsync(frame);
        await FitsAsync(frame);
        await ChooseAsync(frame, "Trennen");
        await ChooseAsync(frame, "Nur bestimmte Seiten");
        await Button(frame, "Start").ClickAsync();

        await FitsAsync(frame);
    }

    private static async Task LeaveAsync(IPage page)
    {
        await page.GetByRole(AriaRole.Link, new() { Name = "Tokens" }).ClickAsync();
        await page.WaitForURLAsync("**/tokens");
        await page.GetByRole(AriaRole.Heading, new() { Name = "Neues Token" }).WaitForAsync();
    }
}
