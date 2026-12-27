using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Abstractions;
using Toolbox.Host.Mcp;
using Toolbox.Module;
using Toolbox.TestPackage;

namespace Toolbox.Tests;

/// <summary>Das SDK für Module, im Testprozess über einen echten Socket.</summary>
public sealed class ModuleHostTests : IAsyncLifetime
{
    private const string Secret = "das-geheimnis";
    private static readonly Guid User = Guid.Parse("0194a000-0000-7000-8000-000000000001");

    private readonly string _folder = ShortTemp.Create();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero));
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Database => Path.Combine(_folder, "data", "module.db");

    private ModuleSettings Settings => new(
        "probe", "1.0.0", 1, "serve", Path.Combine(_folder, "s"), Secret, Path.Combine(_folder, "data"), _folder);

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "data"));
        _app = ModuleHost.Build(new ProbeModule("probe"), Settings, services => services.AddSingleton<TimeProvider>(_clock));
        await ModuleHost.MigrateAsync(_app, 1, Ct);
        await _app.StartAsync(Ct);
        _http = Client(Settings.Socket);
        _http.DefaultRequestHeaders.Add("Toolbox-Secret", Secret);
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _app.StopAsync(CancellationToken.None);
        await _app.DisposeAsync();
        using (var connection = new SqliteConnection($"Data Source={Database}"))
            SqliteConnection.ClearPool(connection);
        Directory.Delete(_folder, recursive: true);
    }

    [Theory]
    [InlineData("/_toolbox/info", null)]
    [InlineData("/_toolbox/info", "falsch")]
    [InlineData("/api/probe/ping", null)]
    [InlineData("/api/probe/ping", "falsch")]
    [InlineData("/gibt/es/nicht", null)]
    public async Task Without_the_secret_everything_is_403(string path, string? secret)
    {
        using var stranger = Client(Settings.Socket);
        if (secret is not null)
            stranger.DefaultRequestHeaders.Add("Toolbox-Secret", secret);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync(path, Ct)).StatusCode);
    }

    [Theory]
    [InlineData("GET", "/_toolbox/info")]
    [InlineData("POST", "/_toolbox/tools/probe_list")]
    [InlineData("POST", "/_toolbox/cleanup")]
    [InlineData("GET", "/_toolbox/openapi.json")]
    public async Task Forwarded_requests_never_reach_the_internal_calls(string method, string path)
    {
        foreach (var caller in (string[])["token", "session", "irgendwas"])
        {
            using var request = AsUser(method, path);
            request.Headers.Remove("Toolbox-Caller");
            request.Headers.Add("Toolbox-Caller", caller);
            Assert.Equal(HttpStatusCode.Forbidden, (await _http.SendAsync(request, Ct)).StatusCode);
        }
        Assert.Empty((await Notes()));
    }

    /// <summary>Zweite Sicherung: Der Kern schickt Besucher ohne Anmeldung nur unter "/public" und sonst niemanden dorthin.</summary>
    [Theory]
    [InlineData("public", "/public/s/abc", 200)]
    [InlineData("public", "/PUBLIC/s/abc", 200)]
    [InlineData("public", "/api/probe/ping", 403)]
    [InlineData("public", "/public/../api/probe/ping", 403)]
    [InlineData("public", "/public/%2e%2e/_toolbox/info", 403)]
    [InlineData("public", "/publicity", 403)]
    [InlineData("public", "/_toolbox/info", 403)]
    [InlineData("session", "/public/s/abc", 403)]
    [InlineData("token", "/public/s/abc", 403)]
    [InlineData("agent", "/public/s/abc", 403)]
    [InlineData("", "/public/s/abc", 403)]
    [InlineData("session", "/public", 403)]
    public async Task The_module_refuses_a_public_call_elsewhere_and_a_normal_call_there(string caller, string path, int status)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(
            "http://localhost" + path, new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true }));
        if (caller != "")
            request.Headers.Add("Toolbox-Caller", caller);
        Assert.Equal(status, (int)(await _http.SendAsync(request, Ct)).StatusCode);
    }

    /// <summary>Ein Nein wäre falsch, ein Ja gefährlich: Woanders kennt das Modul die Gesperrten nicht.</summary>
    [Fact]
    public async Task Only_public_routes_know_who_is_blocked()
        => Assert.Equal(HttpStatusCode.InternalServerError, (await _http.SendAsync(AsUser("GET", "/api/probe/public-active"), Ct)).StatusCode);

    [Theory]
    [InlineData("viewer,editor", true)]
    [InlineData("editor", true)]
    [InlineData("edit", false)]
    [InlineData("", false)]
    public async Task User_and_roles_arrive(string roles, bool editor)
    {
        using var request = AsUser("GET", "/api/probe/whoami");
        request.Headers.TryAddWithoutValidation("Toolbox-Roles", roles);
        var me = await (await _http.SendAsync(request, Ct)).Content.ReadFromJsonAsync<WhoAmI>(Ct);
        Assert.Equal((User, "Jürgen ß", editor), (me!.Id, me.Name, me.Editor));
    }

    [Theory]
    [InlineData("serve")]
    [InlineData("migrate")]
    public async Task Config_contains_exactly_the_settings(string mode)
    {
        IConfiguration? config = null;
        var settings = Settings with
        {
            Mode = mode, Socket = Path.Combine(_folder, "s2"),
            Settings = new Dictionary<string, long> { ["days"] = -7, ["maxFileMegabytes"] = 9007199254740991 },
        };
        await using (ModuleHost.Build(new ConfigModule(read => config = read), settings))
            Assert.Equal(
                new Dictionary<string, string?> { ["days"] = "-7", ["maxFileMegabytes"] = "9007199254740991" },
                config!.AsEnumerable().ToDictionary());
        // So steht es in der Anleitung.
        Assert.Equal(-7, config!.GetValue<long>("days"));

        await using (ModuleHost.Build(new ConfigModule(read => config = read), Settings with { Mode = mode, Socket = settings.Socket }))
            Assert.Empty(config!.AsEnumerable());
    }

    private sealed class ConfigModule(Action<IConfiguration> read) : IModule
    {
        public string Id => "probe";

        public void ConfigureServices(IServiceCollection services, IConfiguration config) => read(config);

        public void MapEndpoints(RouteGroupBuilder group)
        {
        }

        public void MapTools(ModuleTools tools)
        {
        }
    }

    [Fact]
    public async Task Info_lists_tools_like_the_core()
    {
        var tools = new ModuleTools();
        new ProbeModule("probe").MapTools(tools);
        var core = new McpTools(_app.Services, NullLogger<McpTools>.Instance);
        core.Add("probe", tools);
        var expected = core.All.Select(tool => tool.ProtocolTool).ToList();

        var info = await _http.GetFromJsonAsync<ModuleInfo>("/_toolbox/info", Ct);

        Assert.Equal(("probe", "1.0.0"), (info!.Id, info.Version));
        Assert.Equal(expected.Select(t => t.Name), info.Tools.Select(t => t.Name));
        Assert.Equal(expected.Select(t => t.Description), info.Tools.Select(t => t.Description));
        foreach (var (mine, theirs) in info.Tools.Zip(expected))
            Assert.True(JsonNode.DeepEquals(
                JsonNode.Parse(theirs.InputSchema.GetRawText()), JsonNode.Parse(mine.InputSchema.GetRawText())),
                $"{mine.Name}: {theirs.InputSchema} / {mine.InputSchema}");
        Assert.Equal(["text"], info.Tools.Single(t => t.Name == "probe_add").InputSchema
            .GetProperty("properties").EnumerateObject().Select(p => p.Name));
        Assert.True(info.Tools.Single(t => t.Name == "probe_add") is { Writes: true, Destructive: true });
    }

    [Theory]
    [InlineData("probe_text", "{}", 200, "\"Grüße an Jürgen ß\"")]
    [InlineData("probe_add", """{"text":"ä"}""", 200, """{"text":"Größe von „ä“","count":1}""")]
    [InlineData("probe_nothing", "{}", 204, "")]
    [InlineData("probe_list", """{"max":"viele"}""", 400, "Ungültige Argumente. Erwartet wird das Schema des Werkzeugs.")]
    [InlineData("probe_add", "{}", 400, "Ungültige Argumente. Erwartet wird das Schema des Werkzeugs.")]
    [InlineData("probe_add", "[1", 400, "Ungültige Argumente. Erwartet wird das Schema des Werkzeugs.")]
    [InlineData("probe_add", """{"text":""}""", 400, "Der Text fehlt.")]
    [InlineData("probe_fail", "{}", 500, null)]
    [InlineData("probe_andere", "{}", 404, "Dieses Werkzeug gibt es nicht.")]
    public async Task Tool_answers(string tool, string arguments, int status, string? expected)
    {
        using var request = AsUser("POST", $"/_toolbox/tools/{tool}");
        request.Content = new StringContent(arguments, Encoding.UTF8, "application/json");
        var response = await _http.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(status, (int)response.StatusCode);
        if (status < 300)
        {
            Assert.Equal(expected, body);
            return;
        }
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var detail = JsonDocument.Parse(body).RootElement.TryGetProperty("detail", out var value) ? value.GetString() : null;
        Assert.Equal(expected, detail);
        Assert.DoesNotContain("geheime", body);
    }

    [Fact]
    public async Task Rejection_and_error_look_like_in_the_core()
    {
        var rejected = await _http.SendAsync(AsUser("GET", "/api/probe/reject"), Ct);
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.Contains("Testablehnung", await rejected.Content.ReadAsStringAsync(Ct));

        var failed = await _http.SendAsync(AsUser("GET", "/api/probe/fail"), Ct);
        Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        Assert.DoesNotContain("geheime", await failed.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Migrate_creates_the_database()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "neu")).FullName;
        for (var i = 0; i < 2; i++)
        {
            await using var app = ModuleHost.Build(new ProbeModule("probe"), Settings with { DataFolder = folder });
            await ModuleHost.MigrateAsync(app, 7, Ct);

            Assert.Equal(["module.db"], Directory.GetFiles(folder).Select(Path.GetFileName));
            var header = (await File.ReadAllBytesAsync(Path.Combine(folder, "module.db"), Ct)).AsSpan(60, 4);
            Assert.Equal(7, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header));
        }
        Assert.Equal(["0"], await TestToolbox.Query(Path.Combine(folder, "module.db"), "SELECT COUNT(*) FROM probe_notes"));
    }

    [Fact]
    public async Task Cleanup_runs_without_a_user_and_with_the_replaced_clock()
    {
        var response = await _http.PostAsync("/_toolbox/cleanup", null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var note = Assert.Single(await Notes());
        Assert.Equal(("aufgeräumt", _clock.GetUtcNow().UtcDateTime), (note.Text, note.CreatedAt));
    }

    [Fact]
    public async Task Failing_cleanup_does_not_stop_the_others()
    {
        await using var app = ModuleHost.Build(
            new ProbeModule("probe"), Settings with { Socket = Settings.Socket + "2" },
            services => services.Insert(0, ServiceDescriptor.Scoped<ICleanupTask, FailingCleanup>()));
        await app.StartAsync(Ct);
        using var http = Client(Settings.Socket + "2");
        http.DefaultRequestHeaders.Add("Toolbox-Secret", Secret);

        Assert.Equal(HttpStatusCode.InternalServerError, (await http.PostAsync("/_toolbox/cleanup", null, Ct)).StatusCode);
        Assert.Single(await Notes());
        await app.StopAsync(Ct);
    }

    [Fact]
    public async Task Api_description_lists_only_the_routes_of_the_module()
    {
        var paths = JsonDocument.Parse(await _http.GetStringAsync("/_toolbox/openapi.json", Ct))
            .RootElement.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains("/api/probe/ping", paths);
        Assert.DoesNotContain(paths, path => path.StartsWith("/_toolbox"));
    }

    [Fact]
    public void Module_finds_its_folders()
        => Assert.Equal(new ModulePaths(Path.Combine(_folder, "data"), _folder), _app.Services.GetRequiredService<ModulePaths>());

    [Fact]
    public void Wrong_id_stops_the_start()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => ModuleHost.Build(new ProbeModule("andere"), Settings));
        Assert.Contains("andere", error.Message);
        Assert.Contains("probe", error.Message);
    }

    private sealed class FailingCleanup : ICleanupTask
    {
        public Task RunAsync(CancellationToken ct) => throw new InvalidOperationException("Testfehler");
    }

    private async Task<List<Note>> Notes()
        => (await _http.GetFromJsonAsync<List<Note>>("/api/probe/notes", Ct))!;

    private static HttpRequestMessage AsUser(string method, string path)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Add("Toolbox-User", User.ToString("D"));
        request.Headers.Add("Toolbox-User-Name", "J%C3%BCrgen%20%C3%9F");
        request.Headers.Add("Toolbox-Caller", path.StartsWith("/_toolbox") ? "agent" : "session");
        return request;
    }

    private static HttpClient Client(string socket) => new(new SocketsHttpHandler
    {
        ConnectCallback = async (_, ct) =>
        {
            var connection = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await connection.ConnectAsync(new UnixDomainSocketEndPoint(socket), ct);
            return new NetworkStream(connection, ownsSocket: true);
        },
    })
    {
        BaseAddress = new Uri("http://localhost"),
        DefaultRequestHeaders = { { "Accept-Language", "de" } },
    };
}
