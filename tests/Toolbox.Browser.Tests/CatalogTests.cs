using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Toolbox.Host.Catalogs;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

/// <summary>Ein Modul aus dem Katalog ansehen, abbrechen und installieren, nur mit der Tastatur.</summary>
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
        Assert.NotEqual("BODY", await page.EvaluateAsync<string>("() => document.activeElement.tagName"));
        await FitsAsync(page);

        if (width < 600)
            await page.GetByRole(AriaRole.Button, new() { Name = "Menü" }).PressAsync("Enter");
        await page.GetByRole(AriaRole.Link, new() { Name = "Wetter" }).PressAsync("Enter");
        await page.WaitForSelectorAsync("iframe[title=Wetter]");
        Directory.Delete(_zips, recursive: true);
    }

    private static async Task TabToAsync(IPage page, string browser, string label)
    {
        // WebKit auf dem Mac überspringt mit Tab allein die Knöpfe, wie Safari ohne die Einstellung dafür.
        var key = browser == Browsers.WebKit && OperatingSystem.IsMacOS() ? "Alt+Tab" : "Tab";
        for (var i = 0; i < 60; i++)
        {
            await page.Keyboard.PressAsync(key);
            if (await LabelAsync(page) == label)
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
