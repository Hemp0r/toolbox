using Microsoft.Playwright;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

public sealed class StartPageTests(Browsers browsers) : BrowserTest(browsers)
{
    private protected override ToolboxFactory CreateToolbox() => new(["snippets"]) { Packages = ["probe"], Mcp = false };

    private static Task SnippetsAsync(IPage page)
        => page.FrameLocator("iframe[title=Snippets]").GetByRole(AriaRole.Textbox, new() { Name = "Neues Snippet" }).WaitForAsync();

    // Sonst ginge die Einrichtung vor.
    private Task SetUpAsync() => Toolbox.CompleteSetup("anna");

    [Theory, InBoth]
    public async Task Old_bookmark_leads_to_snippets(string browser)
    {
        var page = await OpenAsync(browser, "/", prepare: SetUpAsync);

        await SnippetsAsync(page);
        Assert.Equal($"{Origin}/m/snippets", page.Url);
        Assert.Equal("Snippets", await page.Locator("nav a").First.TextContentAsync());
    }

    [Theory, InBoth]
    public async Task Back_does_not_return_to_the_empty_start_page(string browser)
    {
        var page = await OpenAsync(browser, "/tokens", prepare: SetUpAsync);
        await page.GetByRole(AriaRole.Heading, new() { Level = 1 }).First.WaitForAsync();
        await page.GotoAsync("/");
        await SnippetsAsync(page);

        await page.GoBackAsync();

        await page.WaitForURLAsync($"{Origin}/tokens");
        await page.GetByRole(AriaRole.Heading, new() { Level = 1 }).First.WaitForAsync();
        Assert.Equal(0, await page.Locator("iframe").CountAsync());
    }
}
