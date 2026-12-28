using System.IO.Compression;
using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

/// <summary>Was die Unterseite "Größe" von "Konvertieren" unterscheidet. Alles Gemeinsame steht in <see cref="BilderUmwandelnTests"/>.</summary>
public sealed class BilderGroesseTests(Browsers browsers) : BilderTest(browsers)
{
    private static Task ChooseAsync(IFrame frame, string name) => Shown(frame, "label").Filter(new() { HasText = name }).Locator("input").CheckAsync();

    private static async Task<string[]> ChosenAsync(IFrame frame)
        => await frame.EvaluateAsync<string[]>("""
            () => [...document.querySelectorAll('form:not([hidden]) input[type=radio]:checked')].map(radio => radio.closest('label').textContent.trim())
            """);

    private static async Task StartAsync(IFrame frame)
    {
        await Button(frame, "Start").ClickAsync();
        await Button(frame, "Abbrechen").WaitForAsync(new() { State = WaitForSelectorState.Hidden });
    }

    [Theory, InBoth]
    public async Task Fits_into_the_size_and_keeps_the_format_by_default(string browser)
    {
        var frame = await OpenPicturesAsync(browser, ResizePath);
        await AnswerAsync(new(Body: Jpeg()), new(Body: Png(800, 600)), new(Body: WebP(1000, 400)));
        // Was kein JPEG, PNG oder WebP ist, wird JPEG. Das entscheidet der Inhalt, nicht der Name.
        await PickAsync(frame, ("a.heic", new byte[4_100_000]), ("b.jpg", Png(size: 4_100_000)), ("c.png", WebP(size: 4_100_000)));
        Assert.Equal(["Einpassen", "Wie bisher"], await ChosenAsync(frame));

        await Field(frame, "Breite in Pixel").FillAsync("1920");
        await Field(frame, "Höhe in Pixel").FillAsync("1080");
        await StartAsync(frame);

        const string rest = "&stripMetadata=false&width=1920&height=1080&fit=inside";
        Assert.Equal([$"convert?to=jpeg{rest}", $"convert?to=png{rest}", $"convert?to=webp{rest}"], Asked);
        await RowsAreAsync(frame,
            "a.heic: 4,1 MB → JPEG, 1920 × 1440, 3,2 MB",
            "b.jpg: 4,1 MB → PNG, 800 × 600, 3,2 MB",
            "c.png: 4,1 MB → WebP, 1000 × 400, 3,2 MB");
    }

    /// <summary>Mit dem echten Modul in jedem Format: Breite und Höhe stehen dort an einer anderen Stelle.</summary>
    [Theory, InBoth]
    public async Task Size_of_the_result_is_right_in_every_format(string browser)
    {
        var frame = await OpenPicturesAsync(browser, ResizePath);
        await PickAsync(frame, ("a.tiff", Photo("ort.tiff")));
        await Field(frame, "Breite in Pixel").FillAsync("40");
        foreach (var format in (string[])["JPEG", "PNG", "WebP"])
        {
            await ChooseAsync(frame, format);
            await StartAsync(frame);
            var row = Assert.Single(await RowsAsync(frame));
            var shown = System.Text.RegularExpressions.Regex.Match(row, $"→ {format}, (40 × [0-9]+), 0,1 MB$").Groups[1].Value;
            var (_, bytes) = await SaveAsync(frame, () => Button(frame, "Herunterladen").ClickAsync());
            Assert.Equal(await SizeAsync(frame, bytes), shown);
        }
    }

    private static Task<string> SizeAsync(IFrame frame, byte[] picture) => frame.EvaluateAsync<string>("""
        async text => {
            const bytes = Uint8Array.from(atob(text), letter => letter.charCodeAt(0));
            const { width, height } = await createImageBitmap(new Blob([bytes]));
            return `${width} × ${height}`;
        }
        """, Convert.ToBase64String(picture));

    [Theory]
    [InlineData(Browsers.Chromium, "1920", "", "&width=1920&fit=inside")]
    [InlineData(Browsers.WebKit, "", " 1080 ", "&height=1080&fit=inside")]
    public async Task Empty_sides_are_left_out(string browser, string width, string height, string expected)
    {
        var frame = await OpenPicturesAsync(browser, ResizePath);
        await AnswerAsync(new Answer(Body: Jpeg()));
        await PickAsync(frame, "a.heic");

        await Field(frame, "Breite in Pixel").FillAsync(width);
        await Field(frame, "Höhe in Pixel").FillAsync(height);
        await StartAsync(frame);

        Assert.Equal([$"convert?to=jpeg&stripMetadata=false{expected}"], Asked);
    }

    [Theory, InBoth]
    public async Task Everything_can_be_chosen(string browser)
    {
        var frame = await OpenPicturesAsync(browser, ResizePath);
        await AnswerAsync(new Answer(Body: WebP(500, 500)));
        await PickAsync(frame, "a.heic");
        await frame.GetByText("Das ganze Bild bleibt, eine der beiden Angaben genügt. Vergrößert wird nie.").WaitForAsync();

        await Field(frame, "Breite in Pixel").FillAsync("500");
        await Field(frame, "Höhe in Pixel").FillAsync("500");
        await ChooseAsync(frame, "Zuschneiden");
        await frame.GetByText("Füllt Breite und Höhe aus und schneidet ringsum ab, was übersteht. Vergrößert wird nie.").WaitForAsync();
        await ChooseAsync(frame, "WebP");
        await ChooseAsync(frame, "Metadaten entfernen?");
        await StartAsync(frame);

        Assert.Equal(["convert?to=webp&stripMetadata=true&width=500&height=500&fit=cover"], Asked);
    }

    [Theory, InBoth]
    public async Task Missing_or_wrong_size_is_explained_and_sends_nothing(string browser)
    {
        const string range = "Breite und Höhe müssen zwischen 1 und 50.000 Pixel liegen.";
        var frame = await OpenPicturesAsync(browser, ResizePath);
        await AnswerAsync();
        await PickAsync(frame, "a.heic");
        foreach (var (width, height, fit, expected) in ((string, string, string, string)[])
        [
            ("", "", "Einpassen", "Gib Breite oder Höhe an."),
            ("", "", "Zuschneiden", "Zum Zuschneiden braucht es Breite und Höhe."),
            ("500", "", "Zuschneiden", "Zum Zuschneiden braucht es Breite und Höhe."),
            ("0", "", "Einpassen", range), ("500", "50001", "Einpassen", range), ("50 %", "", "Einpassen", range), ("1e3", "", "Einpassen", range),
        ])
        {
            await Field(frame, "Breite in Pixel").FillAsync(width);
            await Field(frame, "Höhe in Pixel").FillAsync(height);
            await ChooseAsync(frame, fit);

            await Button(frame, "Start").ClickAsync();

            await ErrorIsAsync(frame, expected);
            // Mit der nächsten Eingabe ist die Meldung erledigt.
            await Field(frame, "Breite in Pixel").FillAsync("7");
            Assert.Equal(0, await Error(frame).CountAsync());
        }
        Assert.Empty(Asked);
    }

    [Theory, InBoth]
    public async Task Names_follow_the_format_of_the_result(string browser)
    {
        var frame = await OpenPicturesAsync(browser, ResizePath);
        await AnswerAsync(new(Body: Png()), new(Body: Jpeg()), new(Body: Png()));
        await PickAsync(frame, ("a.PNG", Png()), ("a.heic", new byte[4_100_000]), ("A.png", Png()));
        await Field(frame, "Breite in Pixel").FillAsync("1920");
        await StartAsync(frame);

        Assert.Equal("a.jpg", (await SaveAsync(frame, () => Button(frame, "Herunterladen").Nth(1).ClickAsync())).Name);
        var (_, bytes) = await SaveAsync(frame, () => Button(frame, "Alle als ZIP herunterladen").ClickAsync());
        await using var zip = await ZipArchive.CreateAsync(new MemoryStream(bytes), ZipArchiveMode.Read, false, null, Ct);
        Assert.Equal(["a.png", "a.jpg", "A (2).png"], zip.Entries.Select(entry => entry.FullName));
    }

    [Theory, InBoth]
    public async Task Unreadable_size_of_the_result_is_left_out(string browser)
    {
        var frame = await OpenPicturesAsync(browser, ResizePath);
        await AnswerAsync(new(Body: [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[3_199_996]]), new(Body: [0xFF, 0xD8]));
        await PickAsync(frame, "a.heic", "b.heic");
        await Field(frame, "Breite in Pixel").FillAsync("1920");

        await StartAsync(frame);

        await RowsAreAsync(frame, "a.heic: 4,1 MB → JPEG, 3,2 MB", "b.heic: 4,1 MB → JPEG, 0,1 MB");
    }

    [Theory, InBoth]
    public async Task Changed_settings_forget_the_results_but_not_the_choice(string browser)
    {
        var frame = await OpenPicturesAsync(browser, ResizePath);
        await AnswerAsync([.. Enumerable.Repeat(new Answer(Body: Jpeg()), 5)]);
        await PickAsync(frame, "a.heic");
        await Field(frame, "Breite in Pixel").FillAsync("1920");
        foreach (var change in (Func<Task>[])
        [
            () => Field(frame, "Breite in Pixel").FillAsync("500"), () => Field(frame, "Höhe in Pixel").FillAsync("500"),
            () => ChooseAsync(frame, "Zuschneiden"), () => ChooseAsync(frame, "PNG"), () => ChooseAsync(frame, "Metadaten entfernen?"),
        ])
        {
            await StartAsync(frame);
            await RowsAreAsync(frame, "a.heic: 4,1 MB → JPEG, 1920 × 1440, 3,2 MB");
            Assert.False(await HasAsync(frame, "Start"));

            await change();

            await RowsAreAsync(frame, "a.heic: 4,1 MB");
            Assert.True(await HasAsync(frame, "Start"));
        }
    }

    /// <summary>"Zu lang für dieses Zielformat" lässt sich gerade mit einer anderen Größe beheben.</summary>
    [Theory, InBoth]
    public async Task Changed_settings_give_a_rejected_picture_another_try(string browser)
    {
        var frame = await OpenPicturesAsync(browser, ResizePath);
        await AnswerAsync(new Answer(400, "Für dieses Zielformat ist das Bild zu lang."));
        await PickAsync(frame, ("a.heic", new byte[4_100_000]), ("gross.tiff", new byte[30_000_001]));
        await Field(frame, "Breite in Pixel").FillAsync("17000");
        await StartAsync(frame);
        Assert.Equal("a.heic: Für dieses Zielformat ist das Bild zu lang.", (await RowsAsync(frame))[0]);
        Assert.Equal("0 von 2 fertig, 2 nicht verkleinert", await Shown(frame, ".stand").TextContentAsync());
        Assert.False(await HasAsync(frame, "Start"));

        await Field(frame, "Breite in Pixel").FillAsync("1700");

        await RowsAreAsync(frame, "a.heic: 4,1 MB", "gross.tiff: Zu groß: 30,0 MB, erlaubt sind 30 MB je Bild.");
        Assert.True(await HasAsync(frame, "Start"));
    }

    /// <summary>Beide Listen können zugleich laufen, aber immer nur ein Bild ist unterwegs.</summary>
    [Theory, InBoth]
    public async Task Both_lists_are_separate(string browser)
    {
        var frame = await OpenPicturesAsync(browser);
        var gate = new TaskCompletionSource();
        await AnswerAsync(new(Body: Jpeg(), Gate: gate.Task), new(Body: Jpeg()), new(Body: Jpeg()));
        await PickAsync(frame, "b.heic", "c.heic");
        await Button(frame, "Start").ClickAsync();
        await RowsAreAsync(frame, "b.heic: Wird konvertiert …", "c.heic: Wartet");
        await AskedAsync(1);

        await Button(frame, "Größe").ClickAsync();
        await frame.Locator("#resize").WaitForAsync();
        Assert.Empty(await RowsAsync(frame));
        await PickAsync(frame, "a.heic");
        await Field(frame, "Breite in Pixel").FillAsync("1920");
        await Button(frame, "Start").ClickAsync();
        await frame.GetByText(Waits).WaitForAsync();
        await RowsAreAsync(frame, "a.heic: Wartet");
        Assert.Single(Asked);

        // Abbrechen gilt nur hier.
        await Button(frame, "Abbrechen").ClickAsync();
        await RowsAreAsync(frame, "a.heic: 4,1 MB");
        gate.SetResult();
        await EventuallyAsync(() => Asked.Length == 2, "Die andere Liste ging nicht weiter.");
        await StartAsync(frame);
        await RowsAreAsync(frame, "a.heic: 4,1 MB → JPEG, 1920 × 1440, 3,2 MB");

        await Button(frame, "Liste leeren").ClickAsync();
        await Button(frame, "Konvertieren").ClickAsync();
        await frame.Locator("#convert").WaitForAsync();
        await RowsAreAsync(frame, "b.heic: 4,1 MB → JPEG, 3,2 MB", "c.heic: 4,1 MB → JPEG, 3,2 MB");
    }

    [Theory, InBoth]
    public async Task Leaving_the_page_keeps_pictures_and_settings(string browser)
    {
        var frame = await OpenPicturesAsync(browser, ResizePath);
        await AnswerAsync(new Answer(Body: Jpeg()));
        await PickAsync(frame, "a.heic");
        await Field(frame, "Breite in Pixel").FillAsync("1920");
        await ChooseAsync(frame, "PNG");
        await StartAsync(frame);

        await SwitchAsync(frame.Page, "Probe");
        await frame.Page.GoBackAsync();
        frame = await PicturesAsync(frame.Page);

        await RowsAreAsync(frame, "a.heic: 4,1 MB → JPEG, 1920 × 1440, 3,2 MB");
        Assert.Equal("1920", await Field(frame, "Breite in Pixel").InputValueAsync());
        Assert.Equal(["Einpassen", "PNG"], await ChosenAsync(frame));
        Assert.Equal("Bildgröße ändern", await Shown(frame, "h1").TextContentAsync());
    }

    [Theory]
    [InlineData(Browsers.Chromium, "de-DE")]
    [InlineData(Browsers.WebKit, "en-US")]
    public async Task Everything_fits_at_390(string browser, string language)
    {
        Language = language;
        var frame = await OpenPicturesAsync(browser, ResizePath, 390);

        Assert.True(await frame.EvaluateAsync<bool>("document.documentElement.scrollWidth <= document.documentElement.clientWidth"));
    }
}
