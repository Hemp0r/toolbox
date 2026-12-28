using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using ModelContextProtocol.Client;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;
using Toolbox.Host.Maintenance;
using Toolbox.Host.Modules;
using Toolbox.Host.Processes;
using Toolbox.TestPackage;

namespace Toolbox.Tests;

/// <summary>Der ganze Kern auf einem temporären Datenordner, mit nachgestelltem Authelia.</summary>
public sealed class ToolboxFactory : WebApplicationFactory<Program>
{
    private readonly string _temp = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly string[] _modules;
    private readonly CapturingLogs _logs = new();
    private readonly string _sockets = ShortTemp.Create();
    private readonly InProcessLauncher _launcher;

    /// <param name="modules">Module des Kerns und die, die mit der Toolbox kommen, sonst steht der Name für das Testmodul.</param>
    public ToolboxFactory(string[]? modules = null, string? dataDirectory = null)
    {
        _modules = modules ?? ["good"];
        _launcher = new InProcessLauncher(module => CreateModule?.Invoke(module.Id)
            ?? (PackageModules.Contains(module.Id) ? PackageModules.Create(module.Id) : null)
            ?? new ProbeModule(module.Id, Counts, module.Manifest!.Version.ToString()), Clock);
        DataDirectory = dataDirectory ?? Path.Combine(_temp, "data");
        ClientOptions.BaseAddress = new Uri("https://localhost");
        ClientOptions.AllowAutoRedirect = false;
    }

    public string DataDirectory { get; }

    // Nahe an der echten Zeit: Cookie-Container und Token-Prüfung kennen die Testuhr nicht.
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    public FakeAuthelia Authelia { get; } = new();

    public IEnumerable<string> LogMessages => _logs.Messages;

    /// <summary>Ohne erlaubte Adresse ist MCP aus.</summary>
    public bool Mcp { get; init; } = true;

    public const int McpPort = 8081;

    /// <summary>Die einzige Adresse, die ohne eigene Einstellung an den MCP-Port darf.</summary>
    public const string AgentAddress = "192.168.1.20";

    public const int SharePort = 8082;

    public const string ShareUrl = "https://link.example.com";

    /// <summary>Ob es eine öffentliche Adresse gibt. Ohne sie ist nichts öffentlich.</summary>
    public bool Share { get; init; }

    /// <summary>IDs, unter denen das Testpaket installiert ist.</summary>
    public string[] Packages { get; init; } = [];

    /// <summary>Ändert module.json aller Testpakete. Aufgeräumt wird bei ihnen nicht, das weckte sie nebenbei.</summary>
    public Action<JsonObject>? Manifest { get; init; }

    /// <summary>Ob Module wirklich eigene Prozesse bekommen. Sonst laufen sie im Testprozess, mit der Testuhr.</summary>
    public bool RealProcesses { get; init; }

    /// <summary>Darin hat jedes Modul seinen Zwischenordner.</summary>
    public string TempDirectory => _sockets;

    public string ModulesDirectory { get => field ?? Path.Combine(_temp, "pakete"); init; }

    /// <summary>Stellt einzelne Starte von Modulen anders nach, siehe <see cref="InProcessLauncher.Replace"/>.</summary>
    public Func<ModuleLaunch, ModuleOutput, IModuleProcess?>? ReplaceProcess { set => _launcher.Replace = value; }

    /// <summary>Wie oft ein Modulprozess gestartet wurde.</summary>
    public int ModuleStarts => _launcher.Starts;

    public ProbeCounts Counts { get; } = new();

    /// <summary>Was statt des Testmoduls in den Paketen steckt.</summary>
    public Func<string, IModule>? CreateModule { get; init; }

    /// <summary>Hält Module beim Starten auf, siehe <see cref="InProcessLauncher.Gates"/>.</summary>
    public Dictionary<string, Task> ModuleGates => _launcher.Gates;

    public int ModuleMigrations => _launcher.Migrations;

    public int MostModulesAtOnce => _launcher.MostAtOnce;

    /// <summary>Ob der erste Client wartet, bis der Kern alle Module einmal eingerichtet oder es versucht hat.</summary>
    public bool WaitForModules { get; init; } = true;

    /// <summary>Ob installierte Module ohne Regel für alle da sind. Im Betrieb trägt das die Installation ein.</summary>
    public bool AllowInstalledModules { get; init; } = true;

    public bool ModuleIsRunning(string id)
        => Services.GetRequiredService<ModuleProcesses>().StateOf(id) == ModuleState.Running;

    /// <summary>Überschreibt Einstellungen; muss vor dem ersten Client gesetzt werden.</summary>
    public Dictionary<string, string> Settings { get; } = [];

    /// <summary>Ersetzt Dienste des Kerns und seiner eigenen Module; muss vor dem ersten Client gesetzt werden.</summary>
    public Action<IServiceCollection>? ReplaceServices { get; set; }

    /// <summary>Ersetzt Dienste der Module im eigenen Prozess; muss vor dem ersten Client gesetzt werden.</summary>
    public Action<IServiceCollection>? ReplaceModuleServices { set => _launcher.ReplaceServices = value; }

    protected override void ConfigureClient(HttpClient client)
    {
        base.ConfigureClient(client);
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd(TestLanguage.Name);
    }

    public HttpClient CreateAnonymousClient() => CreateClient();

    /// <param name="groups">Was der Nutzer aus Authelia mitbringt; zählt nur mit "Auth:Groups".</param>
    public async Task<HttpClient> CreateSessionClient(string name, params string[] groups)
    {
        var client = CreateClient();
        var response = await client.GetAsync(
            $"/test/login?name={name}&groups={string.Join(',', groups)}", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return client;
    }

    /// <summary>Die Sitzung eines Admins, die Einrichtung ist schon abgeschlossen.</summary>
    public async Task<HttpClient> CreateAdminClient(string name, params string[] groups)
    {
        var client = await CreateSessionClient(name, groups);
        await CompleteSetup(name);
        return client;
    }

    /// <summary>Macht den Nutzer zum Admin; er muss sich schon einmal angemeldet haben.</summary>
    public Task CompleteSetup(string name) => WithDatabase(async db =>
    {
        var ct = TestContext.Current.CancellationToken;
        var user = await db.Users.SingleAsync(u => u.Name == name, ct);
        user.IsAdmin = true;
        db.Setup.Add(new CompletedSetup { CompletedAt = Clock.GetUtcNow().UtcDateTime, CompletedBy = user.Id });
        await db.SaveChangesAsync(ct);
    });

    /// <summary>Die ID dieses Nutzers; er muss sich schon einmal angemeldet haben.</summary>
    public async Task<Guid> UserId(string name)
    {
        var id = Guid.Empty;
        await WithDatabase(async db => id = (await db.Users.SingleAsync(u => u.Name == name, TestContext.Current.CancellationToken)).Id);
        return id;
    }

    public async Task WithDatabase(Func<CoreDbContext, Task> action)
    {
        await using var scope = Services.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<CoreDbContext>());
    }

    /// <summary>Schreibt die Regeln eines Moduls, ohne die Verwaltung zu benutzen.</summary>
    public Task SetModule(
        string id, bool disabled = false, bool restricted = false, Guid[]? users = null, string[]? groups = null)
        => WithDatabase(async db =>
        {
            var ct = TestContext.Current.CancellationToken;
            await db.Modules.Where(m => m.ModuleId == id).ExecuteDeleteAsync(ct);
            await db.Grants.Where(g => g.ModuleId == id).ExecuteDeleteAsync(ct);
            db.Modules.Add(new ModuleSetting { ModuleId = id, Disabled = disabled, Restricted = restricted });
            db.Grants.AddRange((users ?? []).Select(user =>
                new ModuleGrant { ModuleId = id, Kind = GrantKind.User, Subject = user.ToString("D") }));
            db.Grants.AddRange((groups ?? []).Select(group =>
                new ModuleGrant { ModuleId = id, Kind = GrantKind.Group, Subject = group }));
            await db.SaveChangesAsync(ct);
        });

    /// <summary>Meldet auf dem Weg an, den ein Browser geht.</summary>
    /// <returns>Die Antwort auf die Rückkehr und was die Toolbox bei Authelia angefragt hat.</returns>
    public async Task<(HttpResponseMessage Callback, Dictionary<string, string> Query)> LoginThroughAuthelia(
        HttpClient client, string returnUrl)
    {
        var ct = TestContext.Current.CancellationToken;
        var challenge = await client.GetAsync($"/login?returnUrl={Uri.EscapeDataString(returnUrl)}", ct);
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        var location = challenge.Headers.Location!;
        Assert.StartsWith(FakeAuthelia.Issuer + "/authorize?", location.AbsoluteUri);
        var query = QueryHelpers.ParseQuery(location.Query).ToDictionary(p => p.Key, p => p.Value.ToString());

        Authelia.Nonce = query["nonce"];
        var callback = await client.GetAsync(
            $"/signin-oidc?code=the-authorization-code&state={Uri.EscapeDataString(query["state"])}", ct);
        return (callback, query);
    }

    /// <summary>Ein Client ohne Cookie, mit einem neuen Token dieses Nutzers.</summary>
    public async Task<HttpClient> CreateTokenClient(string name, params string[] modules)
    {
        var session = await CreateSessionClient(name);
        var response = await session.PostAsJsonAsync(
            "/api/tokens", new CreateTokenRequest("test", modules, null), TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<CreatedToken>(TestContext.Current.CancellationToken);

        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created!.Token);
        return client;
    }

    /// <summary>Ein Client am MCP-Port, von einer erlaubten Adresse, mit einem neuen Token für Agenten.</summary>
    public async Task<HttpClient> CreateAgentClient(string name, string module, bool write, params string[] more)
    {
        var session = await CreateSessionClient(name);
        var response = await session.PostAsJsonAsync(
            "/api/tokens",
            new CreateTokenRequest("agent", [module, .. more], null, write ? TokenAccess.AgentWrite : TokenAccess.AgentRead),
            TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var created = await response.Content.ReadFromJsonAsync<CreatedToken>(TestContext.Current.CancellationToken);

        var client = CreateMcpPortClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", created!.Token);
        return client;
    }

    /// <summary>Ein KI-Agent, dessen Token diese Module nennt.</summary>
    public async Task<McpClient> CreateMcpClient(string name, string module, bool write, params string[] more)
        => await McpClient.CreateAsync(
            new HttpClientTransport(
                new HttpClientTransportOptions
                {
                    Endpoint = new Uri(ClientOptions.BaseAddress, "/mcp"),
                    TransportMode = HttpTransportMode.StreamableHttp,
                },
                await CreateAgentClient(name, module, write, more)),
            cancellationToken: TestContext.Current.CancellationToken);

    /// <summary>Ein Client am MCP-Port ohne Anmeldung.</summary>
    /// <param name="address">null: die Verbindung nennt keine Adresse.</param>
    public HttpClient CreateMcpPortClient(string? address = AgentAddress)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(LocalPortHeader, $"{McpPort}");
        if (address is not null)
            client.DefaultRequestHeaders.Add(RemoteAddressHeader, address);
        return client;
    }

    /// <summary>Lässt alle Anfragen dieses Clients am öffentlichen Port ankommen.</summary>
    public static HttpClient AtPublicPort(HttpClient client)
    {
        client.DefaultRequestHeaders.Add(LocalPortHeader, $"{SharePort}");
        return client;
    }

    public HttpClient CreatePublicClient() => AtPublicPort(CreateClient());

    /// <summary>
    /// Führt die Aufräumaufgaben eines Moduls aus. Nicht über den <c>CleanupService</c>: Den startet auch die Testuhr im
    /// Hintergrund. Geht sie weiter, während er noch arbeitet, ist seine Zeit um, und er lässt die Aufgabe beim nächsten
    /// Mal aus. Und sein tägliches Backup verträgt kein zweites zugleich.
    /// </summary>
    public async Task RunCleanup(string module)
    {
        var tasks = Services.GetRequiredService<CleanupTasks>();
        var catalog = Services.GetRequiredService<ModuleCatalog>();
        if (catalog.Find(module)?.Installed is { } installed)
        {
            await Services.GetRequiredService<ModuleCalls>().CleanupAsync(installed, TestContext.Current.CancellationToken);
            return;
        }
        var own = tasks.Registrations.Where(task => catalog.OwnerOf(task)?.Id == module).ToList();
        Assert.NotEmpty(own);
        foreach (var task in own)
            await tasks.RunAsync(task, Services, TestContext.Current.CancellationToken);
    }

    /// <summary>Kopfzeile, mit der ein Test den Port vorgibt, an dem die Anfrage ankommt.</summary>
    public const string LocalPortHeader = "X-Test-Local-Port";

    /// <summary>Kopfzeile, mit der ein Test die Absenderadresse der Verbindung vorgibt.</summary>
    public const string RemoteAddressHeader = "X-Test-Remote-Address";

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);
        var catalog = host.Services.GetRequiredService<ModuleCatalog>();
        // Wie es die Installation täte. Ohne Eintrag dürfte ein Paket niemand benutzen.
        if (AllowInstalledModules)
        {
            using var scope = host.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            var known = db.Modules.Select(m => m.ModuleId).ToList();
            db.Modules.AddRange(catalog.Entries.Where(e => e.Installed is not null && !known.Contains(e.Id))
                .Select(e => new ModuleSetting { ModuleId = e.Id }));
            db.SaveChanges();
        }
        if (WaitForModules && !SpinWait.SpinUntil(
            () => catalog.Entries.All(e => !e.Pending || e.SetupError is not null), TimeSpan.FromSeconds(30)))
            throw new TimeoutException("Die Module sind nicht eingerichtet.");
        return host;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var settings = new Dictionary<string, string>
        {
            ["Data:Directory"] = DataDirectory,
            ["Modules:Paths:0"] = ModuleFolders.CreateRoot(_temp, [.. _modules.Where(id => !PackageModules.Contains(id))]),
            ["Modules:Directory"] = ModulesDirectory,
            ["Modules:TempDirectory"] = _sockets,
            // Tests fragen nie nach außen.
            ["Modules:Catalog"] = "false",
            ["Auth:Authority"] = FakeAuthelia.Issuer,
            ["Auth:ClientId"] = FakeAuthelia.ClientId,
            ["Auth:ClientSecret"] = FakeAuthelia.ClientSecret,
            // Nicht veröffentlichte Dateien bekämen sonst andere Angaben zum Cache als im Betrieb.
            ["EnableStaticAssetsDevelopmentCaching"] = "true",
        };
        if (Mcp)
            settings["Mcp:AllowedNetworks:0"] = AgentAddress;
        if (Share)
            settings["Share:Url"] = ShareUrl;
        foreach (var (key, value) in Settings)
            settings[key] = value;

        foreach (var id in Packages)
            if (!Directory.Exists(Path.Combine(ModulesDirectory, id)))
                TestPackages.Install(ModulesDirectory, id, manifest: json =>
                {
                    json.Remove("cleanupHours");
                    Manifest?.Invoke(json);
                }, complete: RealProcesses);

        foreach (var id in _modules.Where(PackageModules.Contains))
            if (!Directory.Exists(Path.Combine(ModulesDirectory, id)))
                PackageModules.Install(ModulesDirectory, id, complete: RealProcesses);

        // UseSetting, weil Program die Werte schon vor Build() liest.
        foreach (var (key, value) in settings)
            builder.UseSetting(key, value);

        builder.UseEnvironment("Production");
        // Die Dateien der Webseite liegen erst nach dem Veröffentlichen neben dem Kern. Davor sucht
        // ASP.NET Core sie nur in der Umgebung Development von selbst in den Projektordnern.
        builder.UseStaticWebAssets();
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton<ILoggerProvider>(_logs);
            services.AddSingleton<IStartupFilter, TestLogin>();
            services.Configure<OpenIdConnectOptions>(
                OpenIdConnectDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = Authelia);
            if (!RealProcesses)
                services.AddSingleton<IModuleLauncher>(_launcher);
            ReplaceServices?.Invoke(services);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing || !Directory.Exists(_temp))
            return;

        using (var connection = new SqliteConnection($"Data Source={Path.Combine(DataDirectory, "toolbox.db")}"))
            SqliteConnection.ClearPool(connection);
        Directory.Delete(_temp, recursive: true);
        Directory.Delete(_sockets, recursive: true);
    }

    /// <summary>Meldet ohne Authelia an, auf demselben Weg wie OIDC. Gibt es nur in den Tests.</summary>
    private sealed class TestLogin : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            // TestServer kennt keine Absenderadresse; dieser Schritt läuft vor allem im Kern.
            app.Use((context, pipeline) =>
            {
                if (context.Request.Headers.TryGetValue(RemoteAddressHeader, out var address))
                    context.Connection.RemoteIpAddress = IPAddress.Parse(address.ToString());
                if (context.Request.Headers.TryGetValue(LocalPortHeader, out var port))
                    context.Connection.LocalPort = int.Parse(port.ToString());
                // Der Testserver lässt sie leer, Kestrel nie.
                var feature = context.Features.GetRequiredFeature<IHttpRequestFeature>();
                feature.RawTarget = context.Request.Path.ToUriComponent() + context.Request.QueryString;
                return pipeline(context);
            });
            app.Map("/test/login", login => login.Run(async context =>
            {
                string name = context.Request.Query["name"]!;
                string subject = context.Request.Query["sub"].FirstOrDefault() ?? name;
                var sessions = context.RequestServices.GetRequiredService<UserSessions>();
                var groups = context.RequestServices.GetRequiredService<GroupSettings>().Enabled
                    ? context.Request.Query["groups"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries)
                    : null;
                var principal = await sessions.CreateAsync(
                    FakeAuthelia.Issuer, subject, name, groups, context.RequestAborted);
                if (principal is null)
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                else
                    await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
            }));
            next(app);
        };
    }

    private sealed class CapturingLogs : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
