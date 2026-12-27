using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Was ein Nutzer auf der Seite tut.</summary>
public sealed class SnippetsPageTests(Browsers browsers) : SnippetsTest(browsers)
{
    private const string Evil = "<img src=x onerror=\"document.title = 'böse'\"><b>fett</b>";

    [Theory, InBoth]
    public async Task Times_and_lists_are_worded_and_sorted(string browser)
    {
        var frame = await OpenSnippetsAsync(browser);

        // Reine Funktionen, darum alle Fälle in einem Aufruf.
        Assert.Equal("", await frame.EvaluateAsync<string>("""
            async () => {
                const { ago, left } = await import(new URL('zeit.js', document.baseURI));
                const { preview, merge, sorted } = await import(new URL('liste.js', document.baseURI));
                const wrong = [];
                const is = (name, actual, expected) => JSON.stringify(actual) === JSON.stringify(expected)
                    || wrong.push(`${name}: ${JSON.stringify(actual)} statt ${JSON.stringify(expected)}`);

                const now = new Date(2026, 5, 10, 12, 0, 0);
                const [second, minute, hour, day] = [1000, 60_000, 3_600_000, 86_400_000];
                for (const [age, created, end] of [
                    [20 * second, 'gerade eben', 'noch 7 Tage'],
                    [2.5 * minute, 'vor 2 Min.', 'noch 7 Tage'],
                    [3 * hour + 10 * minute, 'vor 3 Std.', 'noch 7 Tage'],
                    [day + 2 * hour, 'gestern', 'noch 6 Tage'],
                    [2 * day - hour, 'vor 2 Tagen', 'noch 6 Tage'],
                    [5 * day + 2 * hour, 'vor 5 Tagen', 'noch 2 Tage'],
                    [6 * day - 30 * second, 'vor 6 Tagen', 'noch 24 Std.'],
                    [6 * day + 30 * second, 'vor 6 Tagen', 'noch 24 Std.'],
                    [6 * day + 20.5 * hour, 'vor 7 Tagen', 'noch 4 Std.'],
                    [6 * day + 22 * hour + 59.5 * minute, 'vor 7 Tagen', 'noch 61 Min.'],
                    [6 * day + 23 * hour + 30 * second, 'vor 7 Tagen', 'noch 60 Min.'],
                    [6 * day + 23 * hour + 49.5 * minute, 'vor 7 Tagen', 'noch 11 Min.'],
                    [7 * day + second, 'vor 7 Tagen', 'abgelaufen'],
                    // Die Uhr des Servers geht vor oder nach.
                    [-2 * minute, 'gerade eben', 'noch 7 Tage'],
                    [50 * second, 'gerade eben', 'noch 7 Tage'],
                ]) {
                    const time = new Date(now - age);
                    is(`ago ${age}`, ago(time, now), created);
                    is(`left ${age}`, left(new Date(+time + 7 * day), now), end);
                }

                is('kurz', preview('kurz'), 'kurz');
                is('lang', preview('x'.repeat(300)), 'x'.repeat(200));
                is('Emoji', preview('x'.repeat(199) + '😀'), 'x'.repeat(199));
                is('Emoji passt', preview('x'.repeat(198) + '😀y'), 'x'.repeat(198) + '😀');

                const item = (id, minutes, pinned = false) => ({ id, createdAt: new Date(now - minutes * minute).toISOString(), pinned });
                const ids = items => items.map(item => item.id).join('');
                const old = [item('a', 1), item('b', 3), item('c', 5)];
                is('Neues', ids(merge(old, [item('n', 0), item('a', 1)], new Set())), 'na');
                is('Benutztes bleibt', ids(merge(old, [item('n', 0), item('a', 1), item('z', 9)], new Set(['b']))), 'nabz');
                is('Am Ende', ids(merge(old, [item('n', 0)], new Set(['a', 'c']))), 'nac');
                is('Nichts doppelt', ids(merge(old, [item('n', 0), item('a', 1), item('a', 1)], new Set(['a']))), 'na');
                is('Stand von dort', merge(old, [{ ...item('a', 1), title: 'neu' }], new Set(['a']))[0].title, 'neu');
                is('Angepinnte', ids(sorted([item('a', 1), item('b', 2, true), item('c', 3), item('d', 4, true)])), 'bdac');
                return wrong.join('\n');
            }
            """));
    }

    [Theory, InBoth]
    public async Task List_shows_pinned_first_and_only_text(string browser)
    {
        var frame = await OpenSnippetsAsync(browser,
            new("neu", AgeMinutes: 2.5), new(Evil, "<i>schräg</i>\u202Egnp.exe", 60 * 26), new("fest", "WLAN Gäste", 60 * 24 * 30, true));

        await ShowsAsync(frame, "fest", "neu", Evil);
        // Gezählt werden Kalendertage: Zwischen 0 und 2 Uhr liegen 26 Stunden zwei Tage zurück.
        var day = DateTime.Now.Hour < 2 ? "vor 2 Tagen" : "gestern";
        Assert.Equal(["angepinnt", "vor 2 Min., noch 7 Tage", $"{day}, noch 6 Tage"], await frame.Locator(".wann").AllTextContentsAsync());
        Assert.Equal(["WLAN Gäste", "<i>schräg</i>\u202Egnp.exe"], await frame.Locator(".zeile bdi").AllTextContentsAsync());
        Assert.Equal(1, await frame.Locator("svg.nadel").CountAsync());
        Assert.Equal(0, await frame.Locator("img, b, i").CountAsync());
        Assert.NotEqual("böse", await frame.TitleAsync());
        // Knöpfe heißen in jeder Zeile gleich. Vorleser hören dazu, um welches Snippet es geht.
        foreach (var (row, name) in new[] { (0, "WLAN Gäste"), (1, "neu") })
        {
            await ExpandAsync(frame, row);
            await Button(Rows(frame).Nth(row), "Löschen").ClickAsync();
            Assert.Equal([name, name, name, name, name], await Rows(frame).Nth(row).EvaluateAsync<string[]>(
                "row => [...row.querySelectorAll('button')].map(b => document.getElementById(b.getAttribute('aria-describedby')).textContent)"));
        }
    }

    [Theory, InBoth]
    public async Task Saving_adds_and_keeps_what_fails_or_comes_meanwhile(string browser)
    {
        var frame = await OpenSnippetsAsync(browser);
        var page = frame.Page;
        Assert.Equal("Noch keine Snippets. Füg oben einen Text ein und speichere ihn.", await frame.Locator(".leer").TextContentAsync());

        // Leeres geht gar nicht erst hinaus.
        await Field(frame).FillAsync(" \n");
        await Button(frame, "Speichern").ClickAsync();
        await RefuseAsync("POST", 413, "Ein Snippet darf höchstens 1 MiB Text enthalten.");
        await Field(frame).FillAsync("eins");
        await Button(frame, "Speichern").ClickAsync();
        await frame.GetByText("Ein Snippet darf höchstens 1 MiB Text enthalten.").WaitForAsync();
        Assert.Equal("eins", await Field(frame).InputValueAsync());
        await Context.UnrouteAllAsync();
        await page.UnrouteAllAsync();

        // Ein Doppelklick speichert einmal, und was währenddessen dazukommt, bleibt stehen.
        var gate = new TaskCompletionSource();
        var held = await HoldAsync(page, "POST", gate.Task);
        await Button(frame, "Speichern").DblClickAsync();
        await EventuallyAsync(() => held() > 0, "Es wurde nichts gespeichert.");
        await Field(frame).FillAsync("eins und zwei");
        gate.SetResult();
        await ShowsAsync(frame, "eins");
        await HeardAsync(page, "Gespeichert");
        Assert.Equal("eins und zwei", await Field(frame).InputValueAsync());
        Assert.Equal(0, await Alerts(frame).CountAsync());
        Assert.Equal(1, held());

        await Field(frame).FillAsync(new string('x', 199) + "😀 Ende");
        await Button(frame, "Speichern").ClickAsync();
        await ShowsAsync(frame, new string('x', 199), "eins");
        Assert.Equal("", await Field(frame).InputValueAsync());
        Assert.Equal([new string('x', 199) + "😀 Ende", "eins"], await StoredAsync());
        Assert.Equal("gerade eben, noch 7 Tage", await frame.Locator(".wann").First.TextContentAsync());
    }

    [Theory, InBoth]
    public async Task Draft_survives_a_page_change_and_a_new_login(string browser)
    {
        var frame = await OpenSnippetsAsync(browser);
        var page = frame.Page;
        await Field(frame).FillAsync("halb\ngetippt");
        await page.GetByRole(AriaRole.Link, new() { Name = "Generatoren" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Snippets" }).ClickAsync();
        frame = await SnippetsAsync(page);
        await frame.WaitForFunctionAsync("() => document.querySelector('textarea').value === 'halb\\ngetippt'");

        // Die Sitzung ist zu Ende: Speichern führt zur Anmeldung und mit dem Text zurück.
        EndSession();
        await Button(frame, "Speichern").ClickAsync();
        await page.WaitForURLAsync("**/m/snippets", new() { WaitUntil = WaitUntilState.Load });
        await EventuallyAsync(() => Requests.Any(r => r.StartsWith("POST /signin-oidc", StringComparison.Ordinal)
            || r.StartsWith("GET /signin-oidc", StringComparison.Ordinal)), "Es gab keine neue Anmeldung.");
        frame = await SnippetsAsync(page);
        await frame.WaitForFunctionAsync("() => document.querySelector('textarea').value === 'halb\\ngetippt'");

        await Button(frame, "Speichern").ClickAsync();
        await ShowsAsync(frame, "halb getippt".Replace(' ', '\n'));
        // Gespeichert ist gespeichert, auch der Entwurf ist weg.
        await page.ReloadAsync();
        Assert.Equal("", await Field(await SnippetsAsync(page)).InputValueAsync());
    }

    [Theory, InBoth]
    public async Task Text_typed_before_the_draft_is_back_is_kept_too(string browser)
    {
        // Tippt schneller, als das Skript der Seite lädt.
        const string typed = """
            new MutationObserver((_, observer) => {
                const field = document.getElementById('neu');
                if (field) {
                    observer.disconnect();
                    field.value = 'neu';
                }
            }).observe(document, { childList: true, subtree: true });
            """;
        var page = await OpenAsync(browser, "/m/snippets", prepare: () => Context.AddInitScriptAsync(typed));
        var frame = await SnippetsAsync(page);
        Assert.Equal("neu", await Field(frame).InputValueAsync());
        await Field(frame).FillAsync("alt");
        await page.GetByRole(AriaRole.Link, new() { Name = "Generatoren" }).ClickAsync();
        await page.GetByRole(AriaRole.Link, new() { Name = "Snippets" }).ClickAsync();
        await (await SnippetsAsync(page)).WaitForFunctionAsync("() => document.querySelector('textarea').value === 'alt\\n\\nneu'");
    }

    [Theory, InBoth]
    public async Task Text_too_large_for_a_draft_says_so(string browser)
    {
        var frame = await OpenSnippetsAsync(browser);
        await Field(frame).FillAsync(new string('x', (1 << 20) + 1));
        await frame.GetByText("Ein Entwurf darf höchstens 1 MB groß sein.").WaitForAsync();
        await Field(frame).FillAsync("kurz");
        await Alerts(frame).WaitForAsync(new() { State = WaitForSelectorState.Detached });
    }

    [Theory, InBoth]
    public async Task Title_can_be_set_removed_and_refused(string browser)
    {
        var frame = await OpenSnippetsAsync(browser, new("text", "Alt"), new("zweites", AgeMinutes: 5));
        var page = frame.Page;
        var row = Rows(frame).First;
        var title = row.GetByRole(AriaRole.Textbox, new() { Name = "Titel" });
        await ExpandAsync(frame);

        // Enter speichert, und was der Server kürzt, steht danach auch im Feld.
        await title.FillAsync("  Neu ");
        await title.PressAsync("Enter");
        await row.Locator("bdi").GetByText("Neu", new() { Exact = true }).WaitForAsync();
        Assert.Equal("Neu", await title.InputValueAsync());
        Assert.Equal("Neu", (await StoredAsync("Title"))[0]);

        await RefuseAsync("PATCH", 400, "Erlaubt sind höchstens 200 Zeichen.");
        await title.FillAsync("zu lang");
        await title.BlurAsync();
        var reason = row.GetByText("Erlaubt sind höchstens 200 Zeichen.");
        await reason.WaitForAsync();
        Assert.Equal(("Neu", "true"), (await row.Locator("bdi").TextContentAsync(), await title.GetAttributeAsync("aria-invalid")));
        await Context.UnrouteAllAsync();
        await page.UnrouteAllAsync();

        // Der Grund bleibt beim Text, auch wenn etwas anderes klappt und die Zeile zu- und wieder aufgeht.
        await Button(row, "Anpinnen").ClickAsync();
        await Button(row, "Lösen").WaitForAsync();
        await ExpandAsync(frame, 1);
        Assert.Equal(["false", "true"], await frame.Locator(".mehr").EvaluateAllAsync<string[]>("all => all.map(b => b.ariaExpanded)"));
        Assert.False(await title.IsVisibleAsync());
        await ExpandAsync(frame);
        Assert.True(await reason.IsVisibleAsync());
        Assert.Equal("zu lang", await title.InputValueAsync());

        await title.FillAsync("");
        await title.BlurAsync();
        await row.Locator("bdi").WaitForAsync(new() { State = WaitForSelectorState.Detached });
        await reason.WaitForAsync(new() { State = WaitForSelectorState.Detached });
        Assert.Equal("–", (await StoredAsync("Title"))[0]);
        await ExpandAsync(frame);
        Assert.False(await title.IsVisibleAsync());
    }

    [Theory, InBoth]
    public async Task Changes_of_a_row_come_one_after_the_other(string browser)
    {
        var frame = await OpenSnippetsAsync(browser, new("neu"), new("alt", AgeMinutes: 60 * 24 * 6));
        var page = frame.Page;
        await ExpandAsync(frame, 1);
        var gate = new TaskCompletionSource();
        var held = await HoldAsync(page, "PATCH", gate.Task);

        // So klickt man aus dem Titelfeld heraus: erst "change", dann sofort der Knopf.
        await Rows(frame).Nth(1).GetByLabel("Titel").FillAsync("Titel");
        await Button(Rows(frame).Nth(1), "Anpinnen").ClickAsync();
        await EventuallyAsync(() => held() > 0, "Der Titel ging nicht hinaus.");
        await Task.Delay(100, Ct);
        Assert.Equal(1, held());
        gate.SetResult();

        await ShowsAsync(frame, "alt", "neu");
        Assert.Equal("angepinnt", await frame.Locator(".wann").First.TextContentAsync());
        Assert.Equal("Titel", await Rows(frame).First.Locator("bdi").TextContentAsync());
        // Lösen beginnt die sieben Tage neu, an der Stelle nach dem Alter.
        await Button(Rows(frame).First, "Lösen").ClickAsync();
        await ShowsAsync(frame, "neu", "alt");
        Assert.Equal("vor 6 Tagen, noch 7 Tage", await frame.Locator(".wann").Nth(1).TextContentAsync());

        // Auch das Löschen wartet.
        gate = new();
        await Context.UnrouteAllAsync();
        await page.UnrouteAllAsync();
        held = await HoldAsync(page, "PATCH", gate.Task);
        await Button(Rows(frame).Nth(1), "Anpinnen").ClickAsync();
        await EventuallyAsync(() => held() > 0, "Das Anpinnen ging nicht hinaus.");
        await DeleteAsync(Rows(frame).Nth(1));
        await Task.Delay(100, Ct);
        Assert.DoesNotContain(Requests, r => r.StartsWith("DELETE", StringComparison.Ordinal));
        gate.SetResult();
        await ShowsAsync(frame, "neu");
        Assert.Equal(["neu"], await StoredAsync());
    }

    [Theory, InBoth]
    public async Task Deleting_asks_and_tells_gone_from_switched_off(string browser)
    {
        var frame = await OpenSnippetsAsync(browser, new("eins"), new("zwei", AgeMinutes: 1), new("drei", AgeMinutes: 2));
        var page = frame.Page;
        await ExpandAsync(frame);
        await Button(frame, "Löschen").ClickAsync();
        await frame.GetByText("Wirklich löschen?").WaitForAsync();
        await Button(frame, "Abbrechen").ClickAsync();
        Assert.Equal(3, await Rows(frame).CountAsync());

        await RefuseAsync("DELETE", 503, "Gerade nicht.");
        await DeleteAsync(Rows(frame).First);
        await Rows(frame).First.GetByText("Gerade nicht.").WaitForAsync();
        await Context.UnrouteAllAsync();
        await page.UnrouteAllAsync();

        await DeleteAsync(Rows(frame).First);
        await ShowsAsync(frame, "zwei", "drei");
        await HeardAsync(page, "Gelöscht");
        Assert.Equal(["zwei", "drei"], await StoredAsync());
        // Der Knopf mit dem Fokus ist weg. Die Tastatur macht bei der Liste weiter, nicht ganz oben.
        Assert.Equal("Gespeicherte Snippets", await frame.EvaluateAsync<string>("document.activeElement.ariaLabel"));

        // Abgelaufen oder auf einem anderen Gerät gelöscht: weg ist weg.
        await ElsewhereAsync("DELETE FROM snippets_snippets WHERE Content = 'zwei'");
        await ExpandAsync(frame);
        await DeleteAsync(Rows(frame).First);
        await ShowsAsync(frame, "drei");

        // Abgeschaltet antwortet das Modul genauso, dann liegt es aber noch da.
        await ExpandAsync(frame);
        await Toolbox.SetModule("snippets", disabled: true, restricted: false);
        await DeleteAsync(Rows(frame).First);
        await Rows(frame).First.GetByText("Gelöscht wurde nichts.").WaitForAsync();
        await ShowsAsync(frame, "drei");
    }

    [Theory, InBoth]
    public async Task Focus_elsewhere_stays_after_deleting(string browser)
    {
        var frame = await OpenSnippetsAsync(browser, new("eins"), new("zwei", AgeMinutes: 1));
        var gate = new TaskCompletionSource();
        await HoldAsync(frame.Page, "DELETE", gate.Task);
        await ExpandAsync(frame);
        await DeleteAsync(Rows(frame).First);
        await Field(frame).FocusAsync();
        gate.SetResult();

        await ShowsAsync(frame, "zwei");
        Assert.Equal("neu", await frame.EvaluateAsync<string>("document.activeElement.id"));
    }

    [Theory, InBoth]
    public async Task All_are_read_and_fifty_shown_at_a_time(string browser)
    {
        var frame = await OpenSnippetsAsync(browser,
            [.. Enumerable.Range(0, 401).Select(i => new Row($"Text {i}", AgeMinutes: i)), new("fest", AgeMinutes: 60 * 24 * 99, Pinned: true)]);
        Assert.Equal(3, Requests.Count(r => r.StartsWith("GET /api/snippets", StringComparison.Ordinal)));

        // Auch das älteste Angepinnte steht gleich oben.
        Assert.Equal(("fest", "Text 0"), await PreviewsAsync(frame) is [var first, var second, ..] ? (first, second) : default);
        for (var shown = 50; shown < 402; shown += 50)
        {
            Assert.Equal(shown, await Rows(frame).CountAsync());
            await Button(frame, "Mehr laden").ClickAsync();
        }
        Assert.Equal(402, await Rows(frame).CountAsync());
        Assert.False(await Button(frame, "Mehr laden").IsVisibleAsync());
        await HeardAsync(frame.Page, "402 von 402 Snippets sichtbar");
    }

    [Fact]
    public async Task Copying_takes_the_whole_content_byte_for_byte()
    {
        // Vorne ein BOM, dazu Nullzeichen, Umkehrzeichen und beide Zeilenenden: Davon darf nichts fehlen.
        var text = "\uFEFF" + Evil + "\0\u202E 😀\r\n\t" + new string('x', 5000) + "Ende\n";
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        var frame = await OpenSnippetsAsync(Browsers.Chromium);
        await frame.EvaluateAsync("""
            async bytes => {
                const { api } = await import(new URL('_toolbox/v1/sdk.js', document.baseURI));
                await api.post('', new Uint8Array(bytes).buffer, { headers: { 'Content-Type': 'text/plain' } });
            }
            """, bytes.Select(b => (int)b).ToArray());
        await ReturnAsync(frame);
        // Was die Seite dem Browser gibt. Die Zwischenablage selbst ändert je nach System etwas daran.
        await frame.EvaluateAsync("""
            () => navigator.clipboard.write = async ([item]) => {
                const blob = await item.getType('text/plain');
                window.copied = [...new Uint8Array(await blob.arrayBuffer())].map(b => b.toString(16).padStart(2, '0')).join('');
            }
            """);

        await Button(frame, "Kopieren").ClickAsync();
        await Button(frame, "Kopiert").WaitForAsync();
        await HeardAsync(frame.Page, "Kopiert");
        Assert.Equal(Convert.ToHexStringLower(bytes), await frame.EvaluateAsync<string>("copied"));

        await ElsewhereAsync("DELETE FROM snippets_snippets");
        await Button(frame, "Kopieren").ClickAsync();
        await Rows(frame).First.Locator(".kit-message.error").WaitForAsync();
    }

    /// <summary>Safari springt mit Tab nur zu Textfeldern, solange der Nutzer es nicht umstellt.</summary>
    [Fact]
    public async Task Everything_works_with_the_keyboard_alone()
    {
        var frame = await OpenSnippetsAsync(Browsers.Chromium);
        var keyboard = frame.Page.Keyboard;
        await Field(frame).FocusAsync();
        await keyboard.TypeAsync("Milch");
        await Keys("Tab", "Enter");
        await ShowsAsync(frame, "Milch");

        await Keys("Tab");
        Assert.Equal("Kopieren", await FocusedAsync());
        await Keys("Tab", "Enter", "Tab");
        await keyboard.TypeAsync("Einkauf");
        await Keys("Tab");
        await Rows(frame).First.Locator("bdi").GetByText("Einkauf").WaitForAsync();
        Assert.Equal("Anpinnen", await FocusedAsync());
        await Keys("Enter");
        await Button(frame, "Lösen").WaitForAsync();
        // Der Knopf heißt jetzt anders, der Fokus bleibt auf ihm.
        Assert.Equal("Lösen", await FocusedAsync());
        await Keys("Tab", "Enter");
        Assert.Equal("Abbrechen", await FocusedAsync());
        await Keys("Shift+Tab", "Enter");
        await frame.Locator(".leer").WaitForAsync();
        Assert.Empty(await StoredAsync());

        async Task Keys(params string[] keys)
        {
            foreach (var key in keys)
                await keyboard.PressAsync(key);
        }

        Task<string> FocusedAsync() => frame.EvaluateAsync<string>("document.activeElement.textContent.trim()");
    }

    private static async Task DeleteAsync(ILocator row)
    {
        await Button(row, "Löschen").ClickAsync();
        await Button(row.GetByRole(AriaRole.Group, new() { Name = "Wirklich löschen?" }), "Löschen").ClickAsync();
    }

    [Theory]
    [InlineData("en-GB", "en", "New snippet", "Untitled", "Copy", "just now, 7 days left", "Deleted")]
    [InlineData("de-AT", "de", "Neues Snippet", "Ohne Titel", "Kopieren", "gerade eben, noch 7 Tage", "Gelöscht")]
    // Weder Englisch noch Deutsch.
    [InlineData("fr-FR", "en", "New snippet", "Untitled", "Copy", "just now, 7 days left", "Deleted")]
    public async Task Page_speaks_the_language_of_the_browser(
        string browser, string code, string heading, string title, string copy, string times, string deleted)
    {
        Language = browser;
        var frame = await OpenSnippetsAsync(Browsers.Chromium);
        var page = frame.Page;

        await Assertions.Expect(frame.Locator("html")).ToHaveAttributeAsync("lang", code);
        await frame.GetByLabel(heading).FillAsync("Hallo");
        await frame.Locator("#speichern").ClickAsync();
        var row = Rows(frame).First;
        await Assertions.Expect(row).ToContainTextAsync(times);
        await Assertions.Expect(row.Locator(".kit-copy button")).ToHaveTextAsync(copy);
        await row.Locator(".mehr").ClickAsync();
        await Assertions.Expect(row.GetByPlaceholder(title)).ToBeVisibleAsync();
        await row.Locator(".kit-button.danger").ClickAsync();
        await row.Locator(".kit-button.danger").ClickAsync();
        await HeardAsync(page, deleted);
    }
}
