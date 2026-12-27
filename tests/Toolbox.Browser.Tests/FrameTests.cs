using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

public sealed class FrameTests(Browsers browsers) : BrowserTest(browsers)
{
    [Theory, InBoth]
    public async Task Page_loads_script_module_style_and_font(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));

        Assert.True(await frame.EvaluateAsync<bool>("window.skript"));
        Assert.Equal("rgb(1, 2, 3)", await frame.EvaluateAsync<string>("getComputedStyle(document.getElementById('schrift')).color"));
        // In der Schrift des Pakets ist das "A" fünfmal so breit wie hoch.
        await frame.WaitForFunctionAsync("() => document.getElementById('schrift').getBoundingClientRect().width > 45");
    }

    [Theory, InBoth]
    public async Task Reload_and_back_work_on_subpages(string browser)
    {
        var page = await OpenAsync(browser, "/m/probe/berlin?tag=2");
        await ModuleAsync(page);

        await page.ReloadAsync();
        var frame = await ModuleAsync(page);
        Assert.Equal("berlin?tag=2", await frame.EvaluateAsync<string>("new Promise(done => sdk.on('navigate', done))"));

        await page.GetByRole(AriaRole.Link, new() { Name = "Generatoren" }).ClickAsync();
        await page.WaitForURLAsync("**/generatoren");
        Assert.Equal(0, await page.Locator("iframe").CountAsync());
        await page.GoBackAsync();
        await page.WaitForURLAsync("**/m/probe/berlin?tag=2");
        frame = await ModuleAsync(page);
        Assert.Equal("berlin?tag=2", await frame.EvaluateAsync<string>("new Promise(done => sdk.on('navigate', done))"));
    }

    [Theory, InBoth]
    public async Task Focus_moves_into_the_module(string browser)
    {
        var page = await OpenAsync(browser, "/generatoren");

        await page.GetByRole(AriaRole.Link, new() { Name = "Probe" }).ClickAsync();
        var frame = await ModuleAsync(page);

        await page.WaitForFunctionAsync("() => document.activeElement.tagName === 'IFRAME'");
        // Auch wenn das Modul die Unterseite wechselt.
        await frame.EvaluateAsync("sdk.navigate('berlin')");
        await page.WaitForURLAsync("**/m/probe/berlin");
        await page.WaitForTimeoutAsync(300);
        Assert.Equal("IFRAME", await page.EvaluateAsync<string>("document.activeElement.tagName"));
    }

    [Theory, InBoth]
    public async Task Focus_moves_into_the_module_from_the_menu(string browser)
    {
        var page = await OpenAsync(browser, "/generatoren", 390, 700);

        await page.GetByRole(AriaRole.Button, new() { Name = "Menü" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Probe" }).ClickAsync();
        await ModuleAsync(page);

        await page.WaitForFunctionAsync("() => document.activeElement.tagName === 'IFRAME'");
    }

    /// <summary>Der Knopf ist schon da, bevor die Seite die Module kennt.</summary>
    [Theory, InBoth]
    public async Task Menu_opened_while_loading_stays_open(string browser)
    {
        var answer = new TaskCompletionSource();
        var page = await OpenAsync(browser, "/generatoren", 390, 700, () => Context.RouteAsync("**/api/me", async route =>
        {
            await answer.Task;
            await route.ContinueAsync();
        }));

        await page.GetByRole(AriaRole.Button, new() { Name = "Menü" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Schließen" }).WaitForAsync();
        answer.SetResult();

        await page.GetByRole(AriaRole.Link, new() { Name = "Probe" }).ClickAsync();
        await ModuleAsync(page);
    }

    /// <summary>Knapp daneben losgelassen, öffnete der Browser die Datei, manche im selben Tab. Was in der Seite lief, wäre dann weg.</summary>
    [Theory, InBoth]
    public async Task File_dropped_beside_the_frame_does_nothing(string browser)
    {
        const string stopped = """
            async kind => {
                const data = new DataTransfer();
                if (kind === 'Datei') data.items.add(new File(['x'], 'a.txt')); else data.setData('text/plain', 'x');
                return ['dragover', 'drop'].map(type => {
                    const event = new DragEvent(type, { bubbles: true, cancelable: true, dataTransfer: data });
                    document.querySelector('.leiste').dispatchEvent(event);
                    return event.defaultPrevented;
                }).join();
            }
            """;
        var page = await OpenAsync(browser);
        await ModuleAsync(page);

        Assert.Equal("true,true", await page.EvaluateAsync<string>(stopped, "Datei"));
        Assert.Equal("false,false", await page.EvaluateAsync<string>(stopped, "Text"));

        // Die übrigen Seiten kümmern sich selbst darum.
        await page.GetByRole(AriaRole.Link, new() { Name = "Generatoren" }).ClickAsync();
        await page.WaitForFunctionAsync("() => !document.querySelector('iframe')");
        Assert.Equal("false,false", await page.EvaluateAsync<string>(stopped, "Datei"));
    }

    [Theory, InBoth]
    public async Task Frame_fills_the_window(string browser)
    {
        var page = await OpenAsync(browser);
        await ModuleAsync(page);

        foreach (var (width, height) in new[] { (1280, 800), (390, 700) })
        {
            await page.SetViewportSizeAsync(width, height);
            var box = (await page.Locator("iframe").BoundingBoxAsync())!;
            Assert.Equal((width, height), ((int)Math.Round(box.X + box.Width), (int)Math.Round(box.Y + box.Height)));
            Assert.Equal(width == 1280 ? 224 : 0, (int)Math.Round(box.X));
            Assert.True(await page.EvaluateAsync<bool>(
                "document.documentElement.scrollWidth <= innerWidth && document.documentElement.scrollHeight <= innerHeight"));
        }
    }
}
