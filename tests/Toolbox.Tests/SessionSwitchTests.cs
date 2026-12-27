using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.EntityFrameworkCore;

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
        }

        await browser.LogOut();
        Assert.Empty(browser.Cookies());
    }

    private static bool IsActivity(Cookie cookie)
        => cookie.Name.StartsWith("__Host-toolbox-activity.", StringComparison.Ordinal);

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
