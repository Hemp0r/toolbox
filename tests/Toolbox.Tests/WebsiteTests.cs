using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Toolbox.Host.Endpoints;
using Toolbox.Web;

namespace Toolbox.Tests;

/// <summary>Wie der Kern die Webseite ausliefert; ihr Inhalt wird im Browser geprüft.</summary>
public sealed partial class WebsiteTests : IDisposable
{
    private const string Script = "/_framework/blazor.webassembly.js";

    private const string Policy =
        "default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self'; img-src 'self' data:; "
        + "font-src 'self'; connect-src 'self'; manifest-src 'self'; base-uri 'self'; form-action 'self'; "
        + "frame-src 'self'; frame-ancestors 'none'";

    private readonly ToolboxFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/", "%2F")]
    [InlineData("/tokens", "%2Ftokens")]
    [InlineData("/tokens?a=b", "%2Ftokens%3Fa%3Db")]
    [InlineData("/bilder/groesse", "%2Fbilder%2Fgroesse")]
    [InlineData("/m/neu/a/b.c?d=e", "%2Fm%2Fneu%2Fa%2Fb.c%3Fd%3De")]
    [InlineData("/connect?port=54321&name=a%20b", "%2Fconnect%3Fport%3D54321%26name%3Da%2520b")]
    public async Task Page_without_session_redirects_to_login_and_back(string path, string returnUrl)
    {
        var response = await _factory.CreateAnonymousClient().GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal($"https://localhost/login?ReturnUrl={returnUrl}", response.Headers.Location!.OriginalString);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/teilen")]
    [InlineData("/teilen/x")]
    [InlineData("/tokens")]
    [InlineData("/module")]
    [InlineData("/setup")]
    [InlineData("/connect")]
    [InlineData("/m/neu")]
    [InlineData("/m/neu/a/b.c")]
    public async Task Page_with_session_is_html(string path)
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await client.GetAsync(path, Ct);
        var html = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html; charset=utf-8", response.Content.Headers.ContentType?.ToString());
        Assert.Contains("<base href=\"/\">", html);
        Assert.Contains($"src=\"{Script[1..]}\"", html);
        // Die gesammelten Stile neben den Seiten. Ohne sie fehlte auch der Leiste ihr Aussehen.
        Assert.Contains("href=\"Toolbox.Web.styles.css\"", html);
        // Im Browser sperrt die Content Security Policy alles, was direkt in der Seite steht.
        Assert.DoesNotContain("<style", html);
        Assert.DoesNotContain("style=", html);
        Assert.DoesNotMatch("<script(?![^>]*src=)", html);
        Assert.DoesNotContain("//", html);
        // Benutzen verlängert die Sitzung, und mit Cookie darf nichts in einen Cache.
        Assert.Contains("__Host-toolbox=", Assert.Single(response.Headers.GetValues("Set-Cookie")));
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/teilen")]
    [InlineData("/teilen/x")]
    [InlineData("/tokens")]
    [InlineData("/module")]
    [InlineData("/setup")]
    [InlineData("/connect")]
    [InlineData("/m/neu")]
    [InlineData("/m/neu/a/b.c")]
    [InlineData("/index.html")]
    [InlineData("/app.css")]
    [InlineData("/Toolbox.Web.styles.css")]
    [InlineData(Script)]
    public async Task Everything_has_the_security_headers(string path)
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(Policy, Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("same-origin", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
    }

    /// <summary>
    /// Für Dateien 401 statt Weiterleitung: niemand soll nach dem Login auf einem Skript landen, und
    /// Dutzende Dateien würden sonst die Grenze für Anmeldungen aufbrauchen.
    /// </summary>
    [Theory]
    [InlineData("/index.html")]
    [InlineData("/app.css")]
    [InlineData("/APP.css")]
    [InlineData(Script)]
    [InlineData("/_framework/blazor.webassembly.js.gz")]
    [InlineData("/_framework/Toolbox.Web.wasm")]
    public async Task Files_need_a_session(string path)
    {
        var token = await _factory.CreateTokenClient("anna", "good");

        foreach (var (client, expected) in new[]
        {
            (_factory.CreateAnonymousClient(), HttpStatusCode.Unauthorized),
            (token, HttpStatusCode.Forbidden),
        })
        {
            foreach (var method in new[] { HttpMethod.Get, HttpMethod.Head })
            {
                var response = await client.SendAsync(new HttpRequestMessage(method, path), Ct);

                Assert.Equal(expected, response.StatusCode);
                // Cloudflare merkt sich nach der Endung auch Fehler und Weiterleitungen.
                Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
            }
        }
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/tokens")]
    [InlineData("/module")]
    [InlineData("/setup")]
    [InlineData("/connect")]
    [InlineData("/m/neu")]
    [InlineData("/m/neu/a/b.c")]
    public async Task Page_with_token_is_forbidden(string path)
    {
        var client = await _factory.CreateTokenClient("anna", "good");

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path, Ct)).StatusCode);
    }

    [Theory]
    [InlineData("/api/gibtsnicht")]
    [InlineData("/gibtsnicht")]
    [InlineData("/gibtsnicht.js")]
    [InlineData("/bilder/x.js")]
    [InlineData("/bilder/a/b")]
    [InlineData("/connect/a")]
    [InlineData("/setup/a")]
    [InlineData("/_framework/gibtsnicht.js")]
    [InlineData("/_framework/..%2F..%2Fappsettings.json")]
    public async Task Unknown_path_stays_404(string path)
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    /// <summary>Lesezeichen von vor dem Umzug. Jeder Umzug schaltet seine Weiterleitung ein, indem er seine Zeile in Areas.cs löscht.</summary>
    [Theory]
    [InlineData("bilder", "groesse")]
    [InlineData("dateien", null)]
    [InlineData("dokumente", "metadaten")]
    [InlineData("generatoren", "passwort")]
    public async Task Old_addresses_lead_to_the_module(string id, string? tool)
    {
        var client = await _factory.CreateSessionClient("anna");
        foreach (var path in new[] { $"/{id}", $"/{id}?x=1&y=%C3%A4", tool is null ? $"/{id}/" : $"/{id}/{tool}?x=1" })
        {
            Assert.Equal($"/m{path}", Website.MovedTo(path, []));

            var response = await client.GetAsync(path, Ct);
            if (Areas.All.Any(area => area.Path == id))
            {
                Assert.Null(Website.MovedTo(path));
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                continue;
            }
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal($"/m{path}", response.Headers.Location!.OriginalString);
            Assert.True(response.Headers.CacheControl!.NoStore);
            var anonymous = await _factory.CreateAnonymousClient().GetAsync(path, Ct);
            Assert.Equal($"https://localhost/login?ReturnUrl={Uri.EscapeDataString(path)}", anonymous.Headers.Location!.OriginalString);
        }
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/teilen")]
    [InlineData("/snippets")]
    [InlineData("/m/bilder")]
    [InlineData("/bildern")]
    [InlineData("/bilder/a/b")]
    [InlineData("/bilder/x.js")]
    [InlineData("/bilder/..")]
    [InlineData("/bilder//example.com")]
    [InlineData("//bilder")]
    [InlineData("/bilder\n")]
    [InlineData("https://example.com/bilder")]
    public void Other_addresses_stay(string path) => Assert.Null(Website.MovedTo(path, []));

    [Fact]
    public async Task Files_do_not_renew_the_session()
    {
        var client = await _factory.CreateSessionClient("anna");
        // Auch nicht in der zweiten Hälfte der Zeit, in der ASP.NET Core von sich aus erneuert.
        _factory.Clock.Advance(TimeSpan.FromHours(5));

        foreach (var path in new[] { "/app.css", Script, "/index.html" })
            Assert.False((await client.GetAsync(path, Ct)).Headers.Contains("Set-Cookie"), path);

        _factory.Clock.Advance(TimeSpan.FromHours(4));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Script, Ct)).StatusCode);
    }

    [Fact]
    public async Task Fingerprinted_files_are_cached_only_by_the_browser()
    {
        var client = await _factory.CreateSessionClient("anna");

        // Die Namen der übrigen Dateien stehen in dotnet.js.
        var boot = await client.GetStringAsync("/_framework/dotnet.js", Ct);
        var names = Fingerprinted().Matches(boot).Select(m => m.Value).Distinct().ToList();

        Assert.NotEmpty(names);
        foreach (var name in names)
        {
            var response = await client.GetAsync($"/_framework/{name}", Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            // HttpClient sortiert die Angaben um.
            Assert.Equal("max-age=31536000, private, immutable", response.Headers.CacheControl?.ToString());
        }
    }

    [Fact]
    public async Task Other_files_are_revalidated_and_never_shared()
    {
        var client = await _factory.CreateSessionClient("anna");

        var first = await client.GetAsync(Script, Ct);
        var request = new HttpRequestMessage(HttpMethod.Get, Script);
        request.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        var second = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
        foreach (var response in new[] { first, second })
        {
            Assert.True(response.Headers.CacheControl!.Private);
            Assert.True(response.Headers.CacheControl.NoCache);
            Assert.False(response.Headers.Contains("Set-Cookie"));
        }
    }

    [Theory]
    [InlineData("Accept-Encoding", "gzip", HttpStatusCode.OK, "no-cache, private")]
    [InlineData("Range", "bytes=0-9", HttpStatusCode.PartialContent, "no-cache, private")]
    [InlineData("Range", "bytes=99999999-", HttpStatusCode.RequestedRangeNotSatisfiable, "no-store")]
    [InlineData("If-Match", "\"anders\"", HttpStatusCode.PreconditionFailed, "no-store")]
    public async Task Special_answers_for_files_are_never_shared(
        string header, string value, HttpStatusCode expected, string cache)
    {
        var client = await _factory.CreateSessionClient("anna");
        var request = new HttpRequestMessage(HttpMethod.Get, Script);
        request.Headers.Add(header, value);

        var response = await client.SendAsync(request, Ct);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(cache, response.Headers.CacheControl?.ToString());
        Assert.False(response.Headers.Contains("Set-Cookie"));
        if (header == "Accept-Encoding")
            Assert.Equal(["gzip"], response.Content.Headers.ContentEncoding);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/teilen")]
    [InlineData("/teilen/x")]
    [InlineData("/tokens")]
    [InlineData("/module")]
    [InlineData("/setup")]
    [InlineData("/connect")]
    [InlineData("/m/neu")]
    [InlineData("/m/neu/a/b.c")]
    public async Task Pages_answer_head_requests(string path)
    {
        var head = new HttpRequestMessage(HttpMethod.Head, path);
        var signedIn = await (await _factory.CreateSessionClient("anna")).SendAsync(head, Ct);
        var anonymous = await _factory.CreateAnonymousClient()
            .SendAsync(new HttpRequestMessage(HttpMethod.Head, path), Ct);

        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.Equal(Policy, Assert.Single(signedIn.Headers.GetValues("Content-Security-Policy")));
        Assert.Empty(await signedIn.Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(HttpStatusCode.Redirect, anonymous.StatusCode);
    }

    /// <summary>Ein Link auf "" ginge wegen der Basisadresse immer zur Startseite.</summary>
    [Fact]
    public async Task Reload_link_is_the_one_blazor_handles()
    {
        var client = await _factory.CreateSessionClient("anna");

        Assert.Contains("class=\"reload\"", await client.GetStringAsync("/tokens", Ct));
        Assert.Contains(".reload", await client.GetStringAsync(Script, Ct));
    }

    /// <summary>Cloudflare speichert .js und .css von sich aus; ein Cookie darin bekäme jeder.</summary>
    [Theory]
    [InlineData("/")]
    [InlineData("/teilen")]
    [InlineData("/teilen/x")]
    [InlineData("/tokens")]
    [InlineData("/module")]
    [InlineData("/setup")]
    [InlineData("/connect")]
    [InlineData("/m/neu")]
    [InlineData("/m/neu/a/b.c")]
    [InlineData("/index.html")]
    [InlineData("/app.css")]
    [InlineData(Script)]
    [InlineData("/_framework/gibtsnicht.js")]
    [InlineData("/docs/")]
    [InlineData("/docs/scalar.js")]
    [InlineData("/openapi/v1.json")]
    [InlineData("/api/me")]
    [InlineData("/api/tokens")]
    [InlineData("/login")]
    [InlineData("/health")]
    public async Task No_shared_cache_may_keep_an_answer(string path)
    {
        var anna = await _factory.CreateSessionClient("anna");
        var ended = await _factory.CreateSessionClient("bert");
        // Ein Cookie, das nicht mehr gilt: die Antwort löscht es.
        await (await _factory.CreateSessionClient("bert")).PostAsync("/logout", null, Ct);

        foreach (var client in new[] { anna, ended, _factory.CreateAnonymousClient() })
        {
            var response = await client.GetAsync(path, Ct);

            var cache = response.Headers.CacheControl;
            Assert.NotNull(cache);
            Assert.False(cache.Public);
            Assert.True(cache.NoStore || cache.Private, cache.ToString());
            if (response.Headers.Contains("Set-Cookie"))
                Assert.True(cache.NoStore, cache.ToString());
        }
    }

    [Fact]
    public async Task Login_without_return_path_ends_on_the_start_page()
    {
        var client = _factory.CreateAnonymousClient();
        var challenge = await client.GetAsync("/login", Ct);
        var query = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
        _factory.Authelia.Nonce = query["nonce"];

        var callback = await client.GetAsync(
            $"/signin-oidc?code=the-authorization-code&state={Uri.EscapeDataString(query["state"]!)}", Ct);

        Assert.Equal("/", callback.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/", Ct)).StatusCode);
    }

    /// <summary>Sonst bekämen Module die Bibliotheken der Webseite als gemeinsame Bibliotheken des Kerns.</summary>
    [Fact]
    public void Website_libraries_stay_out_of_the_kernel()
    {
        var dependencies = File.ReadAllText(Path.Combine(
            AppContext.BaseDirectory, "Toolbox.Tests.deps.json"));

        Assert.Contains("Toolbox.Host", dependencies);
        Assert.DoesNotContain("Microsoft.AspNetCore.Components.WebAssembly", dependencies);
        Assert.DoesNotContain("Toolbox.Web", dependencies);
    }

    [GeneratedRegex(@"[\w.-]+\.[a-z0-9]{10}\.(js|wasm)\b")]
    private static partial Regex Fingerprinted();
}
