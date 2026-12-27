using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Toolbox.Host.Auth;

namespace Toolbox.Tests;

/// <summary>
/// Zwei Tabs, ein Browser: Während eine Anfrage noch läuft, meldet sich jemand anderes an. Die Antwort wird hier gezielt
/// angehalten, sonst träfe der Fehler nur manchmal ein.
/// </summary>
public sealed class SessionSwitchTests : IDisposable
{
    private static readonly Uri Address = new("https://localhost");

    private readonly ToolboxFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Me(Guid Id, string Name);

    /// <summary>Wo die Anfrage beim Wechsel steckt. Dazwischen liegt alles, was auf dem Server geschehen kann.</summary>
    public enum Held
    {
        /// <summary>Mit dem alten Cookie abgeschickt, aber noch nicht beim Server.</summary>
        Request,

        /// <summary>Vom Server fertig beantwortet, aber noch nicht beim Browser. Hier kann der Server nichts mehr ändern.</summary>
        Answer,
    }

    [Theory]
    [InlineData(Held.Request, false)]
    [InlineData(Held.Request, true)]
    [InlineData(Held.Answer, false)]
    [InlineData(Held.Answer, true)]
    public async Task Late_answer_does_not_bring_back_the_previous_user(Held held, bool oidc)
    {
        var browser = new Browser(_factory);
        await browser.SignIn("anna", oidc);
        var late = await browser.Start(held);

        await browser.SignIn("berta", oidc);
        await late.Arrive();

        Assert.Equal("berta", await browser.Name());
        // Bertas Sitzung läuft danach ganz normal weiter.
        _factory.Clock.Advance(TimeSpan.FromHours(7));
        Assert.Equal("berta", await browser.Name());
        _factory.Clock.Advance(TimeSpan.FromHours(7));
        Assert.Equal("berta", await browser.Name());
        _factory.Clock.Advance(TimeSpan.FromHours(8) + TimeSpan.FromMinutes(1));
        Assert.Null(await browser.Name());
    }

    [Theory]
    [InlineData(Held.Request)]
    [InlineData(Held.Answer)]
    public async Task Many_late_answers_change_nothing(Held held)
    {
        var browser = new Browser(_factory);
        await browser.SignIn("anna");
        var late = new List<Late>();
        for (var i = 0; i < 5; i++)
            late.Add(await browser.Start(held));

        await browser.SignIn("berta");
        await Task.WhenAll(late.Select(l => l.Arrive()));

        Assert.Equal("berta", await browser.Name());
    }

    /// <summary>Die alte Sitzung gilt nicht mehr, etwa nach dem Abmelden an einem anderen Gerät.</summary>
    [Theory]
    [InlineData(Held.Request)]
    [InlineData(Held.Answer)]
    public async Task Same_user_stays_signed_in_after_signing_in_again(Held held)
    {
        var browser = new Browser(_factory);
        await browser.SignIn("anna");
        var late = await browser.Start(held);
        await (await _factory.CreateSessionClient("anna")).PostAsync("/logout", null, Ct);

        await browser.SignIn("anna");
        await late.Arrive();

        Assert.Equal("anna", await browser.Name());
    }

    [Theory]
    [InlineData(Held.Request)]
    [InlineData(Held.Answer)]
    public async Task Late_answer_does_not_undo_logging_out(Held held)
    {
        var browser = new Browser(_factory);
        await browser.SignIn("anna");
        var first = await browser.Start(held);
        var second = await browser.Start(held);

        await browser.LogOut();
        await first.Arrive();
        Assert.Null(await browser.Name());

        await browser.SignIn("berta");
        await second.Arrive();
        Assert.Equal("berta", await browser.Name());
    }

    [Theory]
    [InlineData(Held.Request)]
    [InlineData(Held.Answer)]
    public async Task Switching_back_and_forth_keeps_the_last_user(Held held)
    {
        var browser = new Browser(_factory);
        await browser.SignIn("anna");
        var fromAnna = await browser.Start(held);
        await browser.SignIn("berta");
        var fromBerta = await browser.Start(held);
        await browser.SignIn("anna");

        await fromBerta.Arrive();
        Assert.Equal("anna", await browser.Name());
        await fromAnna.Arrive();
        Assert.Equal("anna", await browser.Name());
    }

    /// <summary>Auch eine Absage löscht nichts: Das Cookie im Browser gehört da vielleicht schon dem Nächsten.</summary>
    [Fact]
    public async Task Late_refusal_does_not_sign_out_the_next_user()
    {
        var browser = new Browser(_factory);
        await browser.SignIn("anna");
        await _factory.WithDatabase(db => db.Users.ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true), Ct));
        var late = await browser.Start(Held.Answer);

        await browser.SignIn("berta");
        Assert.Equal(HttpStatusCode.Unauthorized, (await late.Arrive()).StatusCode);

        Assert.Equal("berta", await browser.Name());
    }

    /// <summary>
    /// Das bleibt übrig: Abmelden muss das Cookie löschen, und der Browser fragt nicht, wessen. Danach ist niemand angemeldet,
    /// aber nie der Falsche.
    /// </summary>
    [Fact]
    public async Task Late_logout_never_leaves_the_previous_user()
    {
        var browser = new Browser(_factory);
        await browser.SignIn("anna");
        var late = await browser.Start(Held.Answer, HttpMethod.Post, "/logout");

        await browser.SignIn("berta");
        await late.Arrive();

        Assert.Null(await browser.Name());
    }

    /// <summary>Annas späte Antwort zählt nicht als Nutzung durch berta, auch nicht unter dem Namen von bertas Cookie.</summary>
    [Fact]
    public async Task Activity_of_one_session_does_not_prolong_another()
    {
        var berta = new Browser(_factory);
        await berta.SignIn("berta");
        await berta.Name();
        var session = berta.Cookies().Single(c => c.Name == "__Host-toolbox");
        var own = berta.Cookies().Single(IsActivity);
        _factory.Clock.Advance(TimeSpan.FromHours(9));
        var anna = new Browser(_factory);
        await anna.SignIn("anna");
        await anna.Name();
        var foreign = anna.Cookies().Single(IsActivity);

        foreach (var name in new[] { foreign.Name, own.Name })
        {
            var client = _factory.CreateDefaultClient(Address);
            client.DefaultRequestHeaders.Add("Cookie", $"{session.Name}={session.Value}; {name}={foreign.Value}");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me", Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task Changing_users_does_not_pile_up_cookies()
    {
        var browser = new Browser(_factory);
        for (var i = 0; i < 10; i++)
        {
            await browser.SignIn(i % 2 == 0 ? "anna" : "berta");
            var late = await browser.Start(Held.Answer);
            await browser.Name();
            await browser.SignIn("carl");
            await late.Arrive();
            await browser.Name();
            // Die Sitzung, ihre letzte Nutzung und höchstens die der vorigen.
            Assert.InRange(browser.Cookies().Count, 2, 3);
            // Der Proxy davor nimmt höchstens 8 KiB je Kopfzeile, und die Anmeldung braucht darin auch Platz.
            Assert.InRange(browser.Cookies().Sum(c => c.Name.Length + c.Value.Length + 3), 1, 1536);
        }

        await browser.LogOut();
        Assert.Empty(browser.Cookies());
    }

    /// <summary>Jede Art von Antwort an eine Sitzung, auch die auf eine Ausnahme: Dabei werden die Kopfzeilen geleert.</summary>
    [Theory]
    [InlineData("GET", "/api/me", HttpStatusCode.OK)]
    [InlineData("GET", "/", HttpStatusCode.OK)]
    [InlineData("GET", "/docs", HttpStatusCode.Redirect)]
    [InlineData("GET", "/login", HttpStatusCode.Redirect)]
    [InlineData("GET", "/api/good/ping", HttpStatusCode.OK)]
    [InlineData("POST", "/api/me", HttpStatusCode.MethodNotAllowed)]
    [InlineData("GET", "/api/gibtesnicht", HttpStatusCode.NotFound)]
    [InlineData("GET", "/api/good/reject", HttpStatusCode.Conflict)]
    public async Task Answers_never_write_the_session_cookie(string method, string path, HttpStatusCode expected)
    {
        var client = await _factory.CreateSessionClient("anna");
        // Nach mehr als der halben Zeit erneuerte ASP.NET Core es sonst von selbst.
        _factory.Clock.Advance(TimeSpan.FromHours(7));

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), Ct);

        Assert.Equal(expected, response.StatusCode);
        var set = response.Headers.GetValues("Set-Cookie").ToList();
        Assert.DoesNotContain(set, c => c.StartsWith("__Host-toolbox=", StringComparison.Ordinal));
        var activity = Assert.Single(set, c => c.StartsWith(ActivityPrefix, StringComparison.Ordinal));
        // Wie bei der Anmeldung, und es endet mit dem Browser.
        Assert.Equal(["httponly", "path=/", "samesite=lax", "secure"], activity.ToLowerInvariant().Split("; ").Skip(1).Order());
        Assert.True(response.Headers.CacheControl!.NoStore);
    }

    [Fact]
    public async Task Last_use_survives_a_restart()
    {
        var data = Directory.CreateTempSubdirectory("toolbox-restart-").FullName;
        try
        {
            string cookies;
            DateTimeOffset now;
            using (var before = new ToolboxFactory(dataDirectory: data))
            {
                var browser = new Browser(before);
                await browser.SignIn("anna");
                before.Clock.Advance(TimeSpan.FromHours(7));
                Assert.Equal("anna", await browser.Name());
                cookies = Header(browser.Cookies());
                now = before.Clock.GetUtcNow();
            }

            using var after = new ToolboxFactory(dataDirectory: data);
            after.Clock.SetUtcNow(now + TimeSpan.FromHours(7));
            Assert.Equal(HttpStatusCode.OK, (await Send(after, cookies)).StatusCode);
            after.Clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(after, cookies)).StatusCode);
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
    }

    /// <summary>
    /// Das Cookie der Anmeldung selbst gilt 7 Tage. Wer nur dieses kopiert, etwa mit einem erfundenen Nutzungs-Cookie dazu, kommt
    /// trotzdem nur bis 8 Stunden nach der Anmeldung hinein, auch wenn der Bestohlene weiterarbeitet.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("99999999999")]
    [InlineData("%00%ff;")]
    [InlineData("anmeldung")]
    public async Task Stolen_session_cookie_ends_8_hours_after_signing_in(string? activity)
    {
        var browser = new Browser(_factory);
        await browser.SignIn("anna");
        var session = browser.Cookies().Single();
        await browser.Name();
        var stolen = Header([session]);
        if (activity is not null)
            stolen += $"; {browser.Cookies().Single(IsActivity).Name}={(activity == "anmeldung" ? session.Value : activity)}";
        _factory.Clock.Advance(TimeSpan.FromHours(8) - TimeSpan.FromSeconds(1));
        Assert.Equal("anna", await browser.Name());
        Assert.Equal(HttpStatusCode.OK, (await Send(_factory, stolen)).StatusCode);

        _factory.Clock.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal("anna", await browser.Name());
        var refused = await Send(_factory, stolen);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.False(refused.Headers.Contains("Set-Cookie"));
    }

    /// <summary>Beide Cookies zusammen gelten so lange wie früher das eine: 8 Stunden ab der Nutzung, die darin steht.</summary>
    [Fact]
    public async Task Copied_cookies_end_8_hours_after_their_last_use()
    {
        var browser = new Browser(_factory);
        await browser.SignIn("anna");
        _factory.Clock.Advance(TimeSpan.FromHours(5));
        await browser.Name();
        var copied = Header(browser.Cookies());
        _factory.Clock.Advance(TimeSpan.FromHours(5));
        Assert.Equal("anna", await browser.Name());

        _factory.Clock.Advance(TimeSpan.FromHours(3) - TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.OK, (await Send(_factory, copied)).StatusCode);
        _factory.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(_factory, copied)).StatusCode);
        Assert.Equal("anna", await browser.Name());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Fresh_use_does_not_help_a_user_who_is_gone(bool deleted)
    {
        var browser = new Browser(_factory);
        await browser.SignIn("anna");
        Assert.Equal("anna", await browser.Name());

        await _factory.WithDatabase(db => deleted
            ? db.Users.ExecuteDeleteAsync(Ct)
            : db.Users.ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true), Ct));

        var response = await Send(_factory, Header(browser.Cookies()));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(response.Headers.Contains("Set-Cookie"));
    }

    /// <summary>Ein Cookie von vor der Umstellung nennt keine Sitzung. Es gilt nicht mehr, und einmal anmelden genügt.</summary>
    [Fact]
    public async Task Cookie_without_a_session_id_leads_to_one_sign_in()
    {
        var browser = new Browser(_factory);
        // Mit Kennung gilt dasselbe Cookie. Abgelehnt wird es also nur, weil sie fehlt.
        browser.Add(await SessionCookie(withId: true));
        Assert.Equal("anna", await browser.Name());

        browser.Add(await SessionCookie(withId: false));

        Assert.Null(await browser.Name());
        var page = await browser.Get("/");
        Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
        Assert.Equal("/login", page.Headers.Location!.AbsolutePath);
        await browser.SignIn("anna", oidc: true);
        Assert.Equal(HttpStatusCode.OK, (await browser.Get("/")).StatusCode);
        Assert.Equal("anna", await browser.Name());
    }

    private async Task<Cookie> SessionCookie(bool withId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var principal = (await scope.ServiceProvider.GetRequiredService<UserSessions>()
            .CreateAsync(FakeAuthelia.Issuer, "sub-anna", "anna", null, Ct))!;
        var identity = (ClaimsIdentity)principal.Identity!;
        if (!withId)
            identity.RemoveClaim(identity.FindFirst(ToolboxClaims.SessionId));

        const string scheme = CookieAuthenticationDefaults.AuthenticationScheme;
        var now = _factory.Clock.GetUtcNow();
        var value = _factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme)
            .TicketDataFormat.Protect(new AuthenticationTicket(
                principal, new AuthenticationProperties { IssuedUtc = now, ExpiresUtc = now.AddHours(8) }, scheme));
        return new Cookie("__Host-toolbox", value, "/") { Secure = true };
    }

    /// <summary>Wer ein Token schickt, benutzt die Sitzung nicht, auch wenn deren Cookies mitkommen.</summary>
    [Fact]
    public async Task Tokens_and_agents_do_not_prolong_a_session()
    {
        var browser = new Browser(_factory);
        await browser.SignIn("anna");
        await browser.Name();
        var cookies = Header(browser.Cookies());
        var token = await _factory.CreateTokenClient("berta", "good");
        var agent = await _factory.CreateAgentClient("berta", "good", write: false);
        var stranger = _factory.CreateMcpPortClient();

        foreach (var (client, path, expected) in new[]
        {
            (token, "/api/me", HttpStatusCode.OK),
            (agent, "/mcp", HttpStatusCode.OK),
            (stranger, "/mcp", HttpStatusCode.Unauthorized),
        })
        {
            var request = new HttpRequestMessage(path == "/mcp" ? HttpMethod.Post : HttpMethod.Get, path);
            if (path == "/mcp")
                request.Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/list" });
            request.Headers.Accept.ParseAdd("application/json, text/event-stream");
            request.Headers.Add("Cookie", cookies);
            var response = await client.SendAsync(request, Ct);
            Assert.Equal(expected, response.StatusCode);
            Assert.False(response.Headers.Contains("Set-Cookie"));
        }
    }

    private const string ActivityPrefix = "__Host-toolbox-activity.";

    private static string Header(IEnumerable<Cookie> cookies) => string.Join("; ", cookies.Select(c => $"{c.Name}={c.Value}"));

    private static Task<HttpResponseMessage> Send(ToolboxFactory factory, string cookies)
    {
        var client = factory.CreateDefaultClient(Address);
        client.DefaultRequestHeaders.Add("Cookie", cookies);
        return client.GetAsync("/api/me", Ct);
    }

    private static bool IsActivity(Cookie cookie)
        => cookie.Name.StartsWith(ActivityPrefix, StringComparison.Ordinal);

    /// <summary>Ein Browser mit mehreren Tabs: Alle teilen sich die Cookies.</summary>
    private sealed class Browser
    {
        private readonly ToolboxFactory _factory;
        private readonly CookieContainer _cookies = new();
        private readonly HttpClient _client;

        public Browser(ToolboxFactory factory)
        {
            _factory = factory;
            _client = factory.CreateDefaultClient(Address, new CookieContainerHandler(_cookies));
        }

        public List<Cookie> Cookies() => _cookies.GetCookies(Address).ToList();

        public void Add(Cookie cookie) => _cookies.Add(Address, cookie);

        public Task<HttpResponseMessage> Get(string path) => _client.GetAsync(path, Ct);

        public async Task SignIn(string name, bool oidc = false)
        {
            if (!oidc)
            {
                (await _client.GetAsync($"/test/login?name={name}", Ct)).EnsureSuccessStatusCode();
                return;
            }
            _factory.Authelia.Subject = $"sub-{name}";
            _factory.Authelia.Username = name;
            var (callback, _) = await _factory.LoginThroughAuthelia(_client, "/");
            Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        }

        public async Task LogOut()
            => Assert.Equal(HttpStatusCode.NoContent, (await _client.PostAsync("/logout", null, Ct)).StatusCode);

        /// <returns>null, wenn niemand angemeldet ist.</returns>
        public async Task<string?> Name()
        {
            var response = await _client.GetAsync("/api/me", Ct);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
                return null;
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<Me>(Ct))!.Name;
        }

        /// <summary>Schickt eine Anfrage mit den Cookies von jetzt und hält sie an, bis <see cref="Late.Arrive"/>.</summary>
        public async Task<Late> Start(Held held, HttpMethod? method = null, string path = "/api/me")
        {
            var hold = new Hold(held);
            // Außen die Cookies, innen das Warten: So stehen sie fest, bevor es losgeht, und kommen erst mit der Antwort an.
            var client = _factory.CreateDefaultClient(Address, new CookieContainerHandler(_cookies), hold);
            var answer = client.SendAsync(new HttpRequestMessage(method ?? HttpMethod.Get, path), Ct);
            await hold.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            return new Late(hold, answer);
        }
    }

    private sealed record Late(Hold Hold, Task<HttpResponseMessage> Answer)
    {
        public Task<HttpResponseMessage> Arrive()
        {
            Hold.Release.TrySetResult();
            return Answer;
        }
    }

    private sealed class Hold(Held held) : DelegatingHandler
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (held == Held.Request)
                await Wait();
            var response = await base.SendAsync(request, ct);
            if (held == Held.Answer)
                await Wait();
            return response;

            Task Wait()
            {
                Reached.TrySetResult();
                return Release.Task.WaitAsync(ct);
            }
        }
    }
}
