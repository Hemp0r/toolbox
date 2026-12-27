using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Toolbox.Host.Catalogs;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

/// <summary>Module aus Katalog und fremden Repositories, nur mit der Tastatur.</summary>
public sealed class CatalogTests(Browsers browsers) : BrowserTest(browsers)
{
    private readonly string _zips = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;

    [Theory]
    [InlineData(Browsers.Chromium, 1280)]
    [InlineData(Browsers.Chromium, 390)]
    [InlineData(Browsers.WebKit, 1280)]
    [InlineData(Browsers.WebKit, 390)]
    public async Task Module_is_installed_by_keyboard(string browser, int width)
    {
        await using var catalog = await FakeCatalog.StartAsync();
        catalog.Offer("wetter", "1.0.0", TestPackages.Zip(_zips, "wetter", manifest: json => json["name"] = "Wetter"), name: "Wetter",
            description: "Zeigt das Wetter und hat eine Beschreibung, die auf einem Telefon sicher mehr als eine Zeile braucht");
        var recorder = Toolbox.ReplaceServices!;
        Toolbox.ReplaceServices = services =>
        {
            recorder(services);
            services.AddSingleton(FakeCatalog.CreateDownload(TimeProvider.System));
        };
        catalog.Use(Toolbox);
        catalog.AnswerPackage = async http =>
        {
            await http.Response.Body.WriteAsync(new byte[100], http.RequestAborted);
            await http.Response.Body.FlushAsync(http.RequestAborted);
            await Task.Delay(Timeout.Infinite, http.RequestAborted).ContinueWith(_ => { }, TaskScheduler.Default);
        };
        var page = await OpenAsync(browser, "/module", width, prepare: async () =>
        {
            await Toolbox.CompleteSetup("anna");
            await Toolbox.Services.GetRequiredService<CatalogSources>().RefreshAsync(Ct);
        });
        await page.GetByText("Weitere Module").WaitForAsync();
        await FitsAsync(page);

        await TabToAsync(page, browser, "Ansehen");
        await page.Keyboard.PressAsync("Enter");
        await page.GetByText("Wird geladen …").WaitForAsync();
        await FocusedAsync(page, "Abbrechen");
        await FitsAsync(page);
        await page.Keyboard.PressAsync("Enter");
        await FocusedAsync(page, "Ansehen");

        catalog.AnswerPackage = null;
        await page.Keyboard.PressAsync("Enter");
        await FocusedAsync(page, "Wetter 1.0.0 installieren?");
        await FitsAsync(page);
        // Von der Rückfrage zurück auf den Knopf, aus dem sie kam.
        await TabToAsync(page, browser, "Abbrechen");
        await page.Keyboard.PressAsync("Enter");
        await FocusedAsync(page, "Ansehen");

        await page.Keyboard.PressAsync("Enter");
        await FocusedAsync(page, "Wetter 1.0.0 installieren?");
        await TabToAsync(page, browser, "Installieren");
        await page.Keyboard.PressAsync("Enter");
        await page.GetByText("Wetter 1.0.0 läuft.").First.WaitForAsync();
        Assert.NotEqual("BODY", await TagAsync(page));
        await FitsAsync(page);

        if (width < 600)
            await page.GetByRole(AriaRole.Button, new() { Name = "Menü" }).PressAsync("Enter");
        await page.GetByRole(AriaRole.Link, new() { Name = "Wetter" }).PressAsync("Enter");
        await page.WaitForSelectorAsync("iframe[title=Wetter]");
        Directory.Delete(_zips, recursive: true);
    }

    /// <summary>Beim Abbrechen gibt es das Angebot nicht mehr, und mit ihm fehlt der Knopf, zu dem der Fokus sonst zurückgeht.</summary>
    [Theory]
    [InlineData(Browsers.Chromium, true)]
    [InlineData(Browsers.Chromium, false)]
    [InlineData(Browsers.WebKit, true)]
    [InlineData(Browsers.WebKit, false)]
    public async Task Focus_survives_an_offer_that_disappears(string browser, bool others)
    {
        await using var catalog = await FakeCatalog.StartAsync();
        catalog.Offer("wetter", "1.0.0", TestPackages.Zip(_zips, "wetter"), name: "Wetter");
        var recorder = Toolbox.ReplaceServices!;
        Toolbox.ReplaceServices = services =>
        {
            recorder(services);
            services.AddSingleton(FakeCatalog.CreateDownload(TimeProvider.System));
        };
        catalog.Use(Toolbox);
        var sources = () => Toolbox.Services.GetRequiredService<CatalogSources>();
        var page = await OpenAsync(browser, "/module", prepare: async () =>
        {
            await Toolbox.CompleteSetup("anna");
            await sources().RefreshAsync(Ct);
        });
        await page.GetByRole(AriaRole.Button, new() { Name = "Ansehen" }).PressAsync("Enter");
        await page.Locator(".paket h3").WaitForAsync();
        catalog.Clear();
        if (others)
            catalog.Offer("ping", "1.0.0", TestPackages.Zip(_zips, "ping"), name: "Ping");
        await sources().RefreshAsync(Ct);

        await page.Locator(".paket").GetByRole(AriaRole.Button, new() { Name = "Abbrechen" }).PressAsync("Enter");

        await FocusedAsync(page, others ? "Weitere Module" : "Module");
        Directory.Delete(_zips, recursive: true);
    }

    /// <summary>Vom Eintragen einer Adresse bis zu ihrem Entfernen. Der Fokus geht dabei nie verloren.</summary>
    [Theory]
    [InlineData(Browsers.Chromium, 1280, "de")]
    [InlineData(Browsers.Chromium, 390, "de")]
    [InlineData(Browsers.WebKit, 1280, "de")]
    [InlineData(Browsers.WebKit, 390, "de")]
    [InlineData(Browsers.Chromium, 1280, "en")]
    [InlineData(Browsers.Chromium, 390, "en")]
    [InlineData(Browsers.WebKit, 1280, "en")]
    [InlineData(Browsers.WebKit, 390, "en")]
    public async Task Community_module_is_installed_by_keyboard(string browser, int width, string language)
    {
        var german = language == "de";
        string In(string de, string en) => german ? de : en;
        // Ohne Trennstelle, damit nur Umbrechen mitten im Wort hilft.
        var name = "berta/" + new string('w', 270);
        await using var server = await FakeCatalog.StartAsync();
        var address = server.Repository(name);
        Assert.True(address.Length >= 295);
        server.Offer("wetter", "1.0.0", TestPackages.Zip(_zips, "wetter", manifest: json => json["name"] = "Wetter"), name: "Wetter",
            repository: name);
        var recorder = Toolbox.ReplaceServices!;
        Toolbox.ReplaceServices = services =>
        {
            recorder(services);
            services.AddSingleton(FakeCatalog.CreateDownload(TimeProvider.System));
        };
        Toolbox.Settings["Modules:AllowCommunity"] = "true";
        Toolbox.Settings["Modules:AllowUnprotected"] = "true";
        Language = german ? "de-DE" : "en-US";
        var page = await OpenAsync(browser, "/module", width, prepare: () => Toolbox.CompleteSetup("anna"));
        var field = page.GetByLabel(In("Adresse eines Git-Repositorys", "Address of a Git repository"));
        await field.WaitForAsync();

        // Ein Fehler lässt Eingabe und Fokus stehen.
        await TabToAsync(page, browser, "", "INPUT", "url");
        await page.Keyboard.TypeAsync(server.Repository("berta/x").Replace("/berta/x", "/niemand/da"));
        await page.Keyboard.PressAsync("Enter");
        await page.Locator(".quellen [role=alert]").WaitForAsync();
        Assert.Equal("INPUT", await TagAsync(page));
        await FitsAsync(page);
        await field.FillAsync("");
        await page.Keyboard.TypeAsync(address);
        await page.Keyboard.PressAsync("Enter");
        await page.Locator(".quellen").GetByText(In("Hinzugefügt. Dort gibt es:", "Added. Available there:")).WaitForAsync();
        Assert.Equal("INPUT", await TagAsync(page));
        Assert.Equal("", await field.InputValueAsync());
        await FitsAsync(page);

        await TabToAsync(page, browser, In("Ansehen", "View"));
        await page.Keyboard.PressAsync("Enter");
        await FocusedAsync(page, In("Wetter 1.0.0 installieren?", "Install Wetter 1.0.0?"));
        await page.GetByText(In("Diesen Code hat niemand von der Toolbox geprüft.", "Nobody from Toolbox has reviewed this code.")).WaitForAsync();
        await FitsAsync(page);
        await TabToAsync(page, browser, In("Installieren", "Install"));
        await page.Keyboard.PressAsync("Enter");
        await page.GetByText(In("Wetter 1.0.0 läuft.", "Wetter 1.0.0 is running.")).First.WaitForAsync();
        Assert.NotEqual("BODY", await TagAsync(page));
        await FitsAsync(page);

        // Die Adresse steht hinter allen Karten, darum erst zur Überschrift „Quellen“ und von dort weiter.
        await page.Locator("#quellen").FocusAsync();
        await TabToAsync(page, browser, In("Entfernen", "Remove"));
        await page.Keyboard.PressAsync("Enter");
        await FocusedAsync(page, In("Abbrechen", "Cancel"));
        await FitsAsync(page);
        await page.Keyboard.PressAsync(Back(browser));
        Assert.Equal(In("Entfernen", "Remove"), await LabelAsync(page));
        await page.Keyboard.PressAsync("Enter");
        await FocusedAsync(page, In("Quellen", "Sources"));
        await page.GetByText(In("ohne Updates", "without updates")).WaitForAsync();
        await FitsAsync(page);

        if (width < 600)
            await page.GetByRole(AriaRole.Button, new() { Name = In("Menü", "Menu") }).PressAsync("Enter");
        await page.GetByRole(AriaRole.Link, new() { Name = "Wetter" }).PressAsync("Enter");
        await page.WaitForSelectorAsync("iframe[title=Wetter]");
        Directory.Delete(_zips, recursive: true);
    }

    private static string Back(string browser)
        => browser == Browsers.WebKit && OperatingSystem.IsMacOS() ? "Alt+Shift+Tab" : "Shift+Tab";

    private static Task<string> TagAsync(IPage page) => page.EvaluateAsync<string>("() => document.activeElement.tagName");

    private static async Task TabToAsync(IPage page, string browser, string label, string? tag = null, string? inputMode = null)
    {
        // WebKit auf dem Mac überspringt mit Tab allein die Knöpfe, wie Safari ohne die Einstellung dafür.
        var key = browser == Browsers.WebKit && OperatingSystem.IsMacOS() ? "Alt+Tab" : "Tab";
        for (var i = 0; i < 60; i++)
        {
            await page.Keyboard.PressAsync(key);
            if (await LabelAsync(page) == label && (tag is null || await TagAsync(page) == tag)
                && (inputMode is null || await page.EvaluateAsync<string?>("() => document.activeElement.inputMode") == inputMode))
                return;
        }
        Assert.Fail($"„{label}“ ist mit der Tastatur nicht erreichbar.");
    }

    private static async Task FocusedAsync(IPage page, string label)
    {
        for (var i = 0; i < 200 && await LabelAsync(page) != label; i++)
            await Task.Delay(50, Ct);
        Assert.Equal(label, await LabelAsync(page));
    }

    private static Task<string> LabelAsync(IPage page)
        => page.EvaluateAsync<string>("() => document.activeElement.textContent.trim().replace(/\\s+/g, ' ').slice(0, 100)");

    private static async Task FitsAsync(IPage page)
        => Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth"));
}
