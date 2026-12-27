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

    private const string Dark = """
        () => {
            const colors = { background: '#101816', surface: '#1B2522', text: '#E6EEEB', muted: '#A9BAB5', accent: '#5CC9B8', danger: '#FF9C8F' };
            for (const [name, color] of Object.entries(colors))
                document.documentElement.style.setProperty(`--toolbox-${name}`, color);
        }
        """;

    /// <summary>Hält fest, was die Seite für Vorleser meldet. Danach in "said".</summary>
    private static Task ListenAsync(IFrame frame) => frame.EvaluateAsync("""
        () => {
            window.said = [];
            const post = MessagePort.prototype.postMessage;
            MessagePort.prototype.postMessage = function (data, ...rest) {
                if (data?.f === 'announce')
                    said.push(data.args.text);
                return post.call(this, data, ...rest);
            };
        }
        """);

    /// <summary>
    /// Der Kontrast jedes sichtbaren Textes zum Grund dahinter, gerechnet wie in der WCAG. Zurück kommt, was unter 4,5 liegt.
    /// </summary>
    private static Task<string[]> FaintAsync(IFrame frame, string selector) => frame.EvaluateAsync<string[]>("""
        selector => {
            // Der Browser rechnet auch "color-mix" in Zahlen um.
            const context = document.createElement('canvas').getContext('2d', { willReadFrequently: true });
            const paint = colors => {
                context.clearRect(0, 0, 1, 1);
                for (const color of colors) {
                    context.fillStyle = color;
                    context.fillRect(0, 0, 1, 1);
                }
                return [...context.getImageData(0, 0, 1, 1).data].slice(0, 3);
            };
            const light = rgb => rgb.map(v => v / 255).map(v => v <= .04045 ? v / 12.92 : ((v + .055) / 1.055) ** 2.4)
                .reduce((sum, v, i) => sum + v * [.2126, .7152, .0722][i], 0);
            const elements = [...document.querySelectorAll(`${selector}, ${selector} *`)]
                .filter(e => [...e.childNodes].some(n => n.nodeType === 3 && n.data.trim()) && e.getClientRects().length);
            if (elements.length === 0)
                return ['kein Text gefunden'];
            return elements.flatMap(element => {
                const grounds = [];
                for (let e = element; e; e = e.parentElement)
                    grounds.unshift(getComputedStyle(e).backgroundColor);
                const [a, b] = [light(paint(grounds)), light(paint([...grounds, getComputedStyle(element).color]))].sort((x, y) => y - x);
                const contrast = (a + .05) / (b + .05);
                return contrast >= 4.5 ? [] : [`${element.textContent}: ${contrast.toFixed(2)}`];
            });
        }
        """, selector);

    /// <summary>In 390 Pixeln Breite, hell und dunkel: nichts ragt hinaus, und jeder Text ist zu lesen.</summary>
    private static async Task FitsAsync(IFrame frame, string selector)
    {
        await frame.Page.SetViewportSizeAsync(390, 800);
        await frame.WaitForFunctionAsync("() => innerWidth <= 390");
        Assert.True(await frame.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"), "zu breit");
        Assert.Empty(await FaintAsync(frame, selector));
        await frame.EvaluateAsync(Dark);
        Assert.Empty(await FaintAsync(frame, selector));
    }

    private static Task ShowTabsAsync(IFrame frame) => frame.EvaluateAsync("""
        () => document.body.prepend(kit.tabs([
            { path: '', label: 'Umwandeln' }, { path: '/groesse', label: 'Größe' }, { path: 'verpixeln', label: 'Verpixeln' }, { path: 'metadaten', label: 'Metadaten' },
        ], { label: 'Werkzeuge' }))
        """);

    private static Task CurrentTabAsync(IFrame frame, string labels) => frame.WaitForFunctionAsync(
        "labels => [...document.querySelectorAll('nav [aria-current=page]')].map(e => e.textContent).join() === labels", labels);

    [Theory, InBoth]
    public async Task Tabs_follow_the_address(string browser)
    {
        var page = await OpenAsync(browser);
        var frame = await ModuleAsync(page);
        await ShowTabsAsync(frame);
        var tabs = frame.GetByRole(AriaRole.Navigation, new() { Name = "Werkzeuge" });
        await CurrentTabAsync(frame, "Umwandeln");

        await tabs.GetByRole(AriaRole.Button, new() { Name = "Größe" }).ClickAsync();
        await page.WaitForURLAsync("**/m/probe/groesse");
        await CurrentTabAsync(frame, "Größe");
        // Die Abfrage gehört nicht zur Unterseite.
        await frame.EvaluateAsync("sdk.navigate('metadaten/?von=1')");
        await CurrentTabAsync(frame, "Metadaten");
        await page.GoBackAsync();
        await CurrentTabAsync(frame, "Größe");
        await frame.EvaluateAsync("sdk.navigate('gibt-es-nicht')");
        await CurrentTabAsync(frame, "");
        await tabs.GetByRole(AriaRole.Button, new() { Name = "Umwandeln" }).ClickAsync();
        await CurrentTabAsync(frame, "Umwandeln");
        Assert.Equal($"{Origin}/m/probe", page.Url.TrimEnd('/'));
    }

    [Theory, InBoth]
    public async Task Tabs_open_at_the_right_one(string browser)
    {
        var frame = await ModuleAsync(await OpenAsync(browser, "/m/probe/verpixeln"));
        await ShowTabsAsync(frame);
        await CurrentTabAsync(frame, "Verpixeln");
    }

    [Theory, InBoth]
    public async Task Tabs_work_with_the_keyboard(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ListenAsync(frame);
        await ShowTabsAsync(frame);
        await CurrentTabAsync(frame, "Umwandeln");
        // Beim Öffnen liest der Vorleser ohnehin die Seite.
        Assert.Empty(await frame.EvaluateAsync<string[]>("said"));

        await frame.GetByRole(AriaRole.Button, new() { Name = "Größe" }).PressAsync("Enter");
        await CurrentTabAsync(frame, "Größe");
        // Der Fokus bleibt, so geht es mit den Reitern weiter. Dass sich etwas getan hat, hört man deshalb nur so.
        Assert.Equal("Größe", await frame.EvaluateAsync<string>("document.activeElement.textContent"));
        Assert.NotEqual("none", await frame.EvaluateAsync<string>("getComputedStyle(document.activeElement).outlineStyle"));
        await frame.GetByRole(AriaRole.Button, new() { Name = "Metadaten" }).PressAsync("Space");
        await CurrentTabAsync(frame, "Metadaten");
        Assert.Equal(["Größe", "Metadaten"], await frame.EvaluateAsync<string[]>("said"));
    }

    [Theory, InBoth]
    public async Task Tabs_fit_on_a_phone(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ShowTabsAsync(frame);
        await CurrentTabAsync(frame, "Umwandeln");
        await FitsAsync(frame, ".kit-tabs");
        Assert.True(await frame.EvaluateAsync<bool>("() => [...document.querySelectorAll('.kit-tabs button')].every(b => b.offsetHeight >= 44)"));
    }

    [Theory, InBoth]
    public async Task Progress_shows_how_far_it_is(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await frame.EvaluateAsync("evil => { window.bar = kit.progress(evil); document.body.append(bar.element); }", Evil);
        var bar = frame.GetByRole(AriaRole.Progressbar, new() { Name = Evil, Exact = true });
        await bar.WaitForAsync();

        // Der Text, die Zahl für Vorleser und die Länge des Balkens in Prozent. Null: unbekannt.
        const string State = """
            set => {
                if (set)
                    bar.set(...set);
                const track = bar.element.querySelector('[role=progressbar]');
                return [bar.element.innerText.replace(/\s+/g, ' ').trim().replace(/^.*<\/script>/, ''), track.getAttribute('aria-valuenow'),
                    track.hasAttribute('aria-valuenow') ? Math.round(100 * track.firstChild.getBoundingClientRect().width / track.clientWidth) : null].join('|');
            }
            """;
        Assert.Equal("||", await frame.EvaluateAsync<string>(State, null));
        Assert.Equal(" 0 %|0|0", await frame.EvaluateAsync<string>(State, new[] { 0, 200 }));
        Assert.Equal(" 42 %|42|42", await frame.EvaluateAsync<string>(State, new[] { 85, 200 }));
        // Fertig ist es erst am Ende, nicht schon gerundet.
        Assert.Equal(" 99 %|99|99", await frame.EvaluateAsync<string>(State, new[] { 1999, 2000 }));
        Assert.Equal("||", await frame.EvaluateAsync<string>(State, new int?[] { 5, null }));
        // Der Server hat weniger bekommen als gedacht.
        Assert.Equal(" 10 %|10|10", await frame.EvaluateAsync<string>(State, new[] { 20, 200 }));
        Assert.Equal(" 100 %|100|100", await frame.EvaluateAsync<string>(State, new[] { 300, 200 }));
        // Eine leere Datei ist sofort ganz da.
        Assert.Equal(" 100 %|100|100", await frame.EvaluateAsync<string>(State, new[] { 0, 0 }));
        Assert.Null(await frame.EvaluateAsync<bool?>("window.boese ?? null"));
    }

    [Theory, InBoth]
    public async Task Progress_ends_with_a_text(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ListenAsync(frame);
        // Verspätete Meldungen und ein zweites Ende ändern nichts mehr, etwa wenn nach dem Abbrechen noch der Fehler ankommt.
        await frame.EvaluateAsync("""
            () => {
                const bar = kit.progress('urlaub.zip');
                document.body.append(bar.element);
                bar.set(1, 10);
                bar.finish('Abgebrochen');
                bar.set(9, 10);
                bar.finish('Fehler');
            }
            """);

        await frame.GetByText("Abgebrochen", new() { Exact = true }).WaitForAsync();
        Assert.Equal(0, await frame.GetByRole(AriaRole.Progressbar).CountAsync());
        Assert.Equal(0, await frame.GetByText("%").CountAsync());
        Assert.Equal(["Abgebrochen"], await frame.EvaluateAsync<string[]>("said"));
    }

    [Theory, InBoth]
    public async Task Progress_is_announced_in_steps(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ListenAsync(frame);
        await frame.EvaluateAsync("""
            () => {
                const bar = kit.progress('urlaub.zip');
                for (let done = 0; done <= 600; done++)
                    bar.set(done, 1000);
                // Nach einer Störung noch einmal dasselbe Stück.
                for (let done = 400; done <= 1000; done++)
                    bar.set(done, 1000);
                bar.finish('urlaub.zip ist oben');
                // Schnelle überspringen Schritte, sie werden nicht nachgeholt.
                const fast = kit.progress('klein.txt');
                fast.set(80, 100);
                fast.set(100, 100);
            }
            """);

        // Den Schluss sagt "finish", nicht auch noch der Balken.
        Assert.Equal(["25 %, urlaub.zip", "50 %, urlaub.zip", "75 %, urlaub.zip", "urlaub.zip ist oben", "80 %, klein.txt"],
            await frame.EvaluateAsync<string[]>("said"));
    }

    [Theory, InBoth]
    public async Task Progress_fits_on_a_phone(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await frame.EvaluateAsync("""
            () => {
                for (const total of [100, null]) {
                    const bar = kit.progress(`${'ein-sehr-langer-name-'.repeat(8)}.zip`);
                    document.body.prepend(bar.element);
                    bar.set(40, total);
                }
            }
            """);
        await FitsAsync(frame, ".kit-progress");
        Assert.True(await frame.EvaluateAsync<bool>("() => [...document.querySelectorAll('[role=progressbar]')].every(b => b.offsetHeight >= 8 && b.offsetWidth > 200)"));
    }
}
