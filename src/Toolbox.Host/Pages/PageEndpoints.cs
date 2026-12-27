using System.Security.Claims;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.StaticFiles;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

namespace Toolbox.Host.Pages;

/// <summary>Liefert die Webseiten der Module aus. Der Rahmen zeigt sie in einem iframe ohne eigene Herkunft.</summary>
public static class PageEndpoints
{
    public const string Files = "/m-files";

    // Davor steht im Pfad keine Datei eines Pakets, siehe PackagePath.
    private const string SdkFolder = "_toolbox/v1/";

    private static readonly string[] SdkFiles = ["sdk.js", "sdk.d.ts"];

    private static readonly FileExtensionContentTypeProvider ContentTypes = new()
    {
        Mappings = { [".js"] = "text/javascript", [".mjs"] = "text/javascript", [".ts"] = "text/plain" },
    };

    public static void MapPageEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/modules/{id}/page", OpenAsync).RequireAuthorization(AuthSetup.SessionPolicy);
        // Das Ticket ersetzt hier die Anmeldung.
        app.MapMethods(Files + "/{ticket}/{**path}", [HttpMethods.Get, HttpMethods.Head], FileAsync)
            .AllowAnonymous().ExcludeFromDescription();
    }

    public static bool IsFile(HttpContext context) => context.Request.Path.StartsWithSegments(Files);

    /// <summary>
    /// Auch für Fehler. "sandbox" gilt hier zusätzlich zum iframe: Sonst liefe die Seite mit der Sitzung des Nutzers, sobald
    /// jemand ihre Adresse in einem eigenen Tab öffnet.
    /// </summary>
    public static void SetHeaders(HttpContext context)
    {
        var self = "'self'" + AddressOf(context.Request);
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy =
            "sandbox allow-scripts allow-downloads allow-forms; default-src 'none'; "
            + $"script-src {self} 'wasm-unsafe-eval'; style-src {self} 'unsafe-inline'; img-src {self} data: blob:; "
            + $"media-src {self} data: blob:; font-src {self} data:; worker-src blob:; connect-src 'none'; form-action 'none'; "
            + $"base-uri 'none'; frame-ancestors {self}";
        // JavaScript-Module und Schriften lädt der Browser für eine Seite ohne Herkunft nur so. Daten gibt es hier keine.
        headers.AccessControlAllowOrigin = "*";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        headers.CacheControl = context.Response.StatusCode is
            StatusCodes.Status200OK or StatusCodes.Status206PartialContent or StatusCodes.Status304NotModified
            ? $"private, max-age={(int)PageTickets.Lifetime.TotalSeconds}" : "no-store";
    }

    // Älteres WebKit versteht 'self' in einer Seite ohne Herkunft nicht. Die Angabe kommt vom Browser und soll nichts anderes in
    // die Kopfzeile bringen als eine Adresse.
    private static string AddressOf(HttpRequest request)
        => request.Host.Value is { Length: > 0 } host && host.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or ':' or '[' or ']')
            ? $" {request.Scheme}://{host}" : "";

    private static async Task<IResult> OpenAsync(
        string id, ModuleCatalog catalog, ModuleAccess access, ModuleStates states, ModuleRoles roles, PageTickets tickets,
        ICurrentUser user, ClaimsPrincipal session, CancellationToken ct)
    {
        if (PageTickets.PageOf(catalog.Find(id)) is not { } module || (await states.DisabledAsync(ct)).Contains(id))
            return Results.NotFound();
        if (!(await access.UsableAsync(user.Id, ct)).Contains(id))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var manifest = module.Manifest!;
        return Results.Ok(new
        {
            module.Name,
            Version = manifest.Version.ToString(),
            Url = $"{Files}/{tickets.Create(session, module)}/{Uri.EscapeDataString(Path.GetFileName(manifest.Page!))}",
            UserId = user.Id,
            UserName = user.Name,
            Roles = await roles.OfAsync(session, module, ct),
        });
    }

    private static async Task<IResult> FileAsync(
        string ticket, string? path, HttpContext context, PageTickets tickets, CancellationToken ct)
    {
        // Leer statt mit einem Text für Menschen: Das liest nur ein Skript.
        if (context.Features.Get<IStatusCodePagesFeature>() is { } pages)
            pages.Enabled = false;
        if (await tickets.FindAsync(ticket, ct) is not { } module || path is null)
            return Results.StatusCode(StatusCodes.Status404NotFound);
        var type = ContentTypes.TryGetContentType(path, out var known) ? known : "application/octet-stream";
        if (type.StartsWith("text/", StringComparison.Ordinal))
            type += "; charset=utf-8";

        if (path.StartsWith(SdkFolder, StringComparison.Ordinal))
            return SdkFiles.Contains(path[SdkFolder.Length..])
                ? Results.Stream(typeof(PageEndpoints).Assembly.GetManifestResourceStream(path[SdkFolder.Length..])!, type)
                : Results.StatusCode(StatusCodes.Status404NotFound);

        var file = Path.Combine(module.PackageFolder, Path.GetDirectoryName(module.Manifest!.Page!)!, path);
        // Mit genau diesem Namen: Nicht jedes Dateisystem unterscheidet Groß und Klein.
        if (!PackagePath.IsValid(path) || !File.Exists(file)
            || Directory.GetFiles(Path.GetDirectoryName(file)!, "*").All(f => Path.GetFileName(f) != Path.GetFileName(file)))
            return Results.StatusCode(StatusCodes.Status404NotFound);
        var info = new FileInfo(file);
        return Results.File(
            file, type, lastModified: info.LastWriteTimeUtc, enableRangeProcessing: true,
            entityTag: new($"\"{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}\""));
    }
}
