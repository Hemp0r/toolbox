using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Was ein Modul vom Rahmen um sich herum haben kann.</summary>
public sealed class SdkFrameTests(Browsers browsers) : BrowserTest(browsers)
{
    [Theory, InBoth]
    public async Task Theme_and_user_arrive_at_the_start(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        Assert.Equal("anna|0|light|#0B5D52|#0B5D52", await frame.EvaluateAsync<string>("""
            async () => {
                const user = await sdk.user;
                const theme = await new Promise(done => sdk.on('theme', done));
                return [user.name, user.roles.length, theme.mode, theme.colors.accent, getComputedStyle(document.documentElement).getPropertyValue('--toolbox-accent')].join('|');
            }
            """));
    }

    [Theory, InBoth]
    public async Task Navigate_changes_the_address_without_reloading(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        await frame.EvaluateAsync("() => { window.seen = []; sdk.on('navigate', path => seen.push(path)); }");

        await frame.EvaluateAsync("sdk.navigate('städte/berlin?tag=2')");
        await page.WaitForURLAsync("**/m/probe/st%C3%A4dte/berlin?tag=2");
        await frame.EvaluateAsync("sdk.navigate('?tag=3', { replace: true })");
        await page.WaitForURLAsync("**/m/probe/?tag=3");
        await frame.WaitForFunctionAsync("() => seen.length === 3");
        await page.GoBackAsync();
        await frame.WaitForFunctionAsync("() => seen.length === 4");

        // "städte" ist ersetzt, die Seite nie neu geladen.
        Assert.Equal(["", "st%C3%A4dte/berlin?tag=2", "?tag=3", ""], await frame.EvaluateAsync<string[]>("seen"));
    }

    [Theory, InBoth]
    public async Task Navigate_cannot_leave_the_module(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);

        foreach (var path in new[]
        {
            "../../tokens", "/tokens", "%2e%2e/%2e%2e/tokens", "..%2f..%2ftokens", "..%252ftokens", "..\\..\\tokens", "//example.com", "https://example.com",
            "javascript:alert(1)", "../probe2", "/m/probe2/", "a#b", new string('a', 1001),
        })
            Assert.StartsWith("400 ", await ErrorAsync(frame, "sdk.navigate(arg)", path));

        Assert.Equal($"{Origin}/m/probe", page.Url);
    }

    [Theory, InBoth]
    public async Task Link_is_shown_before_it_opens(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        await Context.RouteAsync("https://xn--exmple-cua.com/**", route => route.FulfillAsync(new() { ContentType = "text/html", Body = "<p>Ziel" }));
        await frame.EvaluateAsync("document.querySelector('a').focus()");

        await frame.EvaluateAsync("() => { window.answer = sdk.openLink('https://exämple.com/a?b=c'); }");
        var dialog = page.GetByRole(AriaRole.Dialog);
        await dialog.GetByText("https://xn--exmple-cua.com/a?b=c").WaitForAsync();
        Assert.StartsWith("409 ", await ErrorAsync(frame, "sdk.openLink('https://example.com')"));
        await page.Keyboard.PressAsync("Escape");
        Assert.False(await frame.EvaluateAsync<bool>("answer"));
        await page.WaitForFunctionAsync("() => document.activeElement.tagName === 'IFRAME'");

        await frame.EvaluateAsync("() => { window.answer = sdk.openLink('https://exämple.com/a?b=c'); }");
        var opened = await Context.RunAndWaitForPageAsync(() => dialog.GetByRole(AriaRole.Link, new() { Name = "Öffnen" }).ClickAsync());
        Assert.True(await frame.EvaluateAsync<bool>("answer"));
        await opened.WaitForURLAsync("https://xn--exmple-cua.com/a?b=c");
        Assert.True(await opened.EvaluateAsync<bool>("opener === null"));
        await dialog.WaitForAsync(new() { State = WaitForSelectorState.Detached });
    }

    [Theory, InBoth]
    public async Task Bad_links_are_refused(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);

        foreach (var url in new[] { "javascript:alert(1)", "data:text/html,x", "blob:https://example.com/x", "file:///etc/passwd", "https://a@example.com", "https://a:b@example.com", "/tokens", "", "https://example.com/" + new string('a', 2000) })
            Assert.StartsWith("400 ", await ErrorAsync(frame, "sdk.openLink(arg)", url));

        Assert.Equal(0, await page.Locator("dialog").CountAsync());
    }

    [Fact]
    public async Task Copy_works_after_loading_the_text()
    {
        var page = await OpenAsync(Browsers.Chromium);
        await Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"], new() { Origin = Origin });
        var frame = await ModuleAsync(page);

        Assert.Equal("ok", await ErrorAsync(frame, "sdk.copy(sdk.api.get('ping').then(r => r.text()))"));
        Assert.Equal("pong", await page.EvaluateAsync<string>("navigator.clipboard.readText()"));
        Assert.StartsWith("ToolboxError", (await frame.EvaluateAsync<string>("sdk.copy(sdk.api.get('reject')).catch(e => e.name)")));
        Assert.Equal("pong", await page.EvaluateAsync<string>("navigator.clipboard.readText()"));
    }

    [Fact]
    public async Task Copy_falls_back_to_the_frame()
    {
        var page = await OpenAsync(Browsers.Chromium);
        await Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"], new() { Origin = Origin });
        var frame = await ModuleAsync(page);
        await frame.EvaluateAsync("() => { navigator.clipboard.write = () => Promise.reject(new Error('gesperrt')); }");

        Assert.Equal("ok", await ErrorAsync(frame, "sdk.copy('Umweg')"));
        Assert.Equal("Umweg", await page.EvaluateAsync<string>("navigator.clipboard.readText()"));
    }

    [Theory, InBoth]
    public async Task Save_hands_the_file_to_the_browser(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);

        var download = await page.RunAndWaitForDownloadAsync(() => frame.EvaluateAsync("sdk.save('Größe.html', new Blob(['<b>x'], { type: 'text/html' }))"));

        // macOS zerlegt Umlaute in Dateinamen.
        Assert.Equal("Größe.html", download.SuggestedFilename.Normalize());
        Assert.Equal("<b>x", await File.ReadAllTextAsync(await download.PathAsync(), Ct));
    }

    [Theory, InBoth]
    public async Task Announcement_reaches_the_frame(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);

        await frame.EvaluateAsync("text => sdk.announce(text)", "Zeile 1\n" + new string('a', 300));

        await page.WaitForFunctionAsync("() => document.querySelector('[role=status].nur-vorleser').textContent.length === 200");
        Assert.StartsWith("Zeile 1 aaa", await page.Locator(".nur-vorleser[role=status]").TextContentAsync());
    }

    [Theory, InBoth]
    public async Task Actions_are_buttons_and_disappear_with_the_page(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);

        await frame.EvaluateAsync("""
            () => {
                window.runs = 0;
                window.off = sdk.actions.register('neu', '<b>Neu</b>', () => { runs++; return new Promise(done => window.finish = done); });
                sdk.actions.register('kaputt', 'Kaputt', () => { throw new Error('x'); });
            }
            """);
        var button = page.GetByRole(AriaRole.Button, new() { Name = "<b>Neu</b>" });
        await button.ClickAsync();
        await frame.WaitForFunctionAsync("() => runs === 1");
        await page.WaitForFunctionAsync("() => document.querySelector('.modul-aktionen button').disabled");
        await frame.EvaluateAsync("finish()");
        await page.WaitForFunctionAsync("() => !document.querySelector('.modul-aktionen button').disabled");

        // Scheitert eine, ist ihr Knopf danach wieder frei.
        await page.GetByRole(AriaRole.Button, new() { Name = "Kaputt" }).ClickAsync();
        await page.WaitForFunctionAsync("() => !document.querySelectorAll('.modul-aktionen button')[1].disabled");

        await frame.EvaluateAsync("off()");
        await button.WaitForAsync(new() { State = WaitForSelectorState.Detached });
        await SwitchAsync(page, "Andere");
        Assert.Equal(0, await page.Locator(".modul-aktionen").CountAsync());
    }

    [Theory, InBoth]
    public async Task Eleventh_action_is_refused(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);

        await frame.EvaluateAsync("() => { for (let i = 0; i < 11; i++) sdk.actions.register(`a${i}`, `Nummer ${i}`, () => { }); }");
        await page.GetByRole(AriaRole.Button, new() { Name = "Nummer 9" }).WaitForAsync();
        await page.WaitForTimeoutAsync(200);

        Assert.Equal(10, await page.Locator(".modul-aktionen button").CountAsync());
    }
}
