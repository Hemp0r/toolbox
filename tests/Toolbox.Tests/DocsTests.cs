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
        Assert.Contains("/api/tokens", paths);
        Assert.Contains("/api/good/ping", paths);
    }

    [Theory]
    [InlineData("/api/snippets", "post", "application/json", "content expiresAt pinned title", Skip = "Die Beschreibung von Snippets kommt mit Aufgabe 5 zurück.")]
    [InlineData("/api/snippets/{id}", "patch", "application/json", "expiresAt pinned title", Skip = "Die Beschreibung von Snippets kommt mit Aufgabe 5 zurück.")]
    [InlineData("/api/tokens", "post", "application/json", "access expiresInDays modules name")]
    public async Task Openapi_describes_json_request_bodies(string path, string method, string type, string fields)
    {
        using var document = await OpenApi();

        var schema = RequestSchema(document, path, method, type);

        Assert.Equal(fields.Split(' '), schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
    }

    [Fact(Skip = "Die Beschreibung von Snippets kommt mit Aufgabe 5 zurück.")]
    public async Task Openapi_offers_plain_text_for_new_snippets()
    {
        using var document = await OpenApi();

        var schema = RequestSchema(document, "/api/snippets", "post", "text/plain");

        Assert.Equal("string", schema.GetProperty("type").GetString());
    }

    /// <summary>Nur was der Server wirklich verlangt: sonst füllt die Testseite Felder vor, die etwas ändern.</summary>
    [Theory]
    [InlineData("/api/snippets", "post", "content", Skip = "Die Beschreibung von Snippets kommt mit Aufgabe 5 zurück.")]
    [InlineData("/api/snippets/{id}", "patch", "", Skip = "Die Beschreibung von Snippets kommt mit Aufgabe 5 zurück.")]
    public async Task Openapi_requires_only_what_the_server_requires(string path, string method, string required)
    {
        using var document = await OpenApi();

        var schema = RequestSchema(document, path, method, "application/json");

        var listed = schema.TryGetProperty("required", out var names)
            ? names.EnumerateArray().Select(n => n.GetString()).ToArray()
            : [];
        Assert.Equal(required.Split(' ', StringSplitOptions.RemoveEmptyEntries), listed);
    }

    /// <summary>Ohne Beispiel füllt die Testseite jedes Feld vor, etwa "pinned": true.</summary>
    [Theory]
    [InlineData("/api/snippets", "post", "content", Skip = "Die Beschreibung von Snippets kommt mit Aufgabe 5 zurück.")]
    [InlineData("/api/snippets/{id}", "patch", "title", Skip = "Die Beschreibung von Snippets kommt mit Aufgabe 5 zurück.")]
    public async Task Openapi_example_changes_nothing_unasked(string path, string method, string field)
    {
        using var document = await OpenApi();

        var media = document.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method)
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json");

        Assert.True(media.TryGetProperty("example", out var example), "Kein Beispiel.");
        Assert.Equal([field], example.EnumerateObject().Select(p => p.Name));
    }

    private async Task<JsonDocument> OpenApi()
    {
        var client = await _factory.CreateSessionClient("anna");
        return JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json", Ct));
    }

    private static JsonElement RequestSchema(JsonDocument document, string path, string method, string type)
    {
        var operation = document.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method);
        Assert.True(operation.TryGetProperty("requestBody", out var body), $"{method} {path} hat keinen Body.");
        var schema = body.GetProperty("content").GetProperty(type).GetProperty("schema");
        if (!schema.TryGetProperty("$ref", out var reference))
            return schema;
        var name = reference.GetString()!.Split('/')[^1];
        return document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(name);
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

    /// <summary>Der Name landet in der Adresse der Beschreibung; mit ".." zeigte er auf ein Snippet.</summary>
    [Theory]
    [InlineData("/docs/..%5Capi%5Csnippets%5Clatest%5Craw%3F")]
    [InlineData("/docs/..%2Fapi%2Fsnippets%2Flatest%2Fraw%3F")]
    [InlineData("/docs/v2")]
    [InlineData("/docs/v1%3F")]
    [InlineData("/docs/V1")]
    public async Task Docs_page_exists_only_for_the_own_description(string path)
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("/docs/")]
    [InlineData("/docs/v1")]
    public async Task Docs_page_cannot_be_framed(string path)
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy")).Split("; ");
        Assert.Contains("frame-ancestors 'none'", policy);
        Assert.Contains("base-uri 'none'", policy);
        Assert.Contains("form-action 'self'", policy);
    }
}
