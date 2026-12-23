using Microsoft.AspNetCore.Authorization;
using Scalar.AspNetCore;
using Toolbox.Host.Auth;

namespace Toolbox.Host.Endpoints;

/// <summary>OpenAPI-Beschreibung und Testseite unter /docs, nur mit Browser-Sitzung.</summary>
public static class ApiDocs
{
    // Der Name, unter dem AddOpenApi die Beschreibung anlegt.
    private const string DocumentName = "v1";

    // Der Browser lädt für diese Seite nichts von fremden Hosts, auch wenn das Skript es versucht,
    // und zeigt sie nicht eingebettet in anderen Seiten.
    private const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; "
        + "img-src 'self' data:; font-src 'self' data:; "
        + "frame-ancestors 'none'; base-uri 'none'; form-action 'self'";

    public static void MapApiDocs(this IEndpointRouteBuilder app)
    {
        app.MapOpenApi().RequireAuthorization(AuthSetup.SessionPolicy);

        var docs = app.MapGroup("")
            .RequireAuthorization(AuthSetup.SessionPolicy)
            .AddEndpointFilter((context, next) =>
            {
                var http = context.HttpContext;
                http.Response.Headers.ContentSecurityPolicy = ContentSecurityPolicy;
                http.Response.Headers.XFrameOptions = "DENY";
                // Scalar setzt den Namen ungeprüft in die Adresse der Beschreibung ein. Mit ".." darin
                // läse die Seite ein Snippet als Beschreibung.
                return http.GetRouteValue("documentName") is null or DocumentName
                    ? next(context)
                    : ValueTask.FromResult<object?>(Results.NotFound());
            });
        // Scalar gibt seine Skripte ohne Anmeldung frei; hier gilt auch für die die Sitzung.
        ((IEndpointConventionBuilder)docs).Finally(endpoint =>
        {
            foreach (var anonymous in endpoint.Metadata.OfType<IAllowAnonymous>().ToList())
                endpoint.Metadata.Remove(anonymous);
        });
        docs.MapScalarApiReference("/docs", options => options
            .WithTitle("Toolbox API")
            // Sonst lädt die Seite Schriften von fonts.scalar.com.
            .DisableDefaultFonts()
            // Alles, was auf die Dienste von Scalar zeigt.
            .DisableAgent()
            .DisableMcp()
            .DisableTelemetry()
            .HideDeveloperTools());
    }
}
