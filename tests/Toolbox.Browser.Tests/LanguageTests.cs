using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

/// <summary>Die Webseite spricht die erste Sprache aus der Liste des Browsers, die sie kann, sonst Englisch.</summary>
public sealed partial class LanguageTests(Browsers browsers) : BrowserTest(browsers)
{
    private protected override ToolboxFactory CreateToolbox()
        => new(["snippets", "dateien", "bilder", "dokumente"]) { Packages = ["probe"], Manifest = json => json["name"] = "Probe", Mcp = false };

    /// <summary>Alle Adressen aus den Seiten selbst, damit keine neue fehlt.</summary>
    private static List<string> Pages()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "Toolbox.slnx")))
            folder = Path.GetDirectoryName(folder)!;
        var pages = Directory.GetFiles(Path.Combine(folder, "src/Toolbox.Web/Pages"), "*.razor")
            .SelectMany(file => Route().Matches(File.ReadAllText(file))).Select(match => match.Groups[1].Value).Where(page => !page.Contains('{'));
        return [.. pages, "/m/snippets", "/m/gibtsnicht", $"/connect?port=50000&state={new string('a', 43)}&challenge={new string('b', 43)}&name=Laptop"];
    }

    [Theory]
    [InlineData(Browsers.Chromium, "en-US", "en-US", "New token", "Files")]
    [InlineData(Browsers.WebKit, "en-US", "en-US", "New token", "Files")]
    [InlineData(Browsers.Chromium, "de-AT", "de-AT", "Neues Token", "Dateien")]
    [InlineData(Browsers.WebKit, "de-AT", "de-AT", "Neues Token", "Dateien")]
    [InlineData(Browsers.Chromium, "fr-FR,de", "de", "Neues Token", "Dateien")]
    [InlineData(Browsers.WebKit, "fr-FR,de", "de", "Neues Token", "Dateien")]
    [InlineData(Browsers.Chromium, "fr-FR", "en", "New token", "Files")]
    [InlineData(Browsers.WebKit, "fr-FR", "en", "New token", "Files")]
    [InlineData(Browsers.Chromium, "fr-FR,en-GB,de", "en-GB", "New token", "Files")]
    [InlineData(Browsers.WebKit, "fr-FR,en-GB,de", "en-GB", "New token", "Files")]
    // Wer sein System anders einstellt als sein Land, schickt auch seltene Paare.
    [InlineData(Browsers.Chromium, "de-US", "de-US", "Neues Token", "Dateien")]
    [InlineData(Browsers.WebKit, "de-US", "de-US", "Neues Token", "Dateien")]
    [InlineData(Browsers.Chromium, "en-PL", "en-PL", "New token", "Files")]
    [InlineData(Browsers.WebKit, "en-PL", "en-PL", "New token", "Files")]
    [InlineData(Browsers.Chromium, "en-XX", "en-XX", "New token", "Files")]
    public async Task Page_follows_the_first_supported_language(
        string browser, string wanted, string language, string heading, string area)
    {
        Language = wanted.Split(',')[0];
        var page = await OpenAsync(browser, "/robots.txt", prepare: async () =>
        {
            await Toolbox.CompleteSetup("anna");
            // Playwright kennt nur eine Sprache. Die Liste steht im Browser an genau dieser Stelle.
            await Context.AddInitScriptAsync(
                $"Object.defineProperty(Navigator.prototype, 'languages', {{ get: () => {System.Text.Json.JsonSerializer.Serialize(wanted.Split(','))} }})");
        });
        var asked = new List<string?>();
        page.Request += (_, request) =>
        {
            if (request.Url.Contains("/api/"))
                asked.Add(request.Headers.GetValueOrDefault("accept-language"));
        };
        await page.GotoAsync("/tokens");
        await page.GetByRole(AriaRole.Heading, new() { Name = heading, Level = 1 }).WaitForAsync();

        Assert.Equal(language, await page.EvaluateAsync<string>("() => document.documentElement.lang"));
        await page.GetByRole(AriaRole.Link, new() { Name = area, Exact = true }).WaitForAsync();
        Assert.NotEmpty(asked);
        Assert.All(asked, header => Assert.Equal(language, header));
    }

    [Theory, InBoth]
    public async Task Every_page_is_free_of_German_in_English(string browser)
    {
        Language = "en-US";
        await OpenAsync(browser, "/robots.txt", prepare: () => Toolbox.CompleteSetup("anna"));
        Assert.Empty(await OnEveryPageAsync(async frame => (await frame.EvaluateAsync<string[]>("""
            () => [document.title, ...document.body.innerText.split('\n'),
                ...[...document.querySelectorAll('[title], [aria-label], [placeholder], [alt]')]
                    .flatMap(e => ['title', 'aria-label', 'placeholder', 'alt'].map(name => e.getAttribute(name) ?? ''))]
            """)).Where(text => German().IsMatch(text))));
    }

    [Theory]
    [InlineData(Browsers.Chromium, "de-DE")]
    [InlineData(Browsers.Chromium, "en-US")]
    [InlineData(Browsers.WebKit, "de-DE")]
    [InlineData(Browsers.WebKit, "en-US")]
    public async Task Nothing_overflows_at_390(string browser, string language)
    {
        Language = language;
        await OpenAsync(browser, "/robots.txt", 390, prepare: () => Toolbox.CompleteSetup("anna"));
        Assert.Empty(await OnEveryPageAsync(async frame =>
            await frame.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth") ? [] : ["zu breit"]));
    }

    /// <summary>Vier Seiten gleichzeitig, sonst dauert es eine halbe Minute.</summary>
    /// <returns>Was die Prüfung in einem der Fenster gefunden hat, mit der Adresse.</returns>
    private async Task<IEnumerable<string>> OnEveryPageAsync(Func<IFrame, Task<IEnumerable<string>>> check)
    {
        var found = new ConcurrentQueue<string>();
        var paths = new ConcurrentQueue<string>(Pages());
        Assert.True(paths.Count > 15);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            var page = await Context.NewPageAsync();
            while (paths.TryDequeue(out var path))
            {
                await LoadAsync(page, path);
                foreach (var frame in page.Frames)
                    foreach (var text in await check(frame))
                        found.Enqueue($"{path}: {text}");
            }
        }));
        return found;
    }

    private static async Task LoadAsync(IPage page, string path)
    {
        if (path == "/not-found")
        {
            // Der Server kennt diese Adresse nicht, dorthin geht es nur in der Webseite.
            await page.GotoAsync("/tokens");
            await page.Locator("h1").First.WaitForAsync();
            await page.EvaluateAsync("() => Blazor.navigateTo('not-found')");
        }
        else
            await page.GotoAsync(path);
        // Eine Seite, die nicht fertig wird, soll mit ihrem Namen scheitern.
        try
        {
            await page.WaitForFunctionAsync("""
            () => document.querySelector('main')?.innerText.trim() && !document.querySelector('.laden')
                || document.querySelector('iframe[title]')
            """, null, new() { Timeout = 10_000 });
        }
        catch (TimeoutException)
        {
            Assert.Fail($"{path} wird nicht fertig: {await page.ContentAsync()}");
        }
        await page.WaitForLoadStateAsync(LoadState.NetworkIdle);
        // Hier stünde die leere Seite, wenn Blazor nicht startet.
        Assert.False(await page.Locator("#blazor-error-ui").IsVisibleAsync(), path);
    }

    [GeneratedRegex("""^@page "([^"]+)""", RegexOptions.Multiline)]
    private static partial Regex Route();

    // Die Namen der Module bleiben, wie sie sind: "dateien" ist eine ID.
    [GeneratedRegex(@"[äöüÄÖÜß„]|\b(der|die|das|den|dem|ist|sind|nicht|kein|keine|und|oder|ein|eine|einen|mit|von|zum|zur|auf|aus|bei|nur|noch|wird|werden|ohne|nach|für|Datei|Dateien|Bild|Bilder|Dokumente|Seite|Seiten|Modul|Module|Nutzer|Rechte|Zugriff|Alle|Neu|Neues|Teilen|Generatoren|Passwort|Firma|Thema|Laden|Speichern|Abbrechen|Herunterladen|Entfernen|Gruppen|Hinzuf\w+|Metadaten|Breite|Wartet|Tage|Std|Version vom)\b")]
    private static partial Regex German();
}
