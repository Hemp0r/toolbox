using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Client;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Tests;

/// <summary>Verbinden über den Browser, mit echten Verbindungen auf 127.0.0.1.</summary>
public sealed class BrowserSignInTests : IDisposable
{
    private const string Revoke = "Widerrufe auf der Webseite unter „Tokens“ den neuesten Eintrag „Desktop-App (";

    private readonly TempDirectory _directory = new();
    private readonly FakeToolbox _api = new();
    private readonly FakeSecrets _secrets = new();
    private readonly FakeBrowser _browser = new();
    private readonly FakeTimeProvider _clock = new(UiTest.Now);
    private readonly SettingsStore _store;
    private readonly Connection _connection;
    private bool _confirmed;

    public BrowserSignInTests()
    {
        _store = new SettingsStore(_directory.Path);
        _connection = new Connection(_store, _secrets, _ => _api);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _directory.Dispose();

    private Task<string?> SignIn(string address = "https://toolbox.test", CancellationToken? ct = null)
        => _connection.SignInAsync(
            address, Hotkey.DefaultSend, Hotkey.DefaultLatest, _browser, _clock, () => { }, () => _confirmed = true, ct ?? Ct);

    /// <summary>Kommt zurück, sobald der Browser offen ist und die App auf ihn wartet.</summary>
    private async Task<Task<string?>> SignInOpened(CancellationToken? ct = null)
    {
        var signIn = SignIn(ct: ct);
        while (_browser.Opened.Count == 0)
        {
            Assert.False(signIn.IsCompleted);
            await Task.Delay(1, Ct);
        }
        return signIn;
    }

    [Fact]
    public async Task Whole_way()
    {
        _api.Account = "<b>Anna</b>";
        var signIn = await SignInOpened();

        var address = Assert.Single(_browser.Opened);
        Assert.Equal("https://toolbox.test/connect", address.GetLeftPart(UriPartial.Path));
        Assert.InRange(int.Parse(_browser.Value("port")), 1024, 65535);
        Assert.Matches("^[A-Za-z0-9_-]{43}$", _browser.Value("state"));
        Assert.Equal(Connection.ComputerName(Environment.MachineName), _browser.Value("name"));
        Assert.False(_confirmed);

        var page = await _browser.AnswerAsync();
        Assert.Null(await signIn);

        Assert.True(_confirmed);
        var redeemed = JsonDocument.Parse(Assert.Single(_api.Redeemed)).RootElement;
        Assert.Equal(FakeToolbox.Code, redeemed.GetProperty("code").GetString());
        var verifier = redeemed.GetProperty("verifier").GetString()!;
        Assert.Matches("^[A-Za-z0-9_-]{43}$", verifier);
        Assert.Equal(
            _browser.Value("challenge"), Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
        Assert.DoesNotContain(verifier, address.OriginalString);
        Assert.Equal(FakeToolbox.Secret, _secrets.Token);
        Assert.Equal(FakeToolbox.Address, _store.Load()!.Address);
        Assert.NotNull(_connection.Toolbox);

        Assert.Equal("<b>Anna</b>", _store.Load()!.Account);
        var html = await page.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Verbunden, du kannst das Fenster schließen", html);
        Assert.Contains("Verbunden als <bdi>&lt;b&gt;Anna&lt;/b&gt;</bdi>.", html);
        // Der Code steht nicht mehr in der Adresse und nicht im Cache.
        Assert.Equal("", page.RequestMessage!.RequestUri!.Query);
        Assert.True(page.Headers.CacheControl!.NoStore);
        Assert.Equal("no-referrer", Assert.Single(page.Headers.GetValues("Referrer-Policy")));
        Assert.StartsWith("default-src 'none'; style-src 'sha256-", Assert.Single(page.Headers.GetValues("Content-Security-Policy")));
        Assert.True(_browser.StopsListening());
    }

    [Fact]
    public async Task Only_the_matching_answer_counts_and_only_once()
    {
        var delay = new TaskCompletionSource();
        _api.Delay = delay.Task;
        var signIn = await SignInOpened();
        var state = _browser.Value("state");

        foreach (var path in new[]
        {
            "/", "/?code=fremd", $"/?state={state}", $"/?code=&state={state}", "/?code=fremd&state=falsch",
            $"/?code=fremd&state={state}x", $"/anders?code=fremd&state={state}", "/ergebnis", "/favicon.ico",
        })
            Assert.Equal(HttpStatusCode.NotFound, (await _browser.GetAsync(path)).StatusCode);
        Assert.False(_confirmed);

        var page = _browser.AnswerAsync();
        while (_api.Requests.Count == 0)
            await Task.Delay(1, Ct);
        Assert.Equal(HttpStatusCode.NotFound, (await _browser.AnswerAsync("zweiter")).StatusCode);
        delay.SetResult();

        Assert.Null(await signIn);
        Assert.Equal(HttpStatusCode.OK, (await page).StatusCode);
        Assert.Contains($"\"{FakeToolbox.Code}\"", Assert.Single(_api.Redeemed));
    }

    /// <summary>Browser öffnen Verbindungen auf Vorrat, und andere Programme schicken irgendetwas.</summary>
    [Fact]
    public async Task Silent_or_strange_connections_do_not_block()
    {
        var signIn = await SignInOpened();
        using var silent = new TcpClient();
        await silent.ConnectAsync(IPAddress.Loopback, int.Parse(_browser.Value("port")), Ct);
        foreach (var text in new[] { "\r\n\r\n", "Unsinn\r\n\r\n", "POST /?code=a HTTP/1.1\r\n\r\n", "GET http://[ HTTP/1.1\r\n\r\n", new string('x', 100_000) })
        {
            using var strange = new TcpClient();
            await strange.ConnectAsync(IPAddress.Loopback, int.Parse(_browser.Value("port")), Ct);
            try
            {
                await strange.GetStream().WriteAsync(Encoding.ASCII.GetBytes(text), Ct);
            }
            catch (IOException)
            {
                // Zu viel: die App hat schon aufgelegt.
            }
        }

        await _browser.AnswerAsync();
        Assert.Null(await signIn);
    }

    [Fact]
    public async Task Gives_up_after_five_minutes()
    {
        var signIn = await SignInOpened();
        _clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.True(_browser.CanConnect());
        Assert.False(signIn.IsCompleted);

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.StartsWith("Im Browser kam fünf Minuten lang keine Bestätigung.", await signIn.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.True(_browser.StopsListening());
        AssertNothingSaved();
    }

    [Fact]
    public async Task Cancelling_stops_listening()
    {
        using var cancel = new CancellationTokenSource();
        var signIn = await SignInOpened(cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => signIn);
        Assert.True(_browser.StopsListening());
        AssertNothingSaved();
    }

    [Fact]
    public async Task Browser_that_does_not_open_is_explained()
    {
        _browser.Broken = true;
        Assert.StartsWith("Der Browser ließ sich nicht öffnen.", await SignIn());
        Assert.True(_browser.StopsListening());
    }

    /// <summary>Sonst entstünde bei jedem Versuch ein Token, das niemand benutzt.</summary>
    [Fact]
    public async Task Secret_store_that_does_not_work_never_opens_the_browser()
    {
        _secrets.Broken = true;
        Assert.Equal("Der Schlüsselbund ist gesperrt.", await SignIn().WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.Empty(_browser.Opened);
        Assert.Empty(_api.Requests);
    }

    [Fact]
    public async Task Cancelling_works_while_the_secret_store_asks_the_user()
    {
        using var cancel = new CancellationTokenSource();
        _secrets.MayCheck.Reset();
        var signIn = SignIn(ct: cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => signIn.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.Empty(_browser.Opened);

        // Die erste Frage ist noch offen; eine zweite daneben hülfe niemandem.
        signIn = SignIn();
        await Task.Delay(50, Ct);
        Assert.Equal(1, _secrets.Checks);
        Assert.False(signIn.IsCompleted);
        _secrets.MayCheck.Set();
        while (_browser.Opened.Count == 0)
            await Task.Delay(1, Ct);
        await _browser.AnswerAsync();
        Assert.Null(await signIn);
        Assert.Equal(1, _secrets.Checks);
    }

    [Theory]
    [InlineData("http://toolbox.test")]
    [InlineData("toolbox.test")]
    [InlineData("")]
    public async Task Bad_address_never_opens_the_browser(string address)
    {
        Assert.Equal("Die Adresse muss mit https:// beginnen.", await SignIn(address));
        Assert.Empty(_browser.Opened);
    }

    [Fact]
    public async Task Refused_code_leaves_nothing_to_revoke()
    {
        _api.RedeemAnswer = () => FakeToolbox.Problem(HttpStatusCode.BadRequest, "Der Code ist <abgelaufen>.");
        var signIn = await SignInOpened();
        var page = await _browser.AnswerAsync();

        Assert.Equal("Der Code ist <abgelaufen>.", await signIn);
        var html = await page.Content.ReadAsStringAsync(Ct);
        Assert.Contains("Nicht verbunden", html);
        Assert.Contains("Der Code ist &lt;abgelaufen&gt;.", html);
        Assert.DoesNotContain("Verbunden, du", html);
        AssertNothingSaved();
    }

    /// <summary>Die App kann ein Token nicht selbst widerrufen, also muss es der Nutzer erfahren.</summary>
    [Theory]
    [InlineData("Antwort verloren", "Die Toolbox ist gerade nicht erreichbar.")]
    [InlineData("Prüfung", "Die Toolbox ist gerade nicht erreichbar.")]
    [InlineData("Konto", "Die Toolbox ist gerade nicht erreichbar.")]
    [InlineData("Schlüsselbund", "Der Schlüsselbund ist gesperrt.")]
    [InlineData("Einstellungen", "Die Einstellungen ließen sich nicht speichern.")]
    public async Task Token_that_may_be_left_over_is_mentioned(string broken, string reason)
    {
        if (broken == "Antwort verloren")
            _api.RedeemAnswer = () => new HttpResponseMessage(HttpStatusCode.BadGateway);
        else if (broken == "Prüfung")
            _api.Answer = () => new HttpResponseMessage(HttpStatusCode.BadGateway);
        else if (broken == "Konto")
            _api.MeAnswer = () => new HttpResponseMessage(HttpStatusCode.BadGateway);
        else if (broken == "Einstellungen")
            Directory.CreateDirectory(_store.Path);
        var signIn = await SignInOpened();
        // Vorher ging er noch.
        _secrets.Broken = broken == "Schlüsselbund";
        var page = await _browser.AnswerAsync();

        var error = (await signIn)!;
        Assert.StartsWith(reason, error);
        Assert.Contains($"{Revoke}{Connection.ComputerName(Environment.MachineName)})“", error);
        Assert.DoesNotContain("tbx_", error);
        Assert.Contains("Widerrufe auf der Webseite", await page.Content.ReadAsStringAsync(Ct));
        Assert.Null(_connection.Toolbox);
    }

    [Fact]
    public async Task Unusable_token_is_never_used()
    {
        _api.RedeemAnswer = () => FakeToolbox.Json(new { id = Guid.NewGuid(), token = "tbx_a\r\nb", expiresAt = UiTest.Now });
        var signIn = await SignInOpened();
        await _browser.AnswerAsync();
        Assert.StartsWith("Das Token enthält ungültige Zeichen.", await signIn);
        AssertNothingSaved();
    }

    [Fact]
    public async Task Browser_that_never_asks_for_the_result_does_not_hold_up_the_app()
    {
        var signIn = await SignInOpened();
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false });
        var answer = await http.GetAsync(
            $"http://127.0.0.1:{_browser.Value("port")}/?code=a&state={_browser.Value("state")}", Ct);
        Assert.Equal(HttpStatusCode.SeeOther, answer.StatusCode);
        Assert.Equal("/ergebnis", answer.Headers.Location!.OriginalString);
        Assert.True(answer.Headers.CacheControl!.NoStore);

        Assert.Null(await signIn.WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    private void AssertNothingSaved()
    {
        Assert.Null(_secrets.Token);
        Assert.Empty(Directory.GetFiles(_directory.Path));
        Assert.Null(_connection.Toolbox);
        Assert.DoesNotContain(_api.Requests, r => r.Contains("/api/snippets"));
    }
}
