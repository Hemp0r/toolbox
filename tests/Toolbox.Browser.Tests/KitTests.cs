using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Der Baukasten in src/Toolbox.Kit, benutzt von der Testseite.</summary>
public sealed class KitTests(Browsers browsers) : BrowserTest(browsers)
{
    private const string Evil = "<img src=x onerror=\"window.boese = true\"><script>window.boese = true</script>";

    private async Task<IFrame> OpenKitAsync(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser));
        await frame.WaitForFunctionAsync("() => window.kit");
        return frame;
    }

    [Theory, InBoth]
    public async Task Text_never_becomes_markup(string browser)
    {
        var frame = await OpenKitAsync(browser);

        Assert.Equal([Evil, "5", "0", "nein"], await frame.EvaluateAsync<string[]>("""
            async evil => {
                const { el, message } = kit;
                const box = el('div', { class: 'ziel', title: evil }, evil, null, false, [el('b', null, 5)]);
                document.body.append(box, message(evil), message(evil, { error: true }));
                await new Promise(done => setTimeout(done, 200));
                return [box.firstChild.data, box.querySelector('b').textContent, String(document.querySelectorAll('img, .ziel script').length), window.boese ? 'ja' : 'nein'];
            }
            """, Evil));
        // Ein Text als Ereignis wäre ausgeführter Code.
        Assert.StartsWith("TypeError", await ErrorAsync(frame, "(async () => kit.el('button', { onclick: 'window.boese = true' }))()"));
    }

    [Theory, InBoth]
    public async Task Empty_list_leaves_no_line(string browser)
        => Assert.Equal("none block", await (await OpenKitAsync(browser)).EvaluateAsync<string>("""
            () => {
                const list = kit.el('ul', { class: 'kit-list' });
                document.body.append(list);
                const empty = getComputedStyle(list).display;
                list.append(kit.el('li', null, 'Eins'));
                return `${empty} ${getComputedStyle(list).display}`;
            }
            """));

    [Theory, InBoth]
    public async Task Copy_button_shows_the_text_when_copying_fails(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await frame.EvaluateAsync("""
            () => {
                window.tries = 0;
                const no = () => { tries++; return Promise.reject(new Error('gesperrt')); };
                navigator.clipboard.write = no;
                document.body.append(kit.copyButton(async () => 'Der Text', { label: 'Probe kopieren', copy: async text => { await text; await no(); } }));
            }
            """);

        await frame.GetByRole(AriaRole.Button, new() { Name = "Probe kopieren" }).ClickAsync();

        var field = frame.GetByRole(AriaRole.Textbox, new() { Name = "Text zum Kopieren" });
        await field.WaitForAsync();
        Assert.Equal("Der Text", await field.InputValueAsync());
        Assert.Equal("Der Text", await frame.EvaluateAsync<string>("(() => { const f = document.activeElement; return f.value.slice(f.selectionStart, f.selectionEnd); })()"));
        Assert.Equal(1, await frame.EvaluateAsync<int>("tries"));
        // Jetzt ist der Text schon da, das erlaubt auch Safari.
        await frame.GetByRole(AriaRole.Button, new() { Name = "Noch einmal kopieren" }).ClickAsync();
        await frame.WaitForFunctionAsync("() => tries === 2");
    }

    [Fact]
    public async Task Copy_button_copies()
    {
        var page = await OpenAsync(Browsers.Chromium);
        await Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"], new() { Origin = Origin });
        var frame = await ModuleAsync(page);
        await frame.WaitForFunctionAsync("() => window.kit");
        await frame.EvaluateAsync("document.body.append(kit.copyButton(() => sdk.api.get('ping').then(r => r.text()), { label: 'Probe kopieren' }))");

        await frame.GetByRole(AriaRole.Button, new() { Name = "Probe kopieren" }).ClickAsync();

        await frame.GetByRole(AriaRole.Button, new() { Name = "Kopiert" }).WaitForAsync();
        Assert.Equal("pong", await page.EvaluateAsync<string>("navigator.clipboard.readText()"));
        await frame.GetByRole(AriaRole.Button, new() { Name = "Probe kopieren" }).WaitForAsync();
    }

    [Theory, InBoth]
    public async Task Confirm_needs_a_second_click_and_escape_cancels(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await frame.EvaluateAsync("() => { window.runs = 0; document.body.append(kit.confirmButton('Leeren', 'Wirklich leeren?', () => { runs++; })); }");
        var button = frame.GetByRole(AriaRole.Button, new() { Name = "Leeren" });
        var cancel = frame.GetByRole(AriaRole.Button, new() { Name = "Abbrechen" });

        await button.ClickAsync();
        Assert.Equal(0, await frame.EvaluateAsync<int>("runs"));
        // Zweimal Enter darf nichts löschen.
        Assert.Equal("Abbrechen", await frame.EvaluateAsync<string>("document.activeElement.textContent"));
        await cancel.PressAsync("Escape");
        await cancel.WaitForAsync(new() { State = WaitForSelectorState.Detached });
        Assert.Equal("Leeren", await frame.EvaluateAsync<string>("document.activeElement.textContent"));

        await button.ClickAsync();
        await frame.GetByRole(AriaRole.Group, new() { Name = "Wirklich leeren?" }).GetByRole(AriaRole.Button, new() { Name = "Leeren" }).ClickAsync();
        await frame.WaitForFunctionAsync("() => runs === 1");
        await cancel.WaitForAsync(new() { State = WaitForSelectorState.Detached });
    }

    [Theory, InBoth]
    public async Task Kit_is_usable_with_the_keyboard(string browser)
    {
        var frame = await OpenKitAsync(browser);
        var page = frame.Page;

        await frame.GetByLabel("Neue Notiz").FocusAsync();
        await page.Keyboard.TypeAsync("Milch");
        await page.Keyboard.PressAsync("Enter");
        var row = frame.GetByRole(AriaRole.Listitem).Filter(new() { HasText = "Milch" });
        await row.WaitForAsync();
        // Vorleser erfahren es über die Toolbox.
        await page.WaitForFunctionAsync("() => document.querySelector('.nur-vorleser[role=status]').textContent === 'Notiz angelegt.'");

        var delete = row.GetByRole(AriaRole.Button, new() { Name = "Löschen" });
        await delete.PressAsync("Enter");
        await page.Keyboard.PressAsync("Shift+Tab");
        // Safari springt mit Tab nur zu Textfeldern, solange der Nutzer es nicht umstellt.
        await row.GetByRole(AriaRole.Group).GetByRole(AriaRole.Button, new() { Name = "Löschen" }).PressAsync("Enter");
        await row.WaitForAsync(new() { State = WaitForSelectorState.Detached });
        Assert.NotEqual("none", await frame.EvaluateAsync<string>("(() => { document.querySelector('input').focus(); return getComputedStyle(document.activeElement).outlineStyle; })()"));
    }

    /// <summary>Dieselben Texte wie FileSize.cs, damit eine Größe überall gleich aussieht.</summary>
    [Theory]
    [InlineData(Browsers.Chromium, "de-DE", "0 Byte|1 Byte|999 Byte|1 KB|1,5 KB|1,2 KB|999,9 KB|1 MB|20 MB|999,9 MB|1 GB|1,1 GB|1234 GB")]
    [InlineData(Browsers.WebKit, "de-DE", "0 Byte|1 Byte|999 Byte|1 KB|1,5 KB|1,2 KB|999,9 KB|1 MB|20 MB|999,9 MB|1 GB|1,1 GB|1234 GB")]
    [InlineData(Browsers.Chromium, "en-US", "0 bytes|1 byte|999 bytes|1 KB|1.5 KB|1.2 KB|999.9 KB|1 MB|20 MB|999.9 MB|1 GB|1.1 GB|1234 GB")]
    [InlineData(Browsers.WebKit, "en-US", "0 bytes|1 byte|999 bytes|1 KB|1.5 KB|1.2 KB|999.9 KB|1 MB|20 MB|999.9 MB|1 GB|1.1 GB|1234 GB")]
    public async Task Sizes_read_like_in_the_toolbox(string browser, string language, string expected)
    {
        Language = language;
        var frame = await OpenKitAsync(browser);

        Assert.Equal(expected, await frame.EvaluateAsync<string>("""
            () => [0, 1, 999, 1000, 1536, 1150, 999_949, 999_950, 20_000_000, 999_949_999, 999_950_000, 2 ** 30, 1.234e12].map(kit.size).join('|')
            """));
    }
}
