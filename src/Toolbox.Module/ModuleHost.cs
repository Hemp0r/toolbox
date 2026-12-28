using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Toolbox.Abstractions;

namespace Toolbox.Module;

/// <summary>
/// Übersetzt zwischen dem Protokoll am Socket und den Schnittstellen aus Toolbox.Abstractions. Getrennt von
/// <see cref="ModuleProgram"/>, damit Tests ein Modul im eigenen Prozess laufen lassen können.
/// </summary>
public static class ModuleHost
{
    /// <param name="configure">Läuft nach dem Modul und ersetzt dessen Dienste, etwa die Uhr in Tests.</param>
    public static WebApplication Build(
        IModule module, ModuleSettings settings, Action<IServiceCollection>? configure = null)
    {
        if (module.Id != settings.Id)
            throw new InvalidOperationException(
                $"The module reports the ID \"{module.Id}\", module.json says \"{settings.Id}\".");

        // Leer, damit weder Umgebungsvariablen noch eine appsettings.json das Verhalten ändern.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environments.Production,
        });
        builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = ModuleProtocol.MaxBodyBytes;
            // Toolbox-Blocked-Users nennt alle gesperrten Nutzer, je 37 Zeichen. Das reicht für über 6.000.
            kestrel.Limits.MaxRequestHeadersTotalSize = 256 * 1024;
            kestrel.ListenUnixSocket(settings.Socket);
        });
        // Der Kern wartet 10 Sekunden, dann beendet er das Modul hart.
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(5));
        builder.Logging
            .AddSimpleConsole(console =>
            {
                console.SingleLine = true;
                console.ColorBehavior = LoggerColorBehavior.Disabled;
            })
            .AddFilter("Microsoft", LogLevel.Warning);

        var services = builder.Services;
        services.AddRouting();
        services.AddProblemDetails();
        services.AddOpenApi();
        services.AddHttpContextAccessor();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<ICurrentUser, ModuleUser>();
        services.AddSingleton<IHeavyWork, ModuleHeavyWork>();
        services.AddSingleton<IPublicAccess>(provider => new ModulePublicAccess(provider.GetRequiredService<IHttpContextAccessor>(), settings));
        services.AddSingleton(new ToolboxDatabase(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(settings.DataFolder, ModuleProtocol.DatabaseFile),
        }.ToString()));
        services.AddSingleton(new ModulePaths(settings.DataFolder, settings.TempFolder));
        // Sonst nichts, auch keine Umgebungsvariablen.
        module.ConfigureServices(services, new ConfigurationBuilder().AddInMemoryCollection(settings.Settings.Select(setting =>
            KeyValuePair.Create(setting.Key, (string?)setting.Value.ToString(CultureInfo.InvariantCulture)))).Build());
        configure?.Invoke(services);

        var tools = new ModuleTools();
        module.MapTools(tools);
        services.AddSingleton(tools);
        services.AddSingleton<ModuleToolRunner>();
        var cleanups = services.Where(d => !d.IsKeyedService && d.ServiceType == typeof(ICleanupTask)).ToList();

        var app = builder.Build();
        app.Use(Guard(settings.Secret));
        app.Use(ReadToEndAsync);
        // Den Header reicht der Kern durch.
        app.UseRequestLanguage();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseRouting();
        MapProtocol(app, settings, cleanups);
        module.MapEndpoints(app.MapGroup($"/api/{settings.Id}").AnswerRejections());
        if (module is IPublicModule open)
            open.MapPublicEndpoints(app.MapGroup(ModuleProtocol.PublicPath).ExcludeFromDescription().AnswerRejections());
        return app;
    }

    /// <summary>
    /// Bringt module.db auf den Stand des Moduls und legt sie beim ersten Mal an. Danach steht <paramref name="dataVersion"/>
    /// in der Datei selbst, ohne Reste daneben: Der Kern liest sie dort, ohne die Datenbank zu öffnen.
    /// </summary>
    public static async Task MigrateAsync(WebApplication app, int dataVersion, CancellationToken ct)
    {
        await using (var scope = app.Services.CreateAsyncScope())
            foreach (var registration in scope.ServiceProvider.GetServices<ModuleDbRegistration>())
                await ((DbContext)scope.ServiceProvider.GetRequiredService(registration.ContextType))
                    .Database.MigrateAsync(ct);

        await using var connection = new SqliteConnection(
            app.Services.GetRequiredService<ToolboxDatabase>().ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA journal_mode=WAL; PRAGMA user_version={dataVersion}; PRAGMA wal_checkpoint(TRUNCATE);";
        await command.ExecuteNonQueryAsync(ct);
        await connection.CloseAsync();
        // Erst wenn die letzte Verbindung zu ist, verschwinden die Dateien neben der Datenbank.
        SqliteConnection.ClearPool(connection);
    }

    /// <summary>
    /// Lässt nur den Kern durch. Der Socket ist für andere Module erreichbar, das Geheimnis kennen sie nicht.
    /// </summary>
    private static Func<HttpContext, RequestDelegate, Task> Guard(string secret)
    {
        var expected = Encoding.UTF8.GetBytes(secret);
        return async (context, next) =>
        {
            var request = context.Request;
            var known = CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(request.Headers[ModuleProtocol.Secret].ToString()), expected);
            // Zweite Sicherung: Der Kern reicht nie die Anfrage eines Nutzers an diese Adressen weiter.
            var misled = request.Path.StartsWithSegments(ModuleProtocol.InternalPath)
                && request.Headers[ModuleProtocol.Caller].ToString() is not ("" or ModuleProtocol.CallerAgent);
            // Besucher ohne Anmeldung erreichen nur öffentliche Wege, und die erreicht sonst niemand.
            var misplaced = request.Path.StartsWithSegments(ModuleProtocol.PublicPath)
                != (request.Headers[ModuleProtocol.Caller].ToString() == ModuleProtocol.CallerPublic);
            if (!known || misled || misplaced)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            await next(context);
        };
    }

    /// <summary>
    /// Lehnt das Modul ab, ohne den Body zu lesen, wartet Kestrel nur 5 Sekunden auf den Rest und schließt dann die Verbindung. Der Kern
    /// liest eine Antwort aber erst, wenn er alles geschickt hat, und hielte das Modul für abgestürzt.
    /// </summary>
    private static async Task ReadToEndAsync(HttpContext context, RequestDelegate next)
    {
        await next(context);
        try
        {
            await context.Request.Body.CopyToAsync(Stream.Null, context.RequestAborted);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException)
        {
            // Der Nutzer ist weg, es war zu viel, oder das Modul hat den Body selbst geschlossen. Die Antwort steht schon fest.
        }
    }

    private static void MapProtocol(WebApplication app, ModuleSettings settings, List<ServiceDescriptor> cleanups)
    {
        // Sofort, damit ein fehlerhaftes Werkzeug den Start verhindert und nicht erst den ersten Aufruf.
        var runner = app.Services.GetRequiredService<ModuleToolRunner>();
        var info = new ModuleInfo(settings.Id, settings.Version, runner.Infos);

        app.MapGet(ModuleProtocol.InfoPath, () => info).ExcludeFromDescription();
        app.MapPost(ModuleProtocol.ToolsPath + "{name}", (string name, HttpContext http) => runner.RunAsync(name, http))
            .ExcludeFromDescription();
        app.MapPost(ModuleProtocol.CleanupPath, (HttpContext http, ILogger<ModuleInfo> logger)
                => CleanAsync(cleanups, http, logger))
            .ExcludeFromDescription();
        app.MapOpenApi(ModuleProtocol.OpenApiPath);
    }

    private static async Task<IResult> CleanAsync(List<ServiceDescriptor> cleanups, HttpContext http, ILogger logger)
    {
        var failed = false;
        foreach (var registration in cleanups)
        {
            // Jede Aufgabe einzeln: Mit GetServices verhinderte eine nicht erzeugbare alle anderen.
            await using var scope = http.RequestServices.CreateAsyncScope();
            try
            {
                var task = (ICleanupTask)(registration.ImplementationInstance
                    ?? registration.ImplementationFactory?.Invoke(scope.ServiceProvider)
                    ?? ActivatorUtilities.CreateInstance(scope.ServiceProvider, registration.ImplementationType!));
                await task.RunAsync(http.RequestAborted);
            }
            catch (Exception ex) when (!http.RequestAborted.IsCancellationRequested)
            {
                logger.LogError(ex, "Cleanup failed");
                failed = true;
            }
        }
        return failed ? Results.StatusCode(StatusCodes.Status500InternalServerError) : Results.NoContent();
    }
}
