using System.Text;
using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>QR-Codes auf der Seite des Moduls "generatoren", und was beide Unterseiten gemeinsam haben.</summary>
public sealed class GeneratorenPageTests(Browsers browsers) : GeneratorenTest(browsers)
{
    private static Task ChooseAsync(IFrame frame, string label) => Field(frame, label).CheckAsync();

    /// <summary>So heißt auch die Auswahl darüber.</summary>
    private static ILocator Address(IFrame frame) => frame.GetByRole(AriaRole.Textbox, new() { Name = "Adresse", Exact = true });

    private static Task<string[]> FieldsAsync(IFrame frame) => frame.EvaluateAsync<string[]>(
        "() => [...document.querySelectorAll('label.kit-field')].filter(label => label.checkVisibility()).map(label => label.innerText.trim())");

    /// <summary>Wartet, bis die Vorschau genau diesen Inhalt zeigt.</summary>
    private async Task ShowsAsync(IFrame frame, string content, string? below = null)
    {
        var (svg, _) = await CodeAsync(content);
        await frame.WaitForFunctionAsync("""
            svg => {
                const code = document.querySelector('img.code');
                return code.checkVisibility() && code.complete && code.naturalWidth > 0 && !document.querySelector('.veraltet')
                    && decodeURIComponent(code.src) === `data:image/svg+xml,${svg}`;
            }
            """, svg);
        if (below is not null)
            Assert.Equal(below, await frame.Locator(".inhalt").TextContentAsync());
    }

    private static async Task MissingAsync(IFrame frame, string expected)
    {
        await frame.Locator(".hinweis").GetByText(expected, new() { Exact = true }).WaitForAsync();
        await NoCodeAsync(frame);
    }

    private static async Task NoCodeAsync(IFrame frame)
    {
        Assert.False(await frame.Locator("img.code").IsVisibleAsync());
        Assert.False(await Button(frame, "Als PNG speichern").IsVisibleAsync());
        Assert.False(await Button(frame, "Als SVG speichern").IsVisibleAsync());
    }

    [Theory, InBoth]
    public async Task Each_kind_shows_its_own_fields_and_keeps_what_was_typed(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);

        Assert.Equal("QR-Code", await frame.Locator("h1:visible").TextContentAsync());
        Assert.Equal(["Adresse"], await FieldsAsync(frame));
        await Address(frame).FillAsync("a.de");
        await ChooseAsync(frame, "WLAN");
        Assert.Equal(["Name des WLANs", "Passwort"], await FieldsAsync(frame));
        await ChooseAsync(frame, "Kontakt");
        Assert.Equal(["Name", "Telefon", "E-Mail", "Firma"], await FieldsAsync(frame));
        await ChooseAsync(frame, "Text");
        Assert.Equal(["Text"], await FieldsAsync(frame));
        await frame.Locator("textarea").FillAsync("Hallo");
        await ShowsAsync(frame, "Hallo", "Hallo");

        await ChooseAsync(frame, "Adresse");
        await ShowsAsync(frame, "https://a.de");
        await ChooseAsync(frame, "Text");
        await ShowsAsync(frame, "Hallo");
    }

    /// <summary>
    /// Sonst merkt sich der Browser die Eingaben oder schickt sie zur Rechtschreibprüfung. Ein Feld vom Typ "password" böte er zum
    /// Speichern an, eines vom Typ "email" macht aus "müller.de" selbst "xn--mller-kva.de", und die Autokorrektur auf dem Handy
    /// ändert Namen und Passwörter.
    /// </summary>
    [Fact]
    public async Task Browser_keeps_and_changes_nothing_that_is_typed()
    {
        var frame = await OpenGeneratorsAsync(Browsers.Chromium, QrPath);

        var fields = await frame.EvaluateAsync<string[]>("""
            () => [...document.querySelectorAll('#qr .kit-field > :is(input, textarea)')].map(field =>
                [field.name, field.type, ...['autocomplete', 'spellcheck', 'autocorrect'].map(name => field.getAttribute(name))].join(' '))
            """);

        Assert.Equal(
            ["address text", "network text", "password text", "name text", "phone tel", "email text", "company text", "text textarea"],
            fields.Select(field => field[..^" off false off".Length]));
        Assert.All(fields, field => Assert.EndsWith(" off false off", field));
    }

    [Theory, InBoth]
    public async Task Missing_input_is_named_instead_of_a_code(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);

        await MissingAsync(frame, "Gib eine Adresse ein.");
        await ChooseAsync(frame, "WLAN");
        await MissingAsync(frame, "Gib den Namen des WLANs ein.");
        await Field(frame, "Name des WLANs").FillAsync("Heim");
        await MissingAsync(frame, "Gib das Passwort ein. Hat das WLAN keins, wähle „Keine“.");
        await ChooseAsync(frame, "Kontakt");
        await Field(frame, "Firma").FillAsync("Rechner");
        await MissingAsync(frame, "Gib einen Namen ein.");
        await ChooseAsync(frame, "Text");
        await frame.Locator("textarea").FillAsync("  ");
        await MissingAsync(frame, "Gib einen Text ein.");
        await Task.Delay(500, Ct);
        Assert.Empty(ApiRequests);

        // Ein Code verschwindet sofort, wenn die Eingabe weg ist.
        await frame.Locator("textarea").FillAsync("da");
        await ShowsAsync(frame, "da");
        Assert.False(await frame.Locator(".hinweis").IsVisibleAsync());
        await frame.Locator("textarea").FillAsync("");
        await MissingAsync(frame, "Gib einen Text ein.");
    }

    [Theory, InBoth]
    public async Task Typing_changes_the_code_once_at_the_end(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);

        await frame.EvaluateAsync("""
            async () => {
                const field = document.querySelector('[name=address]');
                for (const character of 'nas.local:8080') {
                    field.value += character;
                    field.dispatchEvent(new Event('input', { bubbles: true }));
                    // Lange genug für eine Anfrage, die nicht wartet. Hängt der Rechner, hängt auch die Pause der Seite.
                    await new Promise(done => setTimeout(done, 20));
                }
            }
            """);

        await ShowsAsync(frame, "https://nas.local:8080", "https://nas.local:8080");
        // Die zweite kommt vom Test selbst.
        Assert.Equal(2, ApiRequests.Count());
        await Address(frame).FillAsync("nas.local:8081");
        await ShowsAsync(frame, "https://nas.local:8081", "https://nas.local:8081");
    }

    [Theory, InBoth]
    public async Task Wifi_never_shows_the_password_below_the_code(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);
        await ChooseAsync(frame, "WLAN");
        await Field(frame, "Name des WLANs").FillAsync("Büro;1");
        await Field(frame, "Passwort").FillAsync("streng;geheim");
        await ShowsAsync(frame, """WIFI:T:WPA;S:Büro\;1;P:streng\;geheim;;""", "WLAN „Büro;1“ mit Passwort");

        await ChooseAsync(frame, "Das WLAN ist versteckt");
        await ShowsAsync(frame, """WIFI:T:WPA;S:Büro\;1;P:streng\;geheim;H:true;;""", "WLAN „Büro;1“ mit Passwort, versteckt");
        Assert.DoesNotContain("geheim", await frame.ContentAsync());

        await ChooseAsync(frame, "Keine");
        Assert.Equal(["Name des WLANs"], await FieldsAsync(frame));
        await ShowsAsync(frame, """WIFI:T:nopass;S:Büro\;1;H:true;;""", "WLAN „Büro;1“ ohne Passwort, versteckt");
        await Field(frame, "Das WLAN ist versteckt").UncheckAsync();
        await ShowsAsync(frame, """WIFI:T:nopass;S:Büro\;1;;""", "WLAN „Büro;1“ ohne Passwort");

        await ChooseAsync(frame, "WPA");
        await ShowsAsync(frame, """WIFI:T:WPA;S:Büro\;1;P:streng\;geheim;;""");
    }

    [Theory, InBoth]
    public async Task Contact_needs_only_a_name(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);
        await ChooseAsync(frame, "Kontakt");

        await Field(frame, "Name").FillAsync(" Ada ");
        await ShowsAsync(frame, "BEGIN:VCARD\r\nVERSION:3.0\r\nN:Ada;;;;\r\nFN:Ada\r\nEND:VCARD\r\n", "Ada");

        await Field(frame, "Telefon").FillAsync("+49 123");
        await Field(frame, "E-Mail").FillAsync("ada@example.com");
        await Field(frame, "Firma").FillAsync("Rechner");
        await ShowsAsync(frame,
            "BEGIN:VCARD\r\nVERSION:3.0\r\nN:Ada;;;;\r\nFN:Ada\r\nTEL:+49 123\r\nEMAIL:ada@example.com\r\nORG:Rechner\r\nEND:VCARD\r\n",
            "Ada, +49 123, ada@example.com, Rechner");
    }

    [Theory, InBoth]
    public async Task Too_much_text_is_explained(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);
        await ChooseAsync(frame, "Text");
        await ListenAsync(frame.Page);

        await frame.Locator("textarea").FillAsync(new string('ä', 5000));
        await frame.GetByText("Das ist zu viel für einen QR-Code. Kürze den Text.").WaitForAsync();
        await NoCodeAsync(frame);
        Assert.False(await Button(frame, "Noch einmal versuchen").IsVisibleAsync());
        // Wer weitertippt, hört es nicht bei jeder Pause noch einmal.
        await frame.Locator("textarea").FillAsync(new string('ä', 4999));
        await EventuallyAsync(() => ApiRequests.Count() == 2, "Es wurde nicht noch einmal gefragt.");
        await Task.Delay(300, Ct);
        Assert.Equal(["Das ist zu viel für einen QR-Code. Kürze den Text."], await HeardAsync(frame.Page));

        await frame.Locator("textarea").FillAsync("kurz");
        await ShowsAsync(frame, "kurz");
        Assert.Equal(0, await frame.Locator(".kit-message").CountAsync());
    }

    [Theory, InBoth]
    public async Task Code_is_white_with_a_name_and_the_note_tells_the_truth(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);
        await Address(frame).FillAsync("a.de");
        await ShowsAsync(frame, "https://a.de");

        await frame.GetByRole(AriaRole.Img, new() { Name = "Vorschau des QR-Codes", Exact = true }).WaitForAsync();
        Assert.Equal("Entsteht auf dem Server, dort wird nichts gespeichert.", await frame.Locator(".kit-note:visible").TextContentAsync());
        // Der Rand gehört dazu, sonst findet ihn auf dunklem Grund keine Kamera. Darum zählt der Bildpunkt und nicht der Stil.
        var corner = await frame.EvaluateAsync<int[]>("""
            () => {
                const canvas = new OffscreenCanvas(40, 40).getContext('2d');
                canvas.drawImage(document.querySelector('img.code'), 0, 0, 40, 40);
                return [...canvas.getImageData(1, 1, 1, 1).data];
            }
            """);
        Assert.Equal([255, 255, 255, 255], corner);
    }

    [Theory, InBoth]
    public async Task Saved_files_are_the_code_that_is_shown(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);
        await Address(frame).FillAsync("a.de");
        await ShowsAsync(frame, "https://a.de");
        var (svg, png) = await CodeAsync("https://a.de");

        Assert.Equal(("qr-code.png", Convert.ToHexString(png)), await SaveAsync(frame, () => Button(frame, "Als PNG speichern").ClickAsync()));
        Assert.Equal(("qr-code.svg", Convert.ToHexString(Encoding.UTF8.GetBytes(svg))),
            await SaveAsync(frame, () => Button(frame, "Als SVG speichern").ClickAsync()));
    }

    /// <summary>Zwischen dem letzten Zeichen und der Antwort steht noch der alte Code da. Gespeichert wird er nie.</summary>
    [Theory, InBoth]
    public async Task Saving_right_after_typing_takes_the_new_code(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);
        await Address(frame).FillAsync("alt.de");
        await ShowsAsync(frame, "https://alt.de");
        // Die nächste Antwort, die auf "mitte", kommt erst nach der auf "neu".
        var gate = new TaskCompletionSource();
        var held = 0;
        await frame.Page.RouteAsync("**/api/generatoren/qr", async route =>
        {
            if (route.Request.PostData!.Contains("mitte"))
            {
                Interlocked.Increment(ref held);
                await gate.Task;
            }
            await route.ContinueAsync();
        });
        await Address(frame).FillAsync("mitte.de");
        await EventuallyAsync(() => Volatile.Read(ref held) == 1, "Es wurde nicht gefragt.");
        Assert.True(await frame.Locator(".veraltet").IsVisibleAsync());

        var (_, saved) = await SaveAsync(frame, () => frame.EvaluateAsync("""
            () => {
                const field = document.querySelector('[name=address]');
                field.value = 'neu.de';
                field.dispatchEvent(new Event('input', { bubbles: true }));
                document.getElementById('svg').click();
            }
            """));
        gate.SetResult();

        Assert.Equal((await CodeAsync("https://neu.de")).Svg, Encoding.UTF8.GetString(Convert.FromHexString(saved)));
        await Task.Delay(300, Ct);
        await ShowsAsync(frame, "https://neu.de", "https://neu.de");
    }

    private async Task<(string Name, string Hex)> SaveAsync(IFrame frame, Func<Task> click)
    {
        var download = await frame.Page.RunAndWaitForDownloadAsync(click);
        var bytes = await File.ReadAllBytesAsync((await download.PathAsync())!, Ct);
        return (download.SuggestedFilename, Convert.ToHexString(bytes));
    }

    [Theory, InBoth]
    public async Task Failed_saving_is_explained(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);
        await Address(frame).FillAsync("a.de");
        await ShowsAsync(frame, "https://a.de");
        await frame.Page.EvaluateAsync("() => { URL.createObjectURL = () => { throw new Error('nein'); }; }");

        await Button(frame, "Als PNG speichern").ClickAsync();

        await frame.GetByText("Das Speichern hat nicht geklappt. Lade die Seite neu und versuch es noch einmal.").WaitForAsync();
        // Der Code bleibt, und die Meldung gehört zu ihm.
        Assert.True(await frame.Locator("img.code").IsVisibleAsync());
        await Address(frame).FillAsync("b.de");
        await ShowsAsync(frame, "https://b.de");
        Assert.Equal(0, await frame.Locator(".kit-message").CountAsync());
    }

    [Theory, InBoth]
    public async Task Saving_again_clears_the_message_and_a_second_failure_is_heard_too(string browser)
    {
        const string message = "Das Speichern hat nicht geklappt. Lade die Seite neu und versuch es noch einmal.";
        var frame = await OpenGeneratorsAsync(browser, QrPath);
        await Address(frame).FillAsync("a.de");
        await ShowsAsync(frame, "https://a.de");
        await ListenAsync(frame.Page);
        await frame.Page.EvaluateAsync("""
            () => { const real = URL.createObjectURL; window.heal = () => { URL.createObjectURL = real; }; URL.createObjectURL = () => { throw new Error('nein'); }; }
            """);

        await Button(frame, "Als PNG speichern").ClickAsync();
        await frame.GetByText(message).WaitForAsync();
        await Button(frame, "Als PNG speichern").ClickAsync();
        await frame.Page.WaitForFunctionAsync("text => heard.filter(heard => heard === text).length === 2", message);

        await frame.Page.EvaluateAsync("heal()");
        await SaveAsync(frame, () => Button(frame, "Als PNG speichern").ClickAsync());
        Assert.Equal(0, await frame.Locator(".kit-message").CountAsync());
    }

    /// <summary>Ein Fehler nimmt die Knöpfe weg, auch wenn gerade einer den Fokus hat. Die Tastatur finge sonst ganz oben an.</summary>
    [Theory]
    [InlineData(Browsers.Chromium, 400, "text")]
    [InlineData(Browsers.WebKit, 400, "text")]
    [InlineData(Browsers.Chromium, 503, "Noch einmal versuchen")]
    [InlineData(Browsers.WebKit, 503, "Noch einmal versuchen")]
    public async Task Focus_stays_when_the_buttons_disappear(string browser, int status, string expected)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);
        await ChooseAsync(frame, "Text");
        await frame.Locator("textarea").FillAsync("kurz");
        await ShowsAsync(frame, "kurz");
        var gate = new TaskCompletionSource();
        await frame.Page.RouteAsync("**/api/generatoren/qr", async route =>
        {
            await gate.Task;
            await route.FulfillAsync(new()
            {
                Status = status, ContentType = "application/problem+json", Body = $$"""{"status":{{status}},"detail":"Geht nicht."}""",
            });
        });

        await frame.Locator("textarea").FillAsync("lang");
        await Button(frame, "Als PNG speichern").FocusAsync();
        await frame.Page.Keyboard.PressAsync("Enter");
        gate.SetResult();
        await frame.GetByText("Geht nicht.").WaitForAsync();

        await NoCodeAsync(frame);
        Assert.Equal(expected, await frame.EvaluateAsync<string>("document.activeElement.name || document.activeElement.textContent.trim()"));
    }

    /// <summary>Andersherum bleibt der Fokus, wo er ist: Der neue Code nimmt die Knöpfe nicht weg.</summary>
    [Theory, InBoth]
    public async Task Focus_stays_on_the_button_when_the_new_code_arrives(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);
        await Address(frame).FillAsync("a.de");
        await ShowsAsync(frame, "https://a.de");

        await Address(frame).FillAsync("b.de");
        await Button(frame, "Als SVG speichern").FocusAsync();
        await ShowsAsync(frame, "https://b.de");

        Assert.Equal("Als SVG speichern", await frame.EvaluateAsync<string>("document.activeElement.textContent"));
    }

    [Theory, InBoth]
    public async Task Typing_while_saving_waits_saves_the_last_input(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);
        await Address(frame).FillAsync("alt.de");
        await ShowsAsync(frame, "https://alt.de");
        var gate = new TaskCompletionSource();
        var held = 0;
        await frame.Page.RouteAsync("**/api/generatoren/qr", async route =>
        {
            if (route.Request.PostData!.Contains("mitte"))
            {
                Interlocked.Increment(ref held);
                await gate.Task;
            }
            await route.ContinueAsync();
        });

        await Address(frame).FillAsync("mitte.de");
        var (_, saved) = await SaveAsync(frame, async () =>
        {
            await Button(frame, "Als SVG speichern").ClickAsync();
            await EventuallyAsync(() => Volatile.Read(ref held) == 1, "Es wurde nicht gefragt.");
            await Address(frame).FillAsync("neu.de");
        });
        gate.SetResult();

        Assert.Equal((await CodeAsync("https://neu.de")).Svg, Encoding.UTF8.GetString(Convert.FromHexString(saved)));
    }

    /// <summary>Sonst käme der Code mit dem WLAN-Passwort noch in die Seite, die niemand mehr sieht.</summary>
    [Theory, InBoth]
    public async Task Answer_after_leaving_is_dropped(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);
        var gate = new TaskCompletionSource();
        var held = 0;
        await frame.Page.RouteAsync("**/api/generatoren/qr", async route =>
        {
            Interlocked.Increment(ref held);
            await gate.Task;
            await route.ContinueAsync();
        });
        await ChooseAsync(frame, "WLAN");
        await Field(frame, "Name des WLANs").FillAsync("Heim");
        await Field(frame, "Passwort").FillAsync("wortgeheim");
        await EventuallyAsync(() => Volatile.Read(ref held) == 1, "Es wurde nicht gefragt.");

        await Button(frame, "Passwort").ClickAsync();
        await frame.Locator("#passwort").WaitForAsync();
        gate.SetResult();
        await Task.Delay(1000, Ct);

        Assert.Equal((null, ""), (await frame.Locator("img.code").GetAttributeAsync("src"), await frame.Locator(".inhalt").TextContentAsync()));
    }

    [Theory, InBoth]
    public async Task Failed_answer_can_be_tried_again(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);
        await frame.Page.RouteAsync("**/api/generatoren/qr", route => route.FulfillAsync(new()
        {
            Status = 503, ContentType = "application/problem+json", Body = """{"status":503,"detail":"Gerade nicht."}""",
        }));
        await Address(frame).FillAsync("a.de");
        await frame.GetByText("Gerade nicht.").WaitForAsync();
        await NoCodeAsync(frame);

        // Scheitert es wieder, bleibt die Tastatur auf dem Knopf.
        await Button(frame, "Noch einmal versuchen").FocusAsync();
        await frame.Page.Keyboard.PressAsync("Enter");
        await frame.WaitForFunctionAsync("() => document.activeElement.textContent === 'Noch einmal versuchen'");

        await frame.Page.UnrouteAllAsync();
        await frame.Page.Keyboard.PressAsync("Enter");
        await ShowsAsync(frame, "https://a.de");
        Assert.Equal("Als PNG speichern", await frame.EvaluateAsync<string>("document.activeElement.textContent"));
    }

    [Theory, InBoth]
    public async Task Leaving_forgets_what_was_typed_and_nothing_is_kept(string browser)
    {
        var frame = await OpenGeneratorsAsync(browser, QrPath);
        var page = frame.Page;
        await ChooseAsync(frame, "WLAN");
        await Field(frame, "Name des WLANs").FillAsync("netzgeheim");
        await Field(frame, "Passwort").FillAsync("wortgeheim");
        await ShowsAsync(frame, "WIFI:T:WPA;S:netzgeheim;P:wortgeheim;;");
        Assert.DoesNotContain("geheim", await KeptAsync(frame));
        Assert.DoesNotContain(Requests, request => request.Contains("geheim"));

        // Auf die andere Unterseite und zurück
        await Button(frame, "Passwort").ClickAsync();
        await frame.Locator("#passwort").WaitForAsync();
        await page.GoBackAsync();
        await MissingAsync(frame, "Gib eine Adresse ein.");
        await ChooseAsync(frame, "WLAN");
        Assert.Equal(("", ""), (await Field(frame, "Name des WLANs").InputValueAsync(), await Field(frame, "Passwort").InputValueAsync()));

        // Zu einem anderen Modul und zurück
        await Field(frame, "Name des WLANs").FillAsync("netzgeheim");
        await SwitchAsync(page, "Probe");
        await page.GoBackAsync();
        frame = await GeneratorsAsync(page);
        await MissingAsync(frame, "Gib eine Adresse ein.");
        await ChooseAsync(frame, "WLAN");
        Assert.Equal("", await Field(frame, "Name des WLANs").InputValueAsync());
        Assert.DoesNotContain("geheim", await KeptAsync(frame));
    }

    [Theory, InBoth]
    public async Task Old_and_unknown_addresses_lead_to_the_right_page(string browser)
    {
        var page = await OpenAsync(browser, "/generatoren/passwort");
        var frame = await GeneratorsAsync(page);
        Assert.Equal($"{Origin}{PasswordPath}", page.Url);
        Assert.Equal("Passwort", await frame.Locator("h1:visible").TextContentAsync());
        Assert.Equal("Passwort", await frame.Locator("[aria-current]").TextContentAsync());

        await Button(frame, "QR-Code").ClickAsync();
        await page.WaitForURLAsync($"{Origin}{QrPath}/");
        await frame.Locator("#qr").WaitForAsync();
        Assert.False(await frame.Locator("#passwort").IsVisibleAsync());

        await page.GotoAsync("/generatoren?x=1");
        frame = await GeneratorsAsync(page);
        Assert.Equal("QR-Code", await frame.Locator("h1:visible").TextContentAsync());

        await page.GotoAsync("/m/generatoren/gibtsnicht");
        frame = await GeneratorsAsync(page);
        await page.WaitForURLAsync($"{Origin}{QrPath}/");
        Assert.Equal("QR-Code", await frame.Locator("[aria-current]").TextContentAsync());
    }

    /// <summary>Safari springt mit Tab nur zu Textfeldern, solange der Nutzer es nicht umstellt.</summary>
    [Fact]
    public async Task Everything_works_with_the_keyboard_alone()
    {
        var frame = await OpenGeneratorsAsync(Browsers.Chromium, QrPath);
        var keyboard = frame.Page.Keyboard;
        await Button(frame, "QR-Code").FocusAsync();
        foreach (var key in (string[])["Tab", "Tab", "ArrowDown", "Tab"])
            await keyboard.PressAsync(key);
        await keyboard.TypeAsync("Gast");
        await keyboard.PressAsync("Tab");
        await keyboard.TypeAsync("geheim");
        // Enter schickt kein Formular ab.
        await keyboard.PressAsync("Enter");
        await ShowsAsync(frame, "WIFI:T:WPA;S:Gast;P:geheim;;", "WLAN „Gast“ mit Passwort");
        foreach (var key in (string[])["Tab", "Tab", "Tab"])
            await keyboard.PressAsync(key);
        Assert.Equal("Als SVG speichern", await frame.EvaluateAsync<string>("document.activeElement.textContent"));
        var (name, _) = await SaveAsync(frame, () => keyboard.PressAsync("Enter"));
        Assert.Equal("qr-code.svg", name);
    }

    [Theory]
    [InlineData(Browsers.Chromium, "de-DE")]
    [InlineData(Browsers.WebKit, "en-US")]
    public async Task Everything_fits_at_390(string browser, string language)
    {
        Language = language;
        var frame = await OpenGeneratorsAsync(browser, QrPath, 390);
        await frame.Locator("[name=kind][value=text]").CheckAsync();
        await frame.Locator("textarea").FillAsync(new string('x', 1500));
        await ShowsAsync(frame, new string('x', 1500));
        await FitsAsync();
        await frame.Locator("[name=kind][value=wifi]").CheckAsync();
        await FitsAsync();

        await frame.Page.GotoAsync(PasswordPath);
        frame = await GeneratorsAsync(frame.Page);
        await frame.Locator("[name=length]").FillAsync("128");
        await FitsAsync();
        await frame.Locator("[name=art][value=passphrase]").CheckAsync();
        await FitsAsync();

        // Der Text unter dem Code versteckt, was nicht passt. Zu breit wäre er also nur für sich.
        async Task FitsAsync() => Assert.True(await frame.EvaluateAsync<bool>("""
            () => [document.documentElement, document.querySelector('.inhalt')].every(element => element.scrollWidth <= element.clientWidth)
            """));
    }
}
