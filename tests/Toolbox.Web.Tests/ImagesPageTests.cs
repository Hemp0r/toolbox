using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Client;
using Toolbox.Web.Layout;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

/// <summary>Die Seite ohne Browser: was images.js täte, ist nachgestellt.</summary>
public sealed class ImagesPageTests : WebTest
{
    private const string Convert = "toolbox.images.convert";

    public ImagesPageTests() => Api.OtherModules.Add(new ModuleInfo("bilder", true));

    private ImageQueue Queue => Services.GetRequiredService<ImageQueue>();

    private IRenderedComponent<Images> Open(params string[] files)
    {
        var page = Render<Images>();
        page.WaitForAssertion(() => Assert.Contains("GET /api/modules", Api.Requests));
        if (files.Length > 0)
            Add(page, [.. files.Select((name, index) => new PickedFile(index + 1, name, 4_100_000))]);
        return page;
    }

    private void Add(IRenderedComponent<Images> page, params PickedFile[] files)
        => page.InvokeAsync(() => Queue.AddAsync(files)).GetAwaiter().GetResult();

    private void Answers(int id, int status = 200, string? detail = null)
        => JSInterop.Setup<ConvertResult>(Convert, call => call.Arguments[0] is int asked && asked == id)
            .SetResult(new ConvertResult(status, 3_200_000, detail));

    private static string[] Rows(IRenderedComponent<Images> page)
        => [.. page.FindAll(".zeile-text").Select(row => $"{row.QuerySelector("strong")!.TextContent}: {row.QuerySelector("div")!.TextContent}")];

    private List<object?[]> Conversions()
        => [.. JSInterop.Invocations.Where(i => i.Identifier == Convert).Select(i => i.Arguments.ToArray())];

    private static void Finished(IRenderedComponent<Images> page)
        => page.WaitForAssertion(() => Assert.False(HasButton(page, "Abbrechen")));

    [Fact]
    public void One_click_converts_all_in_order_and_a_bad_file_stops_nothing()
    {
        Answers(1);
        Answers(2, 400, "Die Datei ist beschädigt oder unvollständig.");
        Answers(3);
        var said = Announcements();
        var page = Open("a.heic", "b.heic", "c.heic");

        Button(page, "Start").Click();

        Finished(page);
        Assert.Equal(
            [
                "a.heic: 4,1 MB → JPEG, 3,2 MB",
                "b.heic: Die Datei ist beschädigt oder unvollständig.",
                "c.heic: 4,1 MB → JPEG, 3,2 MB",
            ],
            Rows(page));
        Assert.Equal([1, 2, 3], Conversions().Select(c => c[0]));
        Assert.All(Conversions(), c => Assert.Equal("api/bilder/convert?to=jpeg&stripMetadata=false", c[1]));
        Assert.Equal(["2 von 3 fertig, 1 nicht konvertiert"], said);
        // Ein neuer Versuch hülfe nicht.
        Assert.False(HasButton(page, "Start"));
    }

    [Fact]
    public void Format_and_metadata_can_be_chosen()
    {
        Answers(1);
        var page = Open("a.heic");
        Assert.False(page.Find("input[type=checkbox]").HasAttribute("checked"));

        page.FindAll("input[type=radio]")[1].Change("on");
        page.Find("input[type=checkbox]").Change(true);
        Button(page, "Start").Click();

        Finished(page);
        Assert.Equal("api/bilder/convert?to=png&stripMetadata=true", Assert.Single(Conversions())[1]);
    }

    [Fact]
    public void Changing_the_format_keeps_the_choice_and_forgets_the_results()
    {
        Answers(1);
        var page = Open("a.heic");
        Button(page, "Start").Click();
        Finished(page);

        page.FindAll("input[type=radio]")[2].Change("on");

        Assert.Equal(["a.heic: 4,1 MB"], Rows(page));
        Assert.False(HasButton(page, "Herunterladen"));
        Assert.Equal(1, Calls("toolbox.images.forgetResult"));
        Button(page, "Start").Click();
        Finished(page);
        Assert.Equal(["a.heic: 4,1 MB → WebP, 3,2 MB"], Rows(page));
    }

    [Fact]
    public void Results_can_be_downloaded_one_by_one()
    {
        Answers(1);
        var page = Open("Mein Bild.v2.HEIC");
        Button(page, "Start").Click();
        Finished(page);

        Button(page, "Herunterladen").Click();

        Assert.Equal([1, "Mein Bild.v2.jpg"], JSInterop.Invocations["toolbox.images.download"].Single().Arguments);
    }

    [Fact]
    public void Zip_contains_only_results_and_no_name_twice()
    {
        foreach (var id in new[] { 1, 2, 4 })
            Answers(id);
        Answers(3, 400, "Kaputt.");
        JSInterop.Setup<bool>("toolbox.images.zip", _ => true).SetResult(true);
        var page = Open("IMG_1.heic", "img_1.png", "kaputt.heic", "IMG_1.tiff");
        Button(page, "Start").Click();
        Finished(page);

        Button(page, "Alle als ZIP herunterladen").Click();

        var arguments = JSInterop.Invocations["toolbox.images.zip"].Single().Arguments;
        Assert.Equal(
            [new ZipEntry(1, "IMG_1.jpg"), new ZipEntry(2, "img_1 (2).jpg"), new ZipEntry(4, "IMG_1 (3).jpg")],
            Assert.IsType<List<ZipEntry>>(arguments[0]));
        Assert.Equal("bilder.zip", arguments[1]);
    }

    [Fact]
    public void Too_much_for_a_zip_is_explained()
    {
        Answers(1);
        JSInterop.Setup<bool>("toolbox.images.zip", _ => true).SetResult(false);
        var page = Open("a.heic");
        Button(page, "Start").Click();
        Finished(page);

        Button(page, "Alle als ZIP herunterladen").Click();

        page.WaitForAssertion(() => Assert.Equal(
            "Zusammen sind die Bilder zu groß für ein ZIP. Lade sie einzeln herunter.",
            page.Find("[role=alert]").TextContent));
    }

    [Fact]
    public void Too_large_file_is_never_sent()
    {
        Answers(2);
        var page = Open();
        Add(page, new PickedFile(1, "gross.tiff", 30_000_001), new PickedFile(2, "a.heic", 30_000_000));

        Button(page, "Start").Click();

        Finished(page);
        Assert.Equal("gross.tiff: Zu groß: 30,0 MB, erlaubt sind 30 MB je Bild.", Rows(page)[0]);
        Assert.Equal(2, Assert.Single(Conversions())[0]);
    }

    [Fact]
    public void Only_fifty_at_a_time()
    {
        var page = Open([.. Enumerable.Range(1, 52).Select(n => $"{n}.heic")]);

        Assert.Equal(50, Rows(page).Length);
        Assert.Equal(
            "Mehr als 50 Bilder gehen nicht auf einmal. 2 sind nicht dabei.", page.Find("[role=alert]").TextContent);
        Assert.Equal([51, 52], JSInterop.Invocations["toolbox.images.remove"].Select(i => i.Arguments[0]));
    }

    [Fact]
    public void Aborting_keeps_what_is_done()
    {
        Answers(1);
        var second = JSInterop.Setup<ConvertResult>(Convert, call => call.Arguments[0] is 2);
        var page = Open("a.heic", "b.heic", "c.heic");
        Button(page, "Start").Click();
        page.WaitForAssertion(() => Assert.Equal(
            ["a.heic: 4,1 MB → JPEG, 3,2 MB", "b.heic: Wird konvertiert …", "c.heic: Wartet"], Rows(page)));

        Button(page, "Abbrechen").Click();
        second.SetResult(new ConvertResult(-1, 0, null));

        Finished(page);
        Assert.Equal(1, Calls("toolbox.images.abort"));
        Assert.Equal(["a.heic: 4,1 MB → JPEG, 3,2 MB", "b.heic: 4,1 MB", "c.heic: 4,1 MB"], Rows(page));
        Assert.True(HasButton(page, "Start"));
    }

    [Theory]
    [InlineData(0, null, "Die Toolbox ist gerade nicht erreichbar. „Start“ versucht es noch einmal.", true)]
    [InlineData(504, null, "Die Toolbox ist gerade nicht erreichbar. „Start“ versucht es noch einmal.", true)]
    [InlineData(524, null, "Die Toolbox ist gerade nicht erreichbar. „Start“ versucht es noch einmal.", true)]
    [InlineData(413, null, "Der Reverse Proxy lässt so große Dateien nicht durch (client_max_body_size).", false)]
    [InlineData(413, "Die Datei ist zu groß. Erlaubt sind 30 MB je Bild.", "Die Datei ist zu groß. Erlaubt sind 30 MB je Bild.", false)]
    [InlineData(500, null, "Unerwartete Antwort (Status 500).", false)]
    public void Failures_are_explained(int status, string? detail, string expected, bool canRetry)
    {
        Answers(1, status, detail);
        var page = Open("a.heic");

        Button(page, "Start").Click();

        Finished(page);
        Assert.Equal([$"a.heic: {expected}"], Rows(page));
        Assert.Equal(canRetry, HasButton(page, "Start"));
    }

    [Fact]
    public void Ended_session_stops_but_keeps_choice_and_results()
    {
        Answers(1);
        Answers(2, 401);
        var page = Open("a.heic", "b.heic", "c.heic");

        Button(page, "Start").Click();

        Finished(page);
        Assert.StartsWith("Die Anmeldung ist abgelaufen.", page.Find("[role=alert]").TextContent);
        Assert.Equal(["a.heic: 4,1 MB → JPEG, 3,2 MB", "b.heic: 4,1 MB", "c.heic: 4,1 MB"], Rows(page));
        Assert.Equal(2, Conversions().Count);
        Assert.Equal("http://localhost/", Address);
        Assert.True(HasButton(page, "Start"));
    }

    [Fact]
    public void Start_without_a_picture_says_what_is_missing()
    {
        var page = Open();

        Button(page, "Start").Click();

        Assert.Equal("Wähl zuerst mindestens ein Bild aus.", page.Find("[role=alert]").TextContent);
        Add(page, new PickedFile(1, "a.heic", 1));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[role=alert]")));
    }

    [Fact]
    public void Single_pictures_can_be_removed()
    {
        var page = Open("a.heic", "b.heic");

        Button(page.FindAll(".zeile")[0], "Entfernen").Click();

        page.WaitForAssertion(() => Assert.Equal(["b.heic: 4,1 MB"], Rows(page)));
        Assert.Equal(1, JSInterop.Invocations["toolbox.images.remove"].Single().Arguments[0]);
    }

    [Fact]
    public async Task Leaving_the_page_keeps_the_pictures()
    {
        Answers(1);
        var page = Open("a.heic");
        Button(page, "Start").Click();
        Finished(page);
        await DisposeComponentsAsync();

        Assert.Equal(["a.heic: 4,1 MB → JPEG, 3,2 MB"], Rows(Render<Images>()));
        Assert.Equal(1, Calls("toolbox.images.detach"));
    }

    [Fact]
    public void Signing_out_forgets_the_pictures()
    {
        Open("a.heic");
        var layout = Render<MainLayout>();

        Button(layout, "Abmelden").Click();

        layout.WaitForAssertion(() => Assert.Equal(1, Calls("toolbox.images.clear")));
        Assert.Empty(Queue.Items);
    }

    [Fact]
    public void Inactive_module_is_a_hint()
    {
        Api.OtherModules.Clear();
        Api.OtherModules.Add(new ModuleInfo("bilder", false, "Bibliothek fehlt"));

        var page = Open();

        page.WaitForAssertion(() => Assert.Contains(
            "Das Modul „bilder“ ist nicht aktiv.", page.Find(".hinweis").TextContent));
        Assert.Contains("Bibliothek fehlt", page.Find(".hinweis").TextContent);
        Assert.Empty(page.FindAll("button"));
    }
}
