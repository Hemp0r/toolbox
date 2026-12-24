using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Client;
using Toolbox.Host.Data;
using ConnectCodes = Toolbox.Host.Auth.ConnectCodes;
using ToolboxClaims = Toolbox.Host.Auth.ToolboxClaims;

namespace Toolbox.Tests;

/// <summary>Die Desktop-App über den Browser verbinden: Einmalcode holen und gegen ein Token tauschen.</summary>
public sealed class ConnectTests : IDisposable
{
    private const string Name = "MacBook";
    private const string Refused = "Der Code ist ungültig oder abgelaufen. Starte das Verbinden in der Desktop-App neu.";

    private static readonly string Verifier = new('v', 43);
    private static readonly string Challenge = ChallengeFor(Verifier);

    private readonly ToolboxFactory _factory = new(["good", "snippets"]);

    public void Dispose() => _factory.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string ChallengeFor(string verifier)
        => Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    [Fact]
    public async Task Code_becomes_a_token_for_snippets_only()
    {
        var session = await _factory.CreateSessionClient("anna");
        var code = await CodeAsync(session);

        var response = await RedeemAsync(code);
        var created = (await response.Content.ReadFromJsonAsync<CreatedToken>(Ct))!;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", code);
        var token = Assert.Single(await new ToolboxClient(session).ListTokensAsync(Ct));
        Assert.Equal((created.Id, $"Desktop-App ({Name})"), (token.Id, token.Name));
        Assert.Equal(["snippets"], token.Modules);
        Assert.Equal(TimeSpan.FromDays(90), token.ExpiresAt - token.CreatedAt);
        Assert.Equal(Toolbox.Client.TokenAccess.Api, token.Access);

        Assert.Equal(HttpStatusCode.OK, await StatusWith(created.Token, "/api/snippets"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusWith(created.Token, "/api/good/ping"));
        await new ToolboxClient(session).RevokeTokenAsync(created.Id, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusWith(created.Token, "/api/snippets"));
    }

    [Fact]
    public async Task Code_works_only_once()
    {
        var code = await CodeAsync(await _factory.CreateSessionClient("anna"));
        Assert.Equal(HttpStatusCode.OK, (await RedeemAsync(code)).StatusCode);

        await AssertRefused(await RedeemAsync(code));
        Assert.Equal(1, await TokenCount());
    }

    [Fact]
    public async Task Parallel_attempts_get_one_token()
    {
        var code = await CodeAsync(await _factory.CreateSessionClient("anna"));

        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => RedeemAsync(code)));

        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.OK);
        Assert.Equal(1, await TokenCount());
    }

    [Fact]
    public async Task Wrong_verifier_uses_the_code_up()
    {
        var code = await CodeAsync(await _factory.CreateSessionClient("anna"));

        await AssertRefused(await RedeemAsync(code, new string('x', 43)));
        await AssertRefused(await RedeemAsync(code));
        Assert.Equal(0, await TokenCount());
    }

    [Fact]
    public async Task Challenge_itself_is_no_verifier()
    {
        var code = await CodeAsync(await _factory.CreateSessionClient("anna"));

        await AssertRefused(await RedeemAsync(code, Challenge));
    }

    [Theory]
    [InlineData(59, HttpStatusCode.OK)]
    [InlineData(60, HttpStatusCode.BadRequest)]
    public async Task Code_lasts_60_seconds(int seconds, HttpStatusCode expected)
    {
        var code = await CodeAsync(await _factory.CreateSessionClient("anna"));
        _factory.Clock.Advance(TimeSpan.FromSeconds(seconds));

        Assert.Equal(expected, (await RedeemAsync(code)).StatusCode);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"code":null,"verifier":null}""")]
    [InlineData("""{"code":"erfunden","verifier":"erfunden"}""")]
    [InlineData("""{"code":"ü","verifier":"ü"}""")]
    public async Task Unknown_code_is_refused(string body) => await AssertRefused(await Post("/api/connect/token", body));

    [Fact]
    public async Task Logging_out_before_the_exchange_stops_it()
    {
        var session = await _factory.CreateSessionClient("anna");
        var code = await CodeAsync(session);
        (await session.PostAsync("/logout", null, Ct)).EnsureSuccessStatusCode();

        await AssertRefused(await RedeemAsync(code));
        Assert.Equal(0, await TokenCount());
    }

    [Fact]
    public async Task Disabling_the_user_before_the_exchange_stops_it()
    {
        var code = await CodeAsync(await _factory.CreateSessionClient("anna"));
        await WithDatabase(db => db.Users.ExecuteUpdateAsync(u => u.SetProperty(x => x.Disabled, true), Ct));

        await AssertRefused(await RedeemAsync(code));
        Assert.Equal(0, await TokenCount());
    }

    [Fact]
    public async Task Only_a_session_gets_a_code()
    {
        var token = await _factory.CreateTokenClient("anna", "snippets");
        var body = new { challenge = Challenge, name = Name };

        Assert.Equal(HttpStatusCode.Forbidden, (await token.PostAsJsonAsync("/api/connect", body, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _factory.CreateAnonymousClient().PostAsJsonAsync("/api/connect", body, Ct)).StatusCode);
    }

    [Theory]
    [InlineData("/api/connect", "Sec-Fetch-Site", "cross-site")]
    [InlineData("/api/connect", "Sec-Fetch-Site", "same-site")]
    [InlineData("/api/connect", "Origin", "https://evil.example")]
    [InlineData("/api/connect", "Origin", "null")]
    [InlineData("/api/connect/token", "Sec-Fetch-Site", "cross-site")]
    [InlineData("/api/connect/token", "Origin", "https://evil.example")]
    public async Task Foreign_websites_are_refused(string path, string header, string value)
    {
        var session = await _factory.CreateSessionClient("anna");
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(new { challenge = Challenge, name = Name }),
        };
        request.Headers.TryAddWithoutValidation(header, value);

        Assert.Equal(HttpStatusCode.Forbidden, (await session.SendAsync(request, Ct)).StatusCode);
    }

    /// <summary>Ein Link löst nur GET aus, und das darf nie einen Code ergeben.</summary>
    [Theory]
    [InlineData("/api/connect")]
    [InlineData("/api/connect/token")]
    public async Task Links_cannot_ask_for_a_code(string path)
    {
        var session = await _factory.CreateSessionClient("anna");

        Assert.Equal(HttpStatusCode.NotFound, (await session.GetAsync(path, Ct)).StatusCode);
    }

    [Theory]
    [InlineData("<b>Mac</b> & \"Book\"", HttpStatusCode.OK)]
    [InlineData("Küche 👋", HttpStatusCode.OK)]
    [InlineData("", HttpStatusCode.BadRequest)]
    [InlineData("  ", HttpStatusCode.BadRequest)]
    [InlineData(null, HttpStatusCode.BadRequest)]
    [InlineData("Mac\nBook", HttpStatusCode.BadRequest)]
    [InlineData("Mac\u202EkooB", HttpStatusCode.BadRequest)]
    [InlineData("Mac\u200BBook", HttpStatusCode.BadRequest)]
    [InlineData("Mac\U000E0041", HttpStatusCode.BadRequest)]
    public async Task Name_is_plain_text(string? name, HttpStatusCode expected)
    {
        var session = await _factory.CreateSessionClient("anna");

        var response = await session.PostAsJsonAsync("/api/connect", new { challenge = Challenge, name }, Ct);

        Assert.Equal(expected, response.StatusCode);
        if (expected != HttpStatusCode.OK)
            return;
        await RedeemAsync((await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString()!);
        Assert.Equal($"Desktop-App ({name})", Assert.Single(await new ToolboxClient(session).ListTokensAsync(Ct)).Name);
    }

    [Theory]
    [InlineData(80, HttpStatusCode.OK)]
    [InlineData(81, HttpStatusCode.BadRequest)]
    public async Task Name_has_at_most_80_characters(int length, HttpStatusCode expected)
    {
        var session = await _factory.CreateSessionClient("anna");

        Assert.Equal(expected, (await session.PostAsJsonAsync(
            "/api/connect", new { challenge = Challenge, name = new string('n', length) }, Ct)).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("zu-kurz")]
    [InlineData("vvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvv")]
    [InlineData("vvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvv=")]
    [InlineData("vvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvv ")]
    public async Task Challenge_must_be_a_sha256(string? challenge)
    {
        var session = await _factory.CreateSessionClient("anna");

        Assert.Equal(HttpStatusCode.BadRequest,
            (await session.PostAsJsonAsync("/api/connect", new { challenge, name = Name }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Without_the_snippets_module_there_is_no_code()
    {
        using var factory = new ToolboxFactory(["good"]);
        var client = new ToolboxClient(await factory.CreateSessionClient("anna"));

        var error = await Assert.ThrowsAsync<ToolboxException>(() => client.CreateConnectCodeAsync(Challenge, Name, Ct));

        Assert.Equal((ToolboxError.Rejected, "Das Modul „snippets“ ist nicht aktiv."), (error.Error, error.Message));
    }

    [Fact]
    public async Task Failures_count_in_the_limit_for_tokens()
    {
        var session = await _factory.CreateSessionClient("anna");
        for (var i = 0; i < 9; i++)
            await AssertRefused(await RedeemAsync("erfunden"));
        var code = await CodeAsync(session);
        Assert.Equal(HttpStatusCode.OK, (await RedeemAsync(code)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusWith("tbx_erfunden", "/api/me"));

        code = await CodeAsync(session);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await RedeemAsync(code)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, await StatusWith("tbx_erfunden", "/api/me"));

        // Wer gesperrt ist, verbraucht den Code nicht.
        _factory.Clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await RedeemAsync(code)).StatusCode);
        Assert.Equal(1, await TokenCount());
    }

    [Fact]
    public async Task Only_the_five_newest_codes_of_a_user_are_kept()
    {
        var session = await _factory.CreateSessionClient("anna");
        var codes = new List<string>();
        for (var i = 0; i < 6; i++)
            codes.Add(await CodeAsync(session));

        await AssertRefused(await RedeemAsync(codes[0]));
        Assert.Equal(HttpStatusCode.OK, (await RedeemAsync(codes[1])).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RedeemAsync(codes[^1])).StatusCode);
    }

    [Fact]
    public async Task Nobody_pushes_out_the_codes_of_others()
    {
        var code = await CodeAsync(await _factory.CreateSessionClient("anna"));
        var other = await _factory.CreateSessionClient("ben");
        for (var i = 0; i < 101; i++)
            await CodeAsync(other);

        Assert.Equal(HttpStatusCode.OK, (await RedeemAsync(code)).StatusCode);
    }

    [Fact]
    public void All_users_together_have_at_most_100_codes()
    {
        var codes = new ConnectCodes(_factory.Clock);
        var created = new List<string>();
        for (var user = 0; user < 21; user++)
        {
            var session = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ToolboxClaims.UserId, $"{user}")]));
            for (var i = 0; i < 5; i++)
                created.Add(codes.Create(session, Challenge, Name));
        }

        Assert.Equal(created[5..], created.Where(code => codes.Redeem(code, Verifier) is not null));
    }

    /// <summary>Mit einem echten Server, denn der aus den anderen Tests kennt diese Grenze nicht.</summary>
    [Theory]
    [InlineData(4096, HttpStatusCode.BadRequest)]
    [InlineData(4097, HttpStatusCode.RequestEntityTooLarge)]
    public async Task Exchange_reads_at_most_4_KiB(int length, HttpStatusCode expected)
    {
        using var factory = new ToolboxFactory(["snippets"]);
        factory.UseKestrel(0);
        factory.StartServer();
        var body = """{"code":"erfunden","verifier":"erfunden"}""".PadRight(length);

        var response = await factory.CreateAnonymousClient().PostAsync(
            "/api/connect/token", new StringContent(body, Encoding.UTF8, "application/json"), Ct);

        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Client_connects_without_leaking_anything()
    {
        var session = new ToolboxClient(await _factory.CreateSessionClient("anna"));
        var app = new ToolboxClient(_factory.CreateAnonymousClient());

        var code = await session.CreateConnectCodeAsync(Challenge, Name, Ct);
        var created = await app.RedeemConnectCodeAsync(code.Code, Verifier, Ct);
        var error = await Assert.ThrowsAsync<ToolboxException>(() => app.RedeemConnectCodeAsync(code.Code, Verifier, Ct));

        Assert.Equal((ToolboxError.Rejected, Refused), (error.Error, error.Message));
        Assert.DoesNotContain(code.Code, code.ToString());
        var log = string.Join('\n', _factory.LogMessages);
        Assert.NotEmpty(log);
        foreach (var secret in new[] { code.Code, Verifier, created.Token[4..] })
            Assert.DoesNotContain(secret, log);
        foreach (var file in Directory.GetFiles(_factory.DataDirectory, "toolbox.db*"))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.Latin1);
            Assert.DoesNotContain(code.Code, await reader.ReadToEndAsync(Ct));
        }
    }

    /// <summary>Der Weg über Authelia bringt genau diese Adresse zurück, auch mit Umlauten und Sonderzeichen.</summary>
    [Fact]
    public async Task Page_survives_the_login_with_its_query()
    {
        var name = Uri.EscapeDataString("Büro & <b>Mac</b>? #1 50% +ü👋");
        var page = $"/connect?port=54321&state=a-_b&challenge={Challenge}&name={name}";
        var client = _factory.CreateAnonymousClient();

        var toLogin = await client.GetAsync(page, Ct);
        var toAuthelia = await client.GetAsync(toLogin.Headers.Location, Ct);
        var query = QueryHelpers.ParseQuery(toAuthelia.Headers.Location!.Query);
        _factory.Authelia.Nonce = query["nonce"];
        var callback = await client.GetAsync(
            $"/signin-oidc?code=the-authorization-code&state={Uri.EscapeDataString(query["state"]!)}", Ct);

        Assert.Equal(page, callback.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(page, Ct)).StatusCode);
    }

    private static async Task<string> CodeAsync(HttpClient session)
        => (await new ToolboxClient(session).CreateConnectCodeAsync(Challenge, Name, Ct)).Code;

    private Task<HttpResponseMessage> RedeemAsync(string code, string? verifier = null)
        => Post("/api/connect/token", JsonSerializer.Serialize(new { code, verifier = verifier ?? Verifier }));

    private Task<HttpResponseMessage> Post(string path, string body) => _factory.CreateAnonymousClient()
        .PostAsync(path, new StringContent(body, Encoding.UTF8, "application/json"), Ct);

    private static async Task AssertRefused(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        // Immer dieselbe Antwort: sie verrät nicht, woran es lag.
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(Refused, problem.GetProperty("detail").GetString());
    }

    private async Task<HttpStatusCode> StatusWith(string token, string path)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (await _factory.CreateAnonymousClient().SendAsync(request, Ct)).StatusCode;
    }

    private async Task<int> TokenCount()
    {
        var count = 0;
        await WithDatabase(async db => count = await db.Tokens.CountAsync(Ct));
        return count;
    }

    private async Task WithDatabase(Func<CoreDbContext, Task> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<CoreDbContext>());
    }
}
