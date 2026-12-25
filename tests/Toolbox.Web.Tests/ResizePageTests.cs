using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Client;
using Toolbox.Web.Layout;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

/// <summary>Was die Seite "Größe" von "Konvertieren" unterscheidet; alles Gemeinsame steht in ImagesPageTests.</summary>
public sealed class ResizePageTests : WebTest
{
    private const string Convert = "toolbox.images.convert";

    public ResizePageTests() => Api.OtherModules.Add(new ModuleInfo("bilder", true));

    private ResizeQueue Queue => Services.GetRequiredService<ResizeQueue>();

    private IRenderedComponent<Resize> Open(params string[] files)
    {
        var page = Render<Resize>();
        page.WaitForAssertion(() => Assert.Contains("GET /api/modules", Api.Requests));
        if (files.Length > 0)
            page.InvokeAsync(() => Queue.AddAsync(
                [.. files.Select((name, index) => new PickedFile(index + 1, name, 4_100_000))])).GetAwaiter().GetResult();
        return page;
    }

    private void Answers(int id, string format = "jpeg", int width = 1920, int height = 1440, int status = 200, string? detail = null)
        => JSInterop.Setup<ConvertResult>(Convert, call => call.Arguments[0] is int asked && asked == id)
            .SetResult(new ConvertResult(status, 1_200_000, detail, format, width, height));

    private static string[] Rows(IRenderedComponent<Resize> page)
        => [.. page.FindAll(".zeile-text").Select(row => $"{row.QuerySelector("strong")!.TextContent}: {row.QuerySelector("div")!.TextContent}")];

    private string[] Urls()
        => [.. JSInterop.Invocations.Where(i => i.Identifier == Convert).Select(i => (string)i.Arguments[1]!)];

    private static void Finished(IRenderedComponent<Resize> page)
        => page.WaitForAssertion(() => Assert.False(HasButton(page, "Abbrechen")));

    private static void Type(IRenderedComponent<Resize> page, string label, string value)
        => page.FindAll("label.feld").Single(l => l.TextContent.Trim() == label).QuerySelector("input")!.Input(value);

    private static void Choose(IRenderedComponent<Resize> page, string label)
        => page.FindAll("label").Single(l => l.TextContent.Trim() == label).QuerySelector("input")!.Change("on");

    private static string[] Chosen(IRenderedComponent<Resize> page)
        => [.. page.FindAll("label").Where(l => l.QuerySelector("input[type=radio]")?.HasAttribute("checked") == true).Select(l => l.TextContent.Trim())];

    private static void Start(IRenderedComponent<Resize> page)
    {
        Button(page, "Start").Click();
        Finished(page);
    }

    [Fact]
    public void Fits_into_the_size_and_keeps_the_format_by_default()
    {
        Answers(1);
        var page = Open("a.heic");
        Assert.Equal(["Einpassen", "Wie bisher"], Chosen(page));

        Type(page, "Breite in Pixel", "1920");
        Type(page, "Höhe in Pixel", "1080");
        Start(page);

        Assert.Equal(["api/bilder/convert?to=keep&stripMetadata=false&width=1920&height=1080&fit=inside"], Urls());
        Assert.Equal(["a.heic: 4,1 MB → JPEG, 1920 × 1440, 1,2 MB"], Rows(page));
    }

    [Theory]
    [InlineData("1920", "", "&width=1920&fit=inside")]
    [InlineData("", " 1080 ", "&height=1080&fit=inside")]
    public void Empty_sides_are_left_out(string width, string height, string expected)
    {
        Answers(1);
        var page = Open("a.heic");

        Type(page, "Breite in Pixel", width);
        Type(page, "Höhe in Pixel", height);
        Start(page);

        Assert.Equal([$"api/bilder/convert?to=keep&stripMetadata=false{expected}"], Urls());
    }

    [Fact]
    public void Everything_can_be_chosen()
    {
        Answers(1, "webp", 500, 500);
        var page = Open("a.heic");

        Type(page, "Breite in Pixel", "500");
        Type(page, "Höhe in Pixel", "500");
        Choose(page, "Zuschneiden");
        Choose(page, "WebP");
        page.Find("input[type=checkbox]").Change(true);
        Start(page);

        Assert.Equal(["api/bilder/convert?to=webp&stripMetadata=true&width=500&height=500&fit=cover"], Urls());
    }

    [Theory]
    [InlineData("", "", "Einpassen", "Gib Breite oder Höhe an.")]
    [InlineData("", "", "Zuschneiden", "Zum Zuschneiden braucht es Breite und Höhe.")]
    [InlineData("500", "", "Zuschneiden", "Zum Zuschneiden braucht es Breite und Höhe.")]
    [InlineData("0", "", "Einpassen", "Breite und Höhe müssen zwischen 1 und 50.000 Pixel liegen.")]
    [InlineData("500", "50001", "Einpassen", "Breite und Höhe müssen zwischen 1 und 50.000 Pixel liegen.")]
    [InlineData("50 %", "", "Einpassen", "Breite und Höhe müssen zwischen 1 und 50.000 Pixel liegen.")]
    public void Missing_or_wrong_size_is_explained_and_sends_nothing(string width, string height, string fit, string expected)
    {
        var page = Open("a.heic");
        Type(page, "Breite in Pixel", width);
        Type(page, "Höhe in Pixel", height);
        Choose(page, fit);

        Button(page, "Start").Click();

        Assert.Equal(expected, page.Find("[role=alert]").TextContent);
        Assert.Empty(Urls());
        // Mit der nächsten Eingabe ist die Meldung erledigt.
        Type(page, "Breite in Pixel", "7");
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[role=alert]")));
    }

    [Fact]
    public void Names_follow_the_format_of_the_result()
    {
        Answers(1, "png");
        Answers(2, "jpeg");
        Answers(3, "png");
        JSInterop.Setup<bool>("toolbox.images.zip", _ => true).SetResult(true);
        var page = Open("a.PNG", "a.heic", "A.png");
        Type(page, "Breite in Pixel", "1920");
        Start(page);
        Assert.Equal("a.PNG: 4,1 MB → PNG, 1920 × 1440, 1,2 MB", Rows(page)[0]);

        Button(page.FindAll(".zeile")[1], "Herunterladen").Click();
        Button(page, "Alle als ZIP herunterladen").Click();

        Assert.Equal([2, "a.jpg"], JSInterop.Invocations["toolbox.images.download"].Single().Arguments);
        Assert.Equal(
            [new ZipEntry(1, "a.png"), new ZipEntry(2, "a.jpg"), new ZipEntry(3, "A (2).png")],
            Assert.IsType<List<ZipEntry>>(JSInterop.Invocations["toolbox.images.zip"].Single().Arguments[0]));
    }

    [Fact]
    public void Unreadable_size_of_the_result_is_left_out()
    {
        Answers(1, width: 0, height: 0);
        var page = Open("a.heic");
        Type(page, "Breite in Pixel", "1920");

        Start(page);

        Assert.Equal(["a.heic: 4,1 MB → JPEG, 1,2 MB"], Rows(page));
    }

    [Theory]
    [InlineData("Breite")]
    [InlineData("Höhe")]
    [InlineData("Zuschneiden")]
    [InlineData("PNG")]
    public void Changed_settings_forget_the_results_but_not_the_choice(string setting)
    {
        Answers(1);
        var page = Open("a.heic");
        Type(page, "Breite in Pixel", "1920");
        Start(page);
        Assert.False(HasButton(page, "Start"));

        if (setting is "Breite" or "Höhe")
            Type(page, $"{setting} in Pixel", "500");
        else
            Choose(page, setting);

        Assert.Equal(["a.heic: 4,1 MB"], Rows(page));
        Assert.Equal(1, Calls("toolbox.images.forgetResult"));
        Assert.True(HasButton(page, "Start"));
    }

    /// <summary>"Zu lang für dieses Zielformat" lässt sich gerade mit einer anderen Größe beheben.</summary>
    [Fact]
    public async Task Changed_settings_give_a_rejected_picture_another_try()
    {
        Answers(1, status: 400, detail: "Für dieses Zielformat ist das Bild zu lang.");
        var page = Open("a.heic");
        await page.InvokeAsync(() => Queue.AddAsync([new PickedFile(2, "gross.tiff", 30_000_001)]));
        Type(page, "Breite in Pixel", "17000");
        var said = Announcements();
        Start(page);
        Assert.Equal("a.heic: Für dieses Zielformat ist das Bild zu lang.", Rows(page)[0]);
        Assert.Equal(["0 von 2 fertig, 2 nicht verkleinert"], said);
        Assert.False(HasButton(page, "Start"));

        Type(page, "Breite in Pixel", "1700");

        Assert.Equal(["a.heic: 4,1 MB", "gross.tiff: Zu groß: 30,0 MB, erlaubt sind 30 MB je Bild."], Rows(page));
        Assert.True(HasButton(page, "Start"));
    }

    /// <summary>Beide Listen teilen sich ein Skript, und beide können gleichzeitig laufen.</summary>
    [Fact]
    public async Task Both_lists_are_separate()
    {
        var images = Services.GetRequiredService<ImageQueue>();
        JSInterop.Setup<ConvertResult>(Convert, call => call.Arguments[0] is 1 or 7);
        var page = Open("a.heic");
        Type(page, "Breite in Pixel", "1920");
        await page.InvokeAsync(() => images.AddAsync([new PickedFile(7, "b.heic", 1), new PickedFile(8, "c.heic", 1)]));
        _ = page.InvokeAsync(images.RunAsync);
        Assert.Equal(["a.heic: 4,1 MB"], Rows(page));
        Assert.False(Queue.Running);
        Button(page, "Start").Click();
        page.WaitForAssertion(() => Assert.Equal(["a.heic: Wird verkleinert …"], Rows(page)));

        Button(page, "Abbrechen").Click();
        await page.InvokeAsync(images.ClearAsync);

        Assert.Equal([1], Assert.IsType<int[]>(JSInterop.Invocations["toolbox.images.abort"].Single().Arguments[0]));
        Assert.Equal([7, 8], Assert.IsType<int[]>(JSInterop.Invocations["toolbox.images.clear"].Single().Arguments[0]));
        Assert.Single(Queue.Items);
    }

    [Fact]
    public async Task Signing_out_forgets_both_lists()
    {
        var images = Services.GetRequiredService<ImageQueue>();
        await images.AddAsync([new PickedFile(7, "b.heic", 1)]);
        Open("a.heic");
        var layout = Render<MainLayout>();

        Button(layout, "Abmelden").Click();

        layout.WaitForAssertion(() => Assert.Equal(2, Calls("toolbox.images.clear")));
        Assert.Empty(images.Items);
        Assert.Empty(Queue.Items);
    }

    [Fact]
    public async Task Leaving_the_page_keeps_pictures_and_settings()
    {
        Answers(1);
        var page = Open("a.heic");
        Type(page, "Breite in Pixel", "1920");
        Choose(page, "PNG");
        Start(page);
        await DisposeComponentsAsync();

        var again = Render<Resize>();

        Assert.Equal(["a.heic: 4,1 MB → JPEG, 1920 × 1440, 1,2 MB"], Rows(again));
        Assert.Equal("1920", again.Find("label.feld input").GetAttribute("value"));
        Assert.Equal(["Einpassen", "PNG"], Chosen(again));
    }
}
