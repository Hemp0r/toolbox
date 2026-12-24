using System.Net;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Tests;

public sealed class ConnectionTests : IDisposable
{
    private const string Address = "https://toolbox.test";
    private readonly TempDirectory _directory = new();
    private readonly FakeToolbox _api = new();
    private readonly FakeSecrets _secrets = new();
    private readonly SettingsStore _store;
    private readonly Connection _connection;

    public ConnectionTests()
    {
        _store = new SettingsStore(_directory.Path);
        _connection = new Connection(_store, _secrets, _api);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _directory.Dispose();

    private Task<string?> Connect(string address = Address, string token = FakeToolbox.Token)
        => _connection.ConnectAsync(address, token, Hotkey.DefaultSend, Hotkey.DefaultLatest, Ct);

    private void AssertNothingSaved()
    {
        Assert.Null(_secrets.Token);
        Assert.Empty(Directory.GetFiles(_directory.Path));
        Assert.Null(_connection.Toolbox);
    }

    [Fact]
    public async Task Checks_then_saves_and_the_token_only_in_the_secret_store()
    {
        Assert.Null(await Connect(token: $" {FakeToolbox.Token}\n"));
        Assert.Equal(["GET https://toolbox.test/api/snippets?page=1&pageSize=1"], _api.Requests);
        Assert.Equal(FakeToolbox.Token, _secrets.Token);
        Assert.DoesNotContain("tbx_", File.ReadAllText(_store.Path));
        Assert.NotNull(_connection.Toolbox);

        var restarted = new Connection(_store, _secrets, _api);
        Assert.Null(await restarted.LoadAsync());
        Assert.Equal(_connection.Settings, restarted.Settings);
        Assert.Equal(0, (await restarted.Toolbox!.ListSnippetsAsync(1, 1, Ct)).Total);
    }

    [Fact]
    public async Task Wrong_token_is_not_saved()
    {
        Assert.StartsWith("Das Token ist falsch oder abgelaufen.", await Connect(token: "tbx_falsch"));
        AssertNothingSaved();
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "Das Token gilt nicht für Snippets.")]
    [InlineData(HttpStatusCode.NotFound, "Auf der Toolbox läuft das Modul „snippets“ nicht.")]
    [InlineData(HttpStatusCode.Found, "Statt der Toolbox antwortet eine Weiterleitung.")]
    public async Task Refusal_is_not_saved(HttpStatusCode status, string message)
    {
        _api.Answer = () => FakeToolbox.Problem(status);
        Assert.StartsWith(message, await Connect());
        AssertNothingSaved();
    }

    [Theory]
    [InlineData("http://toolbox.test", FakeToolbox.Token, "Die Adresse muss mit https:// beginnen.")]
    [InlineData("", FakeToolbox.Token, "Die Adresse muss mit https:// beginnen.")]
    [InlineData(Address, "", "Das Token fehlt.")]
    [InlineData(Address, "mein-passwort", "Ein Token beginnt mit „tbx_“.")]
    [InlineData(Address, "tbx_ä", "Das Token enthält ungültige Zeichen.")]
    [InlineData(Address, "tbx_a\nb", "Das Token enthält ungültige Zeichen.")]
    public async Task Bad_input_is_never_sent(string address, string token, string message)
    {
        Assert.Equal(message, await Connect(address, token));
        Assert.Empty(_api.Requests);
        AssertNothingSaved();
    }

    [Fact]
    public async Task Same_key_twice_is_refused()
    {
        Assert.Equal("Beide Tastenkombinationen sind gleich.", await _connection.ConnectAsync(
            Address, FakeToolbox.Token, Hotkey.DefaultSend, Hotkey.DefaultSend, Ct));
        AssertNothingSaved();
    }

    [Fact]
    public async Task Saved_token_stays_when_only_a_key_changes()
    {
        await Connect();
        var key = Hotkey.Parse("Ctrl+Shift+X")!;
        Assert.Null(await _connection.ConnectAsync($"{Address}/", "", key, Hotkey.DefaultLatest, Ct));
        Assert.Equal(key, _store.Load()!.Send);
        Assert.Equal(FakeToolbox.Token, _secrets.Token);
    }

    [Fact]
    public async Task Saved_token_never_goes_to_a_new_address()
    {
        await Connect();
        _api.Requests.Clear();
        Assert.Equal("Für eine andere Adresse ist das Token noch einmal nötig.", await Connect("https://anderswo.test", ""));
        Assert.Empty(_api.Requests);
        Assert.Equal(Address, _store.Load()!.Address.OriginalString.TrimEnd('/'));
    }

    [Fact]
    public async Task Locked_secret_store_is_explained()
    {
        _secrets.Broken = true;
        Assert.Equal("Der Schlüsselbund ist gesperrt.", await Connect());
        AssertNothingSaved();
        _store.Save(new Settings(new Uri(Address), Hotkey.DefaultSend, Hotkey.DefaultLatest));
        Assert.Equal("Der Schlüsselbund ist gesperrt.", await _connection.LoadAsync());
        Assert.Null(_connection.Toolbox);
    }

    [Fact]
    public async Task New_token_is_never_kept_for_the_old_address()
    {
        // An der Stelle der Datei steht ein Ordner, also scheitert das Speichern.
        Directory.CreateDirectory(_store.Path);
        Assert.Equal("Die Einstellungen ließen sich nicht speichern.", await Connect());
        Assert.Null(_secrets.Token);

        _secrets.Token = "tbx_alt";
        await Connect();
        Assert.Equal("tbx_alt", _secrets.Token);
        Assert.Null(_connection.Toolbox);
    }

    [Fact]
    public void Gives_up_after_ten_seconds()
        => Assert.Equal(
            TimeSpan.FromSeconds(10),
            Connection.CreateHttpClient(_api, FakeToolbox.Address, FakeToolbox.Token).Timeout);

    [Fact]
    public async Task Token_never_follows_a_redirect()
    {
        using var server = new RedirectingServer();
        var connection = new Connection(_store, _secrets, Connection.CreateHandler());
        var error = await connection.ConnectAsync(
            server.Address, FakeToolbox.Token, Hotkey.DefaultSend, Hotkey.DefaultLatest, Ct);
        Assert.StartsWith("Statt der Toolbox antwortet eine Weiterleitung.", error);
        Assert.Equal(1, server.Requests);
        Assert.Null(_secrets.Token);
    }

    /// <summary>Leitet jede Anfrage an sich selbst weiter; wer folgt, wird also noch einmal gezählt.</summary>
    private sealed class RedirectingServer : IDisposable
    {
        private readonly HttpListener _listener = new();

        public RedirectingServer()
        {
            using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                Address = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}";
            }
            _listener.Prefixes.Add($"{Address}/");
            _listener.Start();
            _ = RunAsync();
        }

        public string Address { get; }
        public int Requests { get; private set; }

        private async Task RunAsync()
        {
            try
            {
                while (true)
                {
                    var context = await _listener.GetContextAsync();
                    Requests++;
                    context.Response.Redirect($"{Address}/login");
                    context.Response.Close();
                }
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
            {
            }
        }

        public void Dispose() => _listener.Close();
    }
}
