using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;

namespace Toolbox.Tests;

public sealed class SessionTests : IDisposable
{
    private readonly ToolboxFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Me(Guid Id, string Name);

    [Theory]
    [InlineData("/api/me")]
    [InlineData("/api/good/ping")]
    [InlineData("/api/modules")]
    [InlineData("/api/gibtesnicht")]
    public async Task Anonymous_api_call_returns_401_problem_details(string path)
    {
        var response = await _factory.CreateAnonymousClient().GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(["nosniff"], response.Headers.GetValues("X-Content-Type-Options"));
    }

    [Fact]
    public async Task Anonymous_docs_redirects_to_login()
    {
        var response = await _factory.CreateAnonymousClient().GetAsync("/docs", Ct);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("https://localhost/login?ReturnUrl=%2Fdocs", response.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Session_can_open_docs()
    {
        var client = await _factory.CreateSessionClient("anna");

        var redirect = await client.GetAsync("/docs", Ct);
        var response = await client.GetAsync(new Uri(redirect.RequestMessage!.RequestUri!, redirect.Headers.Location!), Ct);

        Assert.Equal("docs/", redirect.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Session_cookie_is_host_bound_secure_and_http_only()
    {
        var response = await _factory.CreateAnonymousClient().GetAsync("/test/login?name=anna", Ct);

        var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie")).ToLowerInvariant();
        Assert.StartsWith("__host-toolbox=", cookie);
        Assert.Contains("; secure", cookie);
        Assert.Contains("; httponly", cookie);
        Assert.Contains("; samesite=lax", cookie);
        Assert.Contains("; path=/", cookie);
        Assert.DoesNotContain("domain=", cookie);
    }

    [Fact]
    public async Task Same_subject_reuses_user()
    {
        var client = await _factory.CreateSessionClient("anna");
        var first = await client.GetFromJsonAsync<Me>("/api/me", Ct);

        await client.GetAsync("/test/login?sub=anna&name=anna2", Ct);
        var second = await client.GetFromJsonAsync<Me>("/api/me", Ct);

        Assert.Equal("anna", first!.Name);
        Assert.Equal("anna2", second!.Name);
        Assert.Equal(first.Id, second.Id);
        await WithDatabase(async db => Assert.Equal("anna2", (await db.Users.SingleAsync(Ct)).Name));
    }

    [Fact]
    public async Task Disabled_user_is_rejected_immediately()
    {
        var client = await _factory.CreateSessionClient("anna");

        await WithDatabase(db => db.Users.ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true), Ct));

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me", Ct)).StatusCode);
        var login = await client.GetAsync("/test/login?name=anna", Ct);
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
    }

    [Fact]
    public async Task New_session_stamp_invalidates_old_cookie()
    {
        var client = await _factory.CreateSessionClient("anna");

        var stamp = Guid.NewGuid();
        await WithDatabase(db => db.Users.ExecuteUpdateAsync(u => u.SetProperty(x => x.SessionStamp, stamp), Ct));

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Session_expires_after_8_hours_idle()
    {
        var client = await _factory.CreateSessionClient("anna");

        // Zusammen mehr als 8 Stunden, aber nie so lange am Stück ohne Nutzung.
        _factory.Clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me", Ct)).StatusCode);
        _factory.Clock.Advance(TimeSpan.FromHours(7));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me", Ct)).StatusCode);

        _factory.Clock.Advance(TimeSpan.FromHours(8) + TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Session_ends_7_days_after_login_even_if_used()
    {
        var client = await _factory.CreateSessionClient("anna");

        for (var hours = 0; hours < 7 * 24 - 6; hours += 6)
        {
            _factory.Clock.Advance(TimeSpan.FromHours(6));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me", Ct)).StatusCode);
        }
        _factory.Clock.Advance(TimeSpan.FromHours(6) - TimeSpan.FromSeconds(2));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me", Ct)).StatusCode);
        _factory.Clock.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me", Ct)).StatusCode);
        // Neu anmelden geht sofort.
        await client.GetAsync("/test/login?name=anna", Ct);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("irgendwann")]
    public async Task Cookie_without_login_time_is_invalid(string? loginTime)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var principal = (await scope.ServiceProvider.GetRequiredService<UserSessions>()
            .CreateAsync(FakeAuthelia.Issuer, "anna", "anna", null, Ct))!;
        var identity = (ClaimsIdentity)principal.Identity!;
        foreach (var claim in identity.FindAll("login").ToList())
            identity.RemoveClaim(claim);
        if (loginTime is not null)
            identity.AddClaim(new Claim("login", loginTime));

        const string scheme = CookieAuthenticationDefaults.AuthenticationScheme;
        var now = _factory.Clock.GetUtcNow();
        var cookie = _factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme)
            .TicketDataFormat.Protect(new AuthenticationTicket(
                principal, new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now.AddHours(8) }, scheme));

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await WithCookie($"__Host-toolbox={cookie}").GetAsync("/api/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Session_survives_restart()
    {
        var data = Directory.CreateTempSubdirectory("toolbox-restart-").FullName;
        try
        {
            string cookie;
            using (var before = new ToolboxFactory(dataDirectory: data))
            {
                var login = await before.CreateAnonymousClient().GetAsync("/test/login?name=anna", Ct);
                cookie = Assert.Single(login.Headers.GetValues("Set-Cookie")).Split(';')[0];
            }

            using var after = new ToolboxFactory(dataDirectory: data);
            var client = after.CreateAnonymousClient();
            client.DefaultRequestHeaders.Add("Cookie", cookie);

            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me", Ct)).StatusCode);
            Assert.NotEmpty(Directory.GetFiles(Path.Combine(data, "keys"), "*.xml"));
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
    }

    [Theory]
    [InlineData("Origin", "https://evil.example")]
    [InlineData("Origin", "https://localhost:8443")]
    [InlineData("Origin", "null")]
    [InlineData("Sec-Fetch-Site", "cross-site")]
    [InlineData("Sec-Fetch-Site", "same-site")]
    public async Task Foreign_origin_post_is_rejected(string header, string value)
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await Post(client, "/logout", header, value);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Theory]
    [InlineData("Origin", "https://localhost")]
    [InlineData("Origin", "https://localhost:443")]
    [InlineData("Sec-Fetch-Site", "same-origin")]
    [InlineData("Sec-Fetch-Site", "none")]
    [InlineData("User-Agent", "curl")]
    public async Task Same_origin_post_is_accepted(string header, string value)
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await Post(client, "/logout", header, value);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    /// <summary>So fragt die Seite eines Moduls, wenn sie den Rahmen umgeht. WebKit schickt dabei das Cookie mit.</summary>
    [Theory]
    [InlineData("/api/me", "cross-site", "image", HttpStatusCode.Forbidden)]
    [InlineData("/api/me", "cross-site", "script", HttpStatusCode.Forbidden)]
    [InlineData("/api/me", "cross-site", "iframe", HttpStatusCode.Forbidden)]
    [InlineData("/login", "cross-site", "image", HttpStatusCode.Forbidden)]
    [InlineData("/M-FILES/x/y.js", "cross-site", "script", HttpStatusCode.NotFound)]
    [InlineData("/api/me", "cross-site", "document", HttpStatusCode.OK)]
    [InlineData("/api/me", "same-origin", "image", HttpStatusCode.OK)]
    [InlineData("/api/me", "cross-site", "empty", HttpStatusCode.OK)]
    public async Task Foreign_pages_cannot_embed_anything(string path, string site, string dest, HttpStatusCode expected)
    {
        var client = await _factory.CreateSessionClient("anna");
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Sec-Fetch-Site", site);
        request.Headers.Add("Sec-Fetch-Dest", dest);

        Assert.Equal(expected, (await client.SendAsync(request, Ct)).StatusCode);
    }

    // Die Herkunft zählt bei Bearer nicht, dafür gilt dann auch das Cookie nicht.
    [Theory]
    [InlineData("Bearer egal")]
    [InlineData("bearer egal")]
    [InlineData("Bearer")]
    public async Task Bearer_post_skips_origin_check_but_never_uses_the_cookie(string authorization)
    {
        var client = await _factory.CreateSessionClient("anna");
        var request = new HttpRequestMessage(HttpMethod.Post, "/logout");
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "cross-site");

        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    /// <summary>Eine Weiterleitung führte zu keinem Ziel und verbrauchte einen Login-Versuch.</summary>
    [Theory]
    [InlineData("POST", "/logout", HttpStatusCode.Unauthorized)]
    [InlineData("DELETE", "/gibtsnicht", HttpStatusCode.Unauthorized)]
    [InlineData("HEAD", "/docs", HttpStatusCode.Redirect)]
    public async Task Only_reading_requests_are_sent_to_login(string method, string path, HttpStatusCode expected)
    {
        var response = await _factory.CreateAnonymousClient()
            .SendAsync(new HttpRequestMessage(new HttpMethod(method), path), Ct);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(expected == HttpStatusCode.Redirect, response.Headers.Location is not null);
    }

    [Fact]
    public async Task Logout_clears_cookie()
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await client.PostAsync("/logout", null, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.StartsWith("__Host-toolbox=;", Assert.Single(response.Headers.GetValues("Set-Cookie")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Logout_ends_every_session_of_the_user_but_no_token()
    {
        var login = await _factory.CreateAnonymousClient().GetAsync("/test/login?name=anna", Ct);
        var cookie = Assert.Single(login.Headers.GetValues("Set-Cookie")).Split(';')[0];
        var copied = WithCookie(cookie);
        var otherDevice = await _factory.CreateSessionClient("anna");
        var token = await _factory.CreateTokenClient("anna", "good");
        var bert = await _factory.CreateSessionClient("bert");
        Assert.Equal(HttpStatusCode.OK, (await copied.GetAsync("/api/me", Ct)).StatusCode);
        _factory.Clock.Advance(TimeSpan.FromHours(5));

        var response = await WithCookie(cookie).PostAsync("/logout", null, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        // Nur gelöscht, nicht zugleich erneuert.
        Assert.StartsWith("__Host-toolbox=;", Assert.Single(response.Headers.GetValues("Set-Cookie")));
        Assert.Equal(HttpStatusCode.Unauthorized, (await copied.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await otherDevice.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await token.GetAsync("/api/good/ping", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await bert.GetAsync("/api/me", Ct)).StatusCode);
        var again = await _factory.CreateSessionClient("anna");
        Assert.Equal(HttpStatusCode.OK, (await again.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Token_cannot_log_out_its_user()
    {
        var session = await _factory.CreateSessionClient("anna");
        var token = await _factory.CreateTokenClient("anna", "good");

        var response = await token.PostAsync("/logout", null, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Login_cookies_are_host_bound_and_removed_after_login()
    {
        var client = _factory.CreateAnonymousClient();

        var challenge = await client.GetAsync("/login", Ct);
        var query = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
        _factory.Authelia.Nonce = query["nonce"];
        var callback = await client.GetAsync(
            $"/signin-oidc?code=the-authorization-code&state={Uri.EscapeDataString(query["state"]!)}", Ct);

        var set = challenge.Headers.GetValues("Set-Cookie").ToList();
        Assert.Equal(2, set.Count);
        var removed = callback.Headers.GetValues("Set-Cookie")
            .Where(c => !c.StartsWith("__Host-toolbox=", StringComparison.Ordinal)).ToList();
        Assert.Equal(set.Select(Name).Order(), removed.Select(Name).Order());
        // Ein Browser nimmt "__Host-" nur mit Secure und Path=/ an, auch beim Löschen.
        foreach (var cookie in set.Concat(removed))
        {
            Assert.StartsWith("__Host-", cookie);
            var attributes = cookie.ToLowerInvariant().Split("; ").Skip(1).ToList();
            Assert.Contains("path=/", attributes);
            Assert.Contains("secure", attributes);
            Assert.Contains("httponly", attributes);
            Assert.Contains("samesite=lax", attributes);
            Assert.DoesNotContain(attributes, a => a.StartsWith("domain", StringComparison.Ordinal));
        }
        Assert.All(removed, c => Assert.Contains("expires=Thu, 01 Jan 1970", c));

        static string Name(string cookie) => cookie.Split('=')[0];
    }

    /// <summary>Mit Path=/ gehen sie bei jeder Anfrage mit; zu viele davon weist der Proxy ab.</summary>
    [Fact]
    public async Task Cookies_of_aborted_logins_do_not_pile_up()
    {
        var jar = new Dictionary<string, string> { ["fremd"] = "x" };
        for (var i = 0; i < 40; i++)
        {
            var response = await WithCookie(string.Join("; ", jar.Select(c => $"{c.Key}={c.Value}")))
                .GetAsync("/login", Ct);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            foreach (var cookie in response.Headers.GetValues("Set-Cookie"))
            {
                var pair = cookie.Split(';')[0].Split('=', 2);
                if (cookie.Contains("expires=Thu, 01 Jan 1970"))
                {
                    Assert.Contains("; path=/; secure", cookie);
                    jar.Remove(pair[0]);
                }
                else
                    jar[pair[0]] = pair[1];
            }
            // Fünf Anmeldungen nebeneinander, etwa in mehreren Tabs, bleiben möglich.
            Assert.InRange(jar.Count, 1 + 2, 1 + 12);
            if (i == 4)
                Assert.Equal(1 + 10, jar.Count);
            _factory.Clock.Advance(TimeSpan.FromSeconds(4));
        }

        // nginx erlaubt 8 KiB je Kopfzeile.
        Assert.InRange(jar.Sum(c => c.Key.Length + c.Value.Length + 3), 1, 6 * 1024);
    }

    [Theory]
    [InlineData("/login")]
    [InlineData("/LOGIN/")]
    [InlineData("/signin-oidc?code=abc&state=erfunden")]
    [InlineData("/Signin-Oidc?code=abc&state=erfunden")]
    public async Task Twenty_first_login_request_per_minute_returns_429(string path)
    {
        _factory.Settings["Proxy:KnownNetworks:0"] = "10.0.0.0/8";
        var session = await _factory.CreateSessionClient("anna");
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.Redirect, (await From("198.51.100.1", "/login")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest,
                (await From("198.51.100.1", "/signin-oidc?code=abc&state=erfunden")).StatusCode);
        }
        var asked = _factory.Authelia.Requests;

        var response = await From("198.51.100.1", path);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(asked, _factory.Authelia.Requests);
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await From("198.51.100.2", "/login")).StatusCode);
        // Weitere Versuche verlängern die Sperre nicht.
        _factory.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Redirect, (await From("198.51.100.1", "/login")).StatusCode);
    }

    [Fact]
    public async Task Parallel_logins_from_one_ipv6_network_share_the_limit()
    {
        _factory.Settings["Proxy:KnownNetworks:0"] = "10.0.0.0/8";

        var responses = await Task.WhenAll(
            Enumerable.Range(1, 30).Select(i => From($"2001:db8:1:2::{i}", "/login")));

        Assert.Equal(20, responses.Count(r => r.StatusCode == HttpStatusCode.Redirect));
        Assert.Equal(10, responses.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
        Assert.Equal(HttpStatusCode.Redirect, (await From("2001:db8:1:3::1", "/login")).StatusCode);
    }

    private Task<HttpResponseMessage> From(string sender, string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add(ToolboxFactory.RemoteAddressHeader, "10.1.2.3");
        request.Headers.Add("X-Forwarded-For", sender);
        return _factory.CreateAnonymousClient().SendAsync(request, Ct);
    }

    private HttpClient WithCookie(string cookie)
    {
        var client = _factory.CreateDefaultClient(new Uri("https://localhost"));
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        return client;
    }

    [Fact]
    public async Task Login_returns_503_when_authelia_is_down()
    {
        var client = await _factory.CreateSessionClient("anna");
        _factory.Authelia.Down = true;

        var response = await client.GetAsync("/login", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("nicht erreichbar", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Login_works_again_when_authelia_is_back()
    {
        var client = _factory.CreateAnonymousClient();
        _factory.Authelia.Down = true;
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/login", Ct)).StatusCode);

        _factory.Authelia.Down = false;

        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/login", Ct)).StatusCode);
    }

    [Fact]
    public async Task Login_returns_503_when_authelia_goes_down_later()
    {
        var client = _factory.CreateAnonymousClient();
        Assert.Equal(HttpStatusCode.Redirect, (await client.GetAsync("/login", Ct)).StatusCode);

        _factory.Authelia.Down = true;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/login", Ct)).StatusCode);
    }

    [Fact]
    public async Task Login_returns_503_promptly_when_authelia_hangs()
    {
        var client = _factory.CreateAnonymousClient();
        _factory.Authelia.Hangs = true;

        var watch = Stopwatch.StartNew();
        var response = await client.GetAsync("/login", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task Login_with_pushed_authorization_request_works()
    {
        _factory.Authelia.OffersPar = true;
        var client = _factory.CreateAnonymousClient();

        var challenge = await client.GetAsync("/login", Ct);

        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        var location = challenge.Headers.Location!;
        Assert.Equal(["client_id", "request_uri"],
            QueryHelpers.ParseQuery(location.Query).Keys.Where(k => !k.StartsWith("x-client", StringComparison.Ordinal)).Order());
        Assert.DoesNotContain(FakeAuthelia.ClientSecret, location.AbsoluteUri);
        var pushed = _factory.Authelia.Pushed;
        _factory.Authelia.Nonce = pushed["nonce"];
        var callback = await client.GetAsync(
            $"/signin-oidc?code=the-authorization-code&state={Uri.EscapeDataString(pushed["state"])}", Ct);
        Assert.Equal("/", callback.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Theory]
    [InlineData("falsches-geheimnis", false)]
    [InlineData(FakeAuthelia.ClientSecret, true)]
    public async Task Login_returns_503_when_the_pushed_authorization_request_fails(string secret, bool broken)
    {
        _factory.Settings["Auth:ClientSecret"] = secret;
        _factory.Authelia.OffersPar = true;
        _factory.Authelia.ParBroken = broken;

        var response = await _factory.CreateAnonymousClient().GetAsync("/login", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Authelia", await response.Content.ReadAsStringAsync(Ct));
        Assert.False(response.Headers.Contains("Set-Cookie"));
        var log = string.Join('\n', _factory.LogMessages);
        Assert.Contains("Anmeldung bei Authelia nicht möglich", log);
        Assert.DoesNotContain(secret, log);
    }

    [Fact]
    public async Task Oidc_login_creates_session_for_preferred_username()
    {
        var client = _factory.CreateAnonymousClient();

        var (callback, query) = await LoginThroughAuthelia(client, "/api/me");

        Assert.Equal("code", query["response_type"]);
        Assert.Equal("openid profile", query["scope"]);
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal("https://localhost/signin-oidc", query["redirect_uri"]);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal("/api/me", callback.Headers.Location!.OriginalString);
        // Die Sitzung darf nicht schon mit dem ID-Token enden.
        _factory.Clock.Advance(TimeSpan.FromHours(1));
        var me = await client.GetFromJsonAsync<Me>("/api/me", Ct);
        Assert.Equal("anna", me!.Name);
        await WithDatabase(async db =>
        {
            var user = await db.Users.SingleAsync(Ct);
            Assert.Equal((FakeAuthelia.Issuer, "sub-anna"), (user.Issuer, user.Subject));
        });
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("/\t/evil.example")]
    [InlineData("/ü")]
    [InlineData("docs")]
    [InlineData("")]
    public async Task Login_never_redirects_to_foreign_url(string returnUrl)
    {
        var client = _factory.CreateAnonymousClient();

        var (callback, _) = await LoginThroughAuthelia(client, returnUrl);

        Assert.Equal("/", callback.Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Disabled_user_gets_403_from_authelia_callback()
    {
        var client = await _factory.CreateSessionClient("anna");
        await WithDatabase(db => db.Users.ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true), Ct));
        _factory.Authelia.Subject = "anna";

        var (callback, _) = await LoginThroughAuthelia(client, "/docs");

        Assert.Equal(HttpStatusCode.Forbidden, callback.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Cancelled_login_returns_400()
    {
        var client = _factory.CreateAnonymousClient();
        var challenge = await client.GetAsync("/login", Ct);
        var state = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query)["state"].ToString();

        var response = await client.GetAsync(
            $"/signin-oidc?error=access_denied&state={Uri.EscapeDataString(state)}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Callback_without_login_returns_400()
    {
        var response = await _factory.CreateAnonymousClient().GetAsync("/signin-oidc?code=abc&state=erfunden", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Authelia_cannot_end_a_session_through_a_link()
    {
        var client = await _factory.CreateSessionClient("anna");

        await client.GetAsync("/signout-oidc", Ct);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Login_logs_no_secrets()
    {
        var client = _factory.CreateAnonymousClient();

        var (callback, _) = await LoginThroughAuthelia(client, "/docs");
        await client.GetAsync("/api/me", Ct);

        var cookie = callback.Headers.GetValues("Set-Cookie")
            .Single(c => c.StartsWith("__Host-toolbox=", StringComparison.Ordinal))
            .Split(';')[0].Split('=')[1];
        var log = string.Join('\n', _factory.LogMessages);
        Assert.NotEmpty(log);
        Assert.DoesNotContain(cookie, log);
        Assert.DoesNotContain("the-authorization-code", log);
        Assert.DoesNotContain(FakeAuthelia.ClientSecret, log);
        Assert.DoesNotContain("test-access-token", log);
    }

    [Theory]
    [InlineData("Auth:Authority")]
    [InlineData("Auth:ClientId")]
    [InlineData("Auth:ClientSecret")]
    public void Missing_auth_setting_aborts_start(string key)
    {
        _factory.Settings[key] = "";

        var error = Assert.ThrowsAny<Exception>(_factory.CreateAnonymousClient);

        Assert.Contains(key, error.ToString());
    }

    [Theory]
    [InlineData("Auth:Authority", "http://authelia.test")]
    [InlineData("Auth:Authority", "authelia.test")]
    [InlineData("Auth:ClientSecretFile", "/gibt/es/nicht")]
    public void Unusable_auth_setting_aborts_start(string key, string value)
    {
        if (key == "Auth:ClientSecretFile")
            _factory.Settings["Auth:ClientSecret"] = "";
        _factory.Settings[key] = value;

        var error = Assert.ThrowsAny<Exception>(_factory.CreateAnonymousClient);

        Assert.Contains(key, error.ToString());
    }

    [Fact]
    public async Task Client_secret_can_come_from_a_file()
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, FakeAuthelia.ClientSecret + "\n", Ct);
            _factory.Settings["Auth:ClientSecret"] = "";
            _factory.Settings["Auth:ClientSecretFile"] = file;

            var response = await _factory.CreateAnonymousClient().GetAsync("/health", Ct);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private Task<(HttpResponseMessage Callback, Dictionary<string, string> Query)> LoginThroughAuthelia(
        HttpClient client, string returnUrl) => _factory.LoginThroughAuthelia(client, returnUrl);

    private static Task<HttpResponseMessage> Post(HttpClient client, string path, string header, string value)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.TryAddWithoutValidation(header, value);
        return client.SendAsync(request, Ct);
    }

    private async Task WithDatabase(Func<CoreDbContext, Task> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<CoreDbContext>());
    }
}
