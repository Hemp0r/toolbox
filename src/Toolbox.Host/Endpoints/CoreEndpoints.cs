using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Catalogs;
using Toolbox.Host.Modules;
using Toolbox.Host.Pages;

namespace Toolbox.Host.Endpoints;

/// <summary>Die Routen, die zum Kern selbst gehören.</summary>
public static class CoreEndpoints
{
    private const int MaxPendingLoginCookies = 10;

    public static void MapCoreEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health").AllowAnonymous();
        app.MapGet("/login", LoginAsync).AllowAnonymous();
        app.MapPost("/logout", async (
            HttpContext context, ICurrentUser user, UserSessions sessions, CancellationToken ct) =>
        {
            await sessions.EndAllAsync(user.Id, ct);
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        }).RequireAuthorization(AuthSetup.SessionPolicy);

        // Ein Token verwaltet nie, also ist es auch nie Admin.
        app.MapGet("/api/me", async (
            ICurrentUser user, Admins admins, Setup setup, CatalogViews catalog, ClaimsPrincipal caller, CancellationToken ct) =>
        {
            var session = caller.HasClaim(ToolboxClaims.Kind, ToolboxClaims.Session);
            var admin = session && await admins.IsAdminAsync(user.Id, ct);
            return new
            {
                user.Id,
                user.Name,
                Admin = admin,
                Setup = session && await setup.IsForAsync(user.Id, ct),
                Updates = admin ? catalog.CountUpdates() : 0,
            };
        });
        // Fehlertexte nennen Interna des Servers, deshalb sieht sie nur eine Sitzung.
        app.MapGet("/api/modules", async (
            ModuleCatalog catalog, ModuleAccess access, ICurrentUser user, ClaimsPrincipal caller, CancellationToken ct) =>
        {
            var usable = await access.UsableAsync(user.Id, ct);
            var entries = catalog.Entries.Where(e => usable.Contains(e.Id));
            return caller.HasClaim(ToolboxClaims.Kind, ToolboxClaims.Session)
                ? Results.Ok(entries.Select(e => new
                {
                    e.Id, Active = e.IsActive, Error = e.Error ?? e.SetupError, e.Installed?.Name,
                    HasPage = PageTickets.PageOf(e) is not null, Version = e.Installed?.Manifest?.Version.ToString(),
                }))
                : Results.Ok(entries.Select(e => new { e.Id, Active = e.IsActive }));
        });
    }

    private static async Task<IResult> LoginAsync(
        string? returnUrl,
        HttpContext context,
        IOptionsMonitor<OpenIdConnectOptions> options,
        ILoggerFactory logging,
        CancellationToken ct)
    {
        var oidc = options.Get(OpenIdConnectDefaults.AuthenticationScheme);
        try
        {
            // Jedes Mal nachfragen: die zwischengespeicherte Konfiguration verrät keinen späteren Ausfall.
            using var response = await oidc.Backchannel.GetAsync(oidc.MetadataAddress, ct);
            response.EnsureSuccessStatusCode();
            await oidc.ConfigurationManager!.GetConfigurationAsync(ct);

            RemoveAbortedLogins(context, oidc);
            // Hier und nicht als Ergebnis: mit Pushed Authorization Requests fragt schon die
            // Weiterleitung bei Authelia an und kann scheitern.
            await context.ChallengeAsync(
                OpenIdConnectDefaults.AuthenticationScheme,
                new AuthenticationProperties { RedirectUri = LocalPathOrStartPage(returnUrl) });
            return Results.Empty;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Die Meldung nennt den Fehler von Authelia, aber weder Secret noch Anmeldedaten.
            logging.CreateLogger(typeof(CoreEndpoints)).LogWarning(ex, "Cannot sign in with Authelia");
            // Die angefangene Anmeldung hat schon Cookies gesetzt.
            context.Response.Clear();
            return Results.Problem(
                title: T($"Cannot sign in").ToString(),
                detail: T($"Authelia is not reachable or rejects Toolbox. The log states the reason.").ToString(),
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    // Jede abgebrochene Anmeldung lässt 15 Minuten lang zwei Cookies zurück. Wegen "__Host-" gehen sie bei
    // jeder Anfrage mit, und zu große Kopfzeilen weist schon der Proxy ab.
    private static void RemoveAbortedLogins(HttpContext context, OpenIdConnectOptions oidc)
    {
        var pending = context.Request.Cookies.Keys
            .Where(name => name.StartsWith(oidc.CorrelationCookie.Name!, StringComparison.Ordinal)
                || name.StartsWith(oidc.NonceCookie.Name!, StringComparison.Ordinal))
            .ToList();
        // Einige bleiben für Anmeldungen, die in anderen Tabs noch laufen.
        if (pending.Count <= MaxPendingLoginCookies)
            return;
        foreach (var name in pending)
            context.Response.Cookies.Delete(name, new CookieOptions { Path = "/", Secure = true });
    }

    // Nur ein Pfad auf diesem Host. "//" und "/\" liest der Browser als fremden Host, Steuerzeichen wirft
    // er vorher weg, und andere Zeichen als sichtbares ASCII passen nicht in den Location-Header.
    private static string LocalPathOrStartPage(string? url)
        => url is ['/', ..] and not ['/', '/' or '\\', ..] && url.All(c => c is > ' ' and <= '~')
            ? url
            : Website.StartPage;
}
