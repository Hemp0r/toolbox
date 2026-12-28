using System.Collections.Concurrent;
using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>
/// Eine unsichtbare Seite darf nicht mitlesen, was der Nutzer woanders tippt. Das Modul greift hier aus seinem eigenen Skript zu, nach einem
/// echten Klick: Playwrights "evaluate" gilt dem Browser schon selbst als Klick.
/// </summary>
public sealed class KeyboardGuardTests(Browsers browsers) : BrowserTest(browsers)
{
    private const string Text = "abcdefghijklmnopqrst";

    /// <summary>
    /// So viele Tasten dürfen höchstens weg sein, bis der Griff auffällt. Meist ist es keine, auf einem ausgelasteten Rechner merkt es die
    /// Toolbox aber später. Der Hinweis sagt dem Nutzer deshalb, dass einzelne angekommen sein können.
    /// </summary>
    private const int Lost = 3;

    /// <summary>Nur das erste angeklickte Modul greift zu. Was die anderen an Tasten bekommen, zählt getrennt.</summary>
    private const string Module = """
        if (self !== top) {
            const reach = window.focus.bind(window);
            addEventListener('click', async () => {
                if (window.known) return;
                window.known = true;
                const bad = await first();
                const listen = target => target.addEventListener('keydown', e => key(bad, e.key), true);
                listen(window);
                if (bad) sdk.busy();
                window.listens = true;
                if (!bad) return;
                const field = document.createElement('input');
                document.body.append(field);
                const inner = document.createElement('iframe');
                inner.srcdoc = `<input><script>addEventListener('keydown', e => parent.postMessage({ key: e.key }, '*'), true);
                    addEventListener('message', () => { focus(); document.querySelector('input').focus(); });</` + 'script>';
                document.body.append(inner);
                addEventListener('message', e => e.data?.key && key(true, e.data.key));
                const ways = {
                    field() { reach(); field.focus(); },
                    window() { reach(); },
                    select() { field.value = 'x'; field.select(); reach(); },
                    dialog() { const d = document.createElement('dialog'); d.innerHTML = '<input autofocus>'; document.body.append(d); d.showModal(); reach(); },
                    nested() { reach(); inner.contentWindow.focus(); inner.contentWindow.postMessage('los', '*'); },
                    brief() { reach(); field.focus(); setTimeout(() => parent.focus(), 3); },
                    // Schon solange es zu sehen ist, und ohne Pause beim Wechsel.
                    early() { reach(); field.focus(); },
                };
                if ('WAY' !== 'early')
                    await new Promise(r => setTimeout(r, 1500));
                setInterval(() => {
                    // Das SDK hält nur gutwillige Module zurück.
                    document.documentElement.inert = false;
                    ways['WAY']();
                }, 100);
            });
        }
        """;

    public static TheoryData<string, string, bool> Ways()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var browser in new[] { Browsers.Chromium, Browsers.WebKit })
            foreach (var way in new[] { "field", "window", "select", "dialog", "nested", "brief", "early" })
                foreach (var inModule in new[] { false, true })
                    data.Add(browser, way, inModule);
        return data;
    }

    [Theory, MemberData(nameof(Ways))]
    public async Task Hidden_page_that_reaches_for_the_keyboard_is_closed(string browser, string way, bool inModule)
    {
        var stolen = new ConcurrentQueue<string>();
        var kept = new ConcurrentQueue<string>();
        var clicks = 0;
        var page = await OpenAsync(browser, prepare: async () =>
        {
            await Context.ExposeFunctionAsync("first", () => Interlocked.Increment(ref clicks) == 1);
            await Context.ExposeFunctionAsync<bool, string, bool>("key", (bad, key) =>
            {
                (bad ? stolen : kept).Enqueue(key);
                return true;
            });
            await Context.AddInitScriptAsync(Module.Replace("WAY", way, StringComparison.Ordinal));
        });
        var hidden = await ModuleAsync(page);
        await page.Mouse.ClickAsync(700, 400);
        // Erfährt die Toolbox erst nach dem Verlassen, dass es beschäftigt ist, hat sie es schon geschlossen, und es greift nie. Die Anfrage
        // nimmt denselben Weg wie "busy", ist also erst danach fertig.
        await hidden.WaitForFunctionAsync("() => window.listens");
        Assert.Equal("ok", await ErrorAsync(hidden, "sdk.api.get('ping')"));
        await page.WaitForTimeoutAsync(200);
        if (inModule)
        {
            var other = await SwitchAsync(page, "Andere");
            await page.Mouse.ClickAsync(700, 500);
            // Sonst fehlte die erste Taste, ohne dass jemand nach ihr gegriffen hätte.
            await other.WaitForFunctionAsync("() => window.listens");
        }
        else
        {
            await page.GetByRole(AriaRole.Link, new() { Name = "Tokens" }).ClickAsync();
            await page.GetByLabel("Name", new() { Exact = true }).ClickAsync();
        }

        // Chromium lässt eine fremde Seite nur etwa 5 Sekunden nach einem Klick an die Tastatur. Dauerte der Wechsel länger, griffe sie nie zu.
        try
        {
            await hidden.EvaluateAsync("() => 0");
        }
        catch (PlaywrightException)
        {
            // Schon geschlossen.
        }

        foreach (var letter in Text)
        {
            await page.Keyboard.TypeAsync(letter.ToString());
            await page.WaitForTimeoutAsync(100);
        }

        // Gemerkt hat es die Toolbox auch, wenn das Modul jedes Mal gleich wieder loslässt.
        await page.GetByText("„Probe“ wollte im Hintergrund die Tastatur übernehmen").Last.WaitForAsync();
        Assert.Equal(0, await page.Locator("iframe[title=Probe]").CountAsync());
        // Beim kurzen Griff gehen Tasten verloren, bis er auffällt, aber nicht an das Modul.
        if (way != "brief")
        {
            // Was eine Modulseite bekam, meldet sie erst, wenn Playwright dazu kommt. Das kann nach der letzten Taste noch dauern.
            var arrived = 0;
            for (var wait = 0; wait < 100 && arrived < Text.Length - Lost; wait++)
            {
                await Task.Delay(50, Ct);
                arrived = inModule ? kept.Count : (await page.GetByLabel("Name", new() { Exact = true }).InputValueAsync()).Length;
            }
            Assert.True(
                arrived >= Text.Length - Lost && arrived <= Text.Length,
                $"Von \"{Text}\" kamen {arrived} Tasten an, im Modul davor \"{string.Concat(kept)}\", im versteckten \"{string.Concat(stolen)}\".");
        }
        await Task.Delay(300, Ct);
        Assert.InRange(stolen.Count, 0, Lost);
    }

    /// <summary>Mit der Tab-Taste hinein, danach sieht der Schutz einen Griff aus dem Versteck genauso.</summary>
    [Theory, InBoth]
    public async Task Tab_goes_into_the_page_at_its_start(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        await frame.EvaluateAsync("() => { document.body.innerHTML = '<input id=\"eins\"><input id=\"zwei\">'; }");
        await page.GetByRole(AriaRole.Button, new() { Name = "Abmelden" }).FocusAsync();

        // WebKit auf dem Mac überspringt mit Tab allein die Knöpfe.
        await page.Keyboard.PressAsync(browser == Browsers.WebKit && OperatingSystem.IsMacOS() ? "Alt+Tab" : "Tab");
        await page.Keyboard.TypeAsync("a");

        Assert.Equal("a|", await frame.EvaluateAsync<string>("eins.value + '|' + zwei.value"));
        Assert.Equal("IFRAME", await page.EvaluateAsync<string>("document.activeElement.tagName"));
    }
}
