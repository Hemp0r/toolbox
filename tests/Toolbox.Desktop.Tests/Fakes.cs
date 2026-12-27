using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Web;
using Toolbox.Client;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Tests;

internal sealed class FakeClipboard : IClipboard
{
    public string? Text
    {
        get;
        set
        {
            field = value;
            _changes++;
        }
    } = "Vorher";

    public bool Broken { get; set; }

    /// <summary>Ob das System die Änderungen zählt.</summary>
    public bool Counts { get; set; }
    public int Reads { get; private set; }
    public long? ChangeCount => Counts ? _changes : null;

    private long _changes;

    /// <summary>So lange dauert das Lesen, etwa weil macOS erst den Nutzer fragt.</summary>
    public Task ReadDelay { get; set; } = Task.CompletedTask;

    public async Task<string?> GetTextAsync()
    {
        Reads++;
        var text = Broken ? throw new InvalidOperationException("belegt") : Text;
        await ReadDelay;
        return text;
    }

    public Task SetTextAsync(string text)
    {
        if (Broken)
            throw new InvalidOperationException("belegt");
        Text = text;
        return Task.CompletedTask;
    }
}

internal sealed class FakeSecrets : ISecretStore
{
    public string? Token { get; set; }
    public bool Broken { get; set; }

    /// <summary>Hält das Schreiben auf, als fragte der Schlüsselbund erst den Nutzer.</summary>
    public ManualResetEventSlim MayWrite { get; } = new(initialState: true);
    public volatile bool Writing;

    /// <summary>Hält die Prüfung auf, als fragte der Schlüsselbund erst den Nutzer.</summary>
    public ManualResetEventSlim MayCheck { get; } = new(initialState: true);

    public int Checks { get; private set; }
    public int Writes { get; private set; }

    /// <summary>Den vorhandenen Eintrag gibt der Schlüsselbund nicht frei; einen neuen schon.</summary>
    public bool Refused { get; set; }

    /// <summary>Nimmt an, behält aber nichts.</summary>
    public bool Forgets { get; set; }

    public void Check()
    {
        Checks++;
        Assert.True(MayCheck.Wait(TimeSpan.FromSeconds(15)));
        if (Broken)
            throw new SecretStoreException("Der Schlüsselbund ist gesperrt.");
    }

    public string? Read() => Broken || Refused ? throw new SecretStoreException("Der Schlüsselbund ist gesperrt.") : Token;

    public void Write(string token)
    {
        Writing = true;
        Assert.True(MayWrite.Wait(TimeSpan.FromSeconds(15)));
        Writes++;
        if (Broken)
            throw new SecretStoreException("Der Schlüsselbund ist gesperrt.");
        Refused = false;
        if (!Forgets)
            Token = token;
    }

    public void Delete() => Token = null;
}

internal sealed class FakeHotkeys : IHotkeys
{
    public Dictionary<HotkeyAction, Hotkey> Registered { get; } = [];
    public HashSet<Hotkey> Taken { get; } = [];
    public bool Supported { get; set; } = true;
    public event Action<HotkeyAction>? Pressed;

    event Action<HotkeyAction> IHotkeys.Pressed { add => Pressed += value; remove => Pressed -= value; }

    public bool TryRegister(HotkeyAction action, Hotkey key, out string? error)
    {
        error = Taken.Contains(key) ? "Eine andere App benutzt es schon." : null;
        return error is null && Registered.TryAdd(action, key);
    }

    public void Clear() => Registered.Clear();
    public void Press(HotkeyAction action) => Pressed?.Invoke(action);
    public void Dispose() { }
}

internal sealed class FakeAutostart : IAutostart
{
    public bool Supported { get; set; } = true;
    public bool Enabled { get; set; }
}

/// <summary>Der Browser samt dem, der darin bestätigt. Ohne <see cref="AnswerAsync"/> passiert nichts.</summary>
internal sealed class FakeBrowser : IBrowser
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false });

    public List<Uri> Opened { get; } = [];
    public bool Broken { get; set; }

    public Task<bool> OpenAsync(Uri address)
    {
        Opened.Add(address);
        return Task.FromResult(!Broken);
    }

    /// <summary>Ein Wert aus der zuletzt geöffneten Adresse.</summary>
    public string Value(string name) => HttpUtility.ParseQueryString(Opened[^1].Query)[name]!;

    /// <summary>Kommt zurück, wie es die Webseite nach dem Klick auf „Verbinden“ veranlasst.</summary>
    public Task<HttpResponseMessage> AnswerAsync(string code = FakeToolbox.Code, string? state = null)
        => GetAsync($"/?code={code}&state={state ?? Value("state")}");

    public Task<HttpResponseMessage> GetAsync(string path)
        => Http.GetAsync($"http://127.0.0.1:{Value("port")}{path}");

    /// <summary>Ob die App noch lauscht.</summary>
    /// <summary>Unter Last gibt das System den Port erst kurz nach dem Schließen frei.</summary>
    public bool StopsListening() => SpinWait.SpinUntil(() => !CanConnect(), TimeSpan.FromSeconds(5));

    public bool CanConnect()
    {
        using var client = new TcpClient();
        try
        {
            client.Connect(IPAddress.Loopback, int.Parse(Value("port")));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }
}

/// <summary>Die Toolbox, soweit die App sie benutzt. Antwortet wie SnippetEndpoints.</summary>
internal sealed class FakeToolbox : HttpMessageHandler
{
    public const string Token = "tbx_test-token";
    public const string Code = "einmal-code";
    public static readonly Uri Address = new("https://toolbox.test");

    /// <summary>So steht das Token im Schlüsselbund.</summary>
    public const string Secret = $"https://toolbox.test/ {Token}";

    /// <summary>Neueste zuerst.</summary>
    public List<Snippet> Snippets { get; } = [];
    public List<string> Requests { get; } = [];

    /// <summary>In welcher Sprache die App jede Antwort will.</summary>
    public List<string> Languages { get; } = [];

    /// <summary>Was die App zum Abholen des Tokens geschickt hat.</summary>
    public List<string> Redeemed { get; } = [];

    /// <summary>Antwortet beim Abholen des Tokens statt der Toolbox.</summary>
    public Func<HttpResponseMessage>? RedeemAnswer { get; set; }

    /// <summary>Der Name des Nutzers, dem das Token gehört.</summary>
    public string Account { get; set; } = "Anna";

    /// <summary>Antwortet auf die Frage nach dem Nutzer statt der Toolbox.</summary>
    public Func<HttpResponseMessage>? MeAnswer { get; set; }

    /// <summary>Antwortet statt der Toolbox.</summary>
    public Func<HttpResponseMessage>? Answer { get; set; }
    public Task Delay { get; set; } = Task.CompletedTask;

    /// <summary>So viele Anfragen hat die Toolbox fertig beantwortet.</summary>
    public int Answered { get; private set; }
    public DateTimeOffset Now { get; set; } = UiTest.Now;

    public Snippet Add(string content, string? title = null, TimeSpan age = default)
    {
        var snippet = new Snippet(Guid.NewGuid(), title, content, Now - age, Now.AddDays(7), false);
        Snippets.Add(snippet);
        return snippet;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.PathAndQuery;
        Requests.Add($"{request.Method} {request.RequestUri}");
        Languages.Add(request.Headers.AcceptLanguage.ToString());
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        await Delay.WaitAsync(ct);
        Answered++;
        if (path == "/api/connect/token")
        {
            Assert.Null(request.Headers.Authorization);
            Redeemed.Add(body);
            return RedeemAnswer?.Invoke() ?? Json(new CreatedToken(Guid.NewGuid(), Token, Now.AddDays(90)));
        }
        if (Answer is not null)
            return Answer();
        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: Token })
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        if (path == "/api/me")
            return MeAnswer?.Invoke() ?? Json(new Me(Guid.NewGuid(), Account));
        if (request.Method == HttpMethod.Post)
        {
            var created = Add(body);
            Snippets.Remove(created);
            Snippets.Insert(0, created);
            return Json(created, HttpStatusCode.Created);
        }

        if (path.StartsWith("/api/snippets?", StringComparison.Ordinal))
        {
            var size = int.Parse(path.Split("pageSize=")[1]);
            return Json(new SnippetPage(
                [.. Snippets.Take(size).Select(s => new SnippetListItem(
                    s.Id, s.Title, s.Content[..Math.Min(200, s.Content.Length)], s.CreatedAt, s.ExpiresAt, s.Pinned))],
                1, size, Snippets.Count));
        }

        var id = path.Split('/')[3];
        var content = (id == "latest" ? Snippets.FirstOrDefault() : Snippets.Find(s => s.Id.ToString() == id))?.Content;
        return content is null
            ? Problem(HttpStatusCode.NotFound)
            : new HttpResponseMessage { Content = new StringContent(content, Encoding.UTF8, "text/plain") };
    }

    public static HttpResponseMessage Json<T>(T value, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = JsonContent.Create(value, options: JsonSerializerOptions.Web) };

    public static HttpResponseMessage Problem(HttpStatusCode status, string? detail = null) => new(status)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(new { title = "Error", detail }), Encoding.UTF8, "application/problem+json"),
    };

    public static HttpResponseMessage Html()
        => new() { Content = new StringContent("<html>Anmelden</html>", Encoding.UTF8, "text/html") };

    public static HttpResponseMessage Redirect() => new(HttpStatusCode.Found)
    {
        Headers = { Location = new Uri("https://anderswo.test/login") },
    };
}

/// <summary>Ein eigener Ordner je Test. Kurz, weil Sockets nur kurze Pfade erlauben.</summary>
internal sealed class TempDirectory : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("tbx-").FullName;
    public void Dispose() => Directory.Delete(Path, recursive: true);
}
