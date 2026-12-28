using System.Text;
using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Die Liste der abgelegten Dateien, und dass die Seite mit Tastatur und am Handy geht.</summary>
public sealed class DateienPageTests(Browsers browsers) : DateienTest(browsers)
{
    private const string LongName = "Protokoll_der_Sitzung_vom_14._Dezember_mit_allen_Anlagen_und_Anmerkungen_in_der_letzten_Fassung.pdf";

    private static ILocator Notes(IFrame frame) => frame.Locator("#dateien .kit-message");

    [Theory, InBoth]
    public async Task Files_are_listed_with_limits_and_only_as_text(string browser)
    {
        var frame = await OpenFilesAsync(browser, 1280,
            new("<img src=x onerror=\"document.title = 'böse'\">.zip", Size: 1_073_741_824, AgeMinutes: 121),
            new("rechnung\u202Egnp.exe", Size: 1500, AgeMinutes: 60 * 24 * 6 + 121),
            new("jemand-anderes.txt", Size: 5, User: "berta"));

        await ShowsAsync(frame, "dateien",
            "<img src=x onerror=\"document.title = 'böse'\">.zip: 1,1 GB, vor 2 Std., noch 7 Tage",
            $"rechnung\u202Egnp.exe: 1,5 KB, vor {(DateTime.Now.TimeOfDay < TimeSpan.FromMinutes(121) ? 7 : 6)} Tagen, noch 22 Std.");
        await frame.WaitForFunctionAsync(
            "() => document.querySelector('.kit-drop').textContent.includes('oder hierher ziehen. Bis 1 GB je Datei, nach 7 Tagen gelöscht. Belegt: 1,1 GB von 10 GB.')");
        Assert.Equal(0, await frame.Locator("img").CountAsync());
        Assert.NotEqual("böse", await frame.TitleAsync());
        // Richtungszeichen im Namen drehen nichts außerhalb um.
        Assert.Equal(2, await frame.Locator("strong > bdi").CountAsync());
        // Knöpfe heißen in jeder Zeile gleich. Vorleser hören dazu, um welche Datei es geht.
        Assert.Equal(["rechnung\u202Egnp.exe", "rechnung\u202Egnp.exe"], await Files(frame).Nth(1).EvaluateAsync<string[]>(
            "row => [...row.querySelectorAll('button')].map(b => document.getElementById(b.getAttribute('aria-describedby')).textContent)"));
    }

    [Theory, InBoth]
    public async Task Page_speaks_English_too(string browser)
    {
        Language = "en-US";
        var page = await OpenAsync(browser, "/m/dateien", prepare: () => AddAsync(new Stored("a.txt", Size: 5)));
        var iframe = await page.WaitForSelectorAsync("iframe[title=Files]");
        var frame = (await iframe!.ContentFrameAsync())!;

        await ShowsAsync(frame, "dateien", "a.txt: 5 bytes, just now, 7 days left");
        await frame.WaitForFunctionAsync("() => document.querySelector('.kit-drop').textContent.includes('Up to 1 GB per file, deleted after 7 days.')");
        Assert.Equal("en", (await frame.EvaluateAsync<string>("document.documentElement.lang"))[..2]);
    }

    [Theory, InBoth]
    public async Task Download_brings_the_same_file(string browser)
    {
        var content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Range(0, 60_000).Select(i => $"Zeile {i}\n")));
        var frame = await OpenFilesAsync(browser, 1280, new Stored("Übersicht 2026.txt", content));

        var download = await frame.Page.RunAndWaitForDownloadAsync(() => Button(Files(frame), "Herunterladen").ClickAsync());

        // macOS zerlegt Umlaute in Dateinamen.
        Assert.Equal(SavedAs(browser, "Übersicht 2026.txt"), SavedAs(browser, download.SuggestedFilename.Normalize()));
        Assert.Equal(content, await File.ReadAllBytesAsync(await download.PathAsync(), Ct));
        Assert.Equal(0, await Notes(frame).CountAsync());
    }

    [Theory, InBoth]
    public async Task File_that_is_gone_is_not_downloaded(string browser)
    {
        var frame = await OpenFilesAsync(browser, 1280, new Stored("a.txt", "Inhalt"u8.ToArray()));
        var downloads = 0;
        frame.Page.Download += (_, _) => downloads++;
        await SqlAsync("DELETE FROM dateien_files");

        await Button(Files(frame), "Herunterladen").ClickAsync();
        await Notes(frame).WaitForAsync();

        await frame.Page.WaitForTimeoutAsync(500);
        Assert.Equal(0, downloads);
        Assert.DoesNotContain(Requests, r => r.EndsWith("/content", StringComparison.Ordinal));
        // Der Knopf geht danach wieder.
        Assert.Null(await Button(Files(frame), "Herunterladen").GetAttributeAsync("aria-disabled"));
    }

    [Theory, InBoth]
    public async Task Another_user_downloads_nothing_from_this_page(string browser)
    {
        var frame = await OpenFilesAsync(browser, 1280, new Stored("a.txt", "Inhalt"u8.ToArray()));
        var downloads = 0;
        frame.Page.Download += (_, _) => downloads++;
        await SignInAsync("berta");

        await Button(Files(frame), "Herunterladen").ClickAsync();

        Assert.Equal("In diesem Browser ist jetzt jemand anderes angemeldet. Lade die Seite neu.", await Notes(frame).TextContentAsync());
        Assert.Equal(0, downloads);
    }

    [Theory, InBoth]
    public async Task Deleting_asks_first(string browser)
    {
        var frame = await OpenFilesAsync(browser, 1280, new("a.txt", "eins"u8.ToArray()), new("b.txt", "zwei"u8.ToArray(), 5));
        var row = Files(frame).First;

        await Button(row, "Löschen").ClickAsync();
        await row.GetByText("Wirklich löschen?").WaitForAsync();
        Assert.Equal(2, (await StoredAsync()).Length);
        await Button(row, "Abbrechen").ClickAsync();
        await Button(row, "Löschen").ClickAsync();
        await Button(row, "Löschen").ClickAsync();

        await ShowsAsync(frame, "dateien", "b.txt: 4 Byte, vor 5 Min., noch 7 Tage");
        await HeardAsync(frame.Page, "Gelöscht");
        Assert.Equal("dateien", await FocusAsync(frame));
        Assert.Single(await StoredAsync());
        Assert.Single(Directory.GetFiles(Folder));

        // Anderswo gelöscht: weg ist weg.
        await SqlAsync("DELETE FROM dateien_files");
        await Button(Files(frame), "Löschen").ClickAsync();
        await Button(Files(frame), "Löschen").ClickAsync();
        await frame.GetByText("Noch keine Dateien.").WaitForAsync();
    }

    [Theory, InBoth]
    public async Task Module_switched_off_does_not_look_like_deleted(string browser)
    {
        var frame = await OpenFilesAsync(browser, 1280, new Stored("a.txt", "eins"u8.ToArray()));
        Intercept = (http, _) => RefuseAsync(http, 404, "Not found.");

        await Button(Files(frame), "Löschen").ClickAsync();
        await Button(Files(frame), "Löschen").ClickAsync();

        await frame.GetByText("Das Modul „Dateien“ ist nicht verfügbar. Gelöscht wurde nichts.").WaitForAsync();
        Assert.Equal(1, await Files(frame).CountAsync());
    }

    [Theory, InBoth]
    public async Task List_catches_up_quietly_and_never_goes_back(string browser)
    {
        var frame = await OpenFilesAsync(browser, 1280, new Stored("a.txt", "eins"u8.ToArray()));
        var (gate, arrived) = (new TaskCompletionSource(), new TaskCompletionSource());
        var lists = 0;
        Intercept = async (http, next) =>
        {
            if (http.Request.Method != "GET" || Interlocked.Increment(ref lists) != 1)
            {
                await next();
                return;
            }
            // Diese Antwort kennt den alten Stand und kommt als letzte an.
            http.Response.OnStarting(async () =>
            {
                arrived.TrySetResult();
                await gate.Task;
            });
            await next();
        };
        await VisibleAsync(frame);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);

        // Was ein anderes Gerät inzwischen tut.
        await AddAsync(new Stored("b.txt", "zwei"u8.ToArray()));
        await SqlAsync("DELETE FROM dateien_files WHERE Name = 'a.txt'");
        await VisibleAsync(frame);
        await ShowsAsync(frame, "dateien", "b.txt: 4 Byte, gerade eben, noch 7 Tage");
        gate.SetResult();
        await frame.Page.WaitForTimeoutAsync(500);
        await ShowsAsync(frame, "dateien", "b.txt: 4 Byte, gerade eben, noch 7 Tage");

        // Geht das stille Nachladen schief, bleibt die Liste einfach stehen.
        Intercept = (http, _) => RefuseAsync(http, 503, "Gerade nicht.");
        await VisibleAsync(frame);
        await frame.Page.WaitForTimeoutAsync(500);
        Assert.Equal(1, await Files(frame).CountAsync());
        Assert.Equal(0, await Notes(frame).CountAsync());
    }

    [Theory, InBoth]
    public async Task Failed_first_loading_says_why(string browser)
    {
        Intercept = (http, _) => RefuseAsync(http, 503, "Gerade nicht.");
        var frame = await OpenFilesAsync(browser);
        Assert.Equal("Gerade nicht.", await Notes(frame).TextContentAsync());

        Intercept = null;
        await VisibleAsync(frame);
        await frame.GetByText("Noch keine Dateien.").WaitForAsync();
        Assert.Equal(0, await Notes(frame).CountAsync());
    }

    [Theory, InBoth]
    public async Task Everything_works_with_the_keyboard(string browser)
    {
        var frame = await OpenFilesAsync(browser, 1280, new Stored("a.txt", "eins"u8.ToArray()));
        var page = frame.Page;
        await frame.EvaluateAsync("() => { document.querySelector('.kit-drop button').focus(); }");

        var chooser = await ChooserAsync(frame, () => page.Keyboard.PressAsync("Enter"));
        Assert.True(chooser.IsMultiple);
        Intercept = async (http, next) =>
        {
            if (IsPart(http))
                await RefuseAsync(http, 507, "Kein Platz.");
            else
                await next();
        };
        await chooser.SetFilesAsync(OwnFile("neu.bin", 5));
        await ShowsAsync(frame, "uploads", "neu.bin: Kein Platz.");

        // Safari erreicht Knöpfe mit der Tabulatortaste nur, wenn der Nutzer es einstellt.
        await Button(Uploads(frame), "Erneut versuchen").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await ShowsAsync(frame, "uploads", "neu.bin: Kein Platz.");
        // Der Knopf verschwand zwischendurch, der Fokus blieb in der Zeile.
        Assert.Equal("Entfernen", await FocusAsync(frame));
        await page.Keyboard.PressAsync("Enter");
        await ShowsAsync(frame, "uploads");
        Assert.Equal("Dateien auswählen", await FocusAsync(frame));

        await Button(Files(frame), "Löschen").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await frame.GetByText("Wirklich löschen?").WaitForAsync();
        await Button(Files(frame), "Löschen").FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await frame.GetByText("Noch keine Dateien.").WaitForAsync();
        Assert.Equal("dateien", await FocusAsync(frame));
    }

    [Theory, InBoth]
    public async Task Nothing_overflows_on_a_phone(string browser)
    {
        var frame = await OpenFilesAsync(browser, 390, new Stored(LongName, Size: 1_073_741_824));
        Intercept = async (http, next) =>
        {
            if (IsPart(http))
                await RefuseAsync(http, 507, "Auf dem Server ist kein Platz mehr.");
            else
                await next();
        };

        await ChooseAsync(frame, OwnFile(LongName, 5));
        await ShowsAsync(frame, "uploads", $"{LongName}: Auf dem Server ist kein Platz mehr.");
        await Button(Files(frame).First, "Löschen").ClickAsync();

        Assert.True(await frame.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"));
        Assert.Empty(await frame.EvaluateAsync<string[]>(
            "() => [...document.querySelectorAll('button')].filter(b => b.offsetParent && b.getBoundingClientRect().height < 40).map(b => b.textContent)"));
    }

    /// <summary>Der Tab wird wieder sichtbar.</summary>
    private static Task VisibleAsync(IFrame frame)
        => frame.EvaluateAsync("() => { document.dispatchEvent(new Event('visibilitychange')); }");
}
