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

        app.MapGet("/api/me", (ICurrentUser user) => new { user.Id, user.Name });
        app.MapGet("/api/modules", (ModuleCatalog catalog) =>
            catalog.Entries.Select(entry => new { entry.Id, Active = entry.IsActive, entry.Error }));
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
            logging.CreateLogger(typeof(CoreEndpoints)).LogWarning(ex, "Anmeldung bei Authelia nicht möglich");
            // Die angefangene Anmeldung hat schon Cookies gesetzt.
            context.Response.Clear();
            return Results.Problem(
                title: "Anmeldung nicht möglich",
                detail: "Authelia ist nicht erreichbar oder weist die Toolbox ab. Die Ursache steht im Log.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    // Nur ein Pfad auf diesem Host. "//" und "/\" liest der Browser als fremden Host, Steuerzeichen wirft
    // er vorher weg, und andere Zeichen als sichtbares ASCII passen nicht in den Location-Header.
    private static string LocalPathOrStartPage(string? url)
        => url is ['/', ..] and not ['/', '/' or '\\', ..] && url.All(c => c is > ' ' and <= '~')
            ? url
            : StartPage;
}
