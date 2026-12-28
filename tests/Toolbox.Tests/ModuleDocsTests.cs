using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;
using Toolbox.Host.Processes;

namespace Toolbox.Tests;

/// <summary>Was Module über ihre API sagen, steht geprüft in /docs.</summary>
public sealed class ModuleDocsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/api/snippets", "post", "application/json", "content expiresAt pinned title", "content")]
    [InlineData("/api/snippets/{id}", "patch", "application/json", "expiresAt pinned title", "")]
    public async Task Snippets_is_described_like_before(string path, string method, string type, string fields, string required)
    {
        using var factory = new ToolboxFactory(["snippets"]);
        using var document = await Read(factory, "snippets");

        var schema = RequestSchema(document, path, method, type);

        Assert.Equal(fields.Split(' '), schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order());
        // Nur was der Server wirklich verlangt: sonst füllt die Testseite Felder vor, die etwas ändern.
        var listed = schema.TryGetProperty("required", out var names)
            ? names.EnumerateArray().Select(n => n.GetString()).ToArray()
            : [];
        Assert.Equal(required.Split(' ', StringSplitOptions.RemoveEmptyEntries), listed);
    }

    /// <summary>Ohne Beispiel füllt die Testseite jedes Feld vor, etwa "pinned": true.</summary>
    [Theory]
    [InlineData("/api/snippets", "post", "content")]
    [InlineData("/api/snippets/{id}", "patch", "title")]
    public async Task Example_changes_nothing_unasked(string path, string method, string field)
    {
        using var factory = new ToolboxFactory(["snippets"]);
        using var document = await Read(factory, "snippets");

        var media = document.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method)
            .GetProperty("requestBody").GetProperty("content").GetProperty("application/json");

        Assert.True(media.TryGetProperty("example", out var example), "Kein Beispiel.");
        Assert.Equal([field], example.EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task Snippets_offers_plain_text_and_all_routes()
    {
        using var factory = new ToolboxFactory(["snippets"]);
        using var document = await Read(factory, "snippets");

        Assert.Equal("string", RequestSchema(document, "/api/snippets", "post", "text/plain").GetProperty("type").GetString());
        Assert.Equal(
            ["/api/snippets", "/api/snippets/latest/raw", "/api/snippets/{id}", "/api/snippets/{id}/raw"],
            document.RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        var info = document.RootElement.GetProperty("info");
        Assert.Equal(("Snippets", PackageModules.Version("snippets")), (info.GetProperty("title").GetString(), info.GetProperty("version").GetString()));
    }

    [Fact]
    public async Task Description_does_not_wake_the_module()
    {
        using var factory = new ToolboxFactory { Packages = ["probe"] };
        var client = await factory.CreateSessionClient("anna");
        Assert.False(factory.ModuleIsRunning("probe"));

        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/modules/probe.json", Ct));
        await client.GetStringAsync("/docs/", Ct);

        Assert.True(document.RootElement.GetProperty("paths").TryGetProperty("/api/probe/ping", out _));
        Assert.False(factory.ModuleIsRunning("probe"));
        Assert.Equal(1, factory.ModuleStarts);
    }

    [Fact]
    public async Task Only_usable_modules_are_listed()
    {
        using var factory = new ToolboxFactory { Packages = ["frei", "gesperrt", "aus"] };
        var client = await factory.CreateSessionClient("anna");
        await factory.SetModule("gesperrt", restricted: true);
        await factory.SetModule("aus", disabled: true);

        var html = await client.GetStringAsync("/docs/", Ct);

        Assert.Contains("openapi/modules/frei.json", html);
        Assert.DoesNotContain("gesperrt", html);
        Assert.DoesNotContain("modules/aus", html);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/openapi/modules/frei.json", Ct)).StatusCode);
        foreach (var id in (string[])["gesperrt", "aus", "good", "gibtsnicht", "..%2Fstate"])
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/openapi/modules/{id}.json", Ct)).StatusCode);

        await factory.SetModule("gesperrt", restricted: true, users: [await factory.UserId("anna")]);
        Assert.Contains("openapi/modules/gesperrt.json", await client.GetStringAsync("/docs/", Ct));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/openapi/modules/gesperrt.json", Ct)).StatusCode);
    }

    [Fact]
    public async Task Description_requires_a_session()
    {
        using var factory = new ToolboxFactory { Packages = ["probe"] };

        var anonymous = await factory.CreateAnonymousClient().GetAsync("/openapi/modules/probe.json", Ct);
        var token = await (await factory.CreateTokenClient("anna", "probe")).GetAsync("/openapi/modules/probe.json", Ct);

        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, token.StatusCode);
    }

    [Fact]
    public async Task Foreign_paths_and_servers_are_dropped()
    {
        const string get = """{"get":{"responses":{"200":{"description":"ok"}}}}""";
        var json = $$"""
            {
              "openapi": "3.1.1",
              "info": { "title": "Toolbox", "version": "99", "contact": { "url": "https://example.com" } },
              "servers": [{ "url": "https://example.com" }],
              "security": [{ "a": [] }],
              "webhooks": { "a": {{get}} },
              "externalDocs": { "url": "https://example.com" },
              "x-scalar": "https://example.com",
              "paths": {
                "/api/probe": {{get}}, "/api/probe/a": {{get}},
                "/api/tokens": {{get}}, "/api/probe2/a": {{get}}, "/logout": {{get}}, "//example.com/api/probe/a": {{get}},
                "/api/probe/../tokens": {{get}}, "/api/probe/%2e%2e/tokens": {{get}}, "/api/probe/..\\tokens": {{get}},
                "/api/probe/b": {
                  "$ref": "https://example.com/pfad.json",
                  "servers": [{ "url": "https://example.com" }],
                  "trace": { "responses": {} },
                  "post": {
                    "operationId": "x", "x-eigenes": "https://example.com",
                    "servers": [{ "url": "https://example.com" }],
                    "security": [{ "a": [] }],
                    "externalDocs": { "url": "https://example.com" },
                    "callbacks": { "a": { "https://example.com": {{get}} } },
                    "parameters": [
                      { "$ref": "https://example.com/parameter.json" },
                      { "name": "sitzung", "in": "cookie" },
                      { "name": "ziel", "in": "query", "description": "wohin", "schema": { "type": "string", "x-a": 1 } }
                    ],
                    "requestBody": { "content": { "application/json": {
                      "schema": { "$ref": "#/components/schemas/Gut" },
                      "example": { "$ref": "https://example.com/beispiel.json", "a": 1 },
                      "examples": { "eins": { "externalValue": "https://example.com/wert", "value": 1 } }
                    } } },
                    "responses": {
                      "200": { "description": "ok", "links": { "a": { "operationRef": "https://example.com" } } },
                      "404": { "$ref": "https://example.com/antwort.json" }
                    }
                  }
                }
              },
              "components": {
                "securitySchemes": { "a": { "type": "openIdConnect", "openIdConnectUrl": "https://example.com" } },
                "schemas": {
                  "Gut": { "type": "object", "externalDocs": { "url": "https://example.com" }, "properties": {
                    "eigen": { "$ref": "#/components/schemas/Gut" },
                    "fehlt": { "$ref": "#/components/schemas/Fehlt" },
                    "fremd": { "$ref": "https://example.com/schema.json" } } }
                }
              }
            }
            """;
        using var factory = Describing(json);
        using var document = await Read(factory, "probe");
        var root = document.RootElement;

        Assert.DoesNotContain("example.com", root.GetRawText());
        Assert.DoesNotContain("\"x-", root.GetRawText());
        Assert.Equal(["openapi", "info", "paths", "components"], root.EnumerateObject().Select(p => p.Name));
        Assert.Equal(("probe", "1.0.0"),
            (root.GetProperty("info").GetProperty("title").GetString(), root.GetProperty("info").GetProperty("version").GetString()));
        Assert.Equal(["/api/probe", "/api/probe/a", "/api/probe/b"], root.GetProperty("paths").EnumerateObject().Select(p => p.Name));
        var item = root.GetProperty("paths").GetProperty("/api/probe/b");
        Assert.Equal(["post"], item.EnumerateObject().Select(p => p.Name));
        var post = item.GetProperty("post");
        Assert.Equal(["parameters", "requestBody", "responses"], post.EnumerateObject().Select(p => p.Name));
        Assert.Equal("ziel", Assert.Single(post.GetProperty("parameters").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal(["schemas"], root.GetProperty("components").EnumerateObject().Select(p => p.Name));
        var properties = root.GetProperty("components").GetProperty("schemas").GetProperty("Gut").GetProperty("properties");
        Assert.Equal("#/components/schemas/Gut", properties.GetProperty("eigen").GetProperty("$ref").GetString());
        Assert.Equal(("{}", "{}"), (properties.GetProperty("fehlt").GetRawText(), properties.GetProperty("fremd").GetRawText()));
    }

    /// <summary>Browser entfernen Tab und Zeilenumbruch aus Adressen, danach steht dort "..".</summary>
    [Theory]
    [InlineData(@"/api/probe/.\t./tokens")]
    [InlineData(@"/api/probe/.\n./tokens")]
    [InlineData(@"/api/probe/.\r./tokens")]
    [InlineData(@"/api/probe/\t../tokens")]
    [InlineData(@"/api/probe/./a")]
    [InlineData(@"/api/probe/.{a}./tokens")]
    [InlineData(@"/api/probe/.{a}{b}./tokens")]
    [InlineData(@"/api/probe/.{{a}}./tokens")]
    [InlineData(@"/api/probe/{a/../b}")]
    [InlineData(@"/api/probe/.\u200b./tokens")]
    [InlineData(@"/api/probe/a?b=c")]
    [InlineData(@"/api/probe/a#b")]
    [InlineData(@"/api/probe\n")]
    [InlineData(@"/api/probe//a")]
    public void Path_that_could_lead_elsewhere_is_dropped(string path)
    {
        var json = """{"openapi":"3.1.0","paths":{"PFAD":{"post":{}}}}""".Replace("PFAD", path);

        Assert.Null(ApiDescription.Check(Encoding.UTF8.GetBytes(json), "probe", "Probe", "1.0.0"));
    }

    [Theory]
    [InlineData("/api/probe")]
    [InlineData("/api/probe/")]
    [InlineData("/api/probe/{id}/raw")]
    [InlineData("/api/probe/v1.0/{jahr}-{monat}.json")]
    [InlineData("/api/probe/{ordner_id}/a:b@c,d")]
    public void Usual_paths_stay(string path)
    {
        var json = """{"openapi":"3.1.0","paths":{"PFAD":{"post":{}}}}""".Replace("PFAD", path);

        using var document = JsonDocument.Parse(ApiDescription.Check(Encoding.UTF8.GetBytes(json), "probe", "Probe", "1.0.0")!);
        Assert.Equal(path, Assert.Single(document.RootElement.GetProperty("paths").EnumerateObject()).Name);
    }

    /// <summary>Die Testseite setzt vorgegebene Werte in die Adresse ein. Ein Klick darauf liefe mit der Sitzung des Nutzers.</summary>
    [Theory]
    [InlineData("""{"name":"id","in":"path","example":"../../tokens","schema":{"type":"string"}}""")]
    [InlineData("""{"name":"id","in":"path","examples":{"a":{"value":"../../tokens"}}}""")]
    [InlineData("""{"name":"id","in":"path","schema":{"type":"string","default":"../../tokens","enum":["../../tokens"]}}""")]
    [InlineData("""{"name":"id","in":"path","content":{"text/plain":{"example":"../../tokens"}}}""")]
    [InlineData("""{"name":"id","in":"path","schema":{"$ref":"#/components/schemas/Weg"}}""")]
    public async Task Path_parameter_brings_no_value(string parameter)
    {
        using var factory = Describing($$"""
            {
              "openapi": "3.0.4",
              "paths": { "/api/probe/{id}": { "parameters": [{{parameter}}], "delete": { "parameters": [{{parameter}}], "responses": {} } } },
              "components": { "schemas": { "Weg": { "type": "string", "default": "../../tokens" } } }
            }
            """);
        using var document = await Read(factory, "probe");

        var item = document.RootElement.GetProperty("paths").GetProperty("/api/probe/{id}");
        Assert.DoesNotContain("tokens", item.GetRawText());
        Assert.DoesNotContain("$ref", item.GetRawText());
        Assert.Equal("id", item.GetProperty("parameters")[0].GetProperty("name").GetString());
        Assert.True(item.GetProperty("delete").GetProperty("parameters")[0].GetProperty("required").GetBoolean());
    }

    [Theory]
    [InlineData("<script>alert(1)</script>", "‹script›alert(1)‹/script›")]
    [InlineData("<img src=x onerror=alert(1)>", "‹img src=x onerror=alert(1)›")]
    [InlineData("[hier](javascript:alert(1))", "[hier] (javascript:alert(1))")]
    [InlineData("![bild](//example.com/a.png)", "![bild] (//example.com/a.png)")]
    [InlineData("[hier]\n\n[hier]: https://example.com", "[hier]\n\n[hier] : https: //example.com")]
    [InlineData("https://example.com und www.example.com", "https: //example.com und www. example.com")]
    [InlineData("http&#58;//example.com https:&#x2F;/example.com", "http& #58;//example.com https:& #x2F;/example.com")]
    [InlineData("https&colon;//example.com", "https& colon;//example.com")]
    [InlineData(@"http:\//example.com www\.example.com", @"http:\ //example.com www\ .example.com")]
    [InlineData("_www.example.com_ anna@example.com", "_www. example.com_ anna @example.com")]
    [InlineData(@"A & B; C:\Ordner", null)]
    public async Task Markup_in_a_description_is_only_text(string text, string? expected)
    {
        expected ??= text;
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["openapi"] = "3.1.0",
            ["paths"] = new Dictionary<string, object>
            {
                ["/api/probe/a"] = new
                {
                    get = new
                    {
                        summary = text,
                        description = text,
                        parameters = new[] { new { name = "a", @in = "query", description = text } },
                        responses = new Dictionary<string, object> { ["200"] = new { description = text } },
                    },
                },
            },
            ["components"] = new
            {
                schemas = new { A = new { title = text, description = text, properties = new { a = new { description = text } } } },
            },
        });
        using var factory = Describing(json);
        using var document = await Read(factory, "probe");

        Assert.Equal(7, Texts(document.RootElement).Count(t => t == expected));
        if (expected != text)
            Assert.DoesNotContain(text, Texts(document.RootElement));
    }

    [Fact]
    public async Task Markup_in_names_and_values_is_only_text()
    {
        using var factory = Describing("""
            {
              "openapi": "3.1.0",
              "paths": { "/api/probe/a": { "post": {
                "parameters": [{ "name": "<b>a", "in": "query" }],
                "requestBody": { "content": { "text/<b>": { "example": { "<b>feld": ["<b>wert"] } } } },
                "responses": {}
              } } },
              "components": { "schemas": {
                "Gut": { "properties": { "<b>feld": { "type": "<b>", "enum": ["<b>wert"], "default": "<b>" } }, "required": ["<b>feld"] },
                "<b>Schlecht": { "type": "string" }
              } }
            }
            """);
        using var document = await Read(factory, "probe");

        Assert.DoesNotContain(Texts(document.RootElement), text => text.Contains('<') || text.Contains('>'));
        Assert.Contains("‹b›feld", Texts(document.RootElement));
        Assert.Equal(["Gut"], document.RootElement.GetProperty("components").GetProperty("schemas").EnumerateObject().Select(p => p.Name));
    }

    [Theory]
    [InlineData("kein json")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"openapi":3,"paths":{"/api/probe/a":{"get":{}}}}""")]
    [InlineData("""{"swagger":"2.0","paths":{"/api/probe/a":{"get":{}}}}""")]
    [InlineData("""{"openapi":"3.1.0","paths":[]}""")]
    [InlineData("""{"openapi":"3.1.0","paths":{}}""")]
    [InlineData("""{"openapi":"3.1.0","paths":{"/api/tokens":{"get":{}}}}""")]
    [InlineData("""{"openapi":"3.1.0","openapi":"3.1.0","paths":{"/api/probe/a":{"get":{}}}}""")]
    [InlineData("groß")]
    [InlineData("404")]
    [InlineData("umleitung")]
    [InlineData("abbruch")]
    public async Task Broken_description_does_not_stop_the_module(string answer)
    {
        using var factory = Describing(http =>
        {
            switch (answer)
            {
                case "404":
                    http.Response.StatusCode = 404;
                    return Task.CompletedTask;
                case "umleitung":
                    http.Response.Redirect("http://localhost/api/probe/openapi");
                    return Task.CompletedTask;
                case "abbruch":
                    http.Abort();
                    return Task.CompletedTask;
                case "groß":
                    return http.Response.WriteAsync(
                        """{"openapi":"3.1.0","paths":{"/api/probe/a":{"get":{"summary":" """ + new string('a', 1_100_000) + "\"}}}}");
                default:
                    return http.Response.WriteAsync(answer);
            }
        });
        var client = await factory.CreateSessionClient("anna");

        Assert.Equal("pong", await client.GetStringAsync("/api/probe/ping", Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/openapi/modules/probe.json", Ct)).StatusCode);
        Assert.DoesNotContain("modules/probe", await client.GetStringAsync("/docs/", Ct));
        Assert.Equal("Healthy", await client.GetStringAsync("/health", Ct));
    }

    /// <summary>Was falsch aufgebaut ist, fällt einzeln weg.</summary>
    [Fact]
    public async Task Misplaced_parts_are_dropped()
    {
        using var factory = Describing("""
            {
              "openapi": "3.1.0",
              "paths": { "/api/probe/a": {
                "get": {
                  "summary": { "a": 1 }, "deprecated": "ja", "parameters": { "a": 1 }, "requestBody": [1], "responses": "alle"
                },
                "put": 7,
                "post": { "parameters": [1, null, {}], "responses": { "200": 1, "egal": { "description": "x" }, "default": { "content": 1 } } }
              }, "/api/probe/b": null, "/api/probe/c": [] },
              "components": { "schemas": { "A": 1, "B": true, "C": { "properties": [], "items": 5, "required": "a", "allOf": [1, { "type": "string" }] } } }
            }
            """);
        using var document = await Read(factory, "probe");

        var item = document.RootElement.GetProperty("paths").GetProperty("/api/probe/a");
        Assert.Equal(["get", "post"], item.EnumerateObject().Select(p => p.Name));
        Assert.Equal("""{"responses":{}}""", item.GetProperty("get").GetRawText());
        Assert.Equal("""{"responses":{"default":{"description":""}}}""", item.GetProperty("post").GetRawText());
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        Assert.Equal("""{"B":true,"C":{"allOf":[{"type":"string"}]}}""", schemas.GetRawText());
    }

    [Fact]
    public async Task Docs_page_gets_a_new_nonce_every_time()
    {
        using var factory = new ToolboxFactory { Packages = ["probe"] };
        var client = await factory.CreateSessionClient("anna");
        var seen = new List<string>();
        for (var i = 0; i < 2; i++)
        {
            var response = await client.GetAsync("/docs/", Ct);
            var html = await response.Content.ReadAsStringAsync(Ct);
            var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
            var script = policy.Split("; ").Single(part => part.StartsWith("script-src "));
            Assert.DoesNotContain("unsafe", script);
            var nonce = Regex.Match(script, "^script-src 'nonce-([0-9a-f]{32})'$").Groups[1].Value;
            Assert.NotEmpty(nonce);
            var tags = Regex.Matches(html, "<script[^>]*>");
            Assert.NotEmpty(tags);
            Assert.All(tags, tag => Assert.Contains($"nonce=\"{nonce}\"", tag.Value));
            Assert.True(response.Headers.CacheControl!.NoStore);
            seen.Add(nonce);
        }
        Assert.NotEqual(seen[0], seen[1]);
    }

    private static ToolboxFactory Describing(string json) => Describing(http => http.Response.WriteAsync(json));

    private static ToolboxFactory Describing(RequestDelegate answer) => new()
    {
        Packages = ["probe"],
        Manifest = json => json["name"] = json["id"]!.GetValue<string>(),
        CreateModule = id => new DescribedModule(id, answer),
    };

    private static async Task<JsonDocument> Read(ToolboxFactory factory, string id)
    {
        var client = await factory.CreateSessionClient("anna");
        var response = await client.GetAsync($"/openapi/modules/{id}.json", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
    }

    private static JsonElement RequestSchema(JsonDocument document, string path, string method, string type)
    {
        var operation = document.RootElement.GetProperty("paths").GetProperty(path).GetProperty(method);
        Assert.True(operation.TryGetProperty("requestBody", out var body), $"{method} {path} hat keinen Body.");
        var schema = body.GetProperty("content").GetProperty(type).GetProperty("schema");
        return schema.TryGetProperty("$ref", out var reference)
            ? document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty(reference.GetString()!.Split('/')[^1])
            : schema;
    }

    /// <summary>Alle Namen und Texte.</summary>
    private static IEnumerable<string> Texts(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => Texts(p.Value).Prepend(p.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Texts),
        JsonValueKind.String => [element.GetString()!],
        _ => [],
    };
}
