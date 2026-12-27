using System.ComponentModel;
using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Toolbox.Abstractions;
using Toolbox.Module;

namespace Toolbox.TestPackage;

public sealed record WhoAmI(Guid Id, string Name, bool Editor, Dictionary<string, string> Headers);

/// <param name="Settings">Wie das SDK sie liest.</param>
public sealed record ProcessView(
    string[] Variables, string[] Arguments, string? SettingsVariable, IReadOnlyDictionary<string, long> Settings, string? PublicUrl);

/// <summary>Was bei einem Besucher ohne Anmeldung ankam.</summary>
public sealed record PublicView(string Method, string Path, string Query, int Length, Dictionary<string, string> Headers);

public sealed record ToolAnswer(string Text, int Count);

/// <summary>Was ein Test im selben Prozess über laufende Anfragen erfährt.</summary>
public sealed class ProbeCounts
{
    /// <summary>Wie viele Anfragen das Modul als abgebrochen gesehen hat.</summary>
    public int Cancelled;

    /// <summary>Wie viele gerade warten.</summary>
    public int Waiting;

    /// <summary>Wie viele Anfragen von Besuchern ohne Anmeldung ankamen.</summary>
    public int Public;
}

/// <summary>Ein Modul im eigenen Prozess, das für die Tests allerlei tut, auch Verbotenes.</summary>
public sealed class ProbeModule(string id, ProbeCounts? counts = null, string version = "") : IModule, IPublicModule
{
    private readonly ProbeCounts _counts = counts ?? new ProbeCounts();
    private IConfiguration? _config;

    /// <summary>Länger wartet auch ein vergessener Aufruf nicht.</summary>
    private static readonly TimeSpan Forever = TimeSpan.FromMinutes(30);

    public string Id => id;

    public void ConfigureServices(IServiceCollection services, IConfiguration config)
    {
        _config = config;
        services.AddModuleDbContext<NotesDbContext>("probe");
        services.AddScoped<ICleanupTask, CleanupNote>();
    }

    public void MapEndpoints(RouteGroupBuilder group)
    {
        group.MapGet("/ping", () => "pong");
        group.MapGet("/version", () => version);
        group.MapGet("/whoami", (ICurrentUser user, HttpRequest request) => new WhoAmI(
            user.Id, user.Name, user.HasRole("editor"),
            request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase)));
        group.MapGet("/reject", string () => throw new RejectedException("Testablehnung", 409));
        group.MapGet("/fail", string () => throw new InvalidOperationException("geheime Einzelheit"));
        // Auch mit Methode und Body, wie bei 307.
        group.Map("/redirect", (string to, int status, HttpContext http) =>
        {
            http.Response.StatusCode = status;
            http.Response.Headers.Location = to;
        });
        group.MapGet("/status/{status:int}", (int status) => Results.Problem(detail: "Vom Modul", statusCode: status));
        group.MapGet("/process", () => new ProcessView(
            [.. Environment.GetEnvironmentVariables().Keys.Cast<string>().Order(StringComparer.Ordinal)],
            Environment.GetCommandLineArgs(), Environment.GetEnvironmentVariable(ModuleProtocol.SettingsVariable),
            ModuleSettings.Read().Settings, ModuleSettings.Read().PublicUrl));
        group.MapGet("/settings", () => _config!.AsEnumerable().ToDictionary());
        group.MapGet("/attempts", (string modules, string other) => Attempts.RunAsync(
            Environment.GetEnvironmentVariable(ModuleProtocol.DataVariable)!,
            Environment.GetEnvironmentVariable(ModuleProtocol.TempVariable)!, modules, other));
        // In einer eigenen Sitzung, damit es nicht genügt, die Prozessgruppe des Moduls zu beenden.
        group.MapGet("/child", () => (File.Exists("/usr/bin/setsid")
            ? Process.Start("/usr/bin/setsid", ["/bin/sleep", "300"])
            : Process.Start("/bin/sleep", "300")).Id);
        group.MapGet("/end", (IHostApplicationLifetime lifetime) => lifetime.StopApplication());
        group.MapGet("/crash", void () => Environment.Exit(3));

        // Spiegelt alles zurück, was ankam.
        group.Map("/echo/{**rest}", async (HttpContext http) =>
        {
            http.Response.ContentType = http.Request.ContentType ?? "application/octet-stream";
            http.Response.Headers.ContentLanguage = http.Request.Method;
            http.Response.Headers.ContentLocation = Uri.EscapeDataString(http.Request.Path + http.Request.QueryString);
            // Erst ganz lesen: Über HTTP/1.1 warten Browser und Kern mit der Antwort, bis alles hochgeladen ist.
            using var body = new MemoryStream();
            await http.Request.Body.CopyToAsync(body, http.RequestAborted);
            body.Position = 0;
            await body.CopyToAsync(http.Response.Body, http.RequestAborted);
        });

        group.MapGet("/html", (HttpContext http) =>
        {
            var headers = http.Response.Headers;
            headers.SetCookie = "sitzung=falsch";
            headers["Clear-Site-Data"] = "\"*\"";
            headers["Service-Worker-Allowed"] = "/";
            headers.AccessControlAllowOrigin = "https://example.com";
            headers.AccessControlAllowCredentials = "true";
            headers.StrictTransportSecurity = "max-age=0";
            headers.AltSvc = "h3=\":443\"";
            headers.WWWAuthenticate = "Basic";
            headers.ContentSecurityPolicy = "default-src *";
            headers.CacheControl = "public, max-age=3600";
            headers.XContentTypeOptions = "egal";
            headers["X-Eigenes"] = "x";
            headers["X-Accel-Redirect"] = "/intern";
            headers["X-Sendfile"] = "/etc/passwd";
            headers["NEL"] = "{}";
            headers["Report-To"] = "{}";
            headers["Reporting-Endpoints"] = "a=\"https://example.com\"";
            headers["Refresh"] = "0;url=https://example.com";
            headers["Accept-CH"] = "Sec-CH-UA";
            headers["Content-Security-Policy-Report-Only"] = "default-src *; report-uri https://example.com";
            headers.ETag = "\"abc\"";
            headers.ContentDisposition = "inline; filename=a.html";
            return Results.Content("<script>alert(1)</script>", "text/html");
        });

        // Schreibt "stück 1", wartet auf das Ende der Anfrage oder darauf, dass "go" existiert, dann "stück 2".
        group.MapGet("/stream", async (HttpContext http, string? go) =>
        {
            http.Response.ContentType = "text/plain; charset=utf-8";
            await http.Response.WriteAsync("stück 1\n", http.RequestAborted);
            await http.Response.Body.FlushAsync(http.RequestAborted);
            await HoldAsync(go, http.RequestAborted);
            await http.Response.WriteAsync("stück 2\n", http.RequestAborted);
        });
        group.MapGet("/download", async (HttpContext http, string go) =>
        {
            http.Response.ContentLength = 10;
            await http.Response.WriteAsync("12345", http.RequestAborted);
            await http.Response.Body.FlushAsync(http.RequestAborted);
            await HoldAsync(go, http.RequestAborted);
            await http.Response.WriteAsync("67890", http.RequestAborted);
        });
        group.MapGet("/slow", (HttpContext http, string? go) => HoldAsync(go, http.RequestAborted));
        // Antwortet, ohne den Body zu lesen.
        group.MapPost("/ignore", () => Results.StatusCode(StatusCodes.Status418ImATeapot));
        // Stirbt mitten in der Antwort.
        group.MapGet("/crash-half", async (HttpContext http) =>
        {
            await http.Response.Body.WriteAsync(new byte[100_000], http.RequestAborted);
            await http.Response.Body.FlushAsync(http.RequestAborted);
            Environment.Exit(3);
        });
        group.MapGet("/half", async (HttpContext http) =>
        {
            await http.Response.Body.WriteAsync(new byte[100_000], http.RequestAborted);
            await http.Response.Body.FlushAsync(http.RequestAborted);
            http.Abort();
        });

        // Belegt nur den Platz, ohne zu rechnen. Zurück kommt, wie lange der Kern noch wartet.
        group.MapMethods("/heavy/wait", ["GET", "POST"], async (HttpContext http, string? go) =>
        {
            await HoldAsync(go, http.RequestAborted);
            return http.Request.Headers[ModuleProtocol.Heavy].ToString();
        });
        group.MapPost("/heavy/echo", HeavyAsync);
        // Fehlt mit Absicht unter "heavy" in module.json.
        group.MapPost("/heavy/missing", HeavyAsync);

        group.MapPost("/public-allow", (HttpContext http) =>
        {
            var access = http.RequestServices.GetRequiredService<IPublicAccess>();
            access.RequireAllowed();
            return access.Address;
        });
        group.MapGet("/public-active", async (HttpContext http) => Results.Json(
            await http.RequestServices.GetRequiredService<IPublicAccess>().IsActiveAsync(Guid.Empty, http.RequestAborted)));

        group.MapGet("/notes", (NotesDbContext db, CancellationToken ct) => db.Notes.OrderBy(n => n.Id).ToListAsync(ct));
        group.MapDelete("/notes/{note:guid}", (Guid note, NotesDbContext db, CancellationToken ct)
            => db.Notes.Where(n => n.Id == note).ExecuteDeleteAsync(ct));
        group.MapPost("/notes", async (HttpRequest request, NotesDbContext db, TimeProvider time, CancellationToken ct) =>
        {
            using var reader = new StreamReader(request.Body);
            await AddAsync(await reader.ReadToEndAsync(ct), db, time, ct);
        });
    }

    /// <param name="mode">Siehe <see cref="HeavyTasks"/>.</param>
    private static Task HeavyAsync(HttpContext http, IHeavyWork heavy, CancellationToken ct, string mode = "echo", string path = "")
        => heavy.RunAsync(http, new HeavyJob
        {
            Program = typeof(HeavyTasks),
            Arguments = [mode, path],
            MediaType = "application/x-test",
            MaxInputBytes = 30_000_000,
            TooLarge = "Testgrenze",
            TooSlow = "Testdauer",
            Failed = "Testabsturz",
        }, ct);

    /// <summary>Meldet mehr an, als je in module.json steht: Nur was dort steht, darf erreichbar sein.</summary>
    public void MapPublicEndpoints(RouteGroupBuilder group)
    {
        group.MapGet("/zaehler", () => _counts.Public);
        group.Map("/s/{key}", async (string key, HttpContext http) =>
        {
            Interlocked.Increment(ref _counts.Public);
            var headers = http.Response.Headers;
            switch (key)
            {
                case "fehlt":
                    headers["Retry-After"] = "7";
                    return Results.Problem(detail: "Vom Modul", statusCode: StatusCodes.Status404NotFound);
                case "falsch":
                    headers.Allow = "PATCH";
                    return Results.Text("Vom Modul", statusCode: StatusCodes.Status405MethodNotAllowed);
                case "wartet":
                    await HoldAsync(null, http.RequestAborted);
                    break;
                case "absturz":
                    http.Abort();
                    break;
                case "ziel":
                    return Results.Redirect("https://example.com/weit?a=b");
                case "kopf":
                    headers.SetCookie = "sitzung=falsch";
                    headers.CacheControl = "public, max-age=3600";
                    headers.ContentSecurityPolicy = "default-src *";
                    headers["X-Robots-Tag"] = "all";
                    headers["X-Accel-Redirect"] = "/intern";
                    headers.ETag = "\"abc\"";
                    break;
            }
            using var body = new MemoryStream();
            await http.Request.Body.CopyToAsync(body, http.RequestAborted);
            return Results.Json(new PublicView(
                http.Request.Method, http.Request.Path, http.Request.QueryString.Value ?? "", (int)body.Length,
                http.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase)));
        });
        group.MapGet("/von/{user:guid}", async (Guid user, HttpContext http) =>
        {
            Interlocked.Increment(ref _counts.Public);
            return await http.RequestServices.GetRequiredService<IPublicAccess>().IsActiveAsync(user, http.RequestAborted)
                ? Results.Text("da") : Results.NotFound();
        });
        group.Map("/{**rest}", () =>
        {
            Interlocked.Increment(ref _counts.Public);
            return version;
        });
    }

    public void MapTools(ModuleTools tools)
    {
        tools.Write($"{id}_publish", "Macht etwas öffentlich.",
            (IHttpContextAccessor http) => http.HttpContext!.RequestServices.GetRequiredService<IPublicAccess>().RequireAllowed());
        tools.Read($"{id}_list", "Listet die Notizen.",
            async (NotesDbContext db, CancellationToken ct, [Description("Höchstens so viele")] int max = 10)
                => await db.Notes.OrderBy(n => n.Id).Select(n => n.Text).Take(max).ToListAsync(ct));
        tools.Write($"{id}_add", "Legt eine Notiz an.",
            async ([Description("Der Text")] string text, NotesDbContext db, TimeProvider time, CancellationToken ct) =>
            {
                if (text == "")
                    throw new RejectedException("Der Text fehlt.", field: "text");
                await AddAsync(text, db, time, ct);
                return new ToolAnswer($"Größe von „{text}“", text.Length);
            },
            destructive: true);
        tools.Read($"{id}_text", "Antwortet mit Text.", (ICurrentUser user) => $"Grüße an {user.Name}");
        tools.Read($"{id}_nothing", "Antwortet mit nichts.", string? () => null);
        tools.Read($"{id}_huge", "Antwortet mit elf Millionen Zeichen.", () => new string('x', 11_000_000));
        tools.Read($"{id}_caller", "Nennt den Aufrufer.",
            (IHttpContextAccessor http) => http.HttpContext!.Request.Headers[ModuleProtocol.Caller].ToString());
        tools.Read($"{id}_editor", "Ob der Aufrufer bearbeiten darf.", (ICurrentUser user) => user.HasRole("editor"));
        tools.Read($"{id}_slow", "Antwortet nie.", async (CancellationToken ct) =>
        {
            Interlocked.Increment(ref _counts.Waiting);
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally
            {
                Interlocked.Decrement(ref _counts.Waiting);
            }
        });
        tools.Read($"{id}_fail", "Scheitert.", string () => throw new InvalidOperationException("geheime Einzelheit"));
    }

    private static async Task AddAsync(string text, NotesDbContext db, TimeProvider time, CancellationToken ct)
    {
        db.Notes.Add(new Note { Text = text, CreatedAt = time.GetUtcNow().UtcDateTime });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Wartet, bis es die Datei gibt oder jemand abbricht.</summary>
    private async Task HoldAsync(string? file, CancellationToken ct)
    {
        Interlocked.Increment(ref _counts.Waiting);
        try
        {
            for (var waited = TimeSpan.Zero; waited < Forever && (file is null || !File.Exists(file)); waited += Step)
                await Task.Delay(Step, ct);
        }
        catch (OperationCanceledException)
        {
            Interlocked.Increment(ref _counts.Cancelled);
            throw;
        }
        finally
        {
            Interlocked.Decrement(ref _counts.Waiting);
        }
    }

    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(20);
}
