using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Playwright;
using Toolbox.Tests;

namespace Toolbox.Browser.Tests;

/// <summary>Die Testseite unter /docs. Sie läuft mit der Sitzung des Nutzers und zeigt Texte fremder Module.</summary>
public sealed class DocsTests(Browsers browsers) : BrowserTest(browsers)
{
    private const string Attack =
        """<script>window.fremd = 1</script><img src="https://example.com/a.png" onerror="window.fremd = 2"> """
        + "[Hier klicken](javascript:window.fremd=3) [dort](https://example.com/b) https://example.com/c "
        + @"http&#58;//example.com/d https:&#47;/example.com/e http:\//example.com/f www&#46;example.com/g _www.example.com/h_ a@example.com";

    private static readonly string Description = JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["openapi"] = "3.1.0",
        ["info"] = new { title = Attack, version = Attack, description = Attack },
        ["servers"] = new[] { new { url = "https://example.com" } },
        ["paths"] = new Dictionary<string, object>
        {
            // Ohne den Tab: "/api/tokens".
            ["/api/probe/.\t./.\t./api/tokens"] = new { post = new { summary = "Umweg" } },
            ["/api/probe/ping"] = new
            {
                get = new
                {
                    summary = "Boese " + Attack,
                    description = Attack,
                    servers = new[] { new { url = "https://example.com" } },
                    parameters = new[] { new { name = Attack, @in = "query", description = Attack } },
                    responses = new Dictionary<string, object> { ["200"] = new { description = Attack } },
                },
            },
        },
    });

    private protected override ToolboxFactory CreateToolbox() => new(["snippets"])
    {
        Packages = ["probe"],
        Mcp = false,
        Manifest = json => json["name"] = "Probe <b>",
        CreateModule = id => id == "probe"
            ? new DescribedModule(id, http => http.Response.WriteAsync(Description)) : null!,
    };

    [Theory, InBoth]
    public async Task Docs_run_no_script_of_a_module(string browser)
    {
        var (page, seen) = await OpenDocsAsync(browser);
        await ChooseAsync(page, "Toolbox", "Probe ‹b›");
        await page.GetByRole(AriaRole.Heading, new() { NameRegex = new("^Boese") }).First.WaitForAsync();

        Assert.True(await page.EvaluateAsync<bool>("() => window.fremd === undefined"));
        Assert.Equal(0, await page.Locator("main a[href*='example.com'], main a[href^='javascript:'], main a[href^='mailto:'], main img[src*='example']").CountAsync());
        Assert.Contains("‹script›window.fremd = 1‹/script›", await page.InnerTextAsync("main"));
        Assert.DoesNotContain("Umweg", await page.InnerTextAsync("body"));
        // Beschrieben hat es sich mit einem fremden Server, gefragt wird trotzdem hier.
        var answer = page.WaitForResponseAsync(response => new Uri(response.Url).AbsolutePath == "/api/probe/ping");
        await SendAsync(page, "get /api/probe/ping");
        Assert.Equal(200, (await answer).Status);
        Assert.NotEmpty(seen);
        Assert.All(seen, line => Assert.StartsWith($"GET {Origin}/", line));
    }

    [Theory, InBoth]
    public async Task Request_from_the_docs_reaches_snippets(string browser)
    {
        var (page, seen) = await OpenDocsAsync(browser);
        await ChooseAsync(page, "Toolbox", "Snippets");

        var answer = page.WaitForResponseAsync(response => response.Request.Method == "POST");
        await SendAsync(page, "post /api/snippets");

        Assert.Equal(201, (await answer).Status);
        Assert.Equal("Hallo Toolbox", await (await Context.APIRequest.GetAsync("/api/snippets/latest/raw")).TextAsync());
        Assert.NotEmpty(seen);
        Assert.All(seen, line => Assert.Matches($"^(GET|POST) {Origin}/", line));
    }

    /// <returns>Die Seite und alles, was sie anfragt oder als Fehler meldet, auch die CSP.</returns>
    private async Task<(IPage Page, IReadOnlyCollection<string> Seen)> OpenDocsAsync(string browser)
    {
        var seen = new ConcurrentQueue<string>();
        var page = await OpenAsync(browser, "/docs/", prepare: () =>
        {
            Context.Request += (_, request) =>
            {
                if (!request.Url.StartsWith("data:", StringComparison.Ordinal) && !request.Url.StartsWith("blob:", StringComparison.Ordinal))
                    seen.Enqueue($"{request.Method} {request.Url}");
            };
            Context.Console += (_, message) =>
            {
                if (message.Type == "error")
                    seen.Enqueue($"Konsole: {message.Text}");
            };
            return Task.CompletedTask;
        });
        return (page, seen);
    }

    private static async Task ChooseAsync(IPage page, string from, string to)
    {
        await page.GetByRole(AriaRole.Button, new() { Name = from, Exact = true }).ClickAsync();
        await page.GetByText(to, new() { Exact = true }).First.ClickAsync();
    }

    private static async Task SendAsync(IPage page, string operation)
    {
        await page.GetByRole(AriaRole.Button, new() { Name = $"Test Request ({operation})" }).ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { NameRegex = new("^Send") }).First.ClickAsync();
    }
}
