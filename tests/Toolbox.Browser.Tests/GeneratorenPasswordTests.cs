using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Passwörter auf der Seite des Moduls "generatoren".</summary>
public sealed class GeneratorenPasswordTests(Browsers browsers) : GeneratorenTest(browsers)
{
    private static async Task<string> ShownAsync(IFrame frame) => (await frame.Locator(".erzeugt").TextContentAsync())!;

    private static async Task<string> StrengthAsync(IFrame frame) => (await frame.Locator(".staerke").TextContentAsync())!;

    /// <summary>Eine Passphrase braucht zuerst die Wortliste.</summary>
    private static async Task<IFrame> ChoosePassphraseAsync(IFrame frame)
    {
        await Field(frame, "Passphrase").CheckAsync();
        await frame.WaitForFunctionAsync("() => /^[a-z]+(-[a-z]+)+$/.test(document.querySelector('.erzeugt').textContent)");
        return frame;
    }

    private static async Task EnterAsync(IFrame frame, string label, string text)
    {
        await Field(frame, label).FillAsync(text);
        await Field(frame, label).BlurAsync();
    }

    [Theory, InBoth]
    public async Task A_password_with_20_characters_is_there_at_once(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);

        Assert.Equal("Passwort", await frame.Locator("h1:visible").TextContentAsync());
        Assert.Equal(20, (await ShownAsync(frame)).Length);
        Assert.Equal("20", await Field(frame, "Länge").InputValueAsync());
        Assert.Equal("Entsteht im Browser, nichts wird übertragen.", await frame.Locator(".kit-note:visible").TextContentAsync());
    }

    [Theory, InBoth]
    public async Task New_and_every_setting_give_another_one(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);
        var seen = new HashSet<string> { await ShownAsync(frame) };

        await Button(frame, "Neu").ClickAsync();
        Assert.True(seen.Add(await ShownAsync(frame)));
        await EnterAsync(frame, "Länge", "24");
        Assert.True(seen.Add(await ShownAsync(frame)));
        Assert.Equal(24, (await ShownAsync(frame)).Length);
        await Field(frame, "Sonderzeichen").UncheckAsync();
        Assert.True(seen.Add(await ShownAsync(frame)));
        Assert.All(await ShownAsync(frame), c => Assert.True(char.IsAsciiLetterOrDigit(c)));
        await Field(frame, "Verwechselbare Zeichen weglassen").CheckAsync();
        Assert.True(seen.Add(await ShownAsync(frame)));
        Assert.DoesNotContain(await ShownAsync(frame), c => "Il1|Oo0".Contains(c));
    }

    [Theory, InBoth]
    public async Task Passphrase_has_its_own_settings(string browser)
    {
        var frame = await ChoosePassphraseAsync(await OpenGeneratorsAsync(browser, PasswordPath));

        Assert.Equal(6, (await ShownAsync(frame)).Split('-').Length);
        Assert.Equal("77 Bit. Gut für Konten im Internet.", await StrengthAsync(frame));
        Assert.Equal("6", await Field(frame, "Wörter").InputValueAsync());
        Assert.Equal(["-", " ", ".", "_"], await frame.Locator("option").EvaluateAllAsync<string[]>("all => all.map(o => o.value)"));
        Assert.Equal((0, 0), (await Field(frame, "Länge").CountAsync(), await Field(frame, "Ziffern").CountAsync()));

        await frame.GetByRole(AriaRole.Combobox, new() { Name = "Trennzeichen", Exact = true }).SelectOptionAsync(" ");
        Assert.Equal(6, (await ShownAsync(frame)).Split(' ').Length);
        await EnterAsync(frame, "Wörter", "4");
        Assert.Equal(4, (await ShownAsync(frame)).Split(' ').Length);
        await Field(frame, "Große Anfangsbuchstaben").CheckAsync();
        Assert.All((await ShownAsync(frame)).Split(' '), word => Assert.True(char.IsAsciiLetterUpper(word[0])));
        await Field(frame, "Mit einer Ziffer").CheckAsync();
        Assert.Single(await ShownAsync(frame), char.IsAsciiDigit);

        await Field(frame, "Passwort").CheckAsync();
        Assert.Equal(20, (await ShownAsync(frame)).Length);
    }

    /// <summary>Während des Tippens bleibt das Feld in Ruhe, sonst ließe sich keine 30 eingeben.</summary>
    [Theory, InBoth]
    public async Task Numbers_stay_within_their_limits(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);
        foreach (var (typed, expected) in new[] { ("0", 8), ("7", 8), ("-5", 8), ("9999", 128), ("99999999999", 128), ("", 24), ("e", 24), ("24.5", 24) })
        {
            await EnterAsync(frame, "Länge", "24");
            await Field(frame, "Länge").FocusAsync();
            await Field(frame, "Länge").SelectTextAsync();
            await frame.Page.Keyboard.PressAsync("Delete");
            await frame.Page.Keyboard.TypeAsync(typed);
            if (typed != "9999" && typed != "99999999999")
                Assert.Equal(24, (await ShownAsync(frame)).Length);
            await Field(frame, "Länge").BlurAsync();
            Assert.Equal((typed, expected, $"{expected}"), (typed, (await ShownAsync(frame)).Length, await Field(frame, "Länge").InputValueAsync()));
        }

        await ChoosePassphraseAsync(frame);
        foreach (var (typed, expected) in new[] { ("3", 4), ("11", 10), ("", 10) })
        {
            await EnterAsync(frame, "Wörter", typed);
            Assert.Equal((typed, expected, $"{expected}"),
                (typed, (await ShownAsync(frame)).Split('-').Length, await Field(frame, "Wörter").InputValueAsync()));
        }
    }

    /// <summary>Sonst änderte erst das Verlassen des Feldes das Passwort, also der Klick auf „Kopieren“.</summary>
    [Theory, InBoth]
    public async Task Length_counts_while_typing_and_leaving_the_field_changes_nothing(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);

        await Field(frame, "Länge").FillAsync("30");
        var password = await ShownAsync(frame);
        Assert.Equal(30, password.Length);
        await Field(frame, "Länge").PressAsync("Enter");
        await Field(frame, "Länge").BlurAsync();

        Assert.Equal(password, await ShownAsync(frame));
    }

    [Theory, InBoth]
    public async Task Last_group_cannot_be_unchosen(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);
        string[] groups = ["Kleinbuchstaben", "Großbuchstaben", "Ziffern", "Sonderzeichen"];
        foreach (var group in groups)
            Assert.True(await Field(frame, group).IsEnabledAsync());

        foreach (var group in groups[..3])
            await Field(frame, group).UncheckAsync();

        Assert.False(await Field(frame, "Sonderzeichen").IsEnabledAsync());
        Assert.Equal(20, (await ShownAsync(frame)).Length);
        await Field(frame, "Ziffern").CheckAsync();
        Assert.True(await Field(frame, "Sonderzeichen").IsEnabledAsync());
    }

    [Theory, InBoth]
    public async Task Strength_is_explained(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);
        Assert.Equal("128 Bit. Stark, auch für Verschlüsselung.", await StrengthAsync(frame));
        foreach (var (length, expected) in new[]
        {
            ("8", "51 Bit. Für Wichtiges zu schwach."), ("10", "64 Bit. Gut für Konten im Internet."),
            ("13", "83 Bit. Stark, auch für Verschlüsselung."),
        })
        {
            await EnterAsync(frame, "Länge", length);
            Assert.Equal(expected, await StrengthAsync(frame));
        }
    }

    [Theory, InBoth]
    public async Task Copying_takes_exactly_what_is_shown_and_belongs_to_it(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);
        await frame.EvaluateAsync("""
            () => { navigator.clipboard.write = async ([item]) => { window.copied = await (await item.getType('text/plain')).text(); }; }
            """);

        await Button(frame, "Kopieren").ClickAsync();
        await Button(frame, "Kopiert").WaitForAsync();
        Assert.Equal(await ShownAsync(frame), await frame.EvaluateAsync<string>("copied"));

        // „Kopiert“ gilt nicht für das nächste, egal wie es entsteht.
        await Button(frame, "Neu").ClickAsync();
        Assert.True(await Button(frame, "Kopieren").IsVisibleAsync());
        await Button(frame, "Kopieren").ClickAsync();
        await Button(frame, "Kopiert").WaitForAsync();
        await Field(frame, "Ziffern").UncheckAsync();
        Assert.True(await Button(frame, "Kopieren").IsVisibleAsync());
    }

    /// <summary>Ein Wert außerhalb der Grenzen ändert sich erst beim Verlassen des Feldes, hier mit dem Klick auf „Kopieren“.</summary>
    [Theory, InBoth]
    public async Task Copying_straight_from_the_field_takes_the_corrected_password(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);
        await frame.EvaluateAsync("""
            () => { navigator.clipboard.write = async ([item]) => { window.copied = await (await item.getType('text/plain')).text(); }; }
            """);
        await Field(frame, "Länge").FillAsync("999");

        await Button(frame, "Kopieren").ClickAsync();

        await Button(frame, "Kopiert").WaitForAsync();
        Assert.Equal(128, (await ShownAsync(frame)).Length);
        Assert.Equal(await ShownAsync(frame), await frame.EvaluateAsync<string>("copied"));
    }

    [Theory, InBoth]
    public async Task Refused_copying_shows_the_password_to_copy_by_hand(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);
        await frame.EvaluateAsync("() => { navigator.clipboard.write = () => Promise.reject(new Error('nein')); }");
        await frame.Page.EvaluateAsync("() => { navigator.clipboard.writeText = () => Promise.reject(new Error('nein')); }");

        await Button(frame, "Kopieren").ClickAsync();

        var field = Field(frame, "Text zum Kopieren");
        await field.WaitForAsync();
        Assert.Equal(await ShownAsync(frame), await field.InputValueAsync());
        // Das alte Passwort bleibt nicht daneben stehen.
        await Button(frame, "Neu").ClickAsync();
        Assert.Equal(0, await field.CountAsync());
        Assert.True(await Button(frame, "Kopieren").IsVisibleAsync());
    }

    /// <summary>Erst lehnt der Browser ab, dann nicht mehr. Kopiert wird, was dasteht, auch wenn der Klick es selbst noch ändert.</summary>
    [Theory]
    [InlineData(Browsers.Chromium, "Länge")]
    [InlineData(Browsers.WebKit, "Länge")]
    [InlineData(Browsers.Chromium, "Wörter")]
    [InlineData(Browsers.WebKit, "Wörter")]
    public async Task Copying_again_straight_from_the_field_takes_what_is_shown(string browser, string number)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);
        if (number == "Wörter")
            await ChoosePassphraseAsync(frame);
        await frame.EvaluateAsync("() => { navigator.clipboard.write = () => Promise.reject(new Error('nein')); }");
        await frame.Page.EvaluateAsync("() => { navigator.clipboard.writeText = () => Promise.reject(new Error('nein')); }");
        await Button(frame, "Kopieren").ClickAsync();
        await Button(frame, "Noch einmal kopieren").WaitForAsync();
        await AllowCopyingAsync(frame);
        var old = await ShownAsync(frame);
        // „Kopiert“ soll noch dastehen, auch wenn der Rechner gerade langsam ist.
        await frame.EvaluateAsync("() => { const wait = window.setTimeout; window.setTimeout = (run, ms, ...rest) => wait(run, ms >= 1000 ? 60_000 : ms, ...rest); }");

        await Field(frame, number).FillAsync("999");
        await Button(frame, "Noch einmal kopieren").ClickAsync();

        await Button(frame, "Kopiert").WaitForAsync();
        Assert.NotEqual(old, await ShownAsync(frame));
        Assert.Equal(await ShownAsync(frame), await frame.EvaluateAsync<string>("copied"));
        Assert.Equal(0, await Field(frame, "Text zum Kopieren").CountAsync());

        // Auch solange noch „Kopiert“ dasteht.
        await Field(frame, number).FillAsync("1");
        await frame.EvaluateAsync("""
            () => {
                const button = document.querySelector('.kit-copy button');
                button.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true }));
                window.was = button.textContent;
                button.click();
            }
            """);
        await frame.WaitForFunctionAsync("() => copied === document.querySelector('.erzeugt').textContent");
        Assert.Equal("Kopiert", await frame.EvaluateAsync<string>("was"));
        await Button(frame, "Kopiert").WaitForAsync();
        Assert.Equal(number == "Länge" ? 8 : 4, number == "Länge" ? (await ShownAsync(frame)).Length : (await ShownAsync(frame)).Split('-').Length);
    }

    /// <summary>Etwa, während der Browser noch nach der Erlaubnis fragt.</summary>
    [Theory, InBoth]
    public async Task Refusal_for_an_old_password_does_not_bring_it_back(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);
        await frame.EvaluateAsync("() => { navigator.clipboard.write = () => new Promise((_, no) => window.refuse = () => no(new Error('nein'))); }");
        await frame.Page.EvaluateAsync("() => { navigator.clipboard.writeText = () => Promise.reject(new Error('nein')); }");
        await Button(frame, "Kopieren").ClickAsync();
        await frame.WaitForFunctionAsync("() => window.refuse");
        var old = await ShownAsync(frame);

        await Button(frame, "Neu").ClickAsync();
        await frame.EvaluateAsync("refuse()");
        await Task.Delay(500, Ct);

        Assert.Equal(0, await Field(frame, "Text zum Kopieren").CountAsync());
        Assert.DoesNotContain(old, await ShownAsync(frame));
        await AllowCopyingAsync(frame);
        await Button(frame, "Kopieren").ClickAsync();
        await Button(frame, "Kopiert").WaitForAsync();
        Assert.Equal(await ShownAsync(frame), await frame.EvaluateAsync<string>("copied"));
    }

    private static Task AllowCopyingAsync(IFrame frame) => frame.EvaluateAsync("""
        () => { navigator.clipboard.write = async ([item]) => { window.copied = await (await item.getType('text/plain')).text(); }; }
        """);

    [Theory, InBoth]
    public async Task Numbers_start_again_after_leaving(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);
        await EnterAsync(frame, "Länge", "30");
        await ChoosePassphraseAsync(frame);
        await EnterAsync(frame, "Wörter", "9");
        Assert.Equal(9, (await ShownAsync(frame)).Split('-').Length);

        await Button(frame, "QR-Code").ClickAsync();
        await frame.Locator("#qr").WaitForAsync();
        await Button(frame, "Passwort").ClickAsync();
        await frame.Locator("#passwort").WaitForAsync();

        Assert.Equal(("20", 20), (await Field(frame, "Länge").InputValueAsync(), (await ShownAsync(frame)).Length));
        await ChoosePassphraseAsync(frame);
        Assert.Equal(("6", 6), (await Field(frame, "Wörter").InputValueAsync(), (await ShownAsync(frame)).Split('-').Length));
    }

    [Theory, InBoth]
    public async Task Passphrase_that_comes_too_late_is_dropped(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);
        var gate = new TaskCompletionSource();
        await Context.RouteAsync("**/de-7776-v1.txt", async route =>
        {
            await gate.Task;
            await route.ContinueAsync();
        });
        var asked = frame.Page.WaitForRequestAsync("**/de-7776-v1.txt");
        await Field(frame, "Passphrase").CheckAsync();
        await asked;
        await Field(frame, "Passwort").CheckAsync();
        var password = await ShownAsync(frame);

        var answered = frame.Page.WaitForResponseAsync("**/de-7776-v1.txt");
        gate.SetResult();
        await (await answered).FinishedAsync();
        await Task.Delay(500, Ct);

        Assert.Equal(20, password.Length);
        Assert.Equal(password, await ShownAsync(frame));
    }

    /// <summary>
    /// Nicht an den Server, nicht in die Adresse, nicht in den Entwurf oder die Einstellungen, und nach dem Verlassen ist es weg. Das
    /// Modul läuft dafür nicht einmal.
    /// </summary>
    [Theory, InBoth]
    public async Task Password_never_leaves_the_browser(string browser)
    {
        var sent = new List<string>();
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);
        var page = frame.Page;
        page.Request += (_, request) => sent.Add($"{request.Method} {request.Url} {request.PostData}");
        await ListenAsync(page);
        var secrets = new List<string> { await ShownAsync(frame) };
        await Button(frame, "Neu").ClickAsync();
        secrets.Add(await ShownAsync(frame));
        await ChoosePassphraseAsync(frame);
        secrets.Add(await ShownAsync(frame));
        await Button(frame, "Neu").ClickAsync();
        secrets.Add(await ShownAsync(frame));

        Assert.Empty(ApiRequests);
        Assert.All(sent, request => Assert.StartsWith($"GET {Origin}/", request));
        var kept = await KeptAsync(frame);
        var heard = string.Join('\n', await HeardAsync(page));
        Assert.All(secrets, secret => Assert.DoesNotContain(secret, string.Join('\n', sent) + kept + heard));

        await Button(frame, "QR-Code").ClickAsync();
        await frame.Locator("#qr").WaitForAsync();
        Assert.DoesNotContain(secrets[^1], await frame.ContentAsync());
        await page.GoBackAsync();
        await frame.Locator("#passwort").WaitForAsync();
        Assert.DoesNotContain(await ShownAsync(frame), secrets);
        // Auch die Einstellungen beginnen von vorn.
        Assert.Equal(20, (await ShownAsync(frame)).Length);
    }

    /// <summary>Im Raum soll niemand mithören; auch der Knopf „Kopieren“ verweist deshalb nicht auf das Passwort.</summary>
    [Theory, InBoth]
    public async Task Screen_readers_hear_only_that_there_is_a_new_one(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);
        await ListenAsync(frame.Page);

        await Button(frame, "Neu").ClickAsync();
        await frame.Page.WaitForFunctionAsync("() => heard.length === 1");
        await EnterAsync(frame, "Länge", "30");
        await frame.Page.WaitForFunctionAsync("() => heard.length === 2");

        Assert.Equal(["Neues Passwort", "Neues Passwort"], await HeardAsync(frame.Page));
        Assert.Equal("", await frame.EvaluateAsync<string>("""
            () => {
                const found = [];
                for (let element = document.querySelector('.erzeugt'); element; element = element.parentElement)
                    if (element.matches('output, [aria-live], [role]'))
                        found.push(element.tagName);
                return found.concat([...document.querySelectorAll('.kit-copy [aria-describedby]')].map(e => e.outerHTML)).join();
            }
            """));
        Assert.Equal("no", await frame.Locator(".erzeugt").GetAttributeAsync("translate"));
    }

    [Theory, InBoth]
    public async Task Word_list_that_does_not_load_is_explained(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);
        await Context.RouteAsync("**/de-7776-v1.txt", route => route.AbortAsync());

        await Field(frame, "Passphrase").CheckAsync();

        await frame.Locator(".kit-message.error").WaitForAsync();
        // Das Passwort von eben sähe sonst wie eine Passphrase aus.
        Assert.False(await frame.Locator(".erzeugt").IsVisibleAsync());
        Assert.False(await Button(frame, "Kopieren").IsVisibleAsync());

        await Context.UnrouteAllAsync();
        await Button(frame, "Neu").ClickAsync();
        await frame.WaitForFunctionAsync("() => document.querySelector('.erzeugt').textContent.split('-').length === 6");
        Assert.True(await Button(frame, "Kopieren").IsVisibleAsync());
        Assert.Equal(0, await frame.Locator(".kit-message").CountAsync());
    }

    [Theory, InBoth]
    public async Task Word_list_is_complete_and_unchanged(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);

        var result = await frame.EvaluateAsync<string>("""
            async () => {
                const { file } = await import(new URL('_toolbox/v1/sdk.js', document.baseURI));
                const { words } = await import(new URL('wuerfeln.js', document.baseURI));
                const data = await file('worte/de-7776-v1.txt');
                const hash = [...new Uint8Array(await crypto.subtle.digest('SHA-256', data))].map(b => b.toString(16).padStart(2, '0')).join('');
                const list = words(new TextDecoder().decode(data));
                return [list.length, new Set(list).size, list.every(word => /^[a-z]+$/.test(word)), hash].join(' ');
            }
            """);

        Assert.Equal("7776 7776 true 440fa02c65591328d6351435d3824c27b483a049f4eca0b13456d8c5090442e7", result);
    }

    /// <summary>Lauter Aufrufe derselben reinen Funktionen, darum in einem. Zurück kommt, was nicht stimmt.</summary>
    [Theory, InBoth]
    public async Task Generator_follows_its_rules(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);

        Assert.Equal("", await frame.EvaluateAsync<string>(Rules));
    }

    private const string Rules = """
        async () => {
            const { password, passphrase, LIMITS } = await import(new URL('wuerfeln.js', document.baseURI));
            const wrong = [];
            const is = (name, actual, expected) => JSON.stringify(actual) === JSON.stringify(expected)
                || wrong.push(`${name}: ${JSON.stringify(actual)} statt ${JSON.stringify(expected)}`);
            const refused = (name, run) => {
                try { run(); } catch (error) { if (error instanceof RangeError) return; }
                wrong.push(`${name}: nicht abgelehnt`);
            };
            const symbols = '!#$%&*+-=?@_.:,;()[]{}|';
            const groupOf = c => /[a-z]/.test(c) ? 'lower' : /[A-Z]/.test(c) ? 'upper' : /[0-9]/.test(c) ? 'digits' : symbols.includes(c) ? 'symbols' : c;
            const names = ['lower', 'upper', 'digits', 'symbols'];
            is('Grenzen', LIMITS, { length: [8, 128], words: [4, 10] });

            // Jede gewählte Gruppe kommt vor und keine andere.
            for (let choice = 1; choice < 16; choice++) {
                const groups = names.filter((_, i) => choice & 1 << i);
                for (const [length, rounds] of [[8, 1000], [20, 20], [128, 20]])
                    for (let round = 0; round < rounds; round++) {
                        const { text } = password({ length, groups });
                        if (text.length !== length || names.filter(name => [...text].some(c => groupOf(c) === name)).join() !== groups.join())
                            is(`Gruppen ${groups}`, text, length);
                    }
            }

            // 128.000 Zeichen: Dass eines von 85 zufällig fehlt, kommt praktisch nicht vor.
            const all = [...'abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789' + symbols].sort();
            for (const avoidAmbiguous of [false, true]) {
                const seen = new Set();
                for (let round = 0; round < 1000; round++)
                    for (const c of password({ length: 128, groups: names, avoidAmbiguous }).text)
                        seen.add(c);
                is(`Zeichen ${avoidAmbiguous}`, [...seen].sort(), all.filter(c => !avoidAmbiguous || !'Il1|Oo0'.includes(c)));
            }

            // Wer fehlende Gruppen nachträglich einsetzt, macht deren Zeichen häufiger. Bei Länge 8 fehlen Ziffern in 8 % der Fälle.
            let digits = 0;
            for (let round = 0; round < 40_000; round++)
                digits += password({ length: 8, groups: ['lower', 'digits'] }).text.replace(/[^0-9]/g, '').length;
            const p = 10 / 36;
            const expected = (8 * p - 8 * p ** 8) / (1 - (1 - p) ** 8 - p ** 8);
            if (Math.abs(digits / 40_000 - expected) > 0.04)
                is('gleich wahrscheinlich', digits / 40_000, expected);

            for (const length of [7, 129])
                refused(`Länge ${length}`, () => password({ length, groups: names }));
            refused('keine Gruppe', () => password({ length: 20, groups: [] }));
            refused('fremde Gruppe', () => password({ length: 20, groups: ['andere'] }));

            const list = Array.from({ length: 7776 }, (_, i) => 'w' + [...i.toString(26)].map(c => String.fromCharCode(97 + parseInt(c, 26))).join(''));
            const known = new Set(list);
            for (const count of [3, 11])
                refused(`${count} Wörter`, () => passphrase({ list, count, separator: '-' }));
            for (const [count, separator] of [[4, '-'], [6, ' '], [10, '_']]) {
                const chosen = passphrase({ list, count, separator }).text.split(separator);
                is(`Wörter ${count}`, [chosen.length, chosen.every(word => known.has(word))], [count, true]);
            }
            const capitals = passphrase({ list, count: 6, separator: '.', capitalize: true }).text.split('.');
            is('Große', capitals.every(word => /^[A-Z]/.test(word) && known.has(word[0].toLowerCase() + word.slice(1))), true);
            const places = new Set();
            const last = new Set();
            for (let round = 0; round < 1000; round++) {
                const chosen = passphrase({ list, count: 4, separator: '-', digit: true }).text.split('-');
                const withDigit = chosen.filter(word => /[0-9]$/.test(word));
                if (withDigit.length !== 1 || !known.has(withDigit[0].slice(0, -1)))
                    is('Ziffer', chosen, 1);
                places.add(chosen.indexOf(withDigit[0]));
                last.add(withDigit[0].at(-1));
            }
            is('Ziffer überall', [places.size, last.size], [4, 10]);

            is('Bit', [
                password({ length: 20, groups: names }).bits, password({ length: 20, groups: names, avoidAmbiguous: true }).bits,
                password({ length: 8, groups: ['digits'] }).bits,
                passphrase({ list, count: 6, separator: '-' }).bits,
                // Große Anfangsbuchstaben sind bei jedem Wort gleich und machen das Raten nicht schwerer.
                passphrase({ list, count: 6, separator: '-', capitalize: true }).bits,
                passphrase({ list, count: 6, separator: '-', digit: true }).bits,
            ], [128, 125, 26, 77, 77, 83]);
            return wrong.join('\n');
        }
        """;

    /// <summary>
    /// Mit festem Zufall steht das Ergebnis fest, und Werte über dem größten Vielfachen zählen nicht. Mit "%" allein kämen die ersten
    /// Zeichen öfter, so wenig, dass es keine Statistik fände.
    /// </summary>
    [Theory, InBoth]
    public async Task Random_numbers_have_no_bias(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, PasswordPath);

        Assert.Equal("", await frame.EvaluateAsync<string>("""
            async () => {
                const { password, passphrase } = await import(new URL('wuerfeln.js', document.baseURI));
                const wrong = [];
                const real = crypto.getRandomValues;
                const given = (values, run) => {
                    const rest = [...values];
                    crypto.getRandomValues = array => {
                        for (let i = 0; i < array.length; i++) {
                            if (rest.length === 0)
                                throw new Error('Zu viele gezogen.');
                            array[i] = rest.shift();
                        }
                        return array;
                    };
                    try { return `${run().text} ${rest.length}`; } catch (error) { return String(error); } finally { crypto.getRandomValues = real; }
                };
                const is = (name, actual, expected) => actual === expected || wrong.push(`${name}: ${actual} statt ${expected}`);
                const digits = { length: 8, groups: ['digits'] };
                is('der Reihe nach', given([0, 1, 2, 3, 4, 5, 19, 28], () => password(digits)), '01234598 0');
                // 4294967290 ist das größte Vielfache von 10 unter 2^32.
                is('verworfen', given([4294967290, 4294967295, 4294967289, 0, 0, 0, 0, 0, 0, 0], () => password(digits)), '90000000 0');
                // Ohne Ziffer geht es ganz von vorn los.
                is('noch einmal', given([0, 1, 2, 3, 4, 5, 6, 7, 26, 1, 2, 3, 4, 5, 6, 35],
                    () => password({ length: 8, groups: ['lower', 'digits'] })), '0bcdefg9 0');
                is('Passphrase', given([1, 0, 2, 4294967295, 1, 3, 7],
                    () => passphrase({ list: ['null', 'eins', 'zwei'], count: 4, separator: '-', capitalize: true, digit: true })),
                    'Eins-Null-Zwei-Eins7 0');

                // 100.000 Züge, so wie der Browser sie liefert: je Zeichen höchstens fünf Standardabweichungen daneben.
                const counts = {};
                for (let round = 0; round < 1000; round++)
                    for (const c of password({ length: 100, groups: ['lower'] }).text)
                        counts[c] = (counts[c] ?? 0) + 1;
                const mean = 100_000 / 26;
                const far = Object.entries(counts).filter(([, n]) => Math.abs(n - mean) > 5 * Math.sqrt(mean));
                is('Verteilung', JSON.stringify(far), '[]');
                return wrong.join('\n');
            }
            """));
    }
}
