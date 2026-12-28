using System.Text.Json;
using Microsoft.Playwright;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

/// <summary>Die Seite des Moduls "generatoren", mit seiner echten API.</summary>
public abstract class GeneratorenTest(Browsers browsers) : BrowserTest(browsers)
{
    protected const string QrPath = "/m/generatoren";
    protected const string PasswordPath = "/m/generatoren/passwort";

    private protected override ToolboxFactory CreateToolbox() => new(["generatoren"]) { Packages = ["probe"], Mcp = false };

    protected async Task<IFrame> OpenGeneratorsAsync(string browser, string path, int width = 1280)
        => await GeneratorsAsync(await OpenAsync(browser, path, width));

    /// <summary>Die Seite, sobald sie eine der beiden Unterseiten zeigt.</summary>
    protected static async Task<IFrame> GeneratorsAsync(IPage page)
    {
        var iframe = await page.WaitForSelectorAsync("iframe[title=Generatoren], iframe[title=Generators]");
        var frame = (await iframe!.ContentFrameAsync())!;
        await frame.WaitForSelectorAsync("form:not([hidden]) h1");
        return frame;
    }

    protected static ILocator Button(IFrame frame, string name)
        => frame.GetByRole(AriaRole.Button, new() { Name = name, Exact = true });

    protected static ILocator Field(IFrame frame, string name) => frame.GetByLabel(name, new() { Exact = true }).Filter(new() { Visible = true });

    protected IEnumerable<string> ApiRequests => Requests.Where(r => r.Contains("/api/generatoren", StringComparison.Ordinal));

    /// <summary>Sammelt ab jetzt alles, was Vorleser hören.</summary>
    protected static Task ListenAsync(IPage page) => page.EvaluateAsync("""
        () => {
            const place = document.querySelector('.nur-vorleser[role=status]');
            window.heard = [];
            new MutationObserver(() => place.textContent && window.heard.push(place.textContent))
                .observe(place, { childList: true, characterData: true, subtree: true });
        }
        """);

    protected static Task<string[]> HeardAsync(IPage page) => page.EvaluateAsync<string[]>("window.heard");

    /// <summary>Was der Browser an der Seite behält, auch der Entwurf und die Einstellungen aller Module.</summary>
    protected static async Task<string> KeptAsync(IFrame frame)
        => await frame.Page.EvaluateAsync<string>(
            "() => JSON.stringify([location.href, document.title, { ...localStorage }, { ...sessionStorage }, history.state])")
            // Der Entwurf steht nur im Speicher des Rahmens.
            + await frame.EvaluateAsync<string>("""
                async () => {
                    const { draft } = await import(new URL('_toolbox/v1/sdk.js', document.baseURI));
                    return `Entwurf: ${await draft.get()}`;
                }
                """);

    /// <summary>Was die API für diesen Text liefert. Wie ein Code aussieht, hängt nur von seinem Inhalt ab.</summary>
    protected async Task<(string Svg, byte[] Png)> CodeAsync(string content)
    {
        var response = await Context.APIRequest.PostAsync("/api/generatoren/qr", new()
        {
            DataObject = new { kind = "text", text = content }, Headers = new Dictionary<string, string> { ["Origin"] = Origin },
        });
        Assert.True(response.Ok, await response.TextAsync());
        var code = (await response.JsonAsync<JsonElement>())!;
        return (code.GetProperty("svg").GetString()!, code.GetProperty("png").GetBytesFromBase64());
    }
}
