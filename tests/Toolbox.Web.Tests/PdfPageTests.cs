using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Toolbox.Client;
using Toolbox.Web.Layout;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

/// <summary>Die Seite ohne Browser: was Pdf.razor.js täte, ist nachgestellt.</summary>
public sealed class PdfPageTests : WebTest
{
    private readonly BunitJSModuleInterop _script;

    public PdfPageTests()
    {
        Api.OtherModules.Add(new ModuleInfo("dokumente", true));
        _script = JSInterop.SetupModule("./Pages/Pdf.razor.js");
        foreach (var function in new[] { "attach", "detach", "remove", "abort", "forget", "download" })
            _script.SetupVoid(function, _ => true).SetVoidResult();
    }

    private IRenderedComponent<Pdf> Open(params string[] files)
    {
        var page = Render<Pdf>();
        page.WaitForAssertion(() => Assert.Contains("GET /api/modules", Api.Requests));
        if (files.Length > 0)
            Add(page, [.. files.Select((name, index) => new PickedFile(index + 1, name, 100_000 * (index + 1)))]);
        return page;
    }

    private static void Add(IRenderedComponent<Pdf> page, params PickedFile[] files)
        => page.InvokeAsync(() => page.Instance.AddAsync(files)).GetAwaiter().GetResult();

    private void Answers(int status = 200, long size = 2_100_000, string? detail = null)
        => _script.Setup<PdfResult>("run", _ => true).SetResult(new PdfResult(status, size, detail));

    private static void Choose(IRenderedComponent<Pdf> page, string label)
        => page.FindAll(".auswahl label").Single(l => l.TextContent.Trim() == label).QuerySelector("input")!.Change("on");

    private static void TypePages(IRenderedComponent<Pdf> page, string text) => page.Find("label.feld input").Input(text);

    private static void Start(IRenderedComponent<Pdf> page)
    {
        Button(page, "Start").Click();
        page.WaitForAssertion(() => Assert.False(HasButton(page, "Abbrechen")));
    }

    private static string[] Names(IRenderedComponent<Pdf> page)
        => [.. page.FindAll("li strong").Select(name => name.TextContent)];

    private static string Alert(IRenderedComponent<Pdf> page) => page.Find("[role=alert]").TextContent;

    private static string Footer(IRenderedComponent<Pdf> page) => page.Find(".neu-fuss .nebentext").TextContent;

    /// <summary>Welche Dateien in welcher Reihenfolge wohin gingen.</summary>
    private (int[] Files, string Url) Sent()
    {
        var arguments = Assert.Single(_script.Invocations["run"]).Arguments;
        return (Assert.IsType<int[]>(arguments[0]), Assert.IsType<string>(arguments[1]));
    }

    /// <summary>Woran .NET ein Element erkennt. Vorher merken: Nach dem nächsten Zeichnen nennt bUnit es nicht mehr.</summary>
    private static string Reference(IElement element)
        => Assert.IsType<string>(element.GetAttribute("blazor:elementReference") is { Length: > 0 } id ? id : null);

    private void AssertFocus(string expected)
        => Assert.Equal(expected, Assert.IsType<ElementReference>(
            JSInterop.Invocations["Blazor._internal.domWrapper.focus"][^1].Arguments[0]).Id);

    [Fact]
    public void Merging_is_the_default_and_follows_the_list()
    {
        Answers();
        var said = Announcements();
        var page = Open("a.pdf", "b.pdf", "c.pdf");
        Assert.True(page.Find("input[type=radio]").HasAttribute("checked"));

        Start(page);

        Assert.Equal([1, 2, 3], Sent().Files);
        Assert.Equal("api/dokumente/pdf/merge?sizes=100000-200000-300000", Sent().Url);
        Assert.Contains("zusammengefuegt.pdf", page.Find("[aria-label=Ergebnis]").TextContent);
        Assert.Contains("2,1 MB", page.Find("[aria-label=Ergebnis]").TextContent);
        Assert.Equal(["Fertig: zusammengefuegt.pdf, 2,1 MB"], said);
        Button(page, "Herunterladen").Click();
        Assert.Equal(["zusammengefuegt.pdf"], Assert.Single(_script.Invocations["download"]).Arguments);
    }

    [Fact]
    public void Order_can_be_changed_with_buttons_and_the_focus_follows()
    {
        Answers();
        var said = Announcements();
        var page = Open("a.pdf", "rechnung.pdf", "c.pdf");
        var upOfC = Reference(Button(page.FindAll("li")[2], "Nach oben"));
        var downOfC = Reference(Button(page.FindAll("li")[2], "Nach unten"));
        var upOfA = Reference(Button(page.FindAll("li")[0], "Nach oben"));

        Button(page.FindAll("li")[2], "Nach oben").Click();
        Assert.Equal(["a.pdf", "c.pdf", "rechnung.pdf"], Names(page));
        AssertFocus(upOfC);
        // Ganz oben geht es nicht weiter, ein gesperrter Knopf verlöre den Fokus.
        Button(page.FindAll("li")[1], "Nach oben").Click();
        Assert.Equal(["c.pdf", "a.pdf", "rechnung.pdf"], Names(page));
        AssertFocus(downOfC);
        Button(page.FindAll("li")[1], "Nach unten").Click();
        AssertFocus(upOfA);

        Assert.Equal(["c.pdf ist jetzt 2 von 3", "c.pdf ist jetzt 1 von 3", "a.pdf ist jetzt 3 von 3"], said);
        Assert.True(Button(page.FindAll("li")[0], "Nach oben").HasAttribute("disabled"));
        Assert.True(Button(page.FindAll("li")[2], "Nach unten").HasAttribute("disabled"));
        Start(page);
        Assert.Equal([3, 2, 1], Sent().Files);
        Assert.EndsWith("sizes=300000-200000-100000", Sent().Url);
    }

    [Theory]
    [InlineData(1, 3, true, new[] { "b.pdf", "c.pdf", "a.pdf" })]
    [InlineData(1, 3, false, new[] { "b.pdf", "a.pdf", "c.pdf" })]
    [InlineData(3, 1, false, new[] { "c.pdf", "a.pdf", "b.pdf" })]
    [InlineData(3, 1, true, new[] { "a.pdf", "c.pdf", "b.pdf" })]
    [InlineData(2, 2, true, new[] { "a.pdf", "b.pdf", "c.pdf" })]
    [InlineData(2, 9, true, new[] { "a.pdf", "b.pdf", "c.pdf" })]
    public void Order_can_be_changed_with_the_mouse(int id, int target, bool after, string[] expected)
    {
        var page = Open("a.pdf", "b.pdf", "c.pdf");
        Assert.All(page.FindAll("li"), row => Assert.Equal("true", row.GetAttribute("draggable")));

        page.InvokeAsync(() => page.Instance.DropAsync(id, target, after));

        page.WaitForAssertion(() => Assert.Equal(expected, Names(page)));
    }

    [Fact]
    public void Order_only_matters_for_merging()
    {
        var page = Open("a.pdf", "b.pdf");

        Choose(page, "Komprimieren");

        Assert.False(HasButton(page, "Nach oben"));
        Assert.All(page.FindAll("li"), row => Assert.Equal("false", row.GetAttribute("draggable")));
    }

    [Theory]
    [InlineData("Zusammenfügen", 0, "Wähl zuerst mindestens zwei PDFs aus.")]
    [InlineData("Zusammenfügen", 1, "Zum Zusammenfügen fehlt noch ein PDF.")]
    [InlineData("Trennen", 0, "Wähl zuerst ein PDF aus.")]
    [InlineData("Trennen", 2, "Trennen geht nur mit einem PDF. Entferne die übrigen.")]
    [InlineData("Drehen", 3, "Drehen geht nur mit einem PDF. Entferne die übrigen.")]
    [InlineData("Komprimieren", 2, "Komprimieren geht nur mit einem PDF. Entferne die übrigen.")]
    public void Wrong_number_of_files_is_explained_and_nothing_is_sent(string task, int count, string expected)
    {
        var page = Open([.. Enumerable.Range(1, count).Select(n => $"{n}.pdf")]);
        Choose(page, task);
        if (count > 0)
            Assert.Equal(expected, Footer(page));

        Button(page, "Start").Click();

        Assert.Equal(expected, Alert(page));
        Assert.NotEqual(expected, Footer(page));
        Assert.Empty(_script.Invocations["run"]);
        Assert.Equal(count, page.FindAll("li").Count);
    }

    [Fact]
    public void More_than_30_megabytes_are_not_sent()
    {
        Answers();
        var page = Open();
        Add(page, new PickedFile(1, "a.pdf", 29_000_000), new PickedFile(2, "b.pdf", 2_200_000));

        Button(page, "Start").Click();

        // Mit der Summe stünde knapp darüber "30 MB, erlaubt sind 30 MB" da; sie steht ohnehin daneben.
        Assert.Equal("Mehr als 30 MB gehen nicht auf einmal.", Alert(page));
        Assert.StartsWith("2 PDFs, 31,2 MB", Footer(page));
        Assert.Empty(_script.Invocations["run"]);
        Button(page.FindAll("li")[1], "Entfernen").Click();
        Add(page, new PickedFile(3, "c.pdf", 1_000_000));
        Start(page);
        Assert.Equal([1, 3], Sent().Files);
    }

    [Fact]
    public void Only_fifty_at_a_time()
    {
        var page = Open([.. Enumerable.Range(1, 52).Select(n => $"{n}.pdf")]);

        Assert.Equal(50, page.FindAll("li").Count);
        Assert.Equal("Mehr als 50 PDFs gehen nicht auf einmal. 2 sind nicht dabei.", Alert(page));
        Assert.Equal([51, 52], _script.Invocations["remove"].Select(i => i.Arguments[0]));
    }

    [Theory]
    [InlineData("Jede Seite einzeln", null, "split", "Mein Scan.v2-seiten.zip")]
    [InlineData("Nur bestimmte Seiten", " 1 - 3 ; 7 ", "pages?pages=1-3,7", "Mein Scan.v2-seiten.pdf")]
    [InlineData("Nur bestimmte Seiten", "1–3,7", "pages?pages=1-3,7", "Mein Scan.v2-seiten.pdf")]
    [InlineData("Nur bestimmte Seiten", "1 3", "pages?pages=1,3", "Mein Scan.v2-seiten.pdf")]
    public void Splitting(string how, string? pages, string expected, string name)
    {
        Answers();
        var page = Open("Mein Scan.v2.PDF");
        Choose(page, "Trennen");
        Choose(page, how);
        if (pages is not null)
            TypePages(page, pages);

        Start(page);

        Assert.Equal($"api/dokumente/pdf/{expected}", Sent().Url);
        Button(page, "Herunterladen").Click();
        Assert.Equal([name], Assert.Single(_script.Invocations["download"]).Arguments);
    }

    [Theory]
    [InlineData("", "Gib die Seiten an, zum Beispiel 1-3, 7.")]
    [InlineData("erste", "Der Bereich ist ungültig. Beispiel: 1-3, 7")]
    [InlineData("1,,2", "Der Bereich ist ungültig. Beispiel: 1-3, 7")]
    [InlineData("1-", "Der Bereich ist ungültig. Beispiel: 1-3, 7")]
    [InlineData("1&x=2", "Der Bereich ist ungültig. Beispiel: 1-3, 7")]
    public void Bad_range_is_never_sent(string pages, string expected)
    {
        var page = Open("a.pdf");
        Choose(page, "Trennen");
        Choose(page, "Nur bestimmte Seiten");
        TypePages(page, pages);

        Button(page, "Start").Click();

        Assert.Equal(expected, Alert(page));
        Assert.Empty(_script.Invocations["run"]);
        TypePages(page, "1");
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Theory]
    [InlineData("Nach rechts", "", "rotate?angle=90")]
    [InlineData("Nach links", "", "rotate?angle=270")]
    [InlineData("Um 180°", "2; 4 - 5", "rotate?angle=180&pages=2,4-5")]
    public void Rotating(string direction, string pages, string expected)
    {
        Answers();
        var page = Open("a.pdf");
        Choose(page, "Drehen");
        Choose(page, direction);
        TypePages(page, pages);

        Start(page);

        Assert.Equal($"api/dokumente/pdf/{expected}", Sent().Url);
        Assert.Contains("a-gedreht.pdf", page.Find("[aria-label=Ergebnis]").TextContent);
    }

    [Fact]
    public void Compressing_shows_before_and_after()
    {
        Answers(size: 2_100_000);
        var said = Announcements();
        var page = Open();
        Add(page, new PickedFile(1, "a.pdf", 3_200_000));
        Choose(page, "Komprimieren");
        Assert.Contains("Bei Scans spart das kaum etwas.", page.Markup);

        Start(page);

        Assert.Equal("api/dokumente/pdf/compress", Sent().Url);
        Assert.Contains("3,2 MB → 2,1 MB", page.Find("[aria-label=Ergebnis]").TextContent);
        Assert.Equal(["Fertig: a-komprimiert.pdf, 3,2 MB → 2,1 MB"], said);
        Button(page, "Herunterladen").Click();
        Assert.Equal(["a-komprimiert.pdf"], Assert.Single(_script.Invocations["download"]).Arguments);
    }

    [Theory]
    [InlineData(3_300_000)]
    [InlineData(3_200_000)]
    // "3,2 MB → 3,2 MB" sähe aus wie ein Fehler.
    [InlineData(3_199_000)]
    public void Pdf_that_does_not_get_smaller_is_not_offered(long size)
    {
        Answers(size: size);
        var said = Announcements();
        var page = Open();
        Add(page, new PickedFile(1, "a.pdf", 3_200_000));
        Choose(page, "Komprimieren");

        Start(page);

        Assert.Equal("Das PDF ist schon so klein wie möglich.", page.Find("[aria-label=Ergebnis]").TextContent.Trim());
        Assert.Equal(["Das PDF ist schon so klein wie möglich."], said);
        Assert.False(HasButton(page, "Herunterladen"));
        Assert.Single(_script.Invocations["forget"]);
    }

    [Theory]
    [InlineData("Das 2. PDF ist geschützt.", "rechnung.pdf ist geschützt.")]
    [InlineData("Die 1. Datei ist kein PDF.", "a.pdf ist kein PDF.")]
    [InlineData("PDF 2 is protected.", "rechnung.pdf is protected.")]
    [InlineData("File 1 is not a PDF.", "a.pdf is not a PDF.")]
    [InlineData("Das PDF ist geschützt.", "Das PDF ist geschützt.")]
    [InlineData("Das 7. PDF ist geschützt.", "Das 7. PDF ist geschützt.")]
    public void Error_names_the_file_and_keeps_the_list(string detail, string expected)
    {
        Answers(400, 0, detail);
        var page = Open("a.pdf", "rechnung.pdf");

        Start(page);

        Assert.Equal(expected, Alert(page));
        Assert.Equal(["a.pdf", "rechnung.pdf"], Names(page));
        Assert.Empty(page.FindAll("[aria-label=Ergebnis]"));
    }

    [Theory]
    [InlineData(0, "Die Toolbox ist gerade nicht erreichbar. „Start“ versucht es noch einmal.")]
    [InlineData(504, "Die Toolbox ist gerade nicht erreichbar. „Start“ versucht es noch einmal.")]
    [InlineData(524, "Die Toolbox ist gerade nicht erreichbar. „Start“ versucht es noch einmal.")]
    [InlineData(-2, "Das Ergebnis kam nicht vollständig an. „Start“ versucht es noch einmal.")]
    [InlineData(-3, "Eine der Dateien lässt sich nicht mehr lesen. Entferne sie und wähl sie neu aus.")]
    [InlineData(401, "Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und klicke dann hier wieder auf „Start“.")]
    [InlineData(403, "Dafür fehlt die Berechtigung.")]
    [InlineData(404, "Das Modul „dokumente“ ist nicht aktiv.")]
    [InlineData(413, "Der Reverse Proxy lässt so große Dateien nicht durch (client_max_body_size).")]
    [InlineData(500, "Unerwartete Antwort (Status 500).")]
    public void Failures_are_explained(int status, string expected)
    {
        Answers(status, 0);
        var page = Open("a.pdf", "b.pdf");

        Start(page);

        Assert.Equal(expected, Alert(page));
        Assert.Equal(["a.pdf", "b.pdf"], Names(page));
        Assert.Equal("http://localhost/", Address);
    }

    [Fact]
    public void Aborting_keeps_the_list()
    {
        var running = _script.Setup<PdfResult>("run", _ => true);
        var page = Render<Pdf>();
        var start = Reference(Button(page, "Start"));
        Add(page, new PickedFile(1, "a.pdf", 1), new PickedFile(2, "b.pdf", 1));
        Button(page, "Start").Click();
        // Der Knopf bleibt da, sonst finge die Tastatur wieder ganz oben an. Er tut nur nichts mehr.
        Assert.Equal("true", Button(page, "Start").GetAttribute("aria-disabled"));
        Button(page, "Start").Click();
        Assert.False(HasButton(page, "Entfernen"));
        Assert.All(page.FindAll("fieldset"), f => Assert.True(f.HasAttribute("disabled")));

        Button(page, "Abbrechen").Click();
        running.SetResult(new PdfResult(-1, 0, null));

        page.WaitForAssertion(() => Assert.False(HasButton(page, "Abbrechen")));
        Assert.Single(_script.Invocations["abort"]);
        Assert.Single(_script.Invocations["run"]);
        Assert.Empty(page.FindAll("[role=alert]"));
        Assert.Equal(["a.pdf", "b.pdf"], Names(page));
        AssertFocus(start);
    }

    [Fact]
    public void Nothing_can_be_added_while_it_runs()
    {
        _script.Setup<PdfResult>("run", _ => true);
        var page = Open("a.pdf", "b.pdf");
        Button(page, "Start").Click();

        Add(page, new PickedFile(3, "c.pdf", 1));

        Assert.Equal(["a.pdf", "b.pdf"], Names(page));
        Assert.Equal("Solange es läuft, kommt nichts dazu.", Alert(page));
        Assert.Equal([3], _script.Invocations["remove"].Select(i => i.Arguments[0]));
    }

    /// <summary>Sonst lüde man das Ergebnis der alten Auswahl unter dem neuen Namen herunter.</summary>
    [Theory]
    [InlineData("Drehen")]
    [InlineData("+")]
    [InlineData("-")]
    [InlineData("Nach unten")]
    public void Every_change_forgets_the_result(string change)
    {
        Answers();
        var page = Open("a.pdf", "b.pdf");
        Start(page);
        Assert.True(HasButton(page, "Herunterladen"));

        switch (change)
        {
            case "+": Add(page, new PickedFile(3, "c.pdf", 1)); break;
            case "-": Button(page.FindAll("li")[0], "Entfernen").Click(); break;
            case "Nach unten": Button(page.FindAll("li")[0], "Nach unten").Click(); break;
            default: Choose(page, change); break;
        }

        page.WaitForAssertion(() => Assert.False(HasButton(page, "Herunterladen")));
        Assert.Single(_script.Invocations["forget"]);
    }

    [Fact]
    public void Removing_keeps_the_focus_nearby()
    {
        var page = Render<Pdf>();
        var pick = Reference(Button(page, "PDFs auswählen"));
        Add(page, new PickedFile(1, "a.pdf", 1), new PickedFile(2, "b.pdf", 1));
        var list = Reference(page.Find("[aria-label='Gewählte PDFs']"));

        Button(page.FindAll("li")[0], "Entfernen").Click();
        Assert.Equal(["b.pdf"], Names(page));
        AssertFocus(list);
        Button(page.FindAll("li")[0], "Entfernen").Click();

        AssertFocus(pick);
        Assert.Equal([1, 2], _script.Invocations["remove"].Select(i => i.Arguments[0]));
    }

    [Fact]
    public void Second_click_does_not_start_again()
    {
        Answers();
        var page = Open("a.pdf", "b.pdf");
        Start(page);
        var forget = _script.SetupVoid("forget", _ => true);

        Button(page, "Start").Click();
        Button(page, "Start").Click();
        forget.SetVoidResult();

        page.WaitForAssertion(() => Assert.True(HasButton(page, "Herunterladen")));
        Assert.Equal(2, _script.Invocations["run"].Count);
    }

    [Fact]
    public void Hint_from_while_it_ran_is_gone_when_it_is_done()
    {
        var run = _script.Setup<PdfResult>("run", _ => true);
        var page = Open("a.pdf", "b.pdf");
        Button(page, "Start").Click();
        Add(page, new PickedFile(3, "c.pdf", 1));
        Assert.Equal("Solange es läuft, kommt nichts dazu.", Alert(page));

        run.SetResult(new PdfResult(200, 1000, null));

        page.WaitForAssertion(() => Assert.True(HasButton(page, "Herunterladen")));
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Fact]
    public void Splitting_turns_form_fields_into_text()
    {
        const string Hint = "Formularfelder werden dabei zu festem Text.";
        var page = Open("a.pdf");
        Assert.DoesNotContain(Hint, page.Markup);

        Choose(page, "Trennen");

        Assert.Contains(Hint, page.Markup);
    }

    [Fact]
    public void Signatures_are_mentioned()
        => Assert.Contains("Eine digitale Unterschrift wird durch jede Änderung ungültig.", Open().Markup);

    [Fact]
    public async Task Leaving_the_page_forgets_the_files()
    {
        Open("a.pdf");

        await DisposeComponentsAsync();

        Assert.Single(_script.Invocations["detach"]);
        Assert.Empty(Render<Pdf>().FindAll("li"));
    }

    [Fact]
    public void Missing_script_is_explained()
    {
        JSInterop.SetupModule("./Pages/Pdf.razor.js").SetupVoid("attach", _ => true)
            .SetException(new Microsoft.JSInterop.JSException("weg"));

        var page = Render<Pdf>();

        page.WaitForAssertion(() => Assert.Equal(
            "Die Seite ist nicht vollständig geladen. Lade sie neu.", Alert(page)));
    }

    [Fact]
    public void Inactive_module_is_a_hint()
    {
        Api.OtherModules.Clear();
        Api.OtherModules.Add(new ModuleInfo("dokumente", false, "qpdf fehlt."));

        var page = Open();

        page.WaitForAssertion(() => Assert.Contains(
            "Das Modul „dokumente“ ist nicht aktiv.", page.Find(".hinweis").TextContent));
        Assert.Contains("qpdf fehlt.", page.Find(".hinweis").TextContent);
        Assert.Empty(page.FindAll("button"));
    }

    [Fact]
    public void Area_appears_in_the_navigation()
        => Assert.Contains(Render<MainLayout>().FindAll("nav a"), link => link.GetAttribute("href") == "dokumente");
}
