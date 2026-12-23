using Microsoft.AspNetCore.Authorization;
using Toolbox.Host.Auth;

namespace Toolbox.Host.Modules;

/// <summary>
/// Hängt die Routen der Module unter /api/&lt;id&gt; ein, immer mit Anmeldepflicht.
/// Ein Modul, das sich nicht fehlerfrei und geschützt einhängen lässt, bekommt gar keine Route.
/// </summary>
public static class ModuleMapper
{
    public static void MapModules(this WebApplication app, ModuleCatalog catalog)
    {
        foreach (var entry in catalog.Entries.Where(e => e.IsActive))
        {
            try
            {
                var endpoints = BuildEndpoints(app, entry);
                if (endpoints.Any(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null))
                {
                    const string error = "Module dürfen kein AllowAnonymous verwenden.";
                    app.Logger.LogError("Modul {ModuleId} nicht eingehängt: {Error}", entry.Id, error);
                    entry.Fail(error);
                    continue;
                }

                // Genau die geprüften Endpunkte: die Quellen des Moduls würden sie sonst neu erzeugen.
                ((IEndpointRouteBuilder)app).DataSources.Add(new DefaultEndpointDataSource(endpoints));
            }
            catch (Exception ex)
            {
                app.Logger.LogError(ex, "Modul {ModuleId} konnte nicht eingehängt werden", entry.Id);
                entry.Fail($"MapEndpoints fehlgeschlagen: {ex.Message}");
            }
        }
    }

    private static List<Endpoint> BuildEndpoints(IEndpointRouteBuilder app, ModuleEntry entry)
    {
        var routes = new ModuleRoutes(app);
        var group = routes.MapGroup($"/api/{entry.Id}");
        group.RequireAuthorization(policy => policy
            .RequireAuthenticatedUser()
            .AddRequirements(new ModuleAccessRequirement(entry.Id)));

        entry.Module!.MapEndpoints(group);

        // Erst hier entstehen die Endpunkte, deshalb gehören auch ihre Fehler zum Modul.
        return [.. routes.DataSources.SelectMany(source => source.Endpoints)];
    }

    /// <summary>Sammelt die Routen eines Moduls, ohne sie schon in die Anwendung zu hängen.</summary>
    private sealed class ModuleRoutes(IEndpointRouteBuilder app) : IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider => app.ServiceProvider;

        public ICollection<EndpointDataSource> DataSources { get; } = [];

        public IApplicationBuilder CreateApplicationBuilder() => app.CreateApplicationBuilder();
    }
}
