using Microsoft.AspNetCore.Authorization;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Mcp;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;
using Toolbox.Host.Share;

namespace Toolbox.Host.Modules;

/// <summary>
/// Hängt die Routen der Module unter /api/&lt;id&gt; ein, immer mit Anmeldepflicht, und ihre Werkzeuge in
/// den MCP-Server des Kerns. Öffentliche Routen kommen getrennt davon in <see cref="PublicRoutes"/>.
/// Ein Modul, das sich nicht fehlerfrei und geschützt einhängen lässt, bekommt weder Routen noch Werkzeuge.
/// </summary>
public static class ModuleMapper
{
    public static void MapModules(this WebApplication app, ModuleCatalog catalog)
    {
        var sources = ((IEndpointRouteBuilder)app).DataSources;
        // Was schon eingehängt ist, also die Routen des Kerns; jedes übernommene Modul kommt dazu.
        var names = sources.SelectMany(source => source.Endpoints).Select(NameOf).OfType<string>().ToHashSet();
        var mcp = app.Services.GetRequiredService<McpTools>();
        var publicRoutes = app.Services.GetRequiredService<PublicRoutes>();
        var policies = app.Services.GetRequiredService<ParameterPolicyFactory>();

        foreach (var entry in catalog.Entries.Where(e => e is { IsActive: true, Installed: null }))
        {
            try
            {
                var endpoints = BuildEndpoints(app, entry);
                var publicEndpoints = BuildPublicEndpoints(app, entry);
                var tools = new ModuleTools();
                entry.Module!.MapTools(tools);
                var error = FindError(endpoints, publicEndpoints, names, policies)
                    ?? FindPublicError(publicEndpoints)
                    ?? publicRoutes.FindError(entry.Id, publicEndpoints.Select(endpoint => endpoint.RoutePattern))
                    ?? McpTools.FindError(entry.Id, tools.All.Select(tool => tool.Name));
                if (error is not null)
                {
                    app.Logger.LogError("Module {ModuleId} not mounted: {Error}", entry.Id, error);
                    entry.Fail(error);
                    continue;
                }

                mcp.Add(entry.Id, tools);
                // Genau die geprüften Endpunkte: die Quellen des Moduls würden sie sonst neu erzeugen.
                sources.Add(new DefaultEndpointDataSource(endpoints));
                publicRoutes.Set(entry.Id, publicEndpoints);
                names.UnionWith(endpoints.Concat(publicEndpoints).Select(NameOf).OfType<string>());
            }
            catch (Exception ex)
            {
                app.Logger.LogError(ex, "Module {ModuleId} could not be mounted", entry.Id);
                entry.Fail(T($"Could not be mounted: {ex.Message}"));
            }
        }

        var calls = app.Services.GetRequiredService<ModuleCalls>();
        var introducer = app.Services.GetRequiredService<ModuleIntroducer>();
        foreach (var installed in catalog.Entries.Select(e => e.Installed).OfType<InstalledModule>())
            // Nur ein Blick in eine Datei. Fehlt sie, ist das Modul neu, und der Kern richtet es im Hintergrund ein.
            introducer.Show(installed, installed is { Error: null, Manifest.Run: not null }
                ? calls.KnownInfoAsync(installed, CancellationToken.None).GetAwaiter().GetResult() : null);
        sources.Add(app.Services.GetRequiredService<ModuleEndpointSource>());
    }

    /// <summary>
    /// ASP.NET Core prüft die Routentabelle erst bei der ersten Anfrage, und ein Fehler darin trifft dann alle
    /// Routen. Deshalb hier je Modul, bevor es dazukommt.
    /// </summary>
    private static Text? FindError(
        List<Endpoint> endpoints, List<RouteEndpoint> publicEndpoints, HashSet<string> taken, ParameterPolicyFactory policies)
    {
        if (endpoints.Any(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null))
            return T($"Modules must not use AllowAnonymous.");

        List<Endpoint> all = [.. endpoints, .. publicEndpoints];
        var own = new HashSet<string>();
        foreach (var name in all.Select(NameOf).OfType<string>())
            if (taken.Contains(name) || !own.Add(name))
                return T($"The endpoint name \"{name}\" is already taken. Names must be unique across all modules.");

        foreach (var pattern in all.OfType<RouteEndpoint>().Select(e => e.RoutePattern))
            foreach (var (parameter, references) in pattern.ParameterPolicies)
                foreach (var reference in references)
                {
                    try
                    {
                        policies.Create(pattern.GetParameter(parameter), reference);
                    }
                    catch (Exception ex)
                    {
                        return T($"Route \"{pattern.RawText}\" is invalid: {ex.Message}");
                    }
                }

        return null;
    }

    private static Text? FindPublicError(List<RouteEndpoint> endpoints)
        // Beides wäre ein Irrtum: Am öffentlichen Port wird niemand angemeldet, und nur dort gibt es die Route.
        => endpoints.Any(endpoint => endpoint.Metadata.Any(data => data is IAllowAnonymous or IAuthorizeData or AuthorizationPolicy
            or IAuthorizationRequirementData))
                ? T($"Public routes must use neither AllowAnonymous nor RequireAuthorization.") : null;

    private static string? NameOf(Endpoint endpoint)
        => endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName;

    private static List<Endpoint> BuildEndpoints(IEndpointRouteBuilder app, ModuleEntry entry)
    {
        var routes = new ModuleRoutes(app.ServiceProvider);
        var group = MapGroup(routes, new ModuleRoute(entry.Id));
        group.AnswerRejections();

        entry.Module!.MapEndpoints(group);

        // Erst hier entstehen die Endpunkte, deshalb gehören auch ihre Fehler zum Modul.
        return [.. routes.DataSources.SelectMany(source => source.Endpoints)];
    }

    internal static RouteGroupBuilder MapGroup(ModuleRoutes routes, ModuleRoute route)
    {
        var group = routes.MapGroup($"/api/{route.ModuleId}");
        group.WithMetadata(route);
        group.RequireAuthorization(policy => policy
            .RequireAuthenticatedUser()
            .AddRequirements(new ModuleAccessRequirement(route.ModuleId)));
        return group;
    }

    private static List<RouteEndpoint> BuildPublicEndpoints(IEndpointRouteBuilder app, ModuleEntry entry)
    {
        if (entry.Module is not IPublicModule module)
            return [];

        var routes = new ModuleRoutes(app.ServiceProvider);
        var group = routes.MapGroup("");
        // ASP.NET Core führt die Endpunkte aller Routentabellen in einer Liste, aus der auch /docs entsteht.
        group.ExcludeFromDescription();
        group.AddEndpointFilter(PublicSite.HideNotFound);
        group.AnswerRejections();
        module.MapPublicEndpoints(group);
        return [.. routes.DataSources.SelectMany(source => source.Endpoints).Cast<RouteEndpoint>()];
    }
}
