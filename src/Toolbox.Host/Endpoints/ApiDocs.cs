using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Scalar.AspNetCore;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Modules;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Endpoints;

/// <summary>
/// OpenAPI-Beschreibungen und Testseite unter /docs, nur mit Browser-Sitzung. Die Module haben eigene, siehe
/// <see cref="ModuleDocs"/>.
/// </summary>
public static class ApiDocs
{
    // Der Name, unter dem AddOpenApi die Beschreibung anlegt.
    private const string DocumentName = "v1";

    private const string NonceKey = "docs-nonce";

    private const string LoadingPath = "/docs/laden.js";

    // Scalar zeigt nach dem Laden die Beschreibung, die zuletzt ankommt, nicht die zuletzt gewählte. Darum nimmt die Seite nichts an,
    // solange eine lädt: Zwei können sich so nicht überholen. Danach kommt der Fokus zurück, den "inert" der Auswahl nimmt.
    private const string LoadingScript = """
        const app = document.getElementById('app')
        let chosen = false
        app.inert = true
        export default {
          onDocumentSelect: () => {
            app.inert = true
          },
          onLoaded: () => {
            app.inert = false
            if (chosen && document.activeElement === document.body)
              app.querySelector('.document-selector button')?.focus()
            chosen = true
          },
        }
        """;

    // Der Browser lädt für diese Seite nichts von fremden Hosts, auch wenn das Skript es versucht,
    // und zeigt sie nicht eingebettet in anderen Seiten. Jedes Skript braucht die Nonce dieser Antwort: Käme aus der
    // Beschreibung eines Moduls doch HTML durch, liefe es nicht. Ohne 'self', denn auch Module antworten unter dieser Adresse.
    private static string ContentSecurityPolicy(string nonce) =>
        $"default-src 'self'; script-src 'nonce-{nonce}'; style-src 'self' 'unsafe-inline'; "
        + "img-src 'self' data:; font-src 'self' data:; "
        + "frame-ancestors 'none'; base-uri 'none'; form-action 'self'";

    public static void MapApiDocs(this IEndpointRouteBuilder app)
    {
        app.MapOpenApi().RequireAuthorization(AuthSetup.SessionPolicy);
        app.MapModuleDocs();

        var docs = app.MapGroup("")
            .RequireAuthorization(AuthSetup.SessionPolicy)
            .AddEndpointFilter((context, next) =>
            {
                var http = context.HttpContext;
                var nonce = RandomNumberGenerator.GetHexString(32, lowercase: true);
                http.Items[NonceKey] = nonce;
                http.Response.Headers.ContentSecurityPolicy = ContentSecurityPolicy(nonce);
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
        docs.MapGet(LoadingPath, () => Results.Text(LoadingScript, "text/javascript")).ExcludeFromDescription();
        docs.MapScalarApiReference("/docs", async (options, http) =>
        {
            var services = http.RequestServices;
            var modules = await ModuleDocs.DescribedAsync(
                services.GetRequiredService<ICurrentUser>(), services.GetRequiredService<ModuleAccess>(),
                services.GetRequiredService<ModuleCatalog>(), http.RequestAborted);
            http.Response.Headers.CacheControl = "no-store";
            Configure(options, (string)http.Items[NonceKey]!).AddDocument(DocumentName, "Toolbox", isDefault: true);
            foreach (var module in modules)
                options.AddDocument($"modul-{module.Id}", ApiDescription.Prose(module.Name.In(Languages.English)), ModuleDocs.AddressOf(module));
        });
    }

    private static ScalarOptions Configure(ScalarOptions options, string nonce)
        => options
            .WithTitle("Toolbox API")
            .WithNonce(nonce)
            .WithJavaScriptConfiguration(LoadingPath)
            // Sonst lädt die Seite Schriften von fonts.scalar.com.
            .DisableDefaultFonts()
            // Alles, was auf die Dienste von Scalar zeigt.
            .DisableAgent()
            .DisableMcp()
            .DisableTelemetry()
            .HideDeveloperTools();
}
