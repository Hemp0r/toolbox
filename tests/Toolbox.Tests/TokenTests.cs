using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;

namespace Toolbox.Tests;

public sealed class TokenTests : IDisposable
{
    private const string Proxy = "10.1.2.3";
    private const string Stranger = "203.0.113.7";

    private readonly ToolboxFactory _factory = new(["good", "other", "throws"]);

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Token_has_prefix_and_is_stored_only_as_hash()
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await client.PostAsJsonAsync("/api/tokens", new CreateTokenRequest("ci", ["good"], null), Ct);
        var created = (await response.Content.ReadFromJsonAsync<CreatedToken>(Ct))!;
        await Get(Bearer(created.Token), "/api/me");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Matches("^tbx_[A-Za-z0-9_-]{43}$", created.Token);
        await WithDatabase(async db =>
        {
            var stored = await db.Tokens.SingleAsync(Ct);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(created.Token))), stored.Hash);
            Assert.Equal(created.Id, stored.Id);
        });
        foreach (var file in Directory.GetFiles(_factory.DataDirectory, "toolbox.db*"))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.Latin1);
            Assert.DoesNotContain(created.Token[4..], await reader.ReadToEndAsync(Ct));
        }

        Assert.DoesNotContain(created.Token[4..], string.Join('\n', _factory.LogMessages));
        Assert.DoesNotContain(created.Token[4..], await client.GetStringAsync("/api/tokens", Ct));
    }

    [Fact]
    public async Task Token_can_call_allowed_module()
    {
        var client = await _factory.CreateTokenClient("anna", "good");

        Assert.Equal("pong", await client.GetStringAsync("/api/good/ping", Ct));
    }

    [Fact]
    public async Task Token_identifies_its_user()
    {
        var session = await _factory.CreateSessionClient("anna");
        var client = await _factory.CreateTokenClient("anna", "good");

        // Nur wer es ist: Admin und Einrichtung gelten für ein Token nie.
        var (own, other) = (await Me(session), await Me(client));
        Assert.Equal("anna", other.Name);
        Assert.Equal((own.Id, own.Name), (other.Id, other.Name));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/modules", Ct)).StatusCode);
    }

    private static async Task<(Guid Id, string Name)> Me(HttpClient client)
    {
        var me = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/me", Ct);
        return (me.GetProperty("id").GetGuid(), me.GetProperty("name").GetString()!);
    }

    [Fact]
    public async Task Token_for_other_module_returns_403()
    {
        var client = await _factory.CreateTokenClient("anna", "good");

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/other/ping", Ct)).StatusCode);
    }

    [Fact]
    public async Task Token_cannot_manage_tokens()
    {
        var client = await _factory.CreateTokenClient("anna", "good");
        Guid id = default;
        await WithDatabase(async db => id = (await db.Tokens.SingleAsync(Ct)).Id);

        var list = await client.GetAsync("/api/tokens", Ct);
        var create = await client.PostAsJsonAsync("/api/tokens", new CreateTokenRequest("x", ["good"], null), Ct);
        var delete = await client.DeleteAsync($"/api/tokens/{id}", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, delete.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/docs", Ct)).StatusCode);
        await WithDatabase(async db => Assert.Equal(id, (await db.Tokens.SingleAsync(Ct)).Id));
    }

    [Fact]
    public async Task Default_expiry_is_90_days()
    {
        var client = await _factory.CreateSessionClient("anna");

        var created = await Create(client, new CreateTokenRequest("ci", ["good", "good"], null));

        var expected = _factory.Clock.GetUtcNow().UtcDateTime.AddDays(90);
        Assert.Equal(expected, created.ExpiresAt);
        Assert.Equal(DateTimeKind.Utc, created.ExpiresAt.Kind);
        var listed = Assert.Single((await client.GetFromJsonAsync<TokenInfo[]>("/api/tokens", Ct))!);
        Assert.Equal((created.Id, "ci", expected), (listed.Id, listed.Name, listed.ExpiresAt));
        Assert.Equal(expected.AddDays(-90), listed.CreatedAt);
        Assert.Equal(["good"], listed.Modules);
    }

    [Theory]
    [InlineData(0, HttpStatusCode.BadRequest)]
    [InlineData(-1, HttpStatusCode.BadRequest)]
    [InlineData(366, HttpStatusCode.BadRequest)]
    [InlineData(1, HttpStatusCode.Created)]
    [InlineData(365, HttpStatusCode.Created)]
    public async Task Expiry_outside_1_to_365_returns_400(int days, HttpStatusCode expected)
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await client.PostAsJsonAsync("/api/tokens", new CreateTokenRequest("ci", ["good"], days), Ct);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData(100, HttpStatusCode.Created)]
    [InlineData(101, HttpStatusCode.BadRequest)]
    public async Task Name_has_at_most_100_characters(int length, HttpStatusCode expected)
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await client.PostAsJsonAsync(
            "/api/tokens", new CreateTokenRequest(new string('n', length), ["good"], null), Ct);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("""{"name":"ci","modules":[]}""")]
    [InlineData("""{"name":"ci"}""")]
    [InlineData("""{"name":"ci","modules":null}""")]
    [InlineData("""{"name":"ci","modules":[null]}""")]
    [InlineData("""{"name":"ci","modules":["gibtesnicht"]}""")]
    [InlineData("""{"name":"ci","modules":["good","gibtesnicht"]}""")]
    [InlineData("""{"name":"ci","modules":["throws"]}""")]
    [InlineData("""{"modules":["good"]}""")]
    [InlineData("""{"name":" ","modules":["good"]}""")]
    [InlineData("kein json")]
    public async Task Unknown_or_empty_modules_return_400(string body)
    {
        var client = await _factory.CreateSessionClient("anna");

        var response = await client.PostAsync(
            "/api/tokens", new StringContent(body, Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        await WithDatabase(async db => Assert.False(await db.Tokens.AnyAsync(Ct)));
    }

    [Fact]
    public async Task Expired_revoked_or_garbage_token_returns_401()
    {
        var session = await _factory.CreateSessionClient("anna");
        var expiring = await Create(session, new CreateTokenRequest("kurz", ["good"], 1));
        var revoked = await Create(session, new CreateTokenRequest("weg", ["good"], null));
        Assert.Equal(HttpStatusCode.OK, (await Get(Bearer(expiring.Token), "/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Get(Bearer(revoked.Token), "/api/me")).StatusCode);

        var delete = await session.DeleteAsync($"/api/tokens/{revoked.Id}", Ct);
        _factory.Clock.Advance(TimeSpan.FromDays(1));

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        foreach (var token in new[] { expiring.Token, revoked.Token, "tbx_erfunden", "unsinn" })
        {
            var response = await Get(Bearer(token), "/api/me");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }
    }

    [Fact]
    public async Task Token_of_disabled_user_is_rejected_even_if_the_row_exists()
    {
        var client = await _factory.CreateTokenClient("anna", "good");

        await WithDatabase(db => db.Users.ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true), Ct));

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/good/ping", Ct)).StatusCode);
    }

    [Fact]
    public async Task User_sees_and_deletes_only_own_tokens()
    {
        var anna = await _factory.CreateSessionClient("anna");
        var bert = await _factory.CreateSessionClient("bert");
        var annas = await Create(anna, new CreateTokenRequest("annas", ["good"], null));
        var berts = await Create(bert, new CreateTokenRequest("berts", ["good"], null));

        var listed = await anna.GetFromJsonAsync<TokenInfo[]>("/api/tokens", Ct);
        var delete = await anna.DeleteAsync($"/api/tokens/{berts.Id}", Ct);

        Assert.Equal(annas.Id, Assert.Single(listed!).Id);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Get(Bearer(berts.Token), "/api/me")).StatusCode);
    }

    [Fact]
    public async Task Bearer_header_wins_over_cookie()
    {
        var client = await _factory.CreateSessionClient("anna");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "tbx_erfunden");

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me", Ct)).StatusCode);
    }

    [Fact]
    public async Task Eleventh_failure_per_minute_returns_429()
    {
        var valid = await _factory.CreateTokenClient("anna", "good");
        var session = await _factory.CreateSessionClient("anna");
        // Erfolge zählen nicht.
        for (var i = 0; i < 20; i++)
            Assert.Equal(HttpStatusCode.OK, (await valid.GetAsync("/api/me", Ct)).StatusCode);
        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Fail()).StatusCode);

        var eleventh = await Fail();

        Assert.Equal(HttpStatusCode.TooManyRequests, eleventh.StatusCode);
        Assert.Equal("application/problem+json", eleventh.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await valid.GetAsync("/api/me", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/me", Ct)).StatusCode);
        _factory.Clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Fail()).StatusCode);
        _factory.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Fail()).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await valid.GetAsync("/api/me", Ct)).StatusCode);

        Task<HttpResponseMessage> Fail() => Get(Bearer("tbx_erfunden"), "/api/me");
    }

    [Theory]
    [InlineData(null, "127.0.0.1")]
    [InlineData(null, "::1")]
    [InlineData("10.0.0.0/8", Stranger)]
    [InlineData("10.0.0.0/8", "127.0.0.1")]
    [InlineData("10.0.0.0/8", "::1")]
    public async Task Spoofed_forwarded_for_does_not_bypass_limit(string? knownNetwork, string sender)
    {
        if (knownNetwork is not null)
            _factory.Settings["Proxy:KnownNetworks:0"] = knownNetwork;

        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.Unauthorized, (await Fail(sender, $"198.51.100.{i}")).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Fail(sender, "198.51.100.99")).StatusCode);
    }

    [Fact]
    public async Task Known_proxy_forwards_the_client_address()
    {
        _factory.Settings["Proxy:KnownNetworks:0"] = "192.168.0.0/16";
        _factory.Settings["Proxy:KnownNetworks:1"] = "10.0.0.0/8";
        for (var i = 0; i < 10; i++)
            await Fail(Proxy, "198.51.100.1");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Fail(Proxy, "198.51.100.1")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Fail(Proxy, "198.51.100.2")).StatusCode);
        // Zwei Proxys hintereinander; was der Client davor selbst erfunden hat, zählt nicht.
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await Fail(Proxy, "192.0.2.55, 198.51.100.1, 192.168.1.1")).StatusCode);
    }

    [Theory]
    [InlineData(Proxy, "https")]
    [InlineData(Stranger, "http")]
    public async Task Forwarded_proto_counts_only_from_known_proxy(string sender, string scheme)
    {
        _factory.Settings["Proxy:KnownNetworks:0"] = "10.0.0.0/8";
        _factory.ClientOptions.BaseAddress = new Uri("http://localhost");
        var request = new HttpRequestMessage(HttpMethod.Get, "/login");
        request.Headers.Add(ToolboxFactory.RemoteAddressHeader, sender);
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", "evil.example");

        var response = await _factory.CreateAnonymousClient().SendAsync(request, Ct);

        var query = QueryHelpers.ParseQuery(response.Headers.Location!.Query);
        Assert.Equal($"{scheme}://localhost/signin-oidc", query["redirect_uri"]);
    }

    [Theory]
    [InlineData("Proxy:KnownNetworks:0", "10.0.0.0/33")]
    [InlineData("Proxy:KnownNetworks:0", "10.0.0.1")]
    [InlineData("Proxy:KnownNetworks:0", "proxy")]
    [InlineData("Proxy:KnownNetworks:0", "")]
    [InlineData("Proxy:KnownNetworks", "10.0.0.0/8")]
    public void Invalid_known_network_aborts_start(string key, string value)
    {
        _factory.Settings[key] = value;

        var error = Assert.ThrowsAny<Exception>(_factory.CreateAnonymousClient);

        Assert.Contains("Proxy:KnownNetworks", error.ToString());
    }

    [Fact]
    public void Limiter_forgets_expired_addresses()
    {
        var limiter = new FailedTokenLimiter(_factory.Clock);
        for (var i = 0; i < 100; i++)
            limiter.RecordFailure(IPAddress.Parse($"198.51.100.{i}"));

        _factory.Clock.Advance(TimeSpan.FromMinutes(1));
        limiter.RecordFailure(IPAddress.Parse("203.0.113.1"));

        Assert.Equal(1, limiter.Count);
    }

    [Theory]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2:ffff:ffff:ffff:ffff")]
    [InlineData("fe80::1%1", "fe80::2%2")]
    [InlineData("::ffff:198.51.100.1", "198.51.100.1")]
    [InlineData("198.51.100.1", "::ffff:198.51.100.1")]
    public void Addresses_of_one_client_share_the_limit(string failing, string next)
    {
        var limiter = new FailedTokenLimiter(_factory.Clock);

        Block(limiter, failing);

        Assert.True(limiter.IsBlocked(IPAddress.Parse(next)));
        Assert.Equal(1, limiter.Count);
    }

    [Theory]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:3::1")]
    [InlineData("198.51.100.1", "198.51.100.2")]
    [InlineData("::ffff:198.51.100.1", "::ffff:198.51.100.2")]
    public void Different_clients_have_separate_limits(string failing, string other)
    {
        var limiter = new FailedTokenLimiter(_factory.Clock);

        Block(limiter, failing);

        Assert.False(limiter.IsBlocked(IPAddress.Parse(other)));
    }

    [Fact]
    public async Task Changing_address_within_a_64_does_not_bypass_limit()
    {
        _factory.Settings["Proxy:KnownNetworks:0"] = "10.0.0.0/8";
        for (var i = 0; i < 10; i++)
            await Fail(Proxy, $"2001:db8:1:2::{i + 1}");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Fail(Proxy, "2001:db8:1:2::99")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Fail(Proxy, "2001:db8:1:3::1")).StatusCode);
    }

    [Fact]
    public void Limiter_stays_capped_and_keeps_counting()
    {
        var limiter = new FailedTokenLimiter(_factory.Clock);
        Block(limiter, "203.0.113.1");
        _factory.Clock.Advance(TimeSpan.FromSeconds(1));

        for (var i = 0; i < 10_500; i++)
            limiter.RecordFailure(Numbered(i));

        Assert.Equal(10_000, limiter.Count);
        // Verdrängt wird der älteste Eintrag.
        Assert.False(limiter.IsBlocked(IPAddress.Parse("203.0.113.1")));
        Block(limiter, "203.0.113.2");
        Assert.True(limiter.IsBlocked(IPAddress.Parse("203.0.113.2")));
        Assert.Equal(10_000, limiter.Count);

        _factory.Clock.Advance(TimeSpan.FromMinutes(1));
        limiter.RecordFailure(Numbered(0));

        Assert.Equal(1, limiter.Count);
    }

    [Fact]
    public void Limiter_counts_parallel_failures()
    {
        var limiter = new FailedTokenLimiter(_factory.Clock);

        Parallel.For(0, 30_000, i =>
        {
            limiter.RecordFailure(Numbered(i));
            limiter.IsBlocked(Numbered(i / 2));
            if (i % 3000 == 0)
                limiter.RecordFailure(IPAddress.Loopback);
        });

        Assert.Equal(10_000, limiter.Count);
        Block(limiter, "203.0.113.1");
        Assert.True(limiter.IsBlocked(IPAddress.Parse("203.0.113.1")));
    }

    private static IPAddress Numbered(int i) => new([10, (byte)(i >> 16), (byte)(i >> 8), (byte)i]);

    private static void Block(FailedTokenLimiter limiter, string address)
    {
        for (var i = 0; i < 10; i++)
            limiter.RecordFailure(IPAddress.Parse(address));
    }

    private Task<HttpResponseMessage> Fail(string sender, string forwardedFor)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/me");
        request.Headers.Add("Authorization", "Bearer tbx_erfunden");
        request.Headers.Add(ToolboxFactory.RemoteAddressHeader, sender);
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        return _factory.CreateAnonymousClient().SendAsync(request, Ct);
    }

    private HttpClient Bearer(string token)
    {
        var client = _factory.CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static Task<HttpResponseMessage> Get(HttpClient client, string path) => client.GetAsync(path, Ct);

    private static async Task<CreatedToken> Create(HttpClient session, CreateTokenRequest request)
    {
        var response = await session.PostAsJsonAsync("/api/tokens", request, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreatedToken>(Ct))!;
    }

    private async Task WithDatabase(Func<CoreDbContext, Task> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<CoreDbContext>());
    }
}
