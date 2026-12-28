using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>
/// Die Unterseite "Verpixeln", mit echter Maus und Tastatur. Was unkenntlich gemacht wurde, darf nirgends übrig bleiben: nicht in der Datei,
/// nicht in ihrem Namen, nicht im Entwurf und nicht auf der Seite, wenn der Nutzer sie verlassen hat.
/// </summary>
public sealed class BilderVerpixelnTests(Browsers browsers) : BilderTest(browsers)
{
    private const string Add = "Stelle hinzufügen";
    private const string Download = "Herunterladen";
    private const string Preview = "convert?to=jpeg&stripMetadata=true&width=1600&height=1600&fit=inside";
    private const string OnlyFirst = "Hier geht nur ein Bild auf einmal, gezeigt wird das erste.";

    /// <summary>Ein echtes Bild, 1000 × 500, im Browser gemalt: links rot, rechts blau.</summary>
    private static async Task<byte[]> PictureAsync(IFrame frame, string type = "image/png") => Convert.FromBase64String(await frame.EvaluateAsync<string>("""
        async type => {
            const canvas = new OffscreenCanvas(1000, 500);
            const context = canvas.getContext('2d');
            context.fillStyle = '#F00';
            context.fillRect(0, 0, 500, 500);
            context.fillStyle = '#00F';
            context.fillRect(500, 0, 500, 500);
            const bytes = new Uint8Array(await (await canvas.convertToBlob({ type })).arrayBuffer());
            return btoa(String.fromCharCode(...bytes));
        }
        """, type));

    private async Task<IFrame> OpenWithPictureAsync(string browser, string name = "foto.HEIC", params Answer[] next)
        => await WithPictureAsync(await OpenPicturesAsync(browser, RedactPath), name, next);

    private async Task<IFrame> WithPictureAsync(IFrame frame, string name = "foto.HEIC", params Answer[] next)
    {
        await AnswerAsync([new(Body: await PictureAsync(frame)), .. next]);
        await PickAsync(frame, name);
        await PreviewAsync(frame);
        return frame;
    }

    private static Task PreviewAsync(IFrame frame) => frame.Locator("canvas").WaitForAsync();

    private static ILocator Rects(IFrame frame) => frame.Locator("svg rect[tabindex]");

    private static Task<string[]> AreasAsync(IFrame frame) => frame.EvaluateAsync<string[]>("""
        () => [...document.querySelectorAll('svg rect[tabindex]')].map(rect => ['x', 'y', 'width', 'height'].map(name => rect.getAttribute(name)).join('-'))
        """);

    private static Task AreasAreAsync(IFrame frame, params string[] expected) => EventuallyEqualAsync(expected, () => AreasAsync(frame));

    /// <summary>Welche Stelle gewählt ist, ab 1. 0 ohne eine.</summary>
    private static Task<int> ChosenAsync(IFrame frame) => frame.EvaluateAsync<int>("""
        () => [...document.querySelectorAll('svg rect[tabindex]')].findIndex(rect => rect.classList.contains('gewaehlt')) + 1
        """);

    /// <summary>Zieht mit der Maus. Die Punkte sind Prozent von Breite und Höhe des Bildes.</summary>
    private static async Task DragAsync(IFrame frame, double fromX, double fromY, double toX, double toY, bool release = true)
    {
        await frame.Locator("svg").ScrollIntoViewIfNeededAsync();
        var box = (await frame.Locator("canvas").BoundingBoxAsync())!;
        var mouse = frame.Page.Mouse;
        await mouse.MoveAsync((float)(box.X + box.Width * fromX / 100), (float)(box.Y + box.Height * fromY / 100));
        await mouse.DownAsync();
        await mouse.MoveAsync((float)(box.X + box.Width * toX / 100), (float)(box.Y + box.Height * toY / 100), new() { Steps = 4 });
        if (release)
            await mouse.UpAsync();
    }

    /// <summary>Die Lage in ganzen Prozent, denn die Maus trifft nur ganze Pixel.</summary>
    private static async Task PlacesAreAsync(IFrame frame, params string[] expected)
        => await EventuallyEqualAsync(expected, async () => [.. (await AreasAsync(frame)).Select(area => string.Join(' ', area.Split('-').Select(part => Math.Round(int.Parse(part) / 1000d))))]);

    /// <summary>Welche Farbe der Punkt hat, in Prozent von Breite und Höhe.</summary>
    private static Task<int[]> ColorAsync(IFrame frame, byte[] picture, int x, int y) => frame.EvaluateAsync<int[]>("""
        async ([text, x, y]) => {
            const picture = await createImageBitmap(new Blob([Uint8Array.from(atob(text), letter => letter.charCodeAt(0))]));
            const context = new OffscreenCanvas(picture.width, picture.height).getContext('2d');
            context.drawImage(picture, 0, 0);
            return [...context.getImageData(picture.width * x / 100, picture.height * y / 100, 1, 1).data];
        }
        """, new object[] { Convert.ToBase64String(picture), x, y });

    [Theory, InBoth]
    public async Task Preview_is_small_and_without_metadata(string browser)
    {
        var frame = await OpenPicturesAsync(browser, RedactPath);
        Assert.False(await frame.Locator(".bild").IsVisibleAsync());
        await AnswerAsync(new Answer(Body: await PictureAsync(frame)));

        await PickAsync(frame, "foto.HEIC");
        await PreviewAsync(frame);

        Assert.Equal([Preview], Asked);
        Assert.Equal("foto.HEIC4,1 MB", await frame.Locator("#redact .kopf").TextContentAsync());
        // Die Zahlen gelten für das ganze Bild, egal wie groß es gerade zu sehen ist.
        Assert.Equal("0 0 100000 100000", await frame.Locator("svg").GetAttributeAsync("viewBox"));
        Assert.Equal("none", await frame.Locator("svg").GetAttributeAsync("preserveAspectRatio"));
        Assert.Equal((int[])[1000, 500], await frame.EvaluateAsync<int[]>("() => { const { width, height } = document.querySelector('canvas'); return [width, height]; }"));
    }

    /// <summary>Der Server rechnet die Vorschau, deshalb sieht sie auch ein Browser, der HEIC nicht kennt.</summary>
    [Theory, InBoth]
    public async Task Heic_has_a_preview_in_every_browser(string browser)
    {
        var frame = await OpenPicturesAsync(browser, RedactPath);

        await PickAsync(frame, ("gedreht.heic", Photo("gedreht.heic")));

        await PreviewAsync(frame);
        Assert.True(await frame.EvaluateAsync<bool>("() => { const canvas = document.querySelector('canvas'); return canvas.getContext('2d').getImageData(1, 1, 1, 1).data[3] === 255; }"));
    }

    [Theory, InBoth]
    public async Task New_area_is_in_the_middle_and_gets_the_focus(string browser)
    {
        var frame = await OpenWithPictureAsync(browser);

        await Button(frame, Add).ClickAsync();

        await AreasAreAsync(frame, "40000-40000-20000-20000");
        Assert.Equal("Stelle 1, 40 % von links, 40 % von oben, 20 % breit, 20 % hoch", await frame.EvaluateAsync<string>("document.activeElement.getAttribute('aria-label')"));
    }

    [Theory, InBoth]
    public async Task Arrows_move_and_with_shift_resize(string browser)
    {
        var frame = await OpenWithPictureAsync(browser);
        await ListenAsync(frame.Page);
        foreach (var (key, expected) in ((string, string)[])
        [
            ("ArrowLeft", "39000-40000-20000-20000"), ("ArrowRight", "41000-40000-20000-20000"),
            ("ArrowUp", "40000-39000-20000-20000"), ("ArrowDown", "40000-41000-20000-20000"),
            ("Shift+ArrowLeft", "40000-40000-19000-20000"), ("Shift+ArrowRight", "40000-40000-21000-20000"),
            ("Shift+ArrowUp", "40000-40000-20000-19000"), ("Shift+ArrowDown", "40000-40000-20000-21000"),
            ("a", "40000-40000-20000-20000"),
        ])
        {
            await Button(frame, Add).ClickAsync();
            var top = await frame.EvaluateAsync<int>("scrollY");
            await frame.Page.Keyboard.PressAsync(key);
            await AreasAreAsync(frame, expected);
            // Die Pfeile rollen die Seite nicht mit.
            Assert.Equal(top, await frame.EvaluateAsync<int>("scrollY"));
            await frame.Page.Keyboard.PressAsync("Delete");
            await AreasAreAsync(frame);
        }
        var heard = await HeardAsync(frame.Page);
        Assert.Contains("39 % von links, 40 % von oben", heard);
        Assert.Contains("20 % breit, 21 % hoch", heard);
    }

    /// <summary>Gestellt, denn der Browser blättert damit womöglich wirklich zurück.</summary>
    [Theory, InBoth]
    public async Task Keys_for_the_browser_stay_with_it(string browser)
    {
        var frame = await OpenWithPictureAsync(browser);
        await Button(frame, Add).ClickAsync();
        foreach (var modifier in (string[])["ctrlKey", "altKey", "metaKey"])
        {
            Assert.True(await Rects(frame).EvaluateAsync<bool>("""
                (rect, modifier) => ['ArrowLeft', 'Backspace'].every(key =>
                    rect.dispatchEvent(new KeyboardEvent('keydown', { key, [modifier]: true, bubbles: true, cancelable: true })))
                """, modifier));
            Assert.Equal(["40000-40000-20000-20000"], await AreasAsync(frame));
        }
    }

    [Theory, InBoth]
    public async Task Keys_never_leave_the_picture(string browser)
    {
        var frame = await OpenWithPictureAsync(browser);
        foreach (var (key, shift, expected) in ((string, bool, string)[])
        [
            ("ArrowLeft", false, "0-40000-20000-20000"), ("ArrowRight", false, "80000-40000-20000-20000"),
            ("ArrowUp", false, "40000-0-20000-20000"), ("ArrowDown", false, "40000-80000-20000-20000"),
            ("ArrowLeft", true, "40000-40000-500-20000"), ("ArrowRight", true, "40000-40000-60000-20000"),
            ("ArrowUp", true, "40000-40000-20000-500"), ("ArrowDown", true, "40000-40000-20000-60000"),
        ])
        {
            await Button(frame, Add).ClickAsync();
            // Siebzigmal über den Browser dauerte je Taste Sekunden.
            await frame.EvaluateAsync("""
                ([key, shiftKey]) => {
                    for (let i = 0; i < 70; i++)
                        document.activeElement.dispatchEvent(new KeyboardEvent('keydown', { key, shiftKey, bubbles: true, cancelable: true }));
                }
                """, new object[] { key, shift });
            await AreasAreAsync(frame, expected);
            await frame.Page.Keyboard.PressAsync("Backspace");
        }
    }

    [Theory, InBoth]
    public async Task Drawn_areas_are_taken_over(string browser)
    {
        var frame = await OpenWithPictureAsync(browser);

        await DragAsync(frame, 10, 20, 40, 30);
        await DragAsync(frame, 60, 60, 50, 50);
        await PlacesAreAsync(frame, "10 20 30 10", "50 50 10 10");
        Assert.Equal(2, await ChosenAsync(frame));

        // Verschieben
        await DragAsync(frame, 25, 25, 35, 45);
        await PlacesAreAsync(frame, "20 40 30 10", "50 50 10 10");
        // Die zuletzt angefasste ist gewählt.
        Assert.Equal(1, await ChosenAsync(frame));
        Assert.True(await HasAsync(frame, "Stelle 1 löschen"));

        // An der Ecke größer ziehen
        await DragAsync(frame, 20, 40, 10, 10);
        await PlacesAreAsync(frame, "10 10 40 40", "50 50 10 10");

        // Nur getippt: auf eine Stelle wählt sie, daneben ändert nichts.
        await DragAsync(frame, 55, 55, 55, 55);
        await EventuallyAsync(() => ChosenAsync(frame).GetAwaiter().GetResult() == 2, "Die Stelle ist nicht gewählt.");
        await DragAsync(frame, 90, 90, 90, 90);
        await PlacesAreAsync(frame, "10 10 40 40", "50 50 10 10");
    }

    /// <summary>Etwa der Handballen. Kommt er zuerst auf, während der erste Finger woanders liegt, zieht er nichts auf.</summary>
    [Theory, InBoth]
    public async Task Second_finger_draws_nothing(string browser)
    {
        var frame = await OpenWithPictureAsync(browser);

        Assert.Equal(1, await DrawAsync(primary: true));
        Assert.Equal(1, await DrawAsync(primary: false));

        // Gestellt, denn zwei Finger kann Playwright nicht.
        Task<int> DrawAsync(bool primary) => frame.Locator("svg:has(.gezogen)").EvaluateAsync<int>("""
            (svg, isPrimary) => {
                svg.setPointerCapture = () => { };
                const { left, top, width, height } = svg.getBoundingClientRect();
                const send = (type, part) => svg.dispatchEvent(new PointerEvent(type, {
                    pointerId: isPrimary ? 7 : 8, isPrimary, pointerType: 'touch', button: 0, buttons: 1, bubbles: true, cancelable: true,
                    clientX: left + width * part, clientY: top + height * part,
                }));
                const start = isPrimary ? 0.1 : 0.6;
                send('pointerdown', start);
                send('pointermove', start + 0.2);
                send('pointerup', start + 0.2);
                return svg.querySelectorAll('rect[tabindex]').length;
            }
            """, primary);
    }

    [Theory, InBoth]
    public async Task Drawn_areas_stay_inside(string browser)
    {
        var frame = await OpenWithPictureAsync(browser);

        // Über alle Ränder hinaus
        await DragAsync(frame, 90, 90, 130, 130);
        await PlacesAreAsync(frame, "90 90 10 10");
        await DragAsync(frame, 95, 95, 20, -40);
        await PlacesAreAsync(frame, "15 0 10 10");
        Assert.All(await AreasAsync(frame), area =>
        {
            var parts = area.Split('-').Select(int.Parse).ToArray();
            Assert.InRange(parts[0] + parts[2], 500, 100_000);
            Assert.InRange(parts[1] + parts[3], 500, 100_000);
        });
    }

    /// <summary>Die Adresse muss in jedem Fall gelten, auch bei Werten, die beim Ziehen so nicht vorkommen.</summary>
    [Theory, InBoth]
    public async Task Areas_are_never_too_small_and_never_outside(string browser)
    {
        var frame = await OpenPicturesAsync(browser, RedactPath);

        var results = await frame.EvaluateAsync<string[]>("""
            async () => {
                const { changeAt, clamped } = await import('./geometrie.js');
                const draw = (from, to) => changeAt([], -1, from, [100, 100]).change(to).join('-');
                return [
                    clamped([-500, -500, 100, 100]).join('-'), clamped([99900, 99900, 5000, 5000]).join('-'), clamped([10, 10, 200000, 200000]).join('-'),
                    draw([50000.4, 50000.4], [50001.2, 50000.9]), draw([99999, 99999], [100000, 100000]), draw([1, 1], [0, 0]), draw([-50, 100500], [150000, 99990]),
                ];
            }
            """);

        Assert.Equal(
            [
                "0-0-500-500", "95000-95000-5000-5000", "0-0-100000-100000",
                "50000-50000-500-500", "99500-99500-500-500", "0-0-500-500", "0-99500-100000-500",
            ], results);
    }

    /// <summary>Welche Stelle ein Zeiger trifft: 0 ist die erste, -1 heißt, dass er eine neue aufzieht.</summary>
    [Theory, InBoth]
    public async Task Chosen_area_wins_and_corners_can_be_grabbed_from_outside(string browser)
    {
        var frame = await OpenPicturesAsync(browser, RedactPath);

        var hits = await frame.EvaluateAsync<int[]>("""
            async () => {
                const { changeAt } = await import('./geometrie.js');
                const both = [[10000, 10000, 40000, 40000], [20000, 20000, 40000, 40000]];
                const hit = (chosen, x, y) => changeAt(both, chosen, [x, y], [100, 100]).index;
                return [hit(-1, 35000, 35000), hit(0, 35000, 35000), hit(0, 9000, 9000), hit(-1, 9000, 9000), hit(0, 5000, 5000)];
            }
            """);

        // Übereinander die oberste, außer eine ist gewählt. An eine Ecke der gewählten kommt man auch knapp daneben.
        Assert.Equal((int[])[1, 0, 0, -1, -1], hits);
    }

    [Theory, InBoth]
    public async Task Deleting_moves_the_focus_to_the_next_area(string browser)
    {
        var frame = await OpenWithPictureAsync(browser);
        foreach (var x in (int[])[0, 20, 40])
            await DragAsync(frame, x + 1, 1, x + 11, 21);
        await ListenAsync(frame.Page);
        await Rects(frame).Nth(1).FocusAsync();

        await frame.Page.Keyboard.PressAsync("Delete");

        await PlacesAreAsync(frame, "1 1 10 20", "41 1 10 20");
        Assert.Equal(2, await ChosenAsync(frame));
        Assert.True(await Rects(frame).Nth(1).EvaluateAsync<bool>("rect => document.activeElement === rect"));
        await frame.Page.Keyboard.PressAsync("Backspace");
        await PlacesAreAsync(frame, "1 1 10 20");
        Assert.Equal(1, await ChosenAsync(frame));
        await frame.Page.Keyboard.PressAsync("Delete");
        await PlacesAreAsync(frame);
        // Die Rechtecke sind ja weg.
        Assert.Equal(Add, await FocusedAsync(frame));
        await EventuallyEqualAsync(["Stelle 2 gelöscht, 2 übrig", "Stelle 2 gelöscht, 1 übrig", "Stelle 1 gelöscht, 0 übrig"], () => HeardAsync(frame.Page));
    }

    /// <summary>Am Handy gibt es keine Entf-Taste.</summary>
    [Theory, InBoth]
    public async Task Chosen_area_can_be_deleted_with_a_button(string browser)
    {
        var frame = await OpenWithPictureAsync(browser);
        await DragAsync(frame, 1, 1, 11, 21);
        await DragAsync(frame, 21, 1, 31, 21);
        await Rects(frame).First.FocusAsync();

        await Button(frame, "Stelle 1 löschen").ClickAsync();

        await PlacesAreAsync(frame, "21 1 10 20");
    }

    [Theory, InBoth]
    public async Task Without_an_area_there_is_no_download(string browser)
    {
        var frame = await OpenWithPictureAsync(browser);
        Assert.True(await Button(frame, Download).IsDisabledAsync());

        await Button(frame, Add).ClickAsync();

        Assert.False(await Button(frame, Download).IsDisabledAsync());
    }

    [Theory, InBoth]
    public async Task Black_is_the_default_and_the_page_explains_why(string browser)
    {
        var frame = await OpenWithPictureAsync(browser);

        Assert.Equal(["Schwärzen", "Verpixeln"], await frame.Locator("#redact .kit-choice label").AllTextContentsAsync());
        Assert.True(await frame.GetByLabel("Schwärzen").IsCheckedAsync());
        await frame.GetByText("Text und Nummern lieber schwärzen, verpixelt lassen sie sich manchmal erraten.").WaitForAsync();
        await frame.GetByText("In der Vorschau scheint das Bild noch durch, in der fertigen Datei nicht.").WaitForAsync();
    }

    [Theory]
    [InlineData(Browsers.Chromium, false, "foto.HEIC", "jpeg", "black", "foto-geschwaerzt.jpg")]
    [InlineData(Browsers.WebKit, false, "foto.HEIC", "jpeg", "black", "foto-geschwaerzt.jpg")]
    [InlineData(Browsers.Chromium, true, "foto.HEIC", "jpeg", "pixelate", "foto-verpixelt.jpg")]
    [InlineData(Browsers.WebKit, true, "foto.HEIC", "jpeg", "pixelate", "foto-verpixelt.jpg")]
    [InlineData(Browsers.Chromium, false, "a.b.PNG", "png", "black", "a.b-geschwaerzt.png")]
    [InlineData(Browsers.WebKit, false, "a.b.PNG", "png", "black", "a.b-geschwaerzt.png")]
    public async Task Original_is_covered_and_saved(string browser, bool pixelate, string name, string format, string mode, string expected)
    {
        var frame = await OpenPicturesAsync(browser, RedactPath);
        var picture = await PictureAsync(frame);
        await AnswerAsync(new(Body: picture), new(Body: picture));
        await PickAsync(frame, (name, format == "png" ? picture : new byte[4_100_000]));
        await PreviewAsync(frame);
        await DragAsync(frame, 10, 20, 40, 30);
        await DragAsync(frame, 50, 50, 60, 60);
        var areas = await AreasAsync(frame);
        if (pixelate)
            await frame.GetByLabel("Verpixeln").CheckAsync();
        await ListenAsync(frame.Page);

        var (saved, _) = await SaveAsync(frame, () => Button(frame, Download).ClickAsync());

        Assert.Equal($"redact?to={format}&mode={mode}&areas={string.Join('_', areas)}", Asked[^1]);
        Assert.Equal(expected, saved);
        await EventuallyEqualAsync(["Heruntergeladen"], () => HeardAsync(frame.Page));
        // Vielleicht fehlt noch eine Stelle.
        Assert.Equal(areas, await AreasAsync(frame));
    }

    /// <summary>
    /// Der ganze Weg mit dem echten Modul: Die Stelle, die auf der Seite markiert ist, ist in der Datei schwarz, der Rest nicht. Nichts vom
    /// Bild und von den Stellen bleibt im Browser oder steht in einer anderen Anfrage.
    /// </summary>
    [Theory, InBoth]
    public async Task Marked_area_is_black_in_the_file_and_nothing_is_kept(string browser)
    {
        var frame = await OpenPicturesAsync(browser, RedactPath);
        await PickAsync(frame, ("geheim.png", await PictureAsync(frame)));
        await PreviewAsync(frame);
        await DragAsync(frame, 10, 20, 40, 60);

        var (name, bytes) = await SaveAsync(frame, () => Button(frame, Download).ClickAsync());

        Assert.Equal("geheim-geschwaerzt.png", name);
        foreach (var (x, y) in ((int, int)[])[(11, 22), (25, 40), (39, 58)])
            Assert.Equal((int[])[0, 0, 0, 255], await ColorAsync(frame, bytes, x, y));
        Assert.Equal((int[])[255, 0, 0, 255], await ColorAsync(frame, bytes, 5, 40));
        Assert.Equal((int[])[0, 0, 255, 255], await ColorAsync(frame, bytes, 80, 40));
        var kept = await KeptAsync(frame);
        Assert.DoesNotContain("geheim", kept);
        Assert.EndsWith("Entwurf: ", kept.Replace("null", ""));
        Assert.DoesNotContain(Requests, request => request.Contains("geheim"));
        Assert.Equal(["convert", "redact"], Requests.Where(r => r.StartsWith("POST /api/bilder/", StringComparison.Ordinal)).Select(r => r.Split('/')[3].Split('?')[0]));
    }

    [Theory]
    [InlineData(Browsers.Chromium, 400, "Das Bild braucht zu viel Speicher.", "Das Bild braucht zu viel Speicher.")]
    [InlineData(Browsers.WebKit, 400, "Das Bild braucht zu viel Speicher.", "Das Bild braucht zu viel Speicher.")]
    [InlineData(Browsers.Chromium, 0, null, "Die Toolbox ist gerade nicht erreichbar. „Herunterladen“ versucht es noch einmal.")]
    [InlineData(Browsers.WebKit, 0, null, "Die Toolbox ist gerade nicht erreichbar. „Herunterladen“ versucht es noch einmal.")]
    public async Task Failed_download_keeps_picture_and_areas(string browser, int status, string? detail, string expected)
    {
        var frame = await OpenWithPictureAsync(browser, next: new Answer(status, detail));
        var saved = Downloads(frame.Page);
        await Button(frame, Add).ClickAsync();

        await Button(frame, Download).ClickAsync();

        await ErrorIsAsync(frame, expected);
        await StillThereAsync(frame);
        Assert.Empty(saved);
    }

    [Theory, InBoth]
    public async Task Ended_session_keeps_picture_and_areas(string browser)
    {
        var frame = await OpenPicturesAsync(browser, RedactPath);
        await PickAsync(frame, ("a.png", await PictureAsync(frame)));
        await PreviewAsync(frame);
        await Button(frame, Add).ClickAsync();
        await EndSessionButStayAsync(frame);

        await Button(frame, Download).ClickAsync();

        await ErrorIsAsync(frame, "Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und klicke dann hier wieder auf „Herunterladen“.");
        await StillThereAsync(frame);
        await SignInAsync("anna");
        Assert.Equal("a-geschwaerzt.png", (await SaveAsync(frame, () => Button(frame, Download).ClickAsync())).Name);
    }

    private static async Task StillThereAsync(IFrame frame)
    {
        Assert.Equal(["40000-40000-20000-20000"], await AreasAsync(frame));
        Assert.True(await frame.Locator("canvas").IsVisibleAsync());
        Assert.Equal("false", await Button(frame, Download).GetAttributeAsync("aria-disabled"));
    }

    /// <summary>Sonst fehlte in der Datei eine Stelle, die auf der Seite zu sehen ist.</summary>
    [Theory, InBoth]
    public async Task Nothing_changes_while_the_original_is_covered(string browser)
    {
        var gate = new TaskCompletionSource();
        var frame = await OpenWithPictureAsync(browser, next: new Answer(Body: Jpeg(), Gate: gate.Task));
        await DragAsync(frame, 10, 10, 30, 30);
        var before = await AreasAsync(frame);
        var saved = Downloads(frame.Page);
        await Button(frame, Download).ClickAsync();
        var working = Button(frame, "Wird bearbeitet …");
        // Richtig gesperrt verlöre der Knopf den Fokus.
        Assert.Equal("true", await working.GetAttributeAsync("aria-disabled"));
        Assert.True(await working.EvaluateAsync<bool>("button => !button.disabled"));

        await working.EvaluateAsync("button => button.click()");
        await DragAsync(frame, 50, 50, 70, 70);
        await Button(frame, Add).ClickAsync();
        await Rects(frame).First.FocusAsync();
        await frame.Page.Keyboard.PressAsync("ArrowRight");
        await frame.Page.Keyboard.PressAsync("Delete");
        await Button(frame, "Stelle 1 löschen").ClickAsync();

        Assert.Equal(before, await AreasAsync(frame));
        Assert.True(await frame.GetByLabel("Verpixeln").IsDisabledAsync());
        gate.SetResult();
        await Button(frame, Download).WaitForAsync();
        await EventuallyAsync(() => saved.Count == 1, "Es wurde nichts gespeichert.");
        Assert.Equal(2, Asked.Length);
        await Rects(frame).First.FocusAsync();
        await frame.Page.Keyboard.PressAsync("ArrowRight");
        Assert.NotEqual(before, await AreasAsync(frame));
    }

    /// <summary>Eine Stelle, die noch unter dem Finger ist, kommt nicht mit in die Datei. Dann darf sie auch nicht so aussehen.</summary>
    [Theory, InBoth]
    public async Task Unfinished_drawing_is_dropped_before_sending(string browser)
    {
        var gate = new TaskCompletionSource();
        var frame = await OpenWithPictureAsync(browser, next: new Answer(Body: Jpeg(), Gate: gate.Task));
        await DragAsync(frame, 10, 10, 30, 30);
        var before = await AreasAsync(frame);
        await DragAsync(frame, 50, 50, 70, 70, release: false);
        Assert.True(await frame.Locator(".gezogen").IsVisibleAsync());

        await Button(frame, Download).EvaluateAsync("button => button.click()");
        await EventuallyAsync(() => Asked.Length == 2, "Es wurde nichts geschickt.");

        Assert.Equal("0", await frame.Locator(".gezogen").GetAttributeAsync("width"));
        await frame.Page.Mouse.UpAsync();
        Assert.Equal(before, await AreasAsync(frame));
        Assert.EndsWith($"&areas={before[0]}", Asked[^1]);
        gate.SetResult();
    }

    [Theory, InBoth]
    public async Task Hundred_areas_are_the_limit(string browser)
    {
        var frame = await OpenWithPictureAsync(browser);
        await Button(frame, Add).EvaluateAsync("button => { for (let i = 0; i < 100; i++) button.click(); }");
        Assert.Equal(100, await Rects(frame).CountAsync());

        await DragAsync(frame, 2, 2, 20, 20);

        await ErrorIsAsync(frame, "Mehr als 100 Stellen gehen nicht.");
        Assert.Equal(100, await Rects(frame).CountAsync());
        await Button(frame, Add).ClickAsync();
        Assert.Equal(100, await Rects(frame).CountAsync());
        // Verschieben geht weiter, und die Meldung ist danach weg.
        await DragAsync(frame, 50, 50, 20, 20);
        await PlacesAreAsync(frame, [.. Enumerable.Repeat("40 40 20 20", 99), "10 10 20 20"]);
        Assert.Equal(0, await Error(frame).CountAsync());
    }

    [Theory]
    [InlineData(Browsers.Chromium, 400, "Die Datei ist beschädigt oder unvollständig.", "Die Datei ist beschädigt oder unvollständig.", false)]
    [InlineData(Browsers.WebKit, 400, "Die Datei ist beschädigt oder unvollständig.", "Die Datei ist beschädigt oder unvollständig.", false)]
    [InlineData(Browsers.Chromium, 0, null, "Die Toolbox ist gerade nicht erreichbar. „Erneut laden“ versucht es noch einmal.", true)]
    [InlineData(Browsers.WebKit, 0, null, "Die Toolbox ist gerade nicht erreichbar. „Erneut laden“ versucht es noch einmal.", true)]
    public async Task Failed_preview_is_explained(string browser, int status, string? detail, string expected, bool again)
    {
        var frame = await OpenPicturesAsync(browser, RedactPath);
        await AnswerAsync(new(status, detail), new(Body: await PictureAsync(frame)));

        await PickAsync(frame, "a.heic");

        await ErrorIsAsync(frame, expected);
        Assert.False(await frame.Locator("canvas").IsVisibleAsync());
        Assert.False(await HasAsync(frame, Download));
        Assert.Equal(again, await HasAsync(frame, "Erneut laden"));
        if (!again)
            return;
        await Button(frame, "Erneut laden").ClickAsync();
        await PreviewAsync(frame);
        Assert.Equal(0, await Error(frame).CountAsync());
    }

    [Theory, InBoth]
    public async Task Ended_session_can_load_the_preview_again(string browser)
    {
        var frame = await OpenPicturesAsync(browser, RedactPath);
        await EndSessionButStayAsync(frame);

        await PickAsync(frame, ("a.png", await PictureAsync(frame)));

        await ErrorIsAsync(frame, "Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und klicke dann hier wieder auf „Erneut laden“.");
        await SignInAsync("anna");
        await Button(frame, "Erneut laden").ClickAsync();
        await PreviewAsync(frame);
    }

    /// <summary>Was der Browser nicht anzeigen kann, etwa eine kaputte Antwort.</summary>
    [Theory, InBoth]
    public async Task Preview_the_browser_cannot_show_is_explained(string browser)
    {
        var frame = await OpenPicturesAsync(browser, RedactPath);
        await AnswerAsync(new Answer(Body: Jpeg()));

        await PickAsync(frame, "a.heic");

        await ErrorIsAsync(frame, "Der Browser kann die Vorschau nicht anzeigen.");
        Assert.False(await HasAsync(frame, Download));
    }

    [Theory, InBoth]
    public async Task Too_large_files_are_not_sent(string browser)
    {
        var frame = await OpenPicturesAsync(browser, RedactPath);
        await AnswerAsync();

        await PickAsync(frame, ("a.heic", new byte[30_000_001]));

        await ErrorIsAsync(frame, "Zu groß: 30,0 MB, erlaubt sind 30 MB je Bild.");
        Assert.Empty(Asked);
        Assert.False(await HasAsync(frame, "Erneut laden"));
    }

    [Theory, InBoth]
    public async Task Of_several_files_only_the_first_counts(string browser)
    {
        var frame = await OpenPicturesAsync(browser, RedactPath);
        await AnswerAsync(new Answer(Body: await PictureAsync(frame)));
        await ListenAsync(frame.Page);

        await DropAsync(frame, "a.heic", "b.heic", "c.heic");

        await PreviewAsync(frame);
        Assert.True(await Shown(frame, "p").Filter(new() { HasText = OnlyFirst }).IsVisibleAsync());
        Assert.StartsWith("a.heic", await frame.Locator("#redact .kopf").TextContentAsync());
        await EventuallyEqualAsync([$"Bild geladen. {OnlyFirst}"], () => HeardAsync(frame.Page));
        Assert.Single(Asked);
    }

    /// <summary>Die Stellen gehören zum alten Bild.</summary>
    [Theory, InBoth]
    public async Task New_picture_starts_without_areas(string browser)
    {
        var gate = new TaskCompletionSource();
        var frame = await OpenWithPictureAsync(browser, "alt.jpg", new Answer(Body: Jpeg(), Gate: gate.Task));
        await AnswerAsync(new Answer(Body: await PictureAsync(frame)));
        var saved = Downloads(frame.Page);
        await Button(frame, Add).ClickAsync();
        await Button(frame, Download).ClickAsync();
        await EventuallyAsync(() => Asked.Length == 2, "Es wurde nichts geschickt.");

        await PickAsync(frame, "neu.jpg");
        await EventuallyAsync(() => Asked.Length == 3, "Das neue Bild wurde nicht geladen.");
        gate.SetResult();
        await PreviewAsync(frame);
        await Task.Delay(300, Ct);

        Assert.Empty(await AreasAsync(frame));
        Assert.StartsWith("neu.jpg", await frame.Locator("#redact .kopf").TextContentAsync());
        Assert.Empty(saved);
        Assert.True(await Button(frame, Download).IsDisabledAsync());
    }

    [Theory, InBoth]
    public async Task Late_preview_of_the_old_picture_is_ignored(string browser)
    {
        var frame = await OpenPicturesAsync(browser, RedactPath);
        var gate = new TaskCompletionSource();
        await AnswerAsync(new(Body: await PictureAsync(frame), Gate: gate.Task), new(400, "Neu ist kaputt."));
        await PickAsync(frame, "alt.jpg");
        await EventuallyAsync(() => Asked.Length == 1, "Es wurde nichts geschickt.");

        await PickAsync(frame, "neu.jpg");
        await ErrorIsAsync(frame, "Neu ist kaputt.");
        gate.SetResult();
        await Task.Delay(300, Ct);

        await ErrorIsAsync(frame, "Neu ist kaputt.");
        Assert.False(await frame.Locator("canvas").IsVisibleAsync());
    }

    [Theory, InBoth]
    public async Task Waiting_is_visible_and_can_be_cancelled(string browser)
    {
        var frame = await OpenWithPictureAsync(browser, next: new Answer(503, "Die Toolbox ist gerade beschäftigt.", RetryAfter: 1));
        await AnswerAsync(new Answer(503, "Noch immer.", RetryAfter: 1));
        await ListenAsync(frame.Page);
        await Button(frame, Add).ClickAsync();
        await Button(frame, Download).ClickAsync();
        await frame.GetByText(Waits).WaitForAsync();
        await EventuallyAsync(() => Asked.Length == 3, "Die Seite hat es nicht noch einmal versucht.");

        await Button(frame, "Abbrechen").ClickAsync();

        await Button(frame, Download).WaitForAsync();
        await StillThereAsync(frame);
        Assert.Single(await HeardAsync(frame.Page), text => text.StartsWith(Waits, StringComparison.Ordinal));
        await Task.Delay(1500, Ct);
        Assert.Equal(3, Asked.Length);
    }

    /// <summary>Auch die Pixel auf der versteckten Fläche: Das Bild ist noch nicht unkenntlich.</summary>
    [Theory, InBoth]
    public async Task Picture_is_gone_after_leaving_the_page(string browser)
    {
        var frame = await OpenWithPictureAsync(browser);
        await Button(frame, Add).ClickAsync();
        await frame.GetByLabel("Verpixeln").CheckAsync();

        await Button(frame, "Größe").ClickAsync();
        await frame.Locator("#resize").WaitForAsync();
        await GoneAsync();
        await Button(frame, "Verpixeln").ClickAsync();
        await frame.Locator("#redact").WaitForAsync();
        Assert.False(await frame.Locator("canvas").IsVisibleAsync());
        Assert.True(await frame.EvaluateAsync<bool>("document.querySelector('[name=mode][value=black]').checked"));

        // Auch wenn die Seite wegen einer Liste im Hintergrund weiterlebt.
        await Button(frame, "Größe").ClickAsync();
        await frame.Locator("#resize").WaitForAsync();
        await PickAsync(frame, "offen.heic");
        await Button(frame, "Verpixeln").ClickAsync();
        await frame.Locator("#redact").WaitForAsync();
        await AnswerAsync(new Answer(Body: await PictureAsync(frame)));
        await PickAsync(frame, "foto.HEIC");
        await PreviewAsync(frame);
        await SwitchAsync(frame.Page, "Probe");
        await frame.Page.GoBackAsync();
        Assert.Same(frame, await PicturesAsync(frame.Page));
        await frame.Locator("canvas").WaitForAsync(new() { State = WaitForSelectorState.Hidden });
        await GoneAsync();

        async Task GoneAsync()
        {
            Assert.Equal((int[])[0, 0], await frame.EvaluateAsync<int[]>("() => { const { width, height } = document.querySelector('canvas'); return [width, height]; }"));
            Assert.Empty(await AreasAsync(frame));
            Assert.DoesNotContain("foto", await frame.EvaluateAsync<string>("document.documentElement.outerHTML"));
        }
    }

    /// <summary>Ein Klick auf den Reiter, auf dem man schon ist, verwirft nichts.</summary>
    [Theory, InBoth]
    public async Task Clicking_the_active_tab_keeps_everything(string browser)
    {
        // Bei genau derselben Adresse wechselt schon die Toolbox nicht. Mit "/" am Ende ist es dieselbe Seite unter einer anderen.
        var frame = await WithPictureAsync(await OpenPicturesAsync(browser, RedactPath + "/"));
        await Button(frame, Add).ClickAsync();

        await Button(frame, "Verpixeln").ClickAsync();
        await Task.Delay(300, Ct);

        Assert.Equal(["40000-40000-20000-20000"], await AreasAsync(frame));
        Assert.True(await frame.Locator("canvas").IsVisibleAsync());
    }

    [Theory]
    [InlineData(Browsers.Chromium, "de-DE")]
    [InlineData(Browsers.WebKit, "en-US")]
    public async Task Everything_fits_at_390(string browser, string language)
    {
        Language = language;
        var frame = await OpenPicturesAsync(browser, RedactPath, 390);
        await AnswerAsync(new Answer(Body: await PictureAsync(frame)));
        await PickAsync(frame, new string('w', 120) + ".heic");
        await PreviewAsync(frame);

        // Am Rand des Bildes stehen die Griffe über.
        await frame.Locator("[name=add]").ClickAsync();
        for (var i = 0; i < 45; i++)
            await frame.Page.Keyboard.PressAsync("ArrowRight");
        Assert.True(await frame.EvaluateAsync<bool>("document.documentElement.scrollWidth <= document.documentElement.clientWidth"));
    }
}
