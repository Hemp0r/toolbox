using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Toolbox.Tests;

public sealed class DocsTests : IDisposable
{
    private readonly ToolboxFactory _factory = new(modules: ["good", "snippets"]);

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/openapi/v1.json")]
    [InlineData("/docs")]
    [InlineData("/docs/scalar.js")]
    public async Task Docs_and_openapi_require_a_session(string path)
    {
        var anonymous = await _factory.CreateAnonymousClient().GetAsync(path, Ct);
        var token = await (await _factory.CreateTokenClient("anna", "good")).GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.StartsWith("https://localhost/login?ReturnUrl=", anonymous.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.Forbidden, token.StatusCode);
    }

    [Fact]
    public async Task Openapi_requires_login_and_lists_module_routes()
    {
        var client = await _factory.CreateSessionClient("anna");

        var json = await client.GetStringAsync("/openapi/v1.json", Ct);

        using var document = JsonDocument.Parse(json);
        var paths = document.RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains("/api/snippets", paths);
        Assert.Contains("/api/tokens", paths);
        Assert.Contains("/api/good/ping", paths);
    }

    [Fact]
    public async Task Docs_page_loads_no_external_scripts()
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await client.GetAsync("/docs/", Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var sources = Regex.Matches(html, "<script[^>]*\\ssrc=\"([^\"]*)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(sources);
        Assert.All(sources, source => Assert.DoesNotContain("//", source));
        foreach (var source in sources)
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(new Uri(response.RequestMessage!.RequestUri!, source), Ct)).StatusCode);
        // Auch was das Skript selbst nachladen will, hält der Browser damit auf.
        var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.StartsWith("default-src 'self';", policy);
        Assert.DoesNotContain("http", policy);
        Assert.DoesNotContain("*", policy);
    }
}
