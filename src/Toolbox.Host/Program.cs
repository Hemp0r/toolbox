using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Catalogs;
using Toolbox.Host.Cli;
using Toolbox.Host.Data;
using Toolbox.Host.Endpoints;
using Toolbox.Host.Mcp;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Pages;
using Toolbox.Host.Processes;
using Toolbox.Host.Share;

// Verwaltung im Container: liest nur die Einstellungen und startet nichts.
if (args is ["user", .. var userArgs])
    return await UserCommand.RunAsync(
        userArgs, WebApplication.CreateBuilder().Configuration, Console.Out, Console.Error);

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Logging.ClearProviders().AddJsonConsole();
// Die Anfrage-Logs enthalten die Query, bei /signin-oidc also den Anmeldecode.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);

// Auf "Trace" schriebe das Paket ganze Nachrichten ins Log.
builder.Logging.AddFilter("ModelContextProtocol", LogLevel.Warning);

using var startupLogging = LoggerFactory.Create(logging => logging.AddJsonConsole());
var starter = config["Modules:Starter"];
var protection = Protection.Detect(starter, startupLogging.CreateLogger<Protection>());
var storage = new ModuleStorage(
    config["Modules:Directory"] ?? Path.Combine(config["Data:Directory"] ?? "/data", "modules"),
    // Kurz, denn ein Pfad zu einem Socket darf nur rund 100 Zeichen lang sein.
    config["Modules:TempDirectory"] ?? "/tmp/toolbox",
    protection,
    config.GetValue("Modules:AllowUnprotected", false));
// Bevor jemand liest, was installiert ist: Vielleicht starb der Server mitten in einem Update.
await InstallRecovery.RunAsync(
    storage.Root, new DataDirectory(config["Data:Directory"] ?? "/data").BackupDirectory,
    startupLogging.CreateLogger("Toolbox.Host.Packages.InstallRecovery"));
var installed = InstalledModules.Load(storage, startupLogging.CreateLogger("Toolbox.Host.Packages.InstalledModules"));
var catalog = ModuleCatalog.Load(
    config.GetSection("Modules:Paths").Get<string[]>() ?? [],
    config.GetSection("Modules:Enabled").Get<string[]>() ?? [],
    installed,
    startupLogging.CreateLogger<ModuleCatalog>());

var mcp = McpSettings.Read(config);
mcp.OpenPort(builder.WebHost, config);
var share = ShareSettings.Read(config);
share.OpenPort(builder.WebHost, config);

builder.Services.AddSingleton(catalog);
builder.Services.AddSingleton(mcp);
builder.Services.AddToolboxDatabase(config);
builder.Services.AddToolboxAuth(config);
builder.Services.AddToolboxMcp();
builder.Services.AddToolboxShare(share);
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddCheck<ModuleHealth>("modules");
builder.Services.AddSingleton(HostMemory.Read());
builder.Services.AddSingleton<HeavyTurn>();
builder.Services.AddSingleton<IHeavyWork, HeavyWork>();
builder.Services.AddSingleton<PageTickets>();
builder.Services.AddModuleProcesses(new ProcessStarter(File.Exists(starter) ? starter : null, protection));
builder.Services.AddModulePackages(
    storage, config["Modules:Packages"], config.GetValue("Modules:AllowUpload", false));
builder.Services.AddCatalog(
    CatalogSource.ParseAddress(config["Modules:Catalog"]), config.GetValue("Modules:AllowCommunity", false));
// Zuletzt, damit TryAdd in einem Modul die Registrierungen des Kerns sieht.
catalog.ConfigureServices(builder.Services, config);

var app = builder.Build();

await app.Services.GetRequiredService<DatabaseMigrator>().MigrateAsync(app.Lifetime.ApplicationStopping);

// Ganz vorn: Auch Besucher ohne Anmeldung und KI-Agenten sollen Meldungen verstehen.
app.UseRequestLanguage();
app.UsePublicSite(share, config);
// Ohne diese Zeile stünde das Routing von selbst ganz vorn, noch vor dem öffentlichen Bereich.
app.UseRouting();
// Noch vor den Kopfzeilen der Proxys: hier zählt nur die Verbindung selbst.
app.UseMcpGate(mcp);
// Vor dem Rest, denn alles danach sieht Schema und Absenderadresse.
app.UseTrustedProxyHeaders(config);
app.Use((context, next) =>
{
    var api = context.Request.Path.StartsWithSegments("/api");
    context.Response.OnStarting(() =>
    {
        if (PageEndpoints.IsFile(context))
        {
            PageEndpoints.SetHeaders(context);
            return Task.CompletedTask;
        }
        // Ohne Angabe behält Cloudflare Adressen wie *.js von sich aus, auch Fehler und Weiterleitungen.
        if (api || context.Response.Headers.CacheControl.Count == 0)
            context.Response.Headers.CacheControl = "no-store";
        if (api)
        {
            context.Response.Headers.XContentTypeOptions = "nosniff";
            // WebKit schickt auch dann das Cookie mit, wenn ein Modul seinen iframe hierhin lenkt.
            context.Response.Headers.TryAdd("Content-Security-Policy", "frame-ancestors 'none'");
        }
        // Direkt im Browser geöffnet, liefe eine HTML-Antwort des Moduls sonst mit der Sitzung des Nutzers.
        if (context.GetEndpoint()?.Metadata.GetMetadata<ModuleRoute>() is { Isolated: true })
            context.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'; frame-ancestors 'none'";
        return Task.CompletedTask;
    });
    return next(context);
});
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseOriginCheck();
app.UseLoginLimit();
app.UseAuthentication();
app.UseModuleSwitch();
app.UseAuthorization();

app.MapCoreEndpoints();
app.MapModuleEndpoints();
app.MapPackageEndpoints();
app.MapSourceEndpoints();
app.MapPageEndpoints();
app.MapTokenEndpoints();
app.MapConnectEndpoints();
app.MapToolboxMcp();
app.MapShareEndpoints();
app.MapApiDocs();
app.MapWebsite();
// Zuletzt, damit die Prüfung der Modulrouten alle Routen des Kerns kennt.
app.MapModules(catalog);

// Danach, denn erst jetzt lassen sich Module dazunehmen, und vor der ersten Anfrage: So gibt es sie von Anfang an.
await app.Services.GetRequiredService<FirstInstall>().RunAsync(app.Lifetime.ApplicationStopping);

app.Run();
return 0;
