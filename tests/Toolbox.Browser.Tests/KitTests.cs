using System.Runtime.CompilerServices;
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

    /// <summary>Das Beispiel aus docs/modul-vertrag.md, genau so, wie es dort steht. Nur die Route heißt im Testmodul anders.</summary>
    [Theory, InBoth]
    public async Task Example_from_the_docs_runs(string browser)
    {
        var section = (await File.ReadAllTextAsync(Docs(), Ct)).Split("\n### Baukasten\n")[1].Split("\n### ")[0];
        var code = section.Split("```js\n")[1].Split("```")[0];
        Assert.Contains("api.upload('files'", code, StringComparison.Ordinal);
        // Was es einführt, muss es in SDK und Baukasten auch geben.
        code = code.Replace("api.upload('files'", "api.upload('echo/a'", StringComparison.Ordinal)
            .Replace("import {", "const {", StringComparison.Ordinal)
            .Replace("} from './_toolbox/v1/sdk.js'", "} = sdk", StringComparison.Ordinal).Replace("} from './kit/kit.js'", "} = kit", StringComparison.Ordinal);
        var frame = await OpenKitAsync(browser);
        await frame.EvaluateAsync($"() => {{ {code} }}");

        await frame.Locator(".kit-drop input").SetInputFilesAsync(new FilePayload { Name = "a.pdf", MimeType = "application/pdf", Buffer = new byte[1536] });
        await frame.GetByText("a.pdf, 1,5 KB", new() { Exact = true }).WaitForAsync();
        await frame.GetByRole(AriaRole.Button, new() { Name = "Settings" }).ClickAsync();
        await frame.Locator(".kit-drop").WaitForAsync(new() { State = WaitForSelectorState.Hidden });
    }

    private static string Docs([CallerFilePath] string here = "")
        => Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "docs", "modul-vertrag.md");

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

    /// <summary>
    /// Eine Ablage in "zone", was sie liefert, steht in "got". Dazu "drop" und "paste", die wie der Browser melden, ob die Seite das Ereignis
    /// übernommen hat. "Ordner" heißt darin ein Ordner.
    /// </summary>
    private static Task ShowZoneAsync(IFrame frame, string options = "{}") => frame.EvaluateAsync($$"""
        () => {
            window.got = [];
            window.zone = kit.dropZone({ label: 'Dateien auswählen', hint: 'oder hierher ziehen', onFiles: files => got.push(files.map(f => f.name).join()), ...{{options}} });
            document.body.prepend(zone);
            const fill = (names, text) => {
                const data = new DataTransfer();
                for (const name of names) {
                    const type = { jpg: 'image/jpeg', png: 'image/png', txt: 'text/plain', pdf: 'application/pdf' }[name.split('.')[1]?.toLowerCase()] ?? '';
                    data.items.add(new File(['x'], name, { type }));
                }
                if (text)
                    data.setData('text/plain', text);
                return data;
            };
            DataTransferItem.prototype.webkitGetAsEntry = function () {
                return this.kind === 'file' ? { isDirectory: this.getAsFile().name === 'Ordner' } : null;
            };
            const send = (target, event) => !target.dispatchEvent(event);
            window.drag = (type, target, names, text, relatedTarget = null) =>
                send(target, new DragEvent(type, { bubbles: true, cancelable: true, relatedTarget, dataTransfer: fill(names, text) }));
            window.drop = (target, names, text) => drag('dragover', target, names, text) & drag('drop', target, names, text) ? 'genommen' : 'gelassen';
            window.paste = (target, names, text) =>
                send(target, new ClipboardEvent('paste', { bubbles: true, cancelable: true, clipboardData: fill(names, text) })) ? 'genommen' : 'gelassen';
        }
        """);

    private static Task<string[]> GotAsync(IFrame frame) => frame.EvaluateAsync<string[]>("got.splice(0)");

    private static FilePayload Payload(string name) => new() { Name = name, MimeType = "text/plain", Buffer = "x"u8.ToArray() };

    [Theory, InBoth]
    public async Task Drop_zone_takes_chosen_files(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ShowZoneAsync(frame);
        var button = frame.GetByRole(AriaRole.Button, new() { Name = "Dateien auswählen" });
        Assert.Equal("oder hierher ziehen", await button.EvaluateAsync<string>("b => document.getElementById(b.getAttribute('aria-describedby')).textContent"));

        var chooser = await frame.Page.RunAndWaitForFileChooserAsync(() => button.ClickAsync());
        Assert.True(chooser.IsMultiple);
        await chooser.SetFilesAsync([Payload("a.txt"), Payload("b.txt")]);
        await frame.WaitForFunctionAsync("() => got.length === 1");
        // Steht die Auswahl noch im Feld, meldet der Browser dieselbe Datei kein zweites Mal. Playwright meldet sie immer.
        Assert.Equal(0, await frame.EvaluateAsync<int>("zone.querySelector('input').files.length"));
        // Dieselbe Datei noch einmal, diesmal mit der Tastatur.
        chooser = await frame.Page.RunAndWaitForFileChooserAsync(() => button.PressAsync("Enter"));
        await chooser.SetFilesAsync([Payload("a.txt"), Payload("b.txt")]);
        await frame.WaitForFunctionAsync("() => got.length === 2");

        Assert.Equal(["a.txt,b.txt", "a.txt,b.txt"], await GotAsync(frame));
        Assert.Equal("Dateien auswählen", await frame.EvaluateAsync<string>("document.activeElement.textContent"));
    }

    [Theory, InBoth]
    public async Task Drop_zone_takes_dragged_files(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ShowZoneAsync(frame);
        const string Marked = "zone.classList.contains('over')";

        Assert.True(await frame.EvaluateAsync<bool>("drag('dragover', zone.querySelector('button'), ['a.txt'])"));
        Assert.True(await frame.EvaluateAsync<bool>(Marked));
        await frame.EvaluateAsync("drag('dragover', document.body, ['a.txt'])");
        Assert.False(await frame.EvaluateAsync<bool>(Marked));
        // Aus dem Fenster hinaus.
        await frame.EvaluateAsync("drag('dragover', zone, ['a.txt'])");
        await frame.EvaluateAsync("drag('dragleave', zone, ['a.txt'])");
        Assert.False(await frame.EvaluateAsync<bool>(Marked));

        Assert.Equal("genommen", await frame.EvaluateAsync<string>("drop(zone.querySelector('button').firstChild, ['a.txt', 'b.txt'])"));
        Assert.False(await frame.EvaluateAsync<bool>(Marked));
        Assert.Equal(["a.txt,b.txt"], await GotAsync(frame));
        // Daneben: Der Browser öffnete die Datei sonst, und die Seite wäre weg.
        Assert.Equal("genommen", await frame.EvaluateAsync<string>("drop(document.body, ['a.txt'])"));
        // Text und Zeilen einer Liste zieht die Seite selbst.
        Assert.Equal("gelassen", await frame.EvaluateAsync<string>("drop(zone, [], 'nur Text')"));
        Assert.Empty(await GotAsync(frame));
    }

    /// <summary>Der echte Weg durch den Browser, mit einem echten Ordner. WebKit lässt sich so nicht steuern.</summary>
    [Fact]
    public async Task Dragged_folder_is_recognized_by_the_browser()
    {
        var page = await OpenAsync(Browsers.Chromium);
        var frame = await ModuleAsync(page);
        await frame.WaitForFunctionAsync("() => window.kit");
        await frame.EvaluateAsync("""
            () => {
                window.got = [];
                document.body.prepend(kit.dropZone({ label: 'Dateien auswählen', hint: '', onFiles: files => got.push(files.map(f => f.name).join()) }));
            }
            """);
        var folder = Directory.CreateDirectory(Path.Combine(Toolbox.TempDirectory, "Urlaub")).FullName;
        var file = Path.Combine(Toolbox.TempDirectory, "a.txt");
        await File.WriteAllTextAsync(file, "x", Ct);
        var box = (await frame.Locator(".kit-drop").BoundingBoxAsync())!;
        var session = await Context.NewCDPSessionAsync(page);
        foreach (var type in new[] { "dragEnter", "dragOver", "drop" })
            await session.SendAsync("Input.dispatchDragEvent", new()
            {
                ["type"] = type, ["x"] = box.X + box.Width - 8, ["y"] = box.Y + 8,
                ["data"] = new { items = Array.Empty<object>(), files = new[] { folder, file }, dragOperationsMask = 1 },
            });

        await frame.WaitForFunctionAsync("() => got.length === 1");
        Assert.Equal(["a.txt"], await GotAsync(frame));
        await frame.GetByText("Ordner gehen hier nicht.").WaitForAsync();
    }

    [Theory, InBoth]
    public async Task Drop_zone_refuses_folders_and_other_types(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ListenAsync(frame);
        await ShowZoneAsync(frame, "{ accept: '.jpg, .PDF,image/png' }");
        var error = frame.Locator(".kit-drop .kit-message.error");

        await frame.EvaluateAsync("drop(zone, ['Ordner'])");
        Assert.Empty(await GotAsync(frame));
        Assert.Equal("Ordner gehen hier nicht. Nimm stattdessen die Dateien darin.", await error.TextContentAsync());

        // Endung und Typ zählen, Groß und Klein nicht. Kennt der Browser den Typ nicht, urteilt das Modul nach dem Inhalt.
        await frame.EvaluateAsync("drop(zone, ['a.JPG', 'b.pdf', 'c.png', 'ohne-endung'])");
        Assert.Equal(["a.JPG,b.pdf,c.png,ohne-endung"], await GotAsync(frame));
        Assert.Equal(0, await error.CountAsync());

        await frame.EvaluateAsync("drop(zone, ['a.txt', 'gut.jpg', 'Ordner'])");
        Assert.Equal(["gut.jpg"], await GotAsync(frame));
        Assert.Equal("Ordner gehen hier nicht. Nimm stattdessen die Dateien darin. Das passt hier nicht: a.txt", await error.TextContentAsync());
        await frame.EvaluateAsync("paste(document.body, ['1.txt', '2.txt', '3.txt', '4.txt', '5.txt'])");
        Assert.Equal("Das passt hier nicht: 1.txt, 2.txt, 3.txt (+2)", await error.TextContentAsync());
        Assert.Empty(await GotAsync(frame));
        Assert.Equal("Das passt hier nicht: 1.txt, 2.txt, 3.txt (+2)", (await frame.EvaluateAsync<string[]>("said"))[^1]);

        // Im Dialog lässt sich "Alle Dateien" einstellen.
        await frame.Locator(".kit-drop input").SetInputFilesAsync(Payload("a.txt"));
        await frame.WaitForFunctionAsync("() => zone.querySelector('.error').textContent.endsWith(': a.txt')");
        Assert.Empty(await GotAsync(frame));
    }

    [Theory, InBoth]
    public async Task Drop_zone_for_one_file_still_gives_a_list(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ShowZoneAsync(frame, "{ multiple: false }");

        var chooser = await frame.Page.RunAndWaitForFileChooserAsync(() => frame.GetByRole(AriaRole.Button, new() { Name = "Dateien auswählen" }).ClickAsync());
        Assert.False(chooser.IsMultiple);
        await chooser.SetFilesAsync(Payload("a.txt"));
        await frame.WaitForFunctionAsync("() => got.length === 1");
        // Hineinziehen lassen sich trotzdem mehrere. Ob die erste gilt oder keine, sagt die Seite.
        await frame.EvaluateAsync("drop(zone, ['b.txt', 'c.txt'])");
        Assert.Equal(["a.txt", "b.txt,c.txt"], await GotAsync(frame));
    }

    [Theory, InBoth]
    public async Task Drop_zone_takes_pasted_files_but_no_text(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ShowZoneAsync(frame);
        await frame.EvaluateAsync("""
            () => {
                document.body.append(kit.el('textarea', { id: 'text' }), kit.el('input', { id: 'haken', type: 'checkbox' }), kit.el('p', { id: 'frei', contenteditable: 'true' }, 'x'));
            }
            """);

        Assert.Equal("genommen", await frame.EvaluateAsync<string>("paste(document.body, ['a.png'])"));
        Assert.Equal("genommen", await frame.EvaluateAsync<string>("paste(document.getElementById('haken'), ['b.png'], 'b.png')"));
        // Ein Bild allein kann das Feld nicht aufnehmen.
        Assert.Equal("genommen", await frame.EvaluateAsync<string>("paste(document.getElementById('text'), ['c.png'])"));
        Assert.Equal(["a.png", "b.png", "c.png"], await GotAsync(frame));

        // Word und Excel legen zum Text noch ein Bild davon.
        foreach (var field in new[] { "document.getElementById('text')", "document.querySelector('#neu input')", "document.getElementById('frei')" })
            Assert.Equal("gelassen", await frame.EvaluateAsync<string>($"paste({field}, ['bild.png'], 'Text')"));
        Assert.Equal("gelassen", await frame.EvaluateAsync<string>("paste(document.body, [], 'Text')"));
        Assert.Empty(await GotAsync(frame));
    }

    [Theory, InBoth]
    public async Task Only_a_visible_drop_zone_takes_pasted_files(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ShowZoneAsync(frame);
        await frame.EvaluateAsync("""
            () => {
                window.first = zone;
                window.second = kit.dropZone({ label: 'Zweite', hint: '', onFiles: files => got.push(`2:${files[0].name}`) });
                zone.after(second);
            }
            """);

        // Jede Datei nur einmal, auch bei zwei Ablagen.
        await frame.EvaluateAsync("paste(document.body, ['a.png'])");
        Assert.Equal(["a.png"], await GotAsync(frame));
        await frame.EvaluateAsync("() => { first.hidden = true; paste(document.body, ['b.png']); }");
        Assert.Equal(["2:b.png"], await GotAsync(frame));
        await frame.EvaluateAsync("() => { first.remove(); second.remove(); }");
        Assert.Equal("gelassen", await frame.EvaluateAsync<string>("paste(document.body, ['c.png'])"));

        await ShowZoneAsync(frame, "{ paste: false }");
        Assert.Equal("gelassen", await frame.EvaluateAsync<string>("paste(document.body, ['d.png'])"));
        Assert.Empty(await GotAsync(frame));
    }

    [Theory, InBoth]
    public async Task Drop_zone_fits_on_a_phone(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ShowZoneAsync(frame, "{ accept: '.jpg', hint: 'oder hierher ziehen. HEIC, JPEG, PNG, WebP, AVIF, TIFF, GIF und BMP, je bis 30 MB' }");
        await frame.EvaluateAsync("name => { drop(zone, [name]); drag('dragover', zone, ['a.jpg']); }", $"{new string('x', 200)}.txt");
        Assert.Equal(1, await frame.Locator(".kit-drop.over .error").CountAsync());
        await FitsAsync(frame, ".kit-drop");
        Assert.True(await frame.EvaluateAsync<bool>("zone.querySelector('button').offsetHeight >= 44"));
    }

    /// <summary>Eine Aufgabe, für die der Kern gerade keinen Platz hat: Die Seite wartet, und zwar sichtbar.</summary>
    [Theory]
    [InlineData(Browsers.Chromium, "de-DE", "Wartet, eine andere Aufgabe läuft gerade")]
    [InlineData(Browsers.WebKit, "de-DE", "Wartet, eine andere Aufgabe läuft gerade")]
    [InlineData(Browsers.Chromium, "en-US", "Waiting, another task is running")]
    [InlineData(Browsers.WebKit, "en-US", "Waiting, another task is running")]
    public async Task Progress_can_wait(string browser, string language, string text)
    {
        Language = language;
        var frame = await OpenKitAsync(browser);
        await ListenAsync(frame);
        // Bei jedem neuen Versuch noch einmal gemeldet, vorgelesen aber nur einmal, auch wenn dazwischen wieder Prozente kamen.
        await frame.EvaluateAsync("""
            () => {
                window.bar = kit.progress('foto.heic');
                document.body.append(bar.element);
                bar.set(50, 100);
                bar.wait();
                bar.set(60, 100);
                bar.wait();
                bar.wait();
            }
            """);
        var track = frame.GetByRole(AriaRole.Progressbar, new() { Name = "foto.heic" });
        Assert.Equal($"foto.heic: {text}", await frame.EvaluateAsync<string>("bar.element.innerText.trim()"));
        Assert.Null(await track.GetAttributeAsync("aria-valuenow"));
        Assert.Equal(text, await track.GetAttributeAsync("aria-valuetext"));

        // Dran: Der Hinweis ist weg, auch wenn unbekannt ist, wie lange es dauert.
        await frame.EvaluateAsync("bar.set(0, null)");
        Assert.Equal("foto.heic", await frame.EvaluateAsync<string>("bar.element.innerText.trim()"));
        Assert.Null(await track.GetAttributeAsync("aria-valuetext"));
        await frame.EvaluateAsync("() => { bar.wait(); bar.finish('Abgebrochen'); bar.wait(); }");
        Assert.Equal("Abgebrochen", await frame.EvaluateAsync<string>("bar.element.innerText.trim()"));
        Assert.Equal([$"50{(language == "de-DE" ? " " : "")}%, foto.heic", $"{text}, foto.heic", "Abgebrochen"], await frame.EvaluateAsync<string[]>("said"));
    }

    private static Task ShowFormAsync(IFrame frame) => frame.EvaluateAsync("""
        () => {
            const { el } = kit;
            const choice = (type, name, ...labels) => labels.map((label, i) => el('label', null, el('input', { type, name, checked: i === 0 }), label));
            document.body.replaceChildren(el('main', { id: 'form' },
                el('fieldset', { class: 'kit-choice', id: 'offen' }, el('legend', null, 'Zielformat'), choice('radio', 'format', 'Wie bisher', 'JPEG', 'PNG', 'WebP'),
                    el('span', { class: 'kit-note' }, '„Wie bisher“ lässt JPEG, PNG und WebP, wie sie sind.')),
                el('fieldset', { class: 'kit-choice', id: 'zu', disabled: true }, el('legend', { class: 'kit-reader' }, 'Metadaten'), choice('checkbox', 'meta', 'Metadaten entfernen?')),
                el('button', { type: 'button', class: 'kit-button primary', 'aria-disabled': 'true' }, 'Start')));
        }
        """);

    [Theory, InBoth]
    public async Task Choices_are_easy_to_hit_and_keep_their_names(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ShowFormAsync(frame);

        // Der Name der zweiten Gruppe steht nur für Vorleser da.
        await frame.GetByRole(AriaRole.Group, new() { Name = "Metadaten", Exact = true }).WaitForAsync();
        Assert.Equal("1 1", await frame.EvaluateAsync<string>("(() => { const l = document.querySelector('.kit-reader'); return `${l.offsetWidth} ${l.offsetHeight}`; })()"));
        Assert.True(await frame.EvaluateAsync<bool>("[...document.querySelectorAll('.kit-choice label')].every(l => l.offsetHeight >= 44 && l.firstChild.offsetWidth === 20)"));
        // Die Erklärung steht unter der Auswahl, nicht daneben.
        Assert.True(await frame.EvaluateAsync<bool>("document.querySelector('.kit-note').offsetTop >= document.querySelector('label').offsetTop + 44"));
        Assert.True(await frame.EvaluateAsync<bool>("getComputedStyle(document.querySelector('#zu label')).color !== getComputedStyle(document.querySelector('#offen label')).color"));

        await frame.GetByText("JPEG", new() { Exact = true }).ClickAsync();
        // Safari gibt einem Radioknopf beim Klick nicht den Fokus.
        await frame.GetByRole(AriaRole.Radio, new() { Name = "JPEG" }).PressAsync("ArrowRight");
        Assert.True(await frame.GetByRole(AriaRole.Radio, new() { Name = "PNG" }).IsCheckedAsync());
    }

    /// <summary>Mit "disabled" verlöre der Knopf mitten in der Arbeit den Fokus.</summary>
    [Theory, InBoth]
    public async Task Busy_button_looks_disabled_and_keeps_the_focus(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ShowFormAsync(frame);
        await frame.GetByRole(AriaRole.Button, new() { Name = "Start" }).FocusAsync();
        Assert.Equal("Start 0.6 default", await frame.EvaluateAsync<string>(
            "(() => { const e = document.activeElement, s = getComputedStyle(e); return `${e.textContent} ${s.opacity} ${s.cursor}`; })()"));
    }

    [Theory, InBoth]
    public async Task Choices_fit_on_a_phone(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ShowFormAsync(frame);
        await FitsAsync(frame, ".kit-choice");
    }

    [Theory, InBoth]
    public async Task Progress_shows_a_failure_in_red(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ListenAsync(frame);
        await frame.EvaluateAsync("""
            () => {
                for (const error of [false, true]) {
                    const bar = kit.progress('foto.heic');
                    document.body.prepend(bar.element);
                    bar.finish(error ? 'Das Bild ist kaputt.' : 'Fertig', { error });
                }
            }
            """);

        const string Color = "e => getComputedStyle(e).color";
        Assert.Equal("rgb(163, 38, 27)", await frame.GetByText("Das Bild ist kaputt.").EvaluateAsync<string>(Color));
        Assert.Equal("rgb(74, 91, 87)", await frame.GetByText("Fertig", new() { Exact = true }).EvaluateAsync<string>(Color));
        Assert.Equal(["Fertig", "Das Bild ist kaputt."], await frame.EvaluateAsync<string[]>("said"));
        await FitsAsync(frame, ".kit-progress");
    }

    /// <summary>Baut eine Seite die Reiter neu, sind die alten still und hören nicht mehr zu.</summary>
    [Theory, InBoth]
    public async Task Removed_tabs_are_silent(string browser)
    {
        var frame = await OpenKitAsync(browser);
        await ShowTabsAsync(frame);
        await CurrentTabAsync(frame, "Umwandeln");
        await frame.EvaluateAsync("() => { window.old = document.querySelector('.kit-tabs'); old.remove(); }");
        await ShowTabsAsync(frame);
        await CurrentTabAsync(frame, "Umwandeln");
        await ListenAsync(frame);

        await frame.GetByRole(AriaRole.Button, new() { Name = "Größe" }).ClickAsync();
        await CurrentTabAsync(frame, "Größe");
        await frame.GetByRole(AriaRole.Button, new() { Name = "Metadaten" }).ClickAsync();
        await CurrentTabAsync(frame, "Metadaten");

        Assert.Equal(["Größe", "Metadaten"], await frame.EvaluateAsync<string[]>("said"));
        Assert.Equal("Umwandeln", await frame.EvaluateAsync<string>("old.querySelector('[aria-current]').textContent"));
    }

    /// <summary>Seiten blenden Teile je nach Auswahl aus. Klassen mit eigenem "display" gewännen sonst gegen "hidden".</summary>
    [Theory, InBoth]
    public async Task Hidden_hides_every_part(string browser)
    {
        var frame = await OpenKitAsync(browser);
        Assert.Empty(await frame.EvaluateAsync<string[]>("""
            async () => {
                const css = await (await sdk.file('kit/kit.css')).slice(0);
                const names = [...new Set(new TextDecoder().decode(css).match(/\.kit-[a-z-]+/g))].map(name => name.slice(1));
                if (names.length < 15)
                    return ['zu wenige Klassen gefunden'];
                return names.filter(name => {
                    const part = kit.el('div', { class: name, hidden: true }, 'x');
                    document.body.append(part);
                    return getComputedStyle(part).display !== 'none';
                });
            }
            """));
    }

    /// <summary>Die Schleife aus docs/modul-vertrag.md: „Wartet“ bleibt über alle Versuche stehen und wird einmal vorgelesen.</summary>
    [Theory, InBoth]
    public async Task Waiting_from_the_docs_stays_until_the_answer(string browser)
    {
        var section = (await File.ReadAllTextAsync(Docs(), Ct)).Split("async function convert(")[1].Split("```")[0];
        var frame = await OpenKitAsync(browser);
        await ListenAsync(frame);

        Assert.Equal("fertig|3|foto.heic: Wartet, eine andere Aufgabe läuft gerade", await frame.EvaluateAsync<string>($$"""
            async () => {
                let tries = 0;
                const seen = new Set();
                const bar = kit.progress('foto.heic');
                document.body.append(bar.element);
                const api = { post: async () => {
                    if (tries++ > 0)
                        seen.add(bar.element.innerText.trim());
                    if (tries < 3)
                        throw Object.assign(new Error(), { status: 503, retryAfter: 0.01 });
                    return 'fertig';
                } };
                async function convert({{section}}
                return [await convert(null, bar), tries, ...seen].join('|');
            }
            """));
        Assert.Single(await frame.EvaluateAsync<string[]>("said"));
    }
}
