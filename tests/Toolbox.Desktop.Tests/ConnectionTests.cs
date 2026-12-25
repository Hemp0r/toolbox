using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Avalonia.Input;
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
        _connection = new Connection(_store, _secrets, _ => _api);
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
        Assert.Equal(
            ["GET https://toolbox.test/api/snippets?page=1&pageSize=1", "GET https://toolbox.test/api/me"], _api.Requests);
        Assert.Equal(FakeToolbox.Secret, _secrets.Token);
        Assert.DoesNotContain("tbx_", File.ReadAllText(_store.Path));
        Assert.NotNull(_connection.Toolbox);
        Assert.Equal("Anna", _connection.Settings!.Account);

        var restarted = new Connection(_store, _secrets, _ => _api);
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
    [InlineData(HttpStatusCode.Forbidden, "Snippets sind für dich nicht freigegeben, oder das Token gilt nicht für das Modul „snippets“.")]
    [InlineData(HttpStatusCode.NotFound, "Auf der Toolbox läuft das Modul „snippets“ nicht.")]
    [InlineData(HttpStatusCode.Found, "Statt der Toolbox antwortet eine Weiterleitung.")]
    public async Task Refusal_is_not_saved(HttpStatusCode status, string message)
    {
        _api.Answer = () => FakeToolbox.Problem(status);
        Assert.StartsWith(message, await Connect());
        AssertNothingSaved();
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, "Die Toolbox ist gerade nicht erreichbar.")]
    [InlineData(HttpStatusCode.OK, "Die Toolbox sagt nicht, zu welchem Konto das Token gehört.")]
    public async Task Token_of_an_unknown_account_is_not_saved(HttpStatusCode status, string message)
    {
        _api.MeAnswer = () => status == HttpStatusCode.OK
            ? FakeToolbox.Json(new { id = Guid.NewGuid(), name = " " })
            : FakeToolbox.Problem(status);
        Assert.Equal(message, await Connect());
        AssertNothingSaved();
    }

    [Theory]
    [InlineData("MacBook", "MacBook")]
    [InlineData("Küche 👋", "Küche 👋")]
    [InlineData(" Mac\u202E\u200B\nBook\U000E0041 ", "MacBook")]
    [InlineData("\u200B", "Unbekannter Rechner")]
    [InlineData("", "Unbekannter Rechner")]
    public void Computer_name_is_one_the_toolbox_accepts(string name, string expected)
        => Assert.Equal(expected, Connection.ComputerName(name));

    [Fact]
    public void Computer_name_has_at_most_80_characters()
    {
        Assert.Equal(new string('n', 80), Connection.ComputerName(new string('n', 81)));
        // Kein halbes Emoji am Ende.
        Assert.Equal(new string('n', 79), Connection.ComputerName(new string('n', 79) + "👋"));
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
        Assert.Equal(FakeToolbox.Secret, _secrets.Token);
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

        Directory.Delete(_store.Path);
        Assert.Null(await Connect());
        File.Delete(_store.Path);
        Directory.CreateDirectory(_store.Path);
        Assert.Equal("Die Einstellungen ließen sich nicht speichern.", await Connect("https://neu.test"));
        Assert.Equal(FakeToolbox.Secret, _secrets.Token);
        Assert.Equal(Address, _connection.Settings!.Address.OriginalString.TrimEnd('/'));
    }

    [Fact]
    public void Gives_up_after_ten_seconds()
        => Assert.Equal(
            TimeSpan.FromSeconds(10),
            Connection.CreateHttpClient(_api, FakeToolbox.Address, FakeToolbox.Token).Timeout);

    [Fact]
    public async Task Token_never_follows_a_redirect()
    {
        using var server = new OneAnswerServer("302 Found", "Location: /login");
        var connection = new Connection(_store, _secrets, Connection.CreateHandler);
        var error = await connection.ConnectAsync(
            server.Address, FakeToolbox.Token, Hotkey.DefaultSend, Hotkey.DefaultLatest, Ct);
        Assert.StartsWith("Statt der Toolbox antwortet eine Weiterleitung.", error);
        Assert.Single(server.Requests);
        Assert.Null(_secrets.Token);
    }

    [Fact]
    public async Task Token_for_localhost_never_goes_through_a_proxy()
    {
        using var toolbox = new OneAnswerServer("401 Unauthorized");
        using var proxy = new OneAnswerServer("502 Bad Gateway");
        var system = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = new WebProxy(proxy.Address);
        try
        {
            var connection = new Connection(_store, _secrets, Connection.CreateHandler);
            await connection.ConnectAsync(
                toolbox.Address, FakeToolbox.Token, Hotkey.DefaultSend, Hotkey.DefaultLatest, Ct);
            Assert.Empty(proxy.Requests);
            Assert.Contains(FakeToolbox.Token, Assert.Single(toolbox.Requests));

            // Mit https sieht der Proxy nur den Namen des Hosts.
            await connection.ConnectAsync(
                "https://toolbox.test", FakeToolbox.Token, Hotkey.DefaultSend, Hotkey.DefaultLatest, Ct);
            var request = Assert.Single(proxy.Requests);
            Assert.StartsWith("CONNECT toolbox.test:443", request);
            Assert.DoesNotContain("tbx_", request);
        }
        finally
        {
            HttpClient.DefaultProxy = system;
        }
    }

    [Fact]
    public async Task Token_is_only_used_for_the_address_it_was_saved_for()
    {
        await Connect();
        // Als wäre die App zwischen den beiden Schritten des Speicherns abgestürzt.
        _store.Save(_store.Load()! with { Address = new Uri("https://anderswo.test") });
        _api.Requests.Clear();
        var restarted = new Connection(_store, _secrets, _ => _api);
        Assert.Null(await restarted.LoadAsync());
        Assert.Null(restarted.Toolbox);
        Assert.Equal("Das Token fehlt.", await restarted.ConnectAsync(
            "https://anderswo.test", "", Hotkey.DefaultSend, Hotkey.DefaultLatest, Ct));
        Assert.Empty(_api.Requests);
    }

    [Theory]
    [InlineData("tbx_ohne-adresse")]
    [InlineData("")]
    [InlineData("https://toolbox.test/ ")]
    [InlineData("https://toolbox.test/ tbx_a tbx_b")]
    public async Task Unknown_secret_means_setting_up_again(string secret)
    {
        await Connect();
        _secrets.Token = secret;
        var restarted = new Connection(_store, _secrets, _ => _api);
        Assert.Null(await restarted.LoadAsync());
        Assert.Null(restarted.Toolbox);
    }

    [Fact]
    public async Task Reserved_combination_is_refused()
    {
        Assert.StartsWith("Diese Tastenkombination", await _connection.ConnectAsync(
            Address, FakeToolbox.Token, new Hotkey(KeyModifiers.Meta, Key.V), Hotkey.DefaultLatest, Ct));
        Assert.Empty(_api.Requests);
    }

    /// <summary>Beantwortet jede Anfrage gleich und merkt sich deren Kopf.</summary>
    private sealed class OneAnswerServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly byte[] _answer;

        public OneAnswerServer(string status, string? header = null)
        {
            _answer = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status}\r\n{(header is null ? "" : $"{header}\r\n")}Content-Length: 0\r\nConnection: close\r\n\r\n");
            _listener.Start();
            _ = RunAsync();
        }

        public string Address => $"http://localhost:{((IPEndPoint)_listener.LocalEndpoint).Port}";
        public ConcurrentQueue<string> Requests { get; } = [];

        private async Task RunAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync();
                    using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
                    var head = "";
                    while (await reader.ReadLineAsync() is { Length: > 0 } line)
                        head += line + "\n";
                    // Vor der Antwort: danach ist der Aufrufer schon fertig.
                    Requests.Enqueue(head);
                    await client.GetStream().WriteAsync(_answer);
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException)
            {
                // Der Test ist zu Ende.
            }
        }

        public void Dispose() => _listener.Stop();
    }

    /// <summary>Am Mac legt jedes Schreiben einen neuen Eintrag an.</summary>
    [Fact]
    public async Task Changing_a_setting_leaves_the_secret_alone()
    {
        await Connect();
        var restarted = new Connection(_store, _secrets, _ => _api);
        await restarted.LoadAsync();
        foreach (var key in new[] { Key.X, Key.Y })
            Assert.Null(await restarted.ConnectAsync(
                Address, "", new Hotkey(KeyModifiers.Control | KeyModifiers.Shift, key), Hotkey.DefaultLatest, Ct));
        Assert.Equal(1, _secrets.Writes);
        Assert.Equal(Key.Y, _store.Load()!.Send.Key);

        Assert.Null(await restarted.ConnectAsync(
            "https://neu.test", FakeToolbox.Token, Hotkey.DefaultSend, Hotkey.DefaultLatest, Ct));
        Assert.Equal($"https://neu.test/ {FakeToolbox.Token}", _secrets.Token);
    }

    [Fact]
    public async Task Refused_secret_does_not_prevent_connecting_again()
    {
        await Connect();
        _secrets.Refused = true;
        var restarted = new Connection(_store, _secrets, _ => _api);
        Assert.NotNull(await restarted.LoadAsync());
        Assert.Null(await restarted.ConnectAsync(
            Address, FakeToolbox.Token, Hotkey.DefaultSend, Hotkey.DefaultLatest, Ct));
        Assert.NotNull(restarted.Toolbox);
        Assert.Equal(FakeToolbox.Secret, _secrets.Read());
    }

    [Fact]
    public async Task Secret_that_is_not_kept_is_noticed()
    {
        _secrets.Forgets = true;
        Assert.Equal("Die Anmeldung lässt sich auf diesem Rechner nicht aufbewahren.", await Connect());
        AssertNothingSaved();
    }
}
