using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Toolbox.Client;
using Toolbox.Web.Pages;

namespace Toolbox.Web.Tests;

/// <summary>Die Seite ohne Browser: Was Redact.razor.js täte, ist nachgestellt.</summary>
public sealed class RedactPageTests : WebTest
{
    private const string Add = "Stelle hinzufügen";
    private const string Download = "Herunterladen";

    private readonly BunitJSModuleInterop _script;

    public RedactPageTests()
    {
        Api.OtherModules.Add(new ModuleInfo("bilder", true));
        _script = JSInterop.SetupModule("./Pages/Redact.razor.js");
        foreach (var function in new[] { "attach", "detach", "save" })
            _script.SetupVoid(function, _ => true).SetVoidResult();
        Shows();
    }

    private void Shows(int status = 200, string? detail = null)
        => _script.Setup<ConvertResult>("show", _ => true).SetResult(new ConvertResult(status, 0, detail, null, 1600, 1200));

    private void Redacts(string? format, int status = 200, string? detail = null)
        => _script.Setup<ConvertResult>("redact", _ => true).SetResult(new ConvertResult(status, 1, detail, format));

    private IRenderedComponent<Redact> Open()
    {
        var page = Render<Redact>();
        page.WaitForAssertion(() => Assert.Contains("GET /api/modules", Api.Requests));
        return page;
    }

    private async Task<IRenderedComponent<Redact>> OpenWithPicture(string name = "foto.HEIC")
    {
        var page = Open();
        await Pick(page, name);
        return page;
    }

    private static Task Pick(IRenderedComponent<Redact> page, string name = "foto.HEIC", long size = 4_100_000, int count = 1)
        => page.InvokeAsync(() => page.Instance.PickAsync(name, size, count));

    /// <summary>Was das Skript nach dem Ziehen meldet.</summary>
    private static Task Draw(IRenderedComponent<Redact> page, int index, int x, int y, int width, int height)
        => page.InvokeAsync(() => page.Instance.DrawAsync(index, x, y, width, height));

    private static Task Press(IRenderedComponent<Redact> page, int index, string key, bool shift = false)
        => Rects(page)[index].KeyDownAsync(new KeyboardEventArgs { Key = key, ShiftKey = shift });

    private static IReadOnlyList<IElement> Rects(IRenderedComponent<Redact> page) => page.FindAll("svg rect[tabindex]");

    private static string[] Areas(IRenderedComponent<Redact> page)
        => [.. Rects(page).Select(r => $"{r.GetAttribute("x")}-{r.GetAttribute("y")}-{r.GetAttribute("width")}-{r.GetAttribute("height")}")];

    private static string Error(IRenderedComponent<Redact> page) => page.Find("[role=alert]").TextContent;

    private async Task<string> Request(IRenderedComponent<Redact> page)
    {
        await Button(page, Download).ClickAsync(new());
        return (string)_script.Invocations["redact"][^1].Arguments[0]!;
    }

    [Fact]
    public async Task Preview_is_small_and_without_metadata()
    {
        var page = Open();
        Assert.True(page.Find(".bild").HasAttribute("hidden"));

        await Pick(page);

        Assert.Equal(
            "api/bilder/convert?to=jpeg&stripMetadata=true&width=1600&height=1600&fit=inside",
            Assert.Single(_script.Invocations["show"]).Arguments[0]);
        Assert.False(page.Find(".bild").HasAttribute("hidden"));
        Assert.Contains("foto.HEIC", page.Markup);
        // Die Zahlen gelten für das ganze Bild, egal wie groß es gerade zu sehen ist.
        Assert.Equal("0 0 100000 100000", page.Find("svg").GetAttribute("viewBox"));
        Assert.Equal("none", page.Find("svg").GetAttribute("preserveAspectRatio"));
        Assert.Empty(page.FindAll("[style]"));
    }

    [Fact]
    public async Task New_area_is_in_the_middle_and_gets_the_focus()
    {
        var page = await OpenWithPicture();

        await Button(page, Add).ClickAsync(new());

        Assert.Equal(["40000-40000-20000-20000"], Areas(page));
        JSInterop.VerifyFocusAsyncInvoke();
        Assert.StartsWith("Stelle 1", Rects(page)[0].GetAttribute("aria-label"));
    }

    [Theory]
    [InlineData("ArrowLeft", false, "39000-40000-20000-20000")]
    [InlineData("ArrowRight", false, "41000-40000-20000-20000")]
    [InlineData("ArrowUp", false, "40000-39000-20000-20000")]
    [InlineData("ArrowDown", false, "40000-41000-20000-20000")]
    [InlineData("ArrowLeft", true, "40000-40000-19000-20000")]
    [InlineData("ArrowRight", true, "40000-40000-21000-20000")]
    [InlineData("ArrowUp", true, "40000-40000-20000-19000")]
    [InlineData("ArrowDown", true, "40000-40000-20000-21000")]
    [InlineData("a", false, "40000-40000-20000-20000")]
    public async Task Arrows_move_and_with_shift_resize(string key, bool shift, string expected)
    {
        var page = await OpenWithPicture();
        await Button(page, Add).ClickAsync(new());

        await Press(page, 0, key, shift);

        Assert.Equal([expected], Areas(page));
    }

    [Theory]
    [InlineData("ArrowLeft", false, "0-40000-20000-20000")]
    [InlineData("ArrowRight", false, "80000-40000-20000-20000")]
    [InlineData("ArrowUp", false, "40000-0-20000-20000")]
    [InlineData("ArrowDown", false, "40000-80000-20000-20000")]
    [InlineData("ArrowLeft", true, "40000-40000-500-20000")]
    [InlineData("ArrowRight", true, "40000-40000-60000-20000")]
    [InlineData("ArrowUp", true, "40000-40000-20000-500")]
    [InlineData("ArrowDown", true, "40000-40000-20000-60000")]
    public async Task Keys_never_leave_the_picture(string key, bool shift, string expected)
    {
        var page = await OpenWithPicture();
        await Button(page, Add).ClickAsync(new());

        for (var i = 0; i < 70; i++)
            await Press(page, 0, key, shift);

        Assert.Equal([expected], Areas(page));
    }

    [Fact]
    public async Task Drawn_areas_are_taken_over()
    {
        var page = await OpenWithPicture();

        await Draw(page, -1, 1000, 2000, 30000, 4000);
        await Draw(page, -1, 50000, 50000, 10000, 10000);
        await Draw(page, 0, 1500, 2500, 30000, 4000);

        Assert.Equal(["1500-2500-30000-4000", "50000-50000-10000-10000"], Areas(page));
        // Die zuletzt angefasste ist gewählt.
        Assert.Contains("gewaehlt", Rects(page)[0].ClassList);
        Assert.True(HasButton(page, "Stelle 1 löschen"));
    }

    /// <summary>Das Skript hält sich daran, die Adresse muss aber in jedem Fall gelten.</summary>
    [Theory]
    [InlineData(-500, -500, 100, 100, "0-0-500-500")]
    [InlineData(99900, 99900, 5000, 5000, "95000-95000-5000-5000")]
    [InlineData(10, 10, 200000, 200000, "0-0-100000-100000")]
    public async Task Drawn_areas_stay_inside(int x, int y, int width, int height, string expected)
    {
        var page = await OpenWithPicture();

        await Draw(page, -1, x, y, width, height);

        Assert.Equal([expected], Areas(page));
    }

    [Theory]
    [InlineData("Delete")]
    [InlineData("Backspace")]
    public async Task Deleting_moves_the_focus_to_the_next_area(string key)
    {
        var page = await OpenWithPicture();
        await Draw(page, -1, 0, 0, 1000, 1000);
        await Draw(page, -1, 2000, 0, 1000, 1000);
        await Draw(page, -1, 4000, 0, 1000, 1000);
        var said = Announcements();
        var focused = JSInterop.VerifyFocusAsyncInvoke(3).Count;

        await Press(page, 1, key);

        Assert.Equal(["0-0-1000-1000", "4000-0-1000-1000"], Areas(page));
        Assert.Equal(["Stelle 2 gelöscht, 2 übrig"], said);
        Assert.Contains("gewaehlt", Rects(page)[1].ClassList);
        JSInterop.VerifyFocusAsyncInvoke(focused + 1);

        await Press(page, 1, key);
        Assert.Contains("gewaehlt", Rects(page)[0].ClassList);
        await Press(page, 0, key);

        Assert.Empty(Rects(page));
        Assert.Equal("Stelle 1 gelöscht, 0 übrig", said[^1]);
        // Jetzt ist es "Stelle hinzufügen", die Rechtecke sind ja weg.
        JSInterop.VerifyFocusAsyncInvoke(focused + 3);
    }

    /// <summary>Am Handy gibt es keine Entf-Taste.</summary>
    [Fact]
    public async Task Chosen_area_can_be_deleted_with_a_button()
    {
        var page = await OpenWithPicture();
        await Draw(page, -1, 0, 0, 1000, 1000);
        await Draw(page, -1, 2000, 0, 1000, 1000);
        await Rects(page)[0].FocusAsync(new());

        await Button(page, "Stelle 1 löschen").ClickAsync(new());

        Assert.Equal(["2000-0-1000-1000"], Areas(page));
    }

    [Fact]
    public async Task Without_an_area_there_is_no_download()
    {
        var page = await OpenWithPicture();
        Assert.True(Button(page, Download).HasAttribute("disabled"));

        await Button(page, Add).ClickAsync(new());

        Assert.False(Button(page, Download).HasAttribute("disabled"));
    }

    [Fact]
    public async Task Black_is_the_default_and_the_page_explains_why()
    {
        var page = await OpenWithPicture();

        var modes = page.FindAll("input[type=radio]");
        Assert.Equal(["Schwärzen", "Verpixeln"], modes.Select(mode => mode.ParentElement!.TextContent.Trim()));
        Assert.True(modes[0].HasAttribute("checked"));
        Assert.Contains("Text und Nummern lieber schwärzen, verpixelt lassen sie sich manchmal erraten.", page.Markup);
    }

    [Theory]
    [InlineData(false, "foto.HEIC", "jpeg", "black", "foto-geschwaerzt.jpg")]
    [InlineData(true, "foto.HEIC", "jpeg", "pixelate", "foto-verpixelt.jpg")]
    [InlineData(false, "a.b.PNG", "png", "black", "a.b-geschwaerzt.png")]
    public async Task Original_is_covered_and_saved(bool pixelate, string name, string format, string mode, string expected)
    {
        Redacts(format);
        var page = await OpenWithPicture(name);
        await Draw(page, -1, 1000, 2000, 30000, 4000);
        await Draw(page, -1, 50000, 50001, 10000, 10002);
        if (pixelate)
            await page.FindAll("input[type=radio]")[1].ChangeAsync(new() { Value = "on" });
        var said = Announcements();

        var request = await Request(page);

        Assert.Equal(
            $"api/bilder/redact?to=keep&mode={mode}&areas=1000-2000-30000-4000_50000-50001-10000-10002", request);
        Assert.Equal(expected, Assert.Single(_script.Invocations["save"]).Arguments[0]);
        Assert.Equal(["Heruntergeladen"], said);
        // Vielleicht fehlt noch eine Stelle.
        Assert.Equal(2, Rects(page).Count);
    }

    [Theory]
    [InlineData(400, "Das Bild braucht zu viel Speicher.", "Das Bild braucht zu viel Speicher.")]
    [InlineData(0, null, "Die Toolbox ist gerade nicht erreichbar. „Herunterladen“ versucht es noch einmal.")]
    [InlineData(401, null, "Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und klicke dann hier wieder auf „Herunterladen“.")]
    public async Task Failed_download_keeps_picture_and_areas(int status, string? detail, string expected)
    {
        Redacts(null, status, detail);
        var page = await OpenWithPicture();
        await Button(page, Add).ClickAsync(new());

        await Request(page);

        Assert.Equal(expected, Error(page));
        Assert.Equal(["40000-40000-20000-20000"], Areas(page));
        Assert.False(page.Find(".bild").HasAttribute("hidden"));
        Assert.Empty(_script.Invocations["save"]);
        Assert.Equal("false", Button(page, Download).GetAttribute("aria-disabled"));
    }

    /// <summary>Sonst fehlte in der Datei eine Stelle, die auf der Seite zu sehen ist.</summary>
    [Fact]
    public async Task Nothing_changes_while_the_original_is_covered()
    {
        var late = _script.Setup<ConvertResult>("redact", _ => true);
        var page = await OpenWithPicture();
        await Draw(page, -1, 1000, 1000, 5000, 5000);
        var click = Button(page, Download).ClickAsync(new());
        // Richtig gesperrt verlöre der Knopf den Fokus.
        Assert.Equal("true", Button(page, "Wird bearbeitet …").GetAttribute("aria-disabled"));
        Assert.False(Button(page, "Wird bearbeitet …").HasAttribute("disabled"));

        await Button(page, "Wird bearbeitet …").ClickAsync(new());
        await Draw(page, -1, 50000, 50000, 5000, 5000);
        await Button(page, Add).ClickAsync(new());
        await Press(page, 0, "ArrowRight");
        await Press(page, 0, "Delete");
        await Button(page, "Stelle 1 löschen").ClickAsync(new());

        Assert.Equal(["1000-1000-5000-5000"], Areas(page));
        Assert.True(page.Find("fieldset").HasAttribute("disabled"));
        late.SetResult(new ConvertResult(200, 1, null, "jpeg"));
        await click;
        Assert.Single(_script.Invocations["redact"]);
        Assert.Single(_script.Invocations["save"]);
        await Press(page, 0, "ArrowRight");
        Assert.Equal(["2000-1000-5000-5000"], Areas(page));
    }

    [Fact]
    public async Task Hundred_areas_are_the_limit()
    {
        var page = await OpenWithPicture();
        for (var i = 0; i < 100; i++)
            await Draw(page, -1, i * 100, 0, 1000, 1000);

        await Draw(page, -1, 0, 5000, 1000, 1000);

        Assert.Equal(100, Rects(page).Count);
        Assert.Equal("Mehr als 100 Stellen gehen nicht.", Error(page));
        await Button(page, Add).ClickAsync(new());
        Assert.Equal(100, Rects(page).Count);
        // Verschieben geht weiter, und die Meldung ist danach weg.
        await Draw(page, 0, 7, 0, 1000, 1000);
        Assert.Equal("7-0-1000-1000", Areas(page)[0]);
        Assert.Empty(page.FindAll("[role=alert]"));
    }

    [Theory]
    [InlineData(400, "Die Datei ist beschädigt oder unvollständig.", "Die Datei ist beschädigt oder unvollständig.", false)]
    [InlineData(0, null, "Die Toolbox ist gerade nicht erreichbar. „Erneut laden“ versucht es noch einmal.", true)]
    [InlineData(401, null, "Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und klicke dann hier wieder auf „Erneut laden“.", true)]
    public async Task Failed_preview_is_explained(int status, string? detail, string expected, bool again)
    {
        Shows(status, detail);

        var page = await OpenWithPicture();

        Assert.Equal(expected, Error(page));
        Assert.True(page.Find(".bild").HasAttribute("hidden"));
        Assert.False(HasButton(page, Download));
        Assert.Equal(again, HasButton(page, "Erneut laden"));
        if (!again)
            return;
        Shows();
        await Button(page, "Erneut laden").ClickAsync(new());
        Assert.Empty(page.FindAll("[role=alert]"));
        Assert.False(page.Find(".bild").HasAttribute("hidden"));
    }

    [Fact]
    public async Task Too_large_files_are_not_sent()
    {
        var page = Open();

        await Pick(page, size: 30_000_001);

        Assert.Equal("Zu groß: 30,0 MB, erlaubt sind 30 MB je Bild.", Error(page));
        Assert.Empty(_script.Invocations["show"]);
    }

    [Fact]
    public async Task Of_several_files_only_the_first_counts()
    {
        var said = Announcements();
        var page = Open();

        await Pick(page, count: 3);

        Assert.Contains("Hier geht nur ein Bild auf einmal, gezeigt wird das erste.", page.Markup);
        Assert.Equal(["Bild geladen. Hier geht nur ein Bild auf einmal, gezeigt wird das erste."], said);
    }

    /// <summary>Die Stellen gehören zum alten Bild.</summary>
    [Fact]
    public async Task New_picture_starts_without_areas()
    {
        var late = _script.Setup<ConvertResult>("redact", _ => true);
        var page = await OpenWithPicture("alt.jpg");
        await Button(page, Add).ClickAsync(new());
        var click = Button(page, Download).ClickAsync(new());

        await Pick(page, "neu.jpg");
        late.SetResult(new ConvertResult(200, 1, null, "jpeg"));
        await click;

        Assert.Empty(Rects(page));
        Assert.Contains("neu.jpg", page.Markup);
        Assert.Empty(_script.Invocations["save"]);
        Assert.True(Button(page, Download).HasAttribute("disabled"));
    }

    [Fact]
    public async Task Late_preview_of_the_old_picture_is_ignored()
    {
        var old = _script.Setup<ConvertResult>("show", _ => true);
        var page = Open();
        var first = Pick(page, "alt.jpg");
        Shows(400, "Neu ist kaputt.");

        await Pick(page, "neu.jpg");
        old.SetResult(new ConvertResult(200, 0, null, null, 1600, 1200));
        await first;

        Assert.Equal("Neu ist kaputt.", Error(page));
        Assert.True(page.Find(".bild").HasAttribute("hidden"));
    }

    [Fact]
    public async Task Picture_is_gone_after_leaving_the_page()
    {
        var page = await OpenWithPicture();
        await Button(page, Add).ClickAsync(new());

        await DisposeComponentsAsync();

        Assert.Single(_script.Invocations["detach"]);
        Assert.Empty(Rects(Open()));
    }

    [Fact]
    public void Inactive_module_is_explained()
    {
        Api.OtherModules.Clear();

        var page = Render<Redact>();

        page.WaitForAssertion(() => Assert.Contains("Das Modul „bilder“ ist nicht verfügbar.", page.Markup));
    }
}
