using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;

namespace Toolbox.Tests;

/// <summary>Der ganze Kern auf einem temporären Datenordner, mit nachgestelltem Authelia.</summary>
public sealed class ToolboxFactory : WebApplicationFactory<Program>
{
    private readonly string _temp = Directory.CreateTempSubdirectory("toolbox-tests-").FullName;
    private readonly string[] _modules;
    private readonly CapturingLogs _logs = new();

    public ToolboxFactory(string[]? modules = null, string? dataDirectory = null)
    {
        _modules = modules ?? ["good"];
        DataDirectory = dataDirectory ?? Path.Combine(_temp, "data");
        ClientOptions.BaseAddress = new Uri("https://localhost");
        ClientOptions.AllowAutoRedirect = false;
    }

    public string DataDirectory { get; }

    // Nahe an der echten Zeit: Cookie-Container und Token-Prüfung kennen die Testuhr nicht.
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    public FakeAuthelia Authelia { get; } = new();

    public IEnumerable<string> LogMessages => _logs.Messages;

    /// <summary>Überschreibt Einstellungen; muss vor dem ersten Client gesetzt werden.</summary>
    public Dictionary<string, string> Settings { get; } = [];

    public HttpClient CreateAnonymousClient() => CreateClient();

    public async Task<HttpClient> CreateSessionClient(string name)
    {
        var client = CreateClient();
        var response = await client.GetAsync($"/test/login?name={name}", TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        var settings = new Dictionary<string, string>
        {
            ["Data:Directory"] = DataDirectory,
            ["Modules:Paths:0"] = ModuleFolders.CreateRoot(_temp, _modules),
            ["Auth:Authority"] = FakeAuthelia.Issuer,
            ["Auth:ClientId"] = FakeAuthelia.ClientId,
            ["Auth:ClientSecret"] = FakeAuthelia.ClientSecret,
        };
        foreach (var (key, value) in Settings)
            settings[key] = value;

        // UseSetting, weil Program die Werte schon vor Build() liest.
        foreach (var (key, value) in settings)
            builder.UseSetting(key, value);

        builder.UseEnvironment("Production");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);
            services.AddSingleton<ILoggerProvider>(_logs);
            services.AddSingleton<IStartupFilter, TestLogin>();
            services.Configure<OpenIdConnectOptions>(
                OpenIdConnectDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = Authelia);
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
    }

    /// <summary>Meldet ohne Authelia an, auf demselben Weg wie OIDC. Gibt es nur in den Tests.</summary>
    private sealed class TestLogin : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Map("/test/login", login => login.Run(async context =>
            {
                string name = context.Request.Query["name"]!;
                string subject = context.Request.Query["sub"].FirstOrDefault() ?? name;
                var sessions = context.RequestServices.GetRequiredService<UserSessions>();
                var principal = await sessions.CreateAsync(
                    FakeAuthelia.Issuer, subject, name, context.RequestAborted);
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
