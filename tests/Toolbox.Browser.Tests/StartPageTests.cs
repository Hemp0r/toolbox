using Microsoft.Playwright;

namespace Toolbox.Browser.Tests;

public sealed class StartPageTests(Browsers browsers) : SnippetsTest(browsers)
{
    // Sonst ginge die Einrichtung vor.
    private Task SetUpAsync() => Toolbox.CompleteSetup("anna");

    [Theory, InBoth]
    public async Task Old_bookmark_leads_to_snippets(string browser)
    {
        var page = await OpenAsync(browser, "/", prepare: async () =>
        {
            await SetUpAsync();
            await AddAsync(new Row("steht schon da"));
        });

        await (await SnippetsAsync(page)).GetByText("steht schon da").WaitForAsync();
        Assert.Equal($"{Origin}/m/snippets", page.Url);
        Assert.Equal("Snippets", await page.Locator("nav a").First.TextContentAsync());
    }

    [Theory, InBoth]
    public async Task Back_does_not_return_to_the_empty_start_page(string browser)
    {
        var page = await OpenAsync(browser, "/generatoren", prepare: SetUpAsync);
        await page.GetByRole(AriaRole.Heading, new() { Level = 1 }).First.WaitForAsync();
        await page.GotoAsync("/");
        await SnippetsAsync(page);

        await page.GoBackAsync();

        await page.WaitForURLAsync($"{Origin}/generatoren");
        await page.GetByRole(AriaRole.Heading, new() { Level = 1 }).First.WaitForAsync();
        Assert.Equal(0, await page.Locator("iframe").CountAsync());
    }
}
