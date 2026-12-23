using Microsoft.Extensions.Diagnostics.HealthChecks;
using Toolbox.Host.Auth;
using Toolbox.Host.Data;
using Toolbox.Host.Endpoints;
using Toolbox.Host.Modules;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Logging.ClearProviders().AddJsonConsole();
// Die Anfrage-Logs enthalten die Query, bei /signin-oidc also den Anmeldecode.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);

using var startupLogging = LoggerFactory.Create(logging => logging.AddJsonConsole());
var catalog = ModuleCatalog.Load(
    config.GetSection("Modules:Paths").Get<string[]>() ?? [],
    config.GetSection("Modules:Enabled").Get<string[]>() ?? [],
    startupLogging.CreateLogger<ModuleCatalog>());

builder.Services.AddSingleton(catalog);
builder.Services.AddToolboxDatabase(config);
builder.Services.AddToolboxAuth(config);
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks().AddCheck("modules", () => catalog.Entries.All(e => e.IsActive)
    ? HealthCheckResult.Healthy()
    : HealthCheckResult.Degraded());
// Zuletzt, damit TryAdd in einem Modul die Registrierungen des Kerns sieht.
catalog.ConfigureServices(builder.Services, config);

var app = builder.Build();

await app.Services.GetRequiredService<DatabaseMigrator>().MigrateAsync(app.Lifetime.ApplicationStopping);

app.Use((context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
        context.Response.OnStarting(() =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return Task.CompletedTask;
        });
    return next(context);
});
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseOriginCheck();
app.UseAuthentication();
app.UseAuthorization();

app.MapCoreEndpoints();
app.MapModules(catalog);

app.Run();
