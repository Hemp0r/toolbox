using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using Toolbox.Host.Data;
using Toolbox.Host.Share;

namespace Toolbox.Tests;

/// <summary>Was ohne Anmeldung erreichbar ist: nur eigens angemeldete Routen, nur am öffentlichen Port.</summary>
public sealed class PublicSiteTests : IDisposable
{
    private const string NotFoundText = "Diesen Link gibt es nicht oder nicht mehr.";
    private const string Proxy = "10.0.0.1";

    private readonly ToolboxFactory _factory = new(["good", "offen", "snippets", "dateien"]) { Share = true };
    private readonly string _modules = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private int _sender;

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_modules, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record ModuleInfo(string Id, bool Active, string? Error);

    /// <summary>Jede Route des Kerns, der Webseite und der Module, mit allem, womit man hineinkommen könnte.</summary>
    [Theory]
    [InlineData("nichts")]
    [InlineData("Cookie")]
    [InlineData("Token")]
    [InlineData("Host")]
    public async Task Only_public_routes_exist_on_the_public_port(string with)
    {
        var client = with switch
        {
            "Cookie" => await _factory.CreateSessionClient("anna"),
            "Token" => await _factory.CreateTokenClient("anna", "good", "offen", "snippets", "dateien"),
            _ => _factory.CreateAnonymousClient(),
        };
        ToolboxFactory.AtPublicPort(client);
        if (with == "Host")
            client.DefaultRequestHeaders.Host = "toolbox.example.com";
        var open = _factory.Services.GetRequiredService<PublicRoutes>().Endpoints;
        var others = _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Except(open).Cast<RouteEndpoint>().ToList();
        Assert.True(others.Count > 100, $"Nur {others.Count} Routen gefunden.");
        var expected = await (await Send(client, "GET", "/gibt-es-nicht")).Content.ReadAsStringAsync(Ct);

        var requests = others
            .SelectMany(route => (route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } methods
                ? methods : ["GET"]).Select(method => (method, path: PathOf(route.RoutePattern))))
            // Kein Endpunkt, den bearbeitet die Anmeldung selbst.
            .Append(("GET", "/signin-oidc?code=x&state=x"))
            .Append(("GET", "/api/offen/zweimal/x"))
            .ToHashSet();
        Assert.Contains(("GET", "/login"), requests);
        Assert.Contains(("POST", "/mcp"), requests);
        Assert.Contains(("GET", "/app.css"), requests);
        foreach (var (method, path) in requests)
        {
            var response = await Send(client, method, path);

            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{method} {path}: {response.StatusCode}");
            Assert.False(response.Headers.Contains("Set-Cookie"), path);
            Assert.Null(response.Headers.Location);
            if (method != "HEAD")
                Assert.Equal(expected, await response.Content.ReadAsStringAsync(Ct));
        }
    }

    [Fact]
    public async Task Public_route_exists_only_on_the_public_port()
    {
        var session = await _factory.CreateSessionClient("anna");

        Assert.Equal("offen", await _factory.CreatePublicClient().GetStringAsync("/offen", Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await session.GetAsync("/offen", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await session.GetAsync("/api/offen/offen", Ct)).StatusCode);
        var mcp = await _factory.CreateAgentClient("anna", "offen", write: true);
        Assert.Equal(HttpStatusCode.NotFound, (await mcp.GetAsync("/offen", Ct)).StatusCode);
    }

    [Fact]
    public async Task Public_routes_are_not_in_the_docs()
    {
        var session = await _factory.CreateSessionClient("anna");

        using var docs = JsonDocument.Parse(await session.GetStringAsync("/openapi/v1.json", Ct));

        var paths = docs.RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains("/api/offen/teilen", paths);
        Assert.DoesNotContain(paths, path => path.StartsWith("/offen", StringComparison.Ordinal));
    }

    /// <summary>Auch ein Modul bekommt weder Cookie noch Token zu sehen.</summary>
    [Fact]
    public async Task Cookies_and_tokens_do_not_reach_the_public_port()
    {
        var session = ToolboxFactory.AtPublicPort(await _factory.CreateSessionClient("anna"));
        var token = ToolboxFactory.AtPublicPort(await _factory.CreateTokenClient("anna", "offen"));

        Assert.Equal("False||", await session.GetStringAsync("/offen/wer", Ct));
        Assert.Equal("False||", await token.GetStringAsync("/offen/wer", Ct));
    }

    [Fact]
    public async Task Without_address_nothing_is_public()
    {
        using var factory = new ToolboxFactory(["offen"]);
        var session = await factory.CreateSessionClient("anna");

        Assert.Equal(JsonValueKind.Null, (await Share(session)).ValueKind);
        // Ohne Einstellung ist 8082 ein Port wie jeder andere, falls ihn jemand für die normale API benutzt.
        var client = ToolboxFactory.AtPublicPort(session);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/offen", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Share_address_needs_any_login()
    {
        var session = await _factory.CreateSessionClient("anna");
        var token = await _factory.CreateTokenClient("anna", "good");

        Assert.Equal(ToolboxFactory.ShareUrl, (await Share(session)).GetString());
        Assert.Equal(ToolboxFactory.ShareUrl, (await Share(token)).GetString());
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _factory.CreateAnonymousClient().GetAsync("/api/share", Ct)).StatusCode);
    }

    [Theory]
    [InlineData("https://link.example.com/", "https://link.example.com")]
    [InlineData("https://LINK.example.com:8443", "https://link.example.com:8443")]
    public async Task Address_is_normalized(string setting, string address)
    {
        _factory.Settings["Share:Url"] = setting;

        Assert.Equal(address, (await Share(await _factory.CreateSessionClient("anna"))).GetString());
    }

    [Theory]
    [InlineData("Share:Url", "http://link.example.com")]
    [InlineData("Share:Url", "link.example.com")]
    [InlineData("Share:Url", "https://link.example.com/pfad")]
    [InlineData("Share:Url", "https://link.example.com?a=b")]
    [InlineData("Share:Url", "https://link.example.com/?")]
    [InlineData("Share:Url", "https://link.example.com#x")]
    [InlineData("Share:Url", "https://anna@link.example.com")]
    [InlineData("Share:Url", "https://@link.example.com")]
    [InlineData("Share:Url", " ")]
    [InlineData("Share:Port", "0")]
    [InlineData("Share:Port", "65536")]
    [InlineData("Share:Port", "abc")]
    [InlineData("Share:Port", "8080")]
    [InlineData("Share:Port", "8081")]
    public void Broken_settings_stop_the_start(string key, string value)
    {
        _factory.Settings["http_ports"] = "8080";
        _factory.Settings[key] = value;

        var error = Assert.ThrowsAny<Exception>(_factory.CreateAnonymousClient);

        Assert.Contains($"\"{key}\"", error.ToString());
    }

    [Fact]
    public async Task Sixty_requests_per_sender_and_minute()
    {
        var client = _factory.CreatePublicClient();
        for (var i = 0; i < 60; i++)
            Assert.Equal(HttpStatusCode.OK, (await From(client, "203.0.113.1", "/offen")).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await From(client, "203.0.113.1", "/offen")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await From(client, "203.0.113.1", "/unbekannt")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await From(client, "203.0.113.2", "/offen")).StatusCode);
        // Die normale Seite hat damit nichts zu tun.
        Assert.Equal(HttpStatusCode.OK,
            (await From(_factory.CreateAnonymousClient(), "203.0.113.1", "/health")).StatusCode);
        _factory.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.OK, (await From(client, "203.0.113.1", "/offen")).StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Forwarded_sender_counts_only_from_a_known_proxy(bool known)
    {
        _factory.Settings["Proxy:KnownNetworks:0"] = known ? "10.0.0.0/8" : "192.168.0.0/16";
        var client = _factory.CreatePublicClient();
        for (var i = 0; i < 60; i++)
            await From(client, Proxy, "/offen", "198.51.100.1");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await From(client, Proxy, "/offen", "198.51.100.1")).StatusCode);
        Assert.Equal(known ? HttpStatusCode.OK : HttpStatusCode.TooManyRequests,
            (await From(client, Proxy, "/offen", "198.51.100.2")).StatusCode);
    }

    [Theory]
    [InlineData(4096, false, HttpStatusCode.OK)]
    [InlineData(4096, true, HttpStatusCode.OK)]
    [InlineData(4097, false, HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(4097, true, HttpStatusCode.RequestEntityTooLarge)]
    public async Task Body_is_limited(int length, bool chunked, HttpStatusCode status)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/offen")
        {
            Content = new ByteArrayContent(Encoding.ASCII.GetBytes(new string('a', length))),
        };
        request.Headers.TransferEncodingChunked = chunked;

        var response = await _factory.CreatePublicClient().SendAsync(request, Ct);

        Assert.Equal(status, response.StatusCode);
        if (status == HttpStatusCode.OK)
            Assert.Equal($"{length}", await response.Content.ReadAsStringAsync(Ct));
        AssertHeaders(response);
    }

    [Theory]
    [InlineData("/offen", HttpStatusCode.OK)]
    [InlineData("/offen/kopf", HttpStatusCode.OK)]
    [InlineData("/unbekannt", HttpStatusCode.NotFound)]
    [InlineData("/offen/abgelehnt", HttpStatusCode.Conflict)]
    [InlineData("/offen/absturz", HttpStatusCode.InternalServerError)]
    public async Task Every_answer_has_the_protecting_headers(string path, HttpStatusCode status)
    {
        var response = await _factory.CreatePublicClient().GetAsync(path, Ct);

        Assert.Equal(status, response.StatusCode);
        Assert.DoesNotContain("geheim", await response.Content.ReadAsStringAsync(Ct));
        AssertHeaders(response);
    }

    [Fact]
    public async Task Refused_sender_gets_the_protecting_headers()
    {
        var client = _factory.CreatePublicClient();
        for (var i = 0; i < 60; i++)
            await client.GetAsync("/offen", Ct);

        var response = await client.GetAsync("/offen", Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        AssertHeaders(response);
    }

    /// <summary>Sonst verriete die Antwort, ob es etwas gibt, das nur gerade nicht zu sehen ist.</summary>
    [Theory]
    [InlineData("GET", "/offen/weg/ergebnis")]
    [InlineData("GET", "/offen/weg/auswahl")]
    [InlineData("GET", "/offen/weg/problem")]
    [InlineData("GET", "/offen/weg/ausnahme")]
    [InlineData("GET", "/offen/weg/status")]
    [InlineData("DELETE", "/offen")]
    [InlineData("GET", "/")]
    public async Task Every_404_looks_alike(string method, string path)
    {
        var client = _factory.CreatePublicClient();
        var unknown = await client.GetAsync("/unbekannt", Ct);

        var response = await Send(client, method, path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(await unknown.Content.ReadAsStringAsync(Ct), await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HeaderLines(unknown), HeaderLines(response));
        AssertHeaders(response);
    }

    [Fact]
    public async Task Page_for_404_does_not_mention_the_toolbox()
    {
        var response = await _factory.CreatePublicClient().GetAsync("/unbekannt", Ct);

        var html = await response.Content.ReadAsStringAsync(Ct);
        Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Contains(NotFoundText, html);
        Assert.DoesNotContain("toolbox", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href", html);
    }

    [Theory]
    [InlineData("gleichb", "gleicha")]
    [InlineData("offenanonym", "AllowAnonymous")]
    [InlineData("offenlogin", "RequireAuthorization")]
    [InlineData("offenrichtlinie", "RequireAuthorization")]
    [InlineData("offenname", "Ping")]
    [InlineData("offenconstraint", "gibtsnicht")]
    [InlineData("offenwirft", "Testfehler in MapPublicEndpoints")]
    public async Task Module_with_broken_public_routes_is_not_mapped(string id, string error)
    {
        using var factory = new ToolboxFactory(["gleicha", "namea", "offen", id]) { Share = true };
        var session = await factory.CreateSessionClient("anna");
        var client = factory.CreatePublicClient();

        var module = (await session.GetFromJsonAsync<ModuleInfo[]>("/api/modules", Ct))!.Single(m => m.Id == id);
        Assert.False(module.Active);
        Assert.Contains(error, module.Error);
        Assert.Equal(HttpStatusCode.NotFound, (await session.GetAsync($"/api/{id}/ping", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/x", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/gleich/1", null, Ct)).StatusCode);
        Assert.Equal("1", await client.GetStringAsync("/gleich/1", Ct));
        Assert.Equal("offen", await client.GetStringAsync("/offen", Ct));
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/gleicha/ping", Ct)).StatusCode);
    }

    [Fact]
    public async Task Module_id_share_is_reserved()
    {
        using var factory = new ToolboxFactory(["good", "share"]);
        var session = await factory.CreateSessionClient("anna");

        var module = (await session.GetFromJsonAsync<ModuleInfo[]>("/api/modules", Ct))!.Single(m => m.Id == "share");

        Assert.Contains("reserviert", module.Error);
    }

    [Fact]
    public async Task Only_a_session_may_make_something_public()
    {
        var session = await _factory.CreateSessionClient("anna");
        var token = await _factory.CreateTokenClient("anna", "offen");
        var agent = await _factory.CreateMcpClient("anna", "offen", write: true);

        var allowed = await session.PostAsync("/api/offen/teilen", null, Ct);
        var refused = await token.PostAsync("/api/offen/teilen", null, Ct);
        var refusedAgent = await agent.CallToolAsync("offen_share", cancellationToken: Ct);

        const string reason = "Ohne Login erreichbar machen geht nur auf der Webseite.";
        Assert.Equal("erlaubt", await allowed.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(reason, await Detail(refused));
        Assert.True(refusedAgent.IsError);
        Assert.Equal(reason, Assert.IsType<TextContentBlock>(Assert.Single(refusedAgent.Content)).Text);
    }

    [Fact]
    public async Task Without_address_nothing_can_be_made_public()
    {
        using var factory = new ToolboxFactory(["offen"]);
        var session = await factory.CreateSessionClient("anna");

        var response = await session.PostAsync("/api/offen/teilen", null, Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Dafür fehlt die Einstellung Share__Url.", await Detail(response));
    }

    [Fact]
    public async Task Modules_learn_whether_a_user_is_active()
    {
        var session = await _factory.CreateSessionClient("anna");
        var berta = (await (await _factory.CreateSessionClient("berta")).GetFromJsonAsync<JsonElement>("/api/me", Ct))
            .GetProperty("id").GetGuid();

        Assert.True(await IsActive(berta));
        Assert.False(await IsActive(Guid.NewGuid()));
        await SetDisabled(berta, true);
        Assert.False(await IsActive(berta));
        await SetDisabled(berta, false);
        Assert.True(await IsActive(berta));

        Task<bool> IsActive(Guid id) => session.GetFromJsonAsync<bool>($"/api/offen/aktiv/{id}", Ct);
    }

    /// <summary>Mit echtem Kestrel, denn der Testserver öffnet keine Ports und setzt LocalPort nicht selbst.</summary>
    [Theory]
    [InlineData(true, "http_ports")]
    [InlineData(false, "http_ports")]
    [InlineData(true, "urls")]
    public async Task Without_address_the_port_stays_closed(bool enabled, string setting)
    {
        var (normal, mcp, open) = (RunningHost.FreePort(), RunningHost.FreePort(), RunningHost.FreePort());
        await using var host = await RunningHost.StartAsync(normal, setting,
        [
            $"--Share:Port={open}", $"--Mcp:Port={mcp}", "--Mcp:AllowedNetworks:0=192.168.1.20",
            $"--Modules:Paths:0={ModuleFolders.CreateRoot(_modules, "offen")}",
            .. enabled ? [$"--Share:Url={ToolboxFactory.ShareUrl}"] : Array.Empty<string>(),
        ]);
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { DefaultRequestHeaders = { { "Accept-Language", "de" } } };

        if (!enabled)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync($"http://127.0.0.1:{open}/", Ct));
            return;
        }
        // Kopfzeilen ändern nichts daran, an welchem Port die Anfrage ankam.
        foreach (var name in new[] { $"127.0.0.1:{normal}", "toolbox.example.com", "link.example.com." })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{open}/health");
            request.Headers.Host = name;
            request.Headers.Add("X-Forwarded-Port", $"{normal}");
            var response = await http.SendAsync(request, Ct);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Contains(NotFoundText, await response.Content.ReadAsStringAsync(Ct));
            AssertHeaders(response);
        }
        using var forged = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{normal}/health");
        forged.Headers.Host = $"link.example.com:{open}";
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(forged, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync($"http://127.0.0.1:{mcp}/health", Ct)).StatusCode);

        // Ohne Route liest niemand den Body, und seine Grenze verrät nichts.
        foreach (var (path, status) in new[] { ("offen", HttpStatusCode.RequestEntityTooLarge), ("x", HttpStatusCode.NotFound) })
        {
            using var large = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{open}/{path}")
            {
                Content = new ByteArrayContent(new byte[5000]),
            };
            large.Headers.TransferEncodingChunked = true;
            var refused = await http.SendAsync(large, Ct);
            Assert.Equal(status, refused.StatusCode);
            AssertHeaders(refused);
        }
    }

    /// <summary>Sonst könnte jeder das Log mit Fehlern füllen, die keine der Toolbox sind.</summary>
    [Theory]
    [InlineData("/offen", 400)]
    [InlineData("/x", 404)]
    public async Task Broken_body_is_refused_without_an_error_in_the_log(string path, int status)
    {
        var (normal, open) = (RunningHost.FreePort(), RunningHost.FreePort());
        await using var host = await RunningHost.StartAsync(normal, "http_ports",
            $"--Share:Port={open}", $"--Share:Url={ToolboxFactory.ShareUrl}", $"--Modules:Paths:0={ModuleFolders.CreateRoot(_modules, "offen")}");
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, open, Ct);
        var stream = tcp.GetStream();

        await stream.WriteAsync(
            Encoding.ASCII.GetBytes($"POST {path} HTTP/1.1\r\nHost: x\r\nTransfer-Encoding: chunked\r\n\r\nkaputt\r\n"), Ct);
        var response = await new StreamReader(stream).ReadToEndAsync(Ct);

        Assert.StartsWith($"HTTP/1.1 {status} ", response);
        Assert.Contains("Cache-Control: no-store", response);
        // Das Log kommt mit Verzögerung an, nach dem Beenden ist es vollständig.
        await host.StopAsync();
        Assert.Contains(host.Log, line => line.Contains("Application is shutting down"));
        Assert.DoesNotContain(host.Log, line => line.Contains("\"LogLevel\":\"Error\""));
    }

    private async Task<HttpResponseMessage> Send(HttpClient client, string method, string path)
    {
        // Jedes Mal ein anderer Absender, sonst antwortet bald nur noch die Grenze.
        var sender = ++_sender;
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Add(ToolboxFactory.RemoteAddressHeader, $"203.{sender >> 16}.{(sender >> 8) & 255}.{sender & 255}");
        return await client.SendAsync(request, Ct);
    }

    private static Task<HttpResponseMessage> From(HttpClient client, string address, string path, string? forwarded = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(ToolboxFactory.RemoteAddressHeader, address);
        if (forwarded is not null)
            request.Headers.Add("X-Forwarded-For", forwarded);
        return client.SendAsync(request, Ct);
    }

    /// <summary>Eine Adresse, die auf die Route passt: jeder Parameter bekommt einen Wert nach seiner Regel.</summary>
    private static string PathOf(RoutePattern pattern)
        => "/" + string.Join('/', pattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
        {
            RoutePatternLiteralPart literal => literal.Content,
            RoutePatternSeparatorPart separator => separator.Content,
            RoutePatternParameterPart { ParameterPolicies: var rules }
                when rules.Any(rule => rule.Content == "guid") => $"{Guid.Empty}",
            RoutePatternParameterPart { ParameterPolicies: var rules }
                when rules.Any(rule => Regex.IsMatch(rule.Content ?? "", "^(int|long|min|range)")) => "1",
            _ => "x",
        }))));

    private static void AssertHeaders(HttpResponseMessage response)
    {
        Assert.Equal("no-store", Header("Cache-Control"));
        Assert.Equal("nosniff", Header("X-Content-Type-Options"));
        Assert.Equal("noindex", Header("X-Robots-Tag"));
        Assert.Equal("no-referrer", Header("Referrer-Policy"));
        Assert.Equal("DENY", Header("X-Frame-Options"));
        Assert.Equal("default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; base-uri 'none'; "
            + "form-action 'none'; frame-ancestors 'none'", Header("Content-Security-Policy"));

        string Header(string name) => Assert.Single(response.Headers.GetValues(name));
    }

    private static IEnumerable<string> HeaderLines(HttpResponseMessage response)
        => response.Headers.Concat(response.Content.Headers).Select(h => $"{h.Key}: {string.Join(',', h.Value)}").Order();

    private static async Task<JsonElement> Share(HttpClient client)
        => (await client.GetFromJsonAsync<JsonElement>("/api/share", Ct)).GetProperty("address");

    private static async Task<string?> Detail(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("detail").GetString();

    private async Task SetDisabled(Guid id, bool disabled)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        (await db.Users.FindAsync([id], Ct))!.Disabled = disabled;
        await db.SaveChangesAsync(Ct);
    }
}
