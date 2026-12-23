using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Endpoints;

/// <summary>Die Routen, die zum Kern selbst gehören.</summary>
public static class CoreEndpoints
{
    private const string StartPage = "/docs";

    public static void MapCoreEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapHealthChecks("/health").AllowAnonymous();
        app.MapGet("/login", LoginAsync).AllowAnonymous();
        app.MapPost("/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        });

        // Platzhalter, bis die API-Testseite kommt.
        app.MapGet("/docs", () => "Die API-Testseite folgt.").RequireAuthorization(AuthSetup.SessionPolicy);

        app.MapGet("/api/me", (ICurrentUser user) => new { user.Id, user.Name });
        app.MapGet("/api/modules", (ModuleCatalog catalog) =>
            catalog.Entries.Select(entry => new { entry.Id, Active = entry.IsActive, entry.Error }));
    }

    private static async Task<IResult> LoginAsync(
        string? returnUrl,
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
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logging.CreateLogger(typeof(CoreEndpoints)).LogWarning(ex, "Authelia ist nicht erreichbar");
            return Results.Problem(
                title: "Anmeldedienst nicht erreichbar",
                detail: "Authelia ist nicht erreichbar. Bitte später erneut versuchen.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        return Results.Challenge(
            new AuthenticationProperties { RedirectUri = LocalPathOrStartPage(returnUrl) },
            [OpenIdConnectDefaults.AuthenticationScheme]);
    }

    // Nur ein Pfad auf diesem Host. "//" und "/\" liest der Browser als fremden Host, Steuerzeichen wirft
    // er vorher weg, und andere Zeichen als sichtbares ASCII passen nicht in den Location-Header.
    private static string LocalPathOrStartPage(string? url)
        => url is ['/', ..] and not ['/', '/' or '\\', ..] && url.All(c => c is > ' ' and <= '~')
            ? url
            : StartPage;
}
