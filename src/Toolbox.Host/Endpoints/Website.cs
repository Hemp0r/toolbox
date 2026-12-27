using System.Net.Mime;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.StaticAssets;
using Toolbox.Host.Auth;
using Toolbox.Web;

namespace Toolbox.Host.Endpoints;

/// <summary>Liefert die Webseite (Toolbox.Web) aus, auch Skripte und Stile nur mit Browser-Sitzung.</summary>
public static partial class Website
{
    public const string StartPage = "/";

    // Alles, was die Seite lädt, kommt von hier. WebAssembly braucht 'wasm-unsafe-eval', JavaScript aus
    // Text auszuführen bleibt damit verboten.
    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self' 'wasm-unsafe-eval'; style-src 'self'; img-src 'self' data:; "
        + "font-src 'self'; connect-src 'self'; manifest-src 'self'; base-uri 'self'; form-action 'self'; "
        // Die Seiten der Module. So können sie sich auch nicht selbst zu einer fremden Adresse schicken.
        + "frame-src 'self'; frame-ancestors 'none'";

    private const string Tool = "{tool:regex(^[a-z0-9-]+$)}";

    // Die Seiten selbst wählt Blazor im Browser. Nur bekannte Bereiche, damit Unbekanntes ein 404 bleibt. Welche
    // Werkzeuge ein Bereich hat, weiß der Kern nicht; ohne Punkt im Namen ist es zumindest keine Datei.
    private static readonly string[] Pages =
    [
        StartPage,
        .. Areas.All.Select(area => $"/{area.Path}"),
        .. Areas.All.Select(area => $"/{area.Path}/{Tool}"),
        "/connect",
        "/setup",
        // Ob es das Modul gibt, sagt die Seite.
        "/m/{id:regex(^[a-z][a-z0-9]*$)}/{**path}",
    ];

    // Diese Module lagen früher unter ihrer eigenen Adresse, jetzt unter /m/<id>. Fest aufgezählt und nicht aus dem
    // Katalog, sonst erführe jeder Angemeldete, was installiert ist, auch ohne Zugriff darauf.
    private static readonly string[] MovedModules = ["bilder", "dateien", "dokumente", "generatoren"];

    /// <summary>Ob die Anfrage einer Datei der Webseite gilt und keiner Seite.</summary>
    public static bool IsFile(HttpContext context)
        => context.GetEndpoint()?.Metadata.GetMetadata<StaticAssetDescriptor>() is not null;

    /// <summary>Wohin eine Adresse von vor dem Umzug eines Moduls führt, samt Unterseite und Abfrage.</summary>
    /// <param name="areas">Was noch nicht umgezogen ist; ohne Angabe <see cref="Areas.All"/>.</param>
    /// <returns>null, wenn die Adresse zu keinem umgezogenen Modul gehört.</returns>
    public static string? MovedTo(string pathAndQuery, IReadOnlyList<Area>? areas = null)
        => OldAddress().Match(pathAndQuery) is { Success: true } match
            && FindMoved(areas ?? Areas.All).FirstOrDefault(
                id => id.Equals(match.Groups["id"].Value, StringComparison.OrdinalIgnoreCase)) is { } id
                ? $"/m/{id}{match.Groups["rest"].Value}"
                : null;

    private static IEnumerable<string> FindMoved(IReadOnlyList<Area> areas) => MovedModules.Except(areas.Select(area => area.Path));

    public static void MapWebsite(this IEndpointRouteBuilder app)
    {
        var website = app.MapGroup("").RequireAuthorization(AuthSetup.SessionPolicy).ExcludeFromDescription();
        foreach (var page in Pages)
            website.MapMethods(page, [HttpMethods.Get, HttpMethods.Head], (HttpContext context, IWebHostEnvironment host) =>
            {
                SetSecurityHeaders(context.Response.Headers);
                return Results.Stream(
                    host.WebRootFileProvider.GetFileInfo("index.html").CreateReadStream(),
                    $"{MediaTypeNames.Text.Html}; charset=utf-8");
            });

        foreach (var id in FindMoved(Areas.All))
            foreach (var page in (string[])[$"/{id}", $"/{id}/{Tool}"])
                website.MapMethods(page, [HttpMethods.Get, HttpMethods.Head], (HttpRequest request)
                    => MovedTo(request.Path.ToUriComponent() + request.QueryString.ToUriComponent()) is { } target
                        ? Results.Redirect(target)
                        : Results.NotFound());

        app.MapStaticAssets().RequireAuthorization(AuthSetup.SessionPolicy).Add(endpoint =>
        {
            var serve = endpoint.RequestDelegate!;
            endpoint.RequestDelegate = context =>
            {
                SetSecurityHeaders(context.Response.Headers);
                // Erst am Ende, denn die Angabe zum Cache setzt ASP.NET Core selbst. Ohne "private"
                // dürfte Cloudflare die Dateien an Leute ohne Sitzung ausliefern. Bei Fehlern wie 416 fehlt
                // die Angabe.
                context.Response.OnStarting(() =>
                {
                    var headers = context.Response.Headers;
                    headers.CacheControl = headers.CacheControl.Count == 0
                        ? "no-store"
                        : $"private, {headers.CacheControl}";
                    return Task.CompletedTask;
                });
                return serve(context);
            };
        });
    }

    private static void SetSecurityHeaders(IHeaderDictionary headers)
    {
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        headers.XFrameOptions = "DENY";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "same-origin";
    }

    // Dieselben Adressen wie in Pages, mehr gab es unter einem Bereich nie.
    [GeneratedRegex(@"^/(?<id>[a-z]+)(?<rest>(/([a-z0-9-]+/?)?)?(\?.*)?)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OldAddress();
}
