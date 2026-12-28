using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Seiten, die nach dem Wechsel zu einer anderen Seite unsichtbar weiterarbeiten.</summary>
public sealed class BusyPageTests(Browsers browsers) : BrowserTest(browsers)
{
    /// <summary>Lädt Teil um Teil hoch, bis etwas schiefgeht. "done()" meldet die Seite als fertig.</summary>
    private const string Upload = """
        () => {
            window.mark = 1;
            window.parts = 0;
            window.errors = [];
            window.done = sdk.busy();
            (async () => {
                while (true) {
                    try {
                        await sdk.api.upload('echo/a', new Blob([new Uint8Array(100_000)]), { method: 'PUT' });
                        parts++;
                    } catch (e) {
                        errors.push(`${e.status} ${e.detail}`);
                        return;
                    }
                }
            })();
        }
        """;

    /// <summary>Sonst wartete Playwright auf das nächste Bild, und in einem unsichtbaren iframe kommt keines.</summary>
    private static async Task UntilAsync(IFrame frame, string condition, object? arg = null)
        => await frame.WaitForFunctionAsync(condition, arg, new() { PollingInterval = 50 });

    private static async Task<IFrame> StartAsync(IPage page)
    {
        var frame = await ModuleAsync(page);
        await frame.EvaluateAsync(Upload);
        await frame.WaitForFunctionAsync("() => parts > 0");
        return frame;
    }

    private static async Task LeaveAsync(IPage page)
    {
        await page.GetByRole(AriaRole.Link, new() { Name = "Tokens" }).ClickAsync();
        await page.WaitForURLAsync("**/tokens");
        await page.GetByRole(AriaRole.Heading, new() { Level = 1 }).WaitForAsync();
    }

    private static Task ReturnAsync(IPage page) => page.GetByRole(AriaRole.Link, new() { Name = "Probe" }).ClickAsync();

    private static Task NoFrameAsync(IPage page) => page.WaitForFunctionAsync("() => !document.querySelector('iframe[title]')");

    [Theory, InBoth]
    public async Task A_busy_page_keeps_its_state_and_its_upload(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await StartAsync(page);

        await LeaveAsync(page);
        var parts = await frame.EvaluateAsync<int>("parts");
        await UntilAsync(frame, "before => parts > before + 3", parts);
        await ReturnAsync(page);

        var back = await ModuleAsync(page);
        Assert.Same(frame, back);
        Assert.Equal(1, await back.EvaluateAsync<int>("mark"));
        Assert.Empty(await back.EvaluateAsync<string[]>("errors"));
        await page.WaitForFunctionAsync("() => document.activeElement.tagName === 'IFRAME'");
        // Einmal geladen, nicht zweimal.
        Assert.Single(Requests, r => r.StartsWith("GET /m-files/", StringComparison.Ordinal) && r.EndsWith("/index.html", StringComparison.Ordinal));
    }

    [Theory, InBoth]
    public async Task Another_module_takes_its_place_meanwhile(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await StartAsync(page);

        var other = await SwitchAsync(page, "Andere");
        Assert.Equal("ok", await ErrorAsync(other, "sdk.navigate('x')"));
        await page.WaitForURLAsync("**/m/probe2/x");
        var box = (await page.Locator("iframe[title=Andere]").BoundingBoxAsync())!;
        Assert.Equal((0, 800), ((int)box.Y, (int)Math.Round(box.Height)));

        await ReturnAsync(page);
        Assert.Same(frame, await ModuleAsync(page));
        Assert.Equal(1, await page.Locator("iframe[title]").CountAsync());
    }

    [Theory, InBoth]
    public async Task It_learns_the_current_address_on_return(string browser)
    {
        var page = await OpenAsync(browser, "/m/probe/berlin?tag=2");
        var frame = await StartAsync(page);
        await frame.EvaluateAsync("() => { window.seen = []; sdk.on('navigate', path => seen.push(path)); }");
        await frame.WaitForFunctionAsync("() => seen.length === 1");

        await LeaveAsync(page);
        await page.GoBackAsync();
        await frame.WaitForFunctionAsync("() => seen.length === 2");
        await LeaveAsync(page);
        await ReturnAsync(page);
        await frame.WaitForFunctionAsync("() => seen.length === 3");

        Assert.Equal(["berlin?tag=2", "berlin?tag=2", ""], await frame.EvaluateAsync<string[]>("seen"));
        await frame.EvaluateAsync("sdk.navigate('hamburg')");
        await page.WaitForURLAsync("**/m/probe/hamburg");
    }

    [Theory, InBoth]
    public async Task An_idle_page_is_closed(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await StartAsync(page);
        await frame.EvaluateAsync("done()");
        // Die Meldung ist da, sobald eine spätere Antwort da ist.
        await ErrorAsync(frame, "sdk.storage.get('x')");

        await LeaveAsync(page);

        await NoFrameAsync(page);
    }

    [Theory, InBoth]
    public async Task It_closes_when_it_is_done(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await StartAsync(page);
        await frame.EvaluateAsync("() => { sdk.api.get('slow').catch(() => { }); }");
        await EventuallyAsync(() => Toolbox.Counts.Waiting == 1, "Das Modul hat die Anfrage nicht bekommen.");
        await LeaveAsync(page);
        await page.WaitForTimeoutAsync(500);
        Assert.Equal((1, 0), (Toolbox.Counts.Waiting, Toolbox.Counts.Cancelled));

        await frame.EvaluateAsync("() => { setTimeout(done, 0); }");

        await NoFrameAsync(page);
        await EventuallyAsync(() => Toolbox.Counts is { Waiting: 0, Cancelled: 1 }, "Es läuft noch etwas im geschlossenen Modul.");
    }

    [Theory, InBoth]
    public async Task Releasing_twice_does_not_release_another(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await StartAsync(page);
        await frame.EvaluateAsync("() => { const other = sdk.busy(); other(); other(); }");
        await ErrorAsync(frame, "sdk.storage.get('x')");

        await LeaveAsync(page);
        await page.WaitForTimeoutAsync(500);

        Assert.Equal(1, await frame.EvaluateAsync<int>("mark"));
    }

    [Theory, InBoth]
    public async Task Hidden_it_cannot_navigate_copy_or_open_links(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await StartAsync(page);
        // Kurz nach einem Klick erlaubte WebKit dem SDK den direkten Weg.
        await frame.EvaluateAsync("() => { window.copied = 0; navigator.clipboard.write = () => { copied++; return Promise.resolve(); }; }");
        await LeaveAsync(page);

        foreach (var call in new[] { "sdk.navigate('berlin')", "sdk.copy('x')", "sdk.openLink('https://example.com/')", "sdk.download('ping')" })
            Assert.Equal("409 Die Seite ist gerade nicht zu sehen.", await ErrorAsync(frame, call));
        Assert.Equal(0, await frame.EvaluateAsync<int>("copied"));
        await frame.EvaluateAsync("() => { sdk.announce('Aus dem Off'); sdk.actions.register('a', 'Knopf', () => { }); }");
        await ErrorAsync(frame, "sdk.storage.get('x')");
        await page.WaitForTimeoutAsync(300);

        Assert.EndsWith("/tokens", page.Url);
        Assert.Equal(0, await page.Locator("dialog").CountAsync());
        Assert.DoesNotContain("Aus dem Off", await page.Locator(".nur-vorleser[role=status]").TextContentAsync());
        Assert.Equal(0, await page.GetByRole(AriaRole.Button, new() { Name = "Knopf" }).CountAsync());

        var saved = await page.RunAndWaitForDownloadAsync(() => frame.EvaluateAsync("sdk.save('a.txt', 'fertig')"));
        Assert.Equal("a.txt", saved.SuggestedFilename);

        // Der Knopf wartet, bis die Seite wieder da ist.
        await ReturnAsync(page);
        await page.GetByRole(AriaRole.Button, new() { Name = "Knopf" }).WaitForAsync();
        Assert.Equal("ok", await ErrorAsync(frame, "sdk.copy('x')"));
        Assert.Equal(1, await frame.EvaluateAsync<int>("copied"));
    }

    /// <summary>
    /// Ein gutwilliges Modul setzt den Cursor nach dem Hochladen ins nächste Feld. Das darf dem Nutzer nicht die Tastatur nehmen, und die
    /// Toolbox darf es nicht für einen Angriff halten.
    /// </summary>
    [Theory, InBoth]
    public async Task Hidden_it_cannot_take_the_keyboard(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await StartAsync(page);
        await frame.EvaluateAsync("""
            () => {
                document.body.innerHTML = '<input id="eins"><input id="zwei">';
                addEventListener('keydown', e => window.keys = (window.keys ?? '') + e.key);
            }
            """);
        await frame.ClickAsync("#eins");
        await page.GetByRole(AriaRole.Link, new() { Name = "Tokens" }).ClickAsync();
        var name = page.GetByLabel("Name", new() { Exact = true });
        await name.ClickAsync();
        await UntilAsync(frame, "() => document.documentElement.inert");

        await frame.EvaluateAsync("() => { window.focus(); document.querySelector('#zwei').focus(); }");
        await page.Keyboard.TypeAsync("abc", new() { Delay = 50 });

        Assert.Equal("abc", await name.InputValueAsync());
        Assert.Null(await frame.EvaluateAsync<string?>("window.keys"));
        await ReturnAsync(page);
        Assert.Same(frame, await ModuleAsync(page));
        // Der Nutzer tippt dort weiter, wo er war.
        await page.WaitForFunctionAsync("() => document.activeElement.tagName === 'IFRAME'");
        await UntilAsync(frame, "() => !document.documentElement.inert");
        await UntilAsync(frame, "() => document.activeElement.id === 'eins'");
        await page.Keyboard.TypeAsync("d");
        Assert.Equal("d|", await frame.EvaluateAsync<string>("eins.value + '|' + zwei.value"));
        await frame.EvaluateAsync("() => { window.focus(); document.querySelector('#zwei').focus(); }");
        await page.Keyboard.TypeAsync("e");
        Assert.Equal("d|e", await frame.EvaluateAsync<string>("eins.value + '|' + zwei.value"));
    }

    /// <summary>Mit „Zurück“ geht der Nutzer, während die Tastatur noch in der Seite ist. Dafür kann sie nichts.</summary>
    [Theory, InBoth]
    public async Task Leaving_with_the_keyboard_inside_keeps_it(string browser)
    {
        var page = await OpenAsync(browser, "/tokens");
        await page.GetByRole(AriaRole.Link, new() { Name = "Probe" }).ClickAsync();
        var frame = await StartAsync(page);
        await frame.EvaluateAsync("() => { document.body.innerHTML = '<input>'; }");
        await frame.ClickAsync("input");

        await page.EvaluateAsync("history.back()");
        await page.WaitForURLAsync("**/tokens");
        await page.WaitForFunctionAsync("() => document.activeElement.tagName !== 'IFRAME'");
        await page.Keyboard.TypeAsync("geheim");

        Assert.Equal("", await frame.EvaluateAsync<string>("document.querySelector('input').value"));
        Assert.Equal(1, await page.Locator("iframe[title=Probe]").CountAsync());
        Assert.Equal(0, await page.Locator("main .modul-hinweise .hinweis").CountAsync());
    }

    /// <summary>
    /// Manche Seite holt den Cursor zurück, sobald er ihr Feld verlässt. Beim Wechsel weiß sie noch nicht, dass sie unsichtbar ist: Die Tastatur
    /// bekommt sie nicht, geschlossen wird sie dafür aber nicht.
    /// </summary>
    [Theory, InBoth]
    public async Task Reaching_briefly_while_disappearing_is_forgiven(string browser)
    {
        var page = await OpenAsync(browser, "/tokens");
        await page.GetByRole(AriaRole.Link, new() { Name = "Probe" }).ClickAsync();
        var frame = await StartAsync(page);
        await frame.EvaluateAsync("""
            () => {
                document.body.innerHTML = '<input>';
                const reach = window.focus.bind(window);
                const field = document.querySelector('input');
                window.reached = 0;
                // Das erste Mal verlässt die Tastatur sie vielleicht schon, bevor sie unsichtbar ist.
                addEventListener('blur', () => reached < 2 && setTimeout(() => { reached++; reach(); field.focus(); }));
            }
            """);
        await frame.ClickAsync("input");

        await page.EvaluateAsync("history.back()");
        await page.WaitForURLAsync("**/tokens");
        await UntilAsync(frame, "() => reached > 0");
        await page.WaitForFunctionAsync("() => document.activeElement.tagName !== 'IFRAME'");
        await page.Keyboard.TypeAsync("geheim", new() { Delay = 50 });

        Assert.Equal("", await frame.EvaluateAsync<string>("document.querySelector('input').value"));
        Assert.Equal(1, await page.Locator("iframe[title=Probe]").CountAsync());
        Assert.Equal(0, await page.Locator("main .modul-hinweise .hinweis").CountAsync());
    }

    /// <summary>Danach meldet sich vielleicht kein SDK mehr, und die Seite bliebe bis zum Abmelden offen.</summary>
    [Theory, InBoth]
    public async Task Going_to_another_document_ends_the_work(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await StartAsync(page);

        await page.RunAndWaitForResponseAsync(
            () => frame.EvaluateAsync("() => { setTimeout(() => location.href = 'gibtsnicht.html', 0); }"),
            response => response.Url.EndsWith("/gibtsnicht.html", StringComparison.Ordinal));
        await LeaveAsync(page);

        await NoFrameAsync(page);
        page.Dialog += (_, dialog) => Assert.Fail(dialog.Type);
        await page.ReloadAsync();
    }

    /// <summary>Ein Dialog des Browsers sperrt sonst die ganze Toolbox, auch wenn die Seite dahinter nicht mehr zu sehen ist.</summary>
    [Theory, InBoth]
    public async Task Leaving_closes_an_open_question(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await StartAsync(page);
        await frame.EvaluateAsync("() => { window.answer = sdk.openLink('https://example.com/'); }");
        await page.GetByRole(AriaRole.Dialog).WaitForAsync();

        await page.EvaluateAsync("Blazor.navigateTo('/tokens')");

        Assert.False(await frame.EvaluateAsync<bool>("answer"));
        await page.WaitForFunctionAsync("() => !document.querySelector('dialog')");
    }

    [Theory, InBoth]
    public async Task Signing_out_closes_it(string browser)
    {
        var page = await OpenAsync(browser);
        await StartAsync(page);
        await LeaveAsync(page);

        await page.GetByRole(AriaRole.Button, new() { Name = "Abmelden" }).ClickAsync();
        await page.GetByRole(AriaRole.Heading, new() { Name = "Abgemeldet" }).WaitForAsync();

        await NoFrameAsync(page);
        // Auch die Rückfrage beim Schließen ist weg.
        page.Dialog += (_, dialog) => Assert.Fail(dialog.Type);
        await page.ReloadAsync();
    }

    [Theory, InBoth]
    public async Task Another_user_never_gets_it(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await StartAsync(page);
        await LeaveAsync(page);

        // In einem anderen Tab, mitten im Upload.
        await SignInAsync("berta");
        await UntilAsync(frame, "() => errors.length > 0");
        Assert.Equal(
            "409 In diesem Browser ist jetzt jemand anderes angemeldet. Lade die Seite neu.",
            Assert.Single(await frame.EvaluateAsync<string[]>("errors")));
        var sent = Requests.Count(r => r.StartsWith("PUT ", StringComparison.Ordinal));
        Assert.Equal(sent - 1, await frame.EvaluateAsync<int>("parts"));

        await ReturnAsync(page);
        await page.WaitForFunctionAsync("() => document.querySelector('.modul:not([hidden]) > iframe')");
        var fresh = await ModuleAsync(page);
        Assert.Equal("berta|undefined", await fresh.EvaluateAsync<string>("sdk.user.then(user => `${user.name}|${window.mark}`)"));
        Assert.Equal(1, await page.Locator("iframe[title]").CountAsync());
    }

    /// <summary>Auch ohne dass jemand zur Seite zurückkehrt.</summary>
    [Theory, InBoth]
    public async Task Another_user_closes_it_when_the_tab_is_seen_again(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await StartAsync(page);
        await LeaveAsync(page);
        // In einem anderen Tab, mitten im Upload.
        await SignInAsync("berta");

        await page.EvaluateAsync("() => { document.dispatchEvent(new Event('visibilitychange')); }");

        await NoFrameAsync(page);
    }

    [Theory, InBoth]
    public async Task Switching_the_module_off_closes_it(string browser)
    {
        var page = await OpenAsync(browser);
        await StartAsync(page);
        await LeaveAsync(page);

        await Toolbox.SetModule("probe", disabled: true);
        await page.EvaluateAsync("() => { document.dispatchEvent(new Event('visibilitychange')); }");

        await NoFrameAsync(page);
    }

    [Theory, InBoth]
    public async Task Closing_the_tab_asks(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await StartAsync(page);
        // Browser fragen nur, wenn der Nutzer hier schon etwas getan hat.
        await frame.ClickAsync("h1");
        await LeaveAsync(page);
        var asked = new TaskCompletionSource<string>();
        page.Dialog += async (_, dialog) =>
        {
            asked.TrySetResult(dialog.Type);
            await dialog.DismissAsync();
        };

        // WebKit wartet beim Schließen keine 300 ms auf die Seite und schließt dann ungefragt, auch eine leere. Beim Neuladen fragt es immer,
        // und es ist dieselbe Frage.
        if (browser == Browsers.WebKit)
            await page.EvaluateAsync("() => { setTimeout(() => location.reload(), 0); }");
        else
            await page.CloseAsync(new() { RunBeforeUnload = true });

        Assert.Equal("beforeunload", await asked.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct));
        Assert.Equal(1, await frame.EvaluateAsync<int>("mark"));

        var closed = new TaskCompletionSource();
        page.Close += (_, _) => closed.SetResult();
        await frame.EvaluateAsync("() => { setTimeout(done, 0); }");
        await NoFrameAsync(page);
        // Hört niemand auf das Ereignis, schließt WebKit hier gar nicht, auch keine leere Seite.
        await page.EvaluateAsync("() => { window.addEventListener('beforeunload', () => { }); }");
        await page.CloseAsync(new() { RunBeforeUnload = true });
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(15), Ct);
    }

    /// <summary>Wer auf die Rückfrage hin bleibt, meldet sich in einem anderen Tab an. Dann muss es hier weitergehen.</summary>
    [Theory, InBoth]
    public async Task Staying_after_the_session_ended_goes_on(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        // Kein laufender Upload: Die Uhr springt vor, er liefe in seine Frist.
        await frame.EvaluateAsync("() => { sdk.busy(); }");
        Assert.Equal("ok", await ErrorAsync(frame, "sdk.api.get('ping')"));
        await frame.ClickAsync("h1");
        page.Dialog += async (_, dialog) => await dialog.DismissAsync();

        EndSession();

        Assert.StartsWith("401 Deine Anmeldung ist abgelaufen.", await ErrorAsync(frame, "sdk.api.get('ping')"));
        await SignInAsync("anna");
        Assert.Equal("ok", await ErrorAsync(frame, "sdk.api.get('ping')"));
    }

    [Theory, InBoth]
    public async Task A_hidden_page_is_out_of_reach(string browser)
    {
        var page = await OpenAsync(browser);
        await StartAsync(page);
        await LeaveAsync(page);

        Assert.True(await page.EvaluateAsync<bool>("() => document.querySelector('.modul').inert"));
        Assert.False(await page.Locator("iframe[title=Probe]").IsVisibleAsync());
        for (var i = 0; i < 40; i++)
        {
            await page.Keyboard.PressAsync("Tab");
            Assert.NotEqual("IFRAME", await page.EvaluateAsync<string>("document.activeElement.tagName"));
        }
        // Die andere Seite sieht aus wie sonst auch.
        Assert.Equal("block", await page.EvaluateAsync<string>("getComputedStyle(document.querySelector('main')).display"));
    }
}
