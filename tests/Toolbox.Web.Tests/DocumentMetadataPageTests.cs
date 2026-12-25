using System.Globalization;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Toolbox.Client;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

/// <summary>Die Seite ohne Browser: was DocumentMetadata.razor.js täte, ist nachgestellt.</summary>
public sealed class DocumentMetadataPageTests : WebTest
{
    private readonly BunitJSModuleInterop _script;

    public DocumentMetadataPageTests()
    {
        Api.OtherModules.Add(new ModuleInfo("dokumente", true));
        _script = JSInterop.SetupModule("./Pages/DocumentMetadata.razor.js");
        foreach (var function in new[] { "attach", "detach", "download" })
            _script.SetupVoid(function, _ => true).SetVoidResult();
    }

    private IRenderedComponent<DocumentMetadata> Open()
    {
        var page = Render<DocumentMetadata>();
        page.WaitForAssertion(() => Assert.Contains("GET /api/modules", Api.Requests));
        return page;
    }

    private static void Pick(IRenderedComponent<DocumentMetadata> page, string name, long size = 1_200_000, int count = 1)
        => page.InvokeAsync(() => { _ = page.Instance.OpenAsync(name, size, count); }).GetAwaiter().GetResult();

    private JSRuntimeInvocationHandler<DocumentResult> Reading() => _script.Setup<DocumentResult>("read");

    private JSRuntimeInvocationHandler<DocumentResult> Removing(string type = "pdf")
        => _script.Setup<DocumentResult>("remove", type);

    private static DocumentResult Found(string type, (string Name, string Value)[] values, params (string Kind, int Count)[] rest)
        => new(200, null, new DocumentInfo(
            type, [.. values.Select(v => new DocumentValue(v.Name, v.Value))], [.. rest.Select(r => new DocumentRest(r.Kind, r.Count))]));

    private static string[] Rows(IRenderedComponent<DocumentMetadata> page)
        => [.. page.FindAll("dl > div").Select(row => $"{row.QuerySelector("dt")!.TextContent}: {row.QuerySelector("dd")!.TextContent}")];

    private static string Alert(IRenderedComponent<DocumentMetadata> page) => page.Find("[role=alert]").TextContent;

    [Fact]
    public void Known_fields_have_german_names_and_come_first()
    {
        Reading().SetResult(Found("pdf",
        [
            ("Kunde", "Meier"), ("CreationDate", "D:20250102030405+01'00'"), ("Author", "Anna"), ("Title", "Angebot"), ("Creator", "Writer"),
            ("dc:creator", "Anna"), ("dc:subject", "eins, zwei"), ("firma:ort", "Bonn"), ("Thumb", ""),
        ]));
        var said = Announcements();
        var page = Open();

        Pick(page, "angebot.pdf");

        page.WaitForAssertion(() => Assert.Equal(
            [
                "Titel: Angebot", "Autor: Anna", "Stichwörter: eins, zwei", "Erstellt: 02.01.2025, 03:04 (UTC+01:00)", "Programm: Writer",
                "Vorschaubild: vorhanden", "Kunde: Meier", "firma:ort: Bonn",
            ],
            Rows(page)));
        Assert.Equal(["Weitere Felder"], page.FindAll("h3").Select(h => h.TextContent));
        Assert.Contains("angebot.pdf", page.Find("h2").TextContent);
        Assert.Contains("1,2 MB", page.Markup);
        Assert.Equal(["angebot.pdf: 8 Angaben gefunden"], said);
        Assert.Contains("Metadaten von Bildern im Dokument prüft die Toolbox nicht.", page.Markup);
    }

    [Theory]
    [InlineData("docx", "dc:subject", "Thema")]
    [InlineData("pdf", "dc:subject", "Stichwörter")]
    [InlineData("docx", "dc:description", "Kommentar")]
    [InlineData("pdf", "dc:description", "Thema")]
    [InlineData("docx", "cp:lastModifiedBy", "Zuletzt geändert von")]
    [InlineData("docx", "Company", "Firma")]
    [InlineData("pdf", "Leftovers", "Reste gelöschter Inhalte")]
    [InlineData("docx", "clbl:siteId", "Kennung der Firma (Microsoft 365)")]
    public void Same_name_can_mean_something_else(string type, string name, string expected)
    {
        Reading().SetResult(Found(type, [(name, "x")]));
        var page = Open();

        Pick(page, $"a.{type}");

        page.WaitForAssertion(() => Assert.Equal([$"{expected}: x"], Rows(page)));
    }

    [Theory]
    [InlineData("D:20250102030405+01'00'", "02.01.2025, 03:04 (UTC+01:00)")]
    [InlineData("D:20250102030405-08'30", "02.01.2025, 03:04 (UTC-08:30)")]
    [InlineData("D:20250102030405Z00'00'", "02.01.2025, 03:04 (UTC)")]
    // So schreibt es LibreOffice.
    [InlineData("D:20250102030405Z'", "02.01.2025, 03:04 (UTC)")]
    [InlineData("D:20250102030405", "02.01.2025, 03:04")]
    [InlineData("D:20250102", "02.01.2025")]
    [InlineData("2025-01-02T03:04:05Z", "02.01.2025, 03:04 (UTC)")]
    [InlineData("2025-01-02T03:04:05.123+02:00", "02.01.2025, 03:04 (UTC+02:00)")]
    [InlineData("2025-01-02T03:04:05", "02.01.2025, 03:04")]
    [InlineData("2025-01-02", "02.01.2025")]
    [InlineData("D:20251399", "D:20251399")]
    [InlineData("gestern", "gestern")]
    [InlineData("", "")]
    public void Dates_are_readable(string text, string expected)
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal(expected, DocumentDate.Text(text));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void No_metadata_is_said_clearly()
    {
        Reading().SetResult(Found("docx", []));
        var said = Announcements();
        var page = Open();

        Pick(page, "leer.docx");

        page.WaitForAssertion(() => Assert.Contains("Dieses Dokument enthält keine Metadaten.", page.Markup));
        Assert.False(HasButton(page, "Alle entfernen"));
        Assert.Equal(["leer.docx: keine Metadaten"], said);
    }

    [Theory]
    [InlineData("comments=3 changes=1", "Nicht entfernt: 3 Kommentare, 1 Änderung. Darin können Namen stehen.")]
    [InlineData("annotations=1 attachments=2 signatures=1", "Nicht entfernt: 1 Anmerkung, 2 Anhänge, 1 Unterschrift. Darin können Namen stehen.")]
    [InlineData("people=2 variables=2 templates=1 customData=1", "Nicht entfernt: 2 Einträge im Personenverzeichnis, 2 Dokumentvariablen, 1 Pfad zur Vorlage, 1 Zusatzdatei (customXml). Darin können Namen stehen.")]
    [InlineData("paths=2 mailMerge=1 editors=2 tasks=1 printers=1 other=3", "Nicht entfernt: 2 Pfade zu anderen Dateien, 1 Datenquelle für Serienbriefe, 2 Bearbeitungsrechte, 1 Aufgabe, 1 Druckereinstellung, 3 weitere Stellen. Darin können Namen stehen.")]
    [InlineData("paths=1 mailMerge=2 editors=1 tasks=2 printers=2 other=1", "Nicht entfernt: 1 Pfad zu einer anderen Datei, 2 Datenquellen für Serienbriefe, 1 Bearbeitungsrecht, 2 Aufgaben, 2 Druckereinstellungen, 1 weitere Stelle. Darin können Namen stehen.")]
    [InlineData("neues=4", "Nicht entfernt: 4 × neues. Darin können Namen stehen.")]
    public void What_stays_is_named_with_its_count(string rest, string expected)
    {
        Reading().SetResult(Found("docx", [], [.. rest.Split(' ').Select(r => (r.Split('=')[0], int.Parse(r.Split('=')[1], CultureInfo.InvariantCulture)))]));
        var page = Open();

        Pick(page, "a.docx");

        page.WaitForAssertion(() => Assert.Equal(expected, page.Find(".uebrig").TextContent));
    }

    [Theory]
    [InlineData("Mein Brief.v2.docx", "docx", "Mein Brief.v2-bereinigt.docx")]
    [InlineData("SCAN.PDF", "pdf", "SCAN-bereinigt.PDF")]
    // Entscheidend ist der Inhalt, nicht die Endung.
    [InlineData("ohne-endung", "pdf", "ohne-endung-bereinigt.pdf")]
    public void Removing_downloads_under_the_old_name(string name, string type, string expected)
    {
        Reading().SetResult(Found(type, [("Author", "Anna")], ("comments", 1)));
        Removing(type).SetResult(new DocumentResult(200, null, null));
        var said = Announcements();
        var page = Open();
        Pick(page, name);
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Alle entfernen")));

        Button(page, "Alle entfernen").Click();

        page.WaitForAssertion(() => Assert.Equal([expected], Assert.Single(_script.Invocations["download"]).Arguments));
        Assert.Contains($"Heruntergeladen: {expected}", page.Find("[aria-label=Ergebnis]").TextContent);
        Assert.Contains("Das Original auf deinem Gerät enthält die Metadaten noch.", page.Markup);
        // Was in der neuen Datei noch steht, muss gerade jetzt zu sehen sein.
        Assert.Contains("Nicht entfernt: 1 Kommentar.", page.Markup);
        Assert.Equal($"Fertig: {expected}", said[^1]);
    }

    [Fact]
    public void Incomplete_removal_is_no_success()
    {
        Reading().SetResult(Found("pdf", [("Author", "Anna")]));
        Removing().SetResult(new DocumentResult(500, "Die Metadaten ließen sich nicht vollständig entfernen.", null));
        var page = Open();
        Pick(page, "a.pdf");
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Alle entfernen")));

        Button(page, "Alle entfernen").Click();

        page.WaitForAssertion(() => Assert.Equal("Die Metadaten ließen sich nicht vollständig entfernen.", Alert(page)));
        Assert.Empty(_script.Invocations["download"]);
        Assert.Empty(page.FindAll("[aria-label=Ergebnis]"));
        Assert.Equal(["Autor: Anna"], Rows(page));
    }

    [Fact]
    public async Task New_document_replaces_the_old_one_even_if_its_answer_comes_later()
    {
        // Beide Anfragen laufen zugleich; beantwortet werden sie in umgekehrter Reihenfolge.
        var answers = new List<TaskCompletionSource<DocumentResult>>();
        Services.AddSingleton<IJSRuntime>(new Answering(answers));
        var page = Render<DocumentMetadata>();
        page.WaitForAssertion(() => Assert.Contains("GET /api/modules", Api.Requests));
        Pick(page, "alt.pdf");
        page.WaitForAssertion(() => Assert.Contains("Wird gelesen …", page.Markup));
        Pick(page, "neu.pdf");
        Assert.Equal(2, answers.Count);

        await page.InvokeAsync(() => answers[1].SetResult(Found("pdf", [("Author", "Neu")])));
        page.WaitForAssertion(() => Assert.Equal(["Autor: Neu"], Rows(page)));
        await page.InvokeAsync(() => answers[0].SetResult(Found("pdf", [("Author", "Alt")])));
        await page.InvokeAsync(() => { });

        Assert.Equal(["Autor: Neu"], Rows(page));
        Assert.Contains("neu.pdf", page.Find("h2").TextContent);
        Assert.DoesNotContain("alt.pdf", page.Markup);
    }

    /// <summary>Lässt jede Anfrage einzeln beantworten; bUnit gäbe allen dieselbe Antwort.</summary>
    private sealed class Answering(List<TaskCompletionSource<DocumentResult>> answers) : IJSRuntime, IJSObjectReference
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => AnswerAsync<T>(this, answers, identifier);

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken ct, object?[]? args)
            => AnswerAsync<T>(this, answers, identifier);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // Außerhalb der Klasse: Darin hielte der Analyzer den Aufruf für einen ins echte JavaScript.
    private static async ValueTask<T> AnswerAsync<T>(
        object script, List<TaskCompletionSource<DocumentResult>> answers, string function)
    {
        if (function == "import")
            return (T)script;
        if (function != "read")
            return default!;
        var answer = new TaskCompletionSource<DocumentResult>();
        answers.Add(answer);
        return (T)(object)await answer.Task;
    }

    [Fact]
    public void New_document_while_removing_gets_no_file_of_the_old_one()
    {
        Reading().SetResult(Found("pdf", [("Author", "Anna")]));
        var removing = Removing();
        var page = Open();
        Pick(page, "alt.pdf");
        page.WaitForAssertion(() => Assert.True(HasButton(page, "Alle entfernen")));
        Button(page, "Alle entfernen").Click();
        Assert.Equal("true", Button(page, "Alle entfernen").GetAttribute("aria-disabled"));
        Button(page, "Alle entfernen").Click();
        Assert.Single(_script.Invocations["remove"]);

        Pick(page, "neu.pdf");
        removing.SetResult(new DocumentResult(200, null, null));

        page.WaitForAssertion(() => Assert.Contains("neu.pdf", page.Find("h2").TextContent));
        Assert.Empty(_script.Invocations["download"]);
        Assert.Empty(page.FindAll("[aria-label=Ergebnis]"));
    }

    [Fact]
    public void Only_one_document_and_not_too_large()
    {
        Reading().SetResult(Found("pdf", [("Author", "Anna")]));
        var page = Open();
        Pick(page, "a.pdf");
        page.WaitForAssertion(() => Assert.Single(Rows(page)));

        Pick(page, "b.pdf", count: 2);
        Assert.Equal("Bitte nur ein Dokument auf einmal.", Alert(page));
        Assert.Contains("a.pdf", page.Find("h2").TextContent);

        Pick(page, "c.pdf", size: 30_000_001);
        Assert.Equal("Mehr als 30 MB gehen nicht.", Alert(page));
        Assert.Empty(Rows(page));
        Assert.Single(_script.Invocations["read"]);
    }

    [Theory]
    [InlineData(-2, null, "Die Antwort kam nicht vollständig an. Wähl das Dokument noch einmal aus.")]
    [InlineData(-3, null, "Die Datei lässt sich nicht mehr lesen. Wähl sie neu aus.")]
    [InlineData(0, null, "Die Toolbox ist gerade nicht erreichbar. Wähl das Dokument noch einmal aus.")]
    [InlineData(504, null, "Die Toolbox ist gerade nicht erreichbar. Wähl das Dokument noch einmal aus.")]
    [InlineData(401, null, "Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an. Wähl das Dokument noch einmal aus.")]
    [InlineData(403, null, "Dafür fehlt die Berechtigung.")]
    [InlineData(404, null, "Das Modul „dokumente“ ist nicht aktiv.")]
    [InlineData(413, null, "Der Reverse Proxy lässt so große Dateien nicht durch (client_max_body_size).")]
    [InlineData(418, null, "Unerwartete Antwort (Status 418).")]
    [InlineData(400, "Das Dokument ist geschützt.", "Das Dokument ist geschützt.")]
    // Ohne Inhalt ist nichts gelesen, also auch nichts „ohne Metadaten“.
    [InlineData(200, null, "Unerwartete Antwort (Status 200).")]
    public void Problems_are_explained(int status, string? detail, string expected)
    {
        Reading().SetResult(new DocumentResult(status, detail, null));
        var page = Open();

        Pick(page, "a.pdf");

        page.WaitForAssertion(() => Assert.Equal(expected, Alert(page)));
        Assert.DoesNotContain("enthält keine Metadaten", page.Markup);
        Assert.False(HasButton(page, "Alle entfernen"));
    }

    [Theory]
    [InlineData("pdf", true)]
    [InlineData("docx", false)]
    public void Only_a_pdf_can_lose_its_archive_format(string type, bool expected)
    {
        Reading().SetResult(Found(type, [("Author", "Anna")]));
        var page = Open();

        Pick(page, $"a.{type}");

        page.WaitForAssertion(() => Assert.True(HasButton(page, "Alle entfernen")));
        Assert.Equal(expected, page.Markup.Contains("Aus einem PDF/A wird ein normales PDF.", StringComparison.Ordinal));
    }

    [Fact]
    public void Many_values_are_not_silently_cut()
    {
        Reading().SetResult(Found("docx", [.. Enumerable.Range(0, 300).Select(i => ($"n{i}", "x"))]));
        var page = Open();

        Pick(page, "a.docx");

        page.WaitForAssertion(() => Assert.Contains("Gezeigt sind nur die ersten 300 Angaben. Entfernt werden alle.", page.Markup));
    }

    [Fact]
    public void Inactive_module_is_explained()
    {
        Api.OtherModules.Clear();
        var page = Render<DocumentMetadata>();

        page.WaitForAssertion(() => Assert.Contains("Das Modul „dokumente“ ist nicht verfügbar.", page.Markup));
    }

    [Fact]
    public void Missing_script_is_explained()
    {
        JSInterop.SetupModule("./Pages/DocumentMetadata.razor.js").SetupVoid("attach", _ => true).SetException(new JSException("x"));

        var page = Render<DocumentMetadata>();

        page.WaitForAssertion(() => Assert.Equal("Die Seite ist nicht vollständig geladen. Lade sie neu.", Alert(page)));
    }

    [Fact]
    public async Task Leaving_the_page_forgets_the_document()
    {
        var page = Open();

        await page.Instance.DisposeAsync();

        Assert.Single(_script.Invocations["detach"]);
    }
}
