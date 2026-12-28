using System.Text;
using System.Text.Json;
using Microsoft.Playwright;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

public sealed class DokumenteMetadataPageTests(Browsers browsers) : DokumenteTest(browsers)
{
    private Task<IFrame> OpenMetadataAsync(string browser, int width = 1280) => OpenDocumentsAsync(browser, "/metadaten", width);

    private static Task PickAsync(IFrame frame, string name, byte[]? content = null)
        => frame.Locator("#metadaten input[type=file]").SetInputFilesAsync(Pdf(name, content ?? new byte[1_200_000]));

    /// <summary>Was das Modul gefunden hat.</summary>
    private void Finds(string type, (string Name, string Value)[] values, params (string Kind, int Count)[] rest) => Answer(
        type: "application/json",
        body: JsonSerializer.SerializeToUtf8Bytes(new
        {
            type, values = values.Select(v => new { name = v.Name, value = v.Value }), remaining = rest.Select(r => new { kind = r.Kind, count = r.Count }),
        }));

    private static async Task<string[]> RowsAsync(IFrame frame) => await frame.EvaluateAsync<string[]>(
        "() => [...document.querySelectorAll('#felder:not([hidden]) dl > div')].map(row => `${row.querySelector('dt').textContent}: ${row.querySelector('dd').textContent}`)");

    private static async Task ShowsAsync(IFrame frame, params string[] expected)
    {
        await frame.WaitForFunctionAsync("() => document.querySelector('#aufhoeren').hidden");
        Assert.Equal(expected, await RowsAsync(frame));
    }

    private static ILocator RemoveAll(IFrame frame) => Button(frame, "Alle entfernen");

    /// <summary>Lesen und Entfernen mit dem echten Modul, bis zur Datei auf der Platte.</summary>
    [Theory, InBoth]
    public async Task Metadata_are_found_and_removed(string browser)
    {
        var frame = await OpenMetadataAsync(browser);
        await PickAsync(frame, "Angebot.pdf", TestPdf.CreateWithMetadata());
        await RemoveAll(frame).WaitForAsync();
        Assert.Contains("Titel: TITEL4711", await RowsAsync(frame));
        Assert.Contains("Autor: AUTOR4711 Größe", await RowsAsync(frame));

        var (name, content) = await DownloadAsync(frame, () => RemoveAll(frame).ClickAsync());

        Assert.Equal("Angebot-bereinigt.pdf", name);
        var text = TestPdf.Unpacked(content);
        Assert.DoesNotContain("TITEL4711", text);
        Assert.DoesNotContain("AUTOR4711", text);
        await Result(frame).GetByText("Heruntergeladen: Angebot-bereinigt.pdf").WaitForAsync();

        await PickAsync(frame, "sauber.pdf", content);
        await frame.WaitForFunctionAsync("() => document.querySelector('#aufhoeren').hidden && document.querySelector('h2').textContent === 'sauber.pdf'");
        Assert.DoesNotContain(await RowsAsync(frame), row => row.StartsWith("Autor", StringComparison.Ordinal) || row.StartsWith("Titel", StringComparison.Ordinal));
    }

    [Theory, InBoth]
    public async Task Known_fields_have_names_and_come_first(string browser)
    {
        Finds("pdf",
        [
            ("Kunde", "Meier"), ("CreationDate", "D:20250102030405+01'00'"), ("Author", "<b>Anna</b>"), ("Title", "Angebot"), ("Creator", "Writer"),
            ("dc:creator", "<b>Anna</b>"), ("dc:subject", "eins, zwei"), ("firma:ort", "Bonn"), ("Thumb", ""),
        ]);
        var frame = await OpenMetadataAsync(browser);

        await PickAsync(frame, "angebot.pdf");

        await ShowsAsync(frame, "Titel: Angebot", "Autor: <b>Anna</b>", "Stichwörter: eins, zwei", "Erstellt: 02.01.2025, 03:04 (UTC+01:00)",
            "Programm: Writer", "Vorschaubild: vorhanden", "Kunde: Meier", "firma:ort: Bonn");
        Assert.Equal(["Weitere Felder"], await frame.Locator("#felder h3").AllTextContentsAsync());
        Assert.Equal("angebot.pdf", await frame.Locator("h2").TextContentAsync());
        Assert.Equal("1,2 MB", await frame.Locator("#zustand").TextContentAsync());
        await HeardAsync(frame.Page, "angebot.pdf: 8 Angaben gefunden");
        Assert.True(await frame.GetByText("Metadaten von Bildern im Dokument prüft die Toolbox nicht.").IsVisibleAsync());
        Assert.Equal("metadata", Assert.Single(Sent).Url);
    }

    [Fact]
    public async Task Same_name_can_mean_something_else()
    {
        var frame = await OpenMetadataAsync(Browsers.Chromium);
        foreach (var (type, name, expected) in new[]
        {
            ("docx", "dc:subject", "Thema"), ("pdf", "dc:subject", "Stichwörter"), ("docx", "dc:description", "Kommentar"), ("pdf", "dc:description", "Thema"),
            ("docx", "cp:lastModifiedBy", "Zuletzt geändert von"), ("docx", "Company", "Firma"), ("pdf", "Leftovers", "Reste gelöschter Inhalte"),
            ("docx", "clbl:siteId", "Kennung der Firma (Microsoft 365)"),
        })
            Assert.Equal(expected, await frame.EvaluateAsync<string>("""
                async ([type, name]) => {
                    const { fieldsOf } = await import(new URL('felder.js', document.baseURI));
                    return fieldsOf({ type, values: [{ name, value: 'x' }] })[0].name;
                }
                """, new[] { type, name }));
    }

    [Theory, InBoth]
    public async Task Dates_are_readable(string browser)
    {
        var frame = await OpenMetadataAsync(browser);
        foreach (var (text, expected) in new[]
        {
            ("D:20250102030405+01'00'", "02.01.2025, 03:04 (UTC+01:00)"), ("D:20250102030405-08'30", "02.01.2025, 03:04 (UTC-08:30)"),
            ("D:20250102030405Z00'00'", "02.01.2025, 03:04 (UTC)"),
            // So schreibt es LibreOffice.
            ("D:20250102030405Z'", "02.01.2025, 03:04 (UTC)"),
            ("D:20250102030405", "02.01.2025, 03:04"), ("D:20250102", "02.01.2025"), ("2025-01-02T03:04:05Z", "02.01.2025, 03:04 (UTC)"),
            ("2025-01-02T03:04:05.123+02:00", "02.01.2025, 03:04 (UTC+02:00)"), ("2025-01-02T03:04:05", "02.01.2025, 03:04"), ("2025-01-02", "02.01.2025"),
            ("D:20251399", "D:20251399"), ("gestern", "gestern"), ("", ""),
        })
            Assert.Equal(expected, await DateAsync(frame, text));
    }

    [Theory]
    [InlineData("en-US", "12/24/2026, 3:04 PM (UTC)")]
    [InlineData("en-GB", "24/12/2026, 15:04 (UTC)")]
    // Weder Deutsch noch Englisch: Die Toolbox spricht dann Englisch, und so stehen auch die Zeiten da.
    [InlineData("fr-FR", "12/24/2026, 3:04 PM (UTC)")]
    public async Task Dates_follow_the_language(string language, string expected)
    {
        Language = language;
        var page = await OpenAsync(Browsers.Chromium, "/m/dokumente/metadaten");
        var iframe = await page.WaitForSelectorAsync("iframe[title=Documents]");
        var frame = (await iframe!.ContentFrameAsync())!;
        await frame.GetByRole(AriaRole.Heading, new() { Name = "Metadata" }).WaitForAsync();

        // Je nach Betriebssystem steht vor PM ein schmales Leerzeichen.
        Assert.Equal(expected, (await DateAsync(frame, "2026-12-24T15:04:05Z")).Replace('\u202f', ' '));
    }

    private static Task<string> DateAsync(IFrame frame, string text)
        => frame.EvaluateAsync<string>("async text => (await import(new URL('felder.js', document.baseURI))).dateText(text)", text);

    [Theory, InBoth]
    public async Task No_metadata_is_said_clearly(string browser)
    {
        Finds("docx", []);
        var frame = await OpenMetadataAsync(browser);

        await PickAsync(frame, "leer.docx");

        await frame.GetByText("Dieses Dokument enthält keine Metadaten.").WaitForAsync();
        Assert.Equal(0, await RemoveAll(frame).CountAsync());
        await HeardAsync(frame.Page, "leer.docx: keine Metadaten");
    }

    [Fact]
    public async Task What_stays_is_named_with_its_count()
    {
        var frame = await OpenMetadataAsync(Browsers.Chromium);
        foreach (var (rest, expected) in new[]
        {
            ("comments=3 changes=1", "3 Kommentare, 1 Änderung"),
            ("annotations=1 attachments=2 signatures=1", "1 Anmerkung, 2 Anhänge, 1 Unterschrift"),
            ("people=2 variables=2 templates=1 customData=1", "2 Einträge im Personenverzeichnis, 2 Dokumentvariablen, 1 Pfad zur Vorlage, 1 Zusatzdatei (customXml)"),
            ("paths=2 mailMerge=1 editors=2 tasks=1 printers=1 other=3", "2 Pfade zu anderen Dateien, 1 Datenquelle für Serienbriefe, 2 Bearbeitungsrechte, 1 Aufgabe, 1 Druckereinstellung, 3 weitere Stellen"),
            ("paths=1 mailMerge=2 editors=1 tasks=2 printers=2 other=1", "1 Pfad zu einer anderen Datei, 2 Datenquellen für Serienbriefe, 1 Bearbeitungsrecht, 2 Aufgaben, 2 Druckereinstellungen, 1 weitere Stelle"),
            ("neues=4 constructor=1", "4 × neues, 1 × constructor"),
        })
        {
            Finds("docx", [], [.. rest.Split(' ').Select(r => r.Split('=')).Select(r => (r[0], int.Parse(r[1], System.Globalization.CultureInfo.InvariantCulture)))]);
            await PickAsync(frame, "a.docx");
            await ShowsAsync(frame);
            Assert.Equal($"Nicht entfernt: {expected}. Darin können Namen stehen.", await frame.Locator(".uebrig").TextContentAsync());
        }
    }

    [Theory, InBoth]
    public async Task Removing_downloads_under_the_old_name(string browser)
    {
        var frame = await OpenMetadataAsync(browser);
        foreach (var (name, type, expected) in new[]
        {
            ("Mein Brief.v2.docx", "docx", "Mein Brief.v2-bereinigt.docx"), ("SCAN.PDF", "pdf", "SCAN-bereinigt.PDF"),
            // Entscheidend ist der Inhalt, nicht die Endung.
            ("ohne-endung", "pdf", "ohne-endung-bereinigt.pdf"),
        })
        {
            Finds(type, [("Author", "Anna")], ("comments", 1));
            await PickAsync(frame, name);
            await RemoveAll(frame).WaitForAsync();
            await ShowsAsync(frame, "Autor: Anna");
            Sent.Clear();
            Answer(body: [1, 2, 3], type: type == "pdf" ? "application/pdf" : "application/vnd.openxmlformats-officedocument.wordprocessingml.document");

            var (saved, content) = await DownloadAsync(frame, () => RemoveAll(frame).ClickAsync());

            Assert.Equal(SavedAs(browser, expected), SavedAs(browser, saved));
            Assert.Equal([1, 2, 3], content);
            Assert.Equal($"metadata/remove?type={type}", Assert.Single(Sent).Url);
            await Result(frame).GetByText($"Heruntergeladen: {expected}").WaitForAsync();
            Assert.True(await frame.GetByText("Das Original auf deinem Gerät enthält die Metadaten noch.").IsVisibleAsync());
            // Was in der neuen Datei noch steht, muss gerade jetzt zu sehen sein.
            Assert.True(await frame.GetByText("Nicht entfernt: 1 Kommentar.").IsVisibleAsync());
            await HeardAsync(frame.Page, $"Fertig: {expected}");
        }
    }

    [Theory, InBoth]
    public async Task Incomplete_removal_is_no_success(string browser)
    {
        Finds("pdf", [("Author", "Anna")]);
        var frame = await OpenMetadataAsync(browser);
        await PickAsync(frame, "a.pdf");
        await RemoveAll(frame).WaitForAsync();
        var downloads = 0;
        frame.Page.Download += (_, _) => downloads++;
        Answer(500, detail: "Die Metadaten ließen sich nicht vollständig entfernen.");

        await RemoveAll(frame).ClickAsync();

        await AlertsAsync(frame, "Die Metadaten ließen sich nicht vollständig entfernen.");
        Assert.Equal(0, downloads);
        Assert.Equal(0, await Result(frame).CountAsync());
        await ShowsAsync(frame, "Autor: Anna");
    }

    /// <summary>Auch wenn die Antwort für das alte erst nach der für das neue kommt.</summary>
    [Theory, InBoth]
    public async Task New_document_replaces_the_old_one(string browser)
    {
        var gate = new TaskCompletionSource();
        Answer(gate: gate.Task);
        var frame = await OpenMetadataAsync(browser);
        await PickAsync(frame, "alt.pdf");
        await frame.GetByText("1,2 MB, Wird gelesen …").WaitForAsync();
        await EventuallyAsync(() => !Sent.IsEmpty, "Nichts kam an.");
        var next = new TaskCompletionSource();
        Finds("pdf", [("Author", "Neu")]);
        var answer = Intercept!;
        Intercept = async (http, pipeline) =>
        {
            await next.Task;
            await answer(http, pipeline);
        };

        await PickAsync(frame, "neu.pdf");
        await Task.Delay(300, Ct);
        // Das Ende des alten räumt nicht auf, was schon zum neuen gehört.
        Assert.True(await frame.GetByText("1,2 MB, Wird gelesen …").IsVisibleAsync());
        Assert.True(await Button(frame, "Abbrechen").IsVisibleAsync());
        next.SetResult();
        await RemoveAll(frame).WaitForAsync();
        gate.SetResult();
        await Task.Delay(300, Ct);

        await ShowsAsync(frame, "Autor: Neu");
        Assert.Equal("neu.pdf", await frame.Locator("h2").TextContentAsync());
        Assert.Equal(0, await Alert(frame).CountAsync());
    }

    [Theory, InBoth]
    public async Task New_document_while_removing_gets_no_file_of_the_old_one(string browser)
    {
        Finds("pdf", [("Author", "Anna")]);
        var frame = await OpenMetadataAsync(browser);
        await PickAsync(frame, "alt.pdf");
        await RemoveAll(frame).WaitForAsync();
        var downloads = 0;
        frame.Page.Download += (_, _) => downloads++;
        var gate = new TaskCompletionSource();
        Sent.Clear();
        Answer(gate: gate.Task);
        await RemoveAll(frame).ClickAsync();
        await EventuallyAsync(() => !Sent.IsEmpty, "Nichts kam an.");
        Assert.Equal("true", await frame.Locator("#entfernen").GetAttributeAsync("aria-disabled"));
        await frame.Locator("#entfernen").DispatchEventAsync("click");
        Assert.Single(Sent);

        Finds("pdf", [("Author", "Neu")]);
        await PickAsync(frame, "neu.pdf");
        gate.SetResult();

        await frame.GetByText("Neu", new() { Exact = true }).WaitForAsync();
        await Task.Delay(300, Ct);
        Assert.Equal(0, downloads);
        Assert.Equal(0, await Result(frame).CountAsync());
        Assert.Equal("neu.pdf", await frame.Locator("h2").TextContentAsync());
    }

    [Theory, InBoth]
    public async Task Cancelling_keeps_the_focus(string browser)
    {
        var gate = new TaskCompletionSource();
        Answer(gate: gate.Task);
        var frame = await OpenMetadataAsync(browser);
        await PickAsync(frame, "a.pdf");
        await Button(frame, "Abbrechen").ClickAsync();
        await frame.WaitForFunctionAsync("() => document.querySelector('.dokument').hidden");
        Assert.Equal("Dokument auswählen", await FocusAsync(frame));

        Finds("pdf", [("Author", "Anna")]);
        await PickAsync(frame, "a.pdf");
        await RemoveAll(frame).WaitForAsync();
        Answer(gate: gate.Task);
        await RemoveAll(frame).ClickAsync();
        await Button(frame, "Abbrechen").ClickAsync();
        await ShowsAsync(frame, "Autor: Anna");
        Assert.Equal("entfernen", await FocusAsync(frame));
        Assert.Equal(0, await Alert(frame).CountAsync());
        gate.SetResult();
    }

    [Theory, InBoth]
    public async Task Only_one_document_and_not_too_large(string browser)
    {
        Finds("pdf", [("Author", "Anna")]);
        var frame = await OpenMetadataAsync(browser);
        await PickAsync(frame, "a.pdf");
        await RemoveAll(frame).WaitForAsync();

        await frame.EvaluateAsync("""
            () => {
                const data = new DataTransfer();
                for (const name of ['b.pdf', 'c.pdf'])
                    data.items.add(new File(['x'], name, { type: 'application/pdf' }));
                document.querySelector('#metadaten .kit-drop').dispatchEvent(new DragEvent('drop', { bubbles: true, cancelable: true, dataTransfer: data }));
            }
            """);
        await AlertsAsync(frame, "Bitte nur ein Dokument auf einmal.");
        Assert.Equal("a.pdf", await frame.Locator("h2").TextContentAsync());

        await frame.Locator("#metadaten input[type=file]").SetInputFilesAsync(OwnFile("c.pdf", 30_000_001));
        await AlertsAsync(frame, "Mehr als 30 MB gehen nicht.");
        Assert.Empty(await RowsAsync(frame));
        Assert.Single(Sent);
    }

    [Theory, InBoth]
    public async Task Problems_are_explained(string browser)
    {
        const string unreachable = "Die Toolbox ist gerade nicht erreichbar. Wähl das Dokument noch einmal aus.";
        var frame = await OpenMetadataAsync(browser);
        foreach (var (status, detail, expected) in new[]
        {
            (504, null, unreachable), (530, null, unreachable), (418, null, "Unerwartete Antwort (Status 418)."),
            (413, null, "Der Reverse Proxy lässt so große Dateien nicht durch (client_max_body_size)."), (400, "Das Dokument ist geschützt.", "Das Dokument ist geschützt."),
        })
        {
            Answer(status, detail: detail);
            await FailsAsync(expected);
        }
        // Ohne lesbare Antwort ist nichts gelesen, also auch nichts „ohne Metadaten“.
        Answer(body: Encoding.UTF8.GetBytes("""{"type":"pdf","val"""), type: "application/json");
        await FailsAsync("Die Antwort kam nicht vollständig an. Wähl das Dokument noch einmal aus.");
        Answer(body: [], type: "text/html");
        await FailsAsync("Unerwartete Antwort (Status 500).");
        Intercept = null;
        await StayAsync(frame);
        EndSession();
        await FailsAsync("Deine Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und versuche es hier noch einmal.");

        async Task FailsAsync(string expected)
        {
            await PickAsync(frame, "a.pdf");
            await AlertsAsync(frame, expected);
            Assert.False(await frame.GetByText("enthält keine Metadaten").IsVisibleAsync());
            Assert.Equal(0, await RemoveAll(frame).CountAsync());
        }
    }

    [Theory]
    [InlineData("pdf", true)]
    [InlineData("docx", false)]
    public async Task Only_a_pdf_can_lose_its_archive_format(string type, bool expected)
    {
        Finds(type, [("Author", "Anna")]);
        var frame = await OpenMetadataAsync(Browsers.Chromium);

        await PickAsync(frame, $"a.{type}");

        await RemoveAll(frame).WaitForAsync();
        Assert.Equal(expected, await frame.GetByText("Aus einem PDF/A wird ein normales PDF.").IsVisibleAsync());
        Assert.True(await frame.GetByText("Eine digitale Unterschrift wird dadurch ungültig.").IsVisibleAsync());
    }

    [Fact]
    public async Task Many_values_are_not_silently_cut()
    {
        Finds("docx", [.. Enumerable.Range(0, 300).Select(i => ($"n{i}", "x"))]);
        var frame = await OpenMetadataAsync(Browsers.Chromium);

        await PickAsync(frame, "a.docx");

        await frame.GetByText("Gezeigt sind nur die ersten 300 Angaben. Entfernt werden alle.").WaitForAsync();
    }

    [Theory, InBoth]
    public async Task Nothing_overflows_on_a_phone(string browser)
    {
        Finds("pdf", [("Author", new string('x', 300)), (new string('n', 100), "eins\nzwei")], ("comments", 3));
        var frame = await OpenMetadataAsync(browser, 390);

        await PickAsync(frame, $"{new string('x', 120)}.pdf");

        await RemoveAll(frame).WaitForAsync();
        await FitsAsync(frame);
    }
}
