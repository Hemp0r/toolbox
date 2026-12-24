using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing.Patterns;
using Toolbox.Abstractions;
using Toolbox.Host.Auth;
using Toolbox.Host.Mcp;

namespace Toolbox.Host.Modules;

/// <summary>
/// Hängt die Routen der Module unter /api/&lt;id&gt; ein, immer mit Anmeldepflicht, und ihre MCP-Werkzeuge.
/// Ein Modul, das sich nicht fehlerfrei und geschützt einhängen lässt, bekommt gar keine Route.
/// </summary>
public static class ModuleMapper
{
    public static void MapModules(this WebApplication app, ModuleCatalog catalog)
    {
        var sources = ((IEndpointRouteBuilder)app).DataSources;
        // Was schon eingehängt ist, also die Routen des Kerns; jedes übernommene Modul kommt dazu.
        var names = sources.SelectMany(source => source.Endpoints).Select(NameOf).OfType<string>().ToHashSet();
        var policies = app.Services.GetRequiredService<ParameterPolicyFactory>();

        foreach (var entry in catalog.Entries.Where(e => e.IsActive))
        {
            try
            {
                var endpoints = BuildEndpoints(app, entry);
                var tools = new ModuleTools();
                entry.Module!.MapTools(tools);
                var error = FindError(endpoints, names, policies) ?? McpTools.FindError(entry.Id, tools, endpoints);
                if (error is not null)
                {
                    app.Logger.LogError("Modul {ModuleId} nicht eingehängt: {Error}", entry.Id, error);
                    entry.Fail(error);
                    continue;
                }

                var mcp = new ModuleRoutes(app);
                mcp.MapModuleTools(entry.Id, tools);
                endpoints.AddRange(mcp.DataSources.SelectMany(source => source.Endpoints));

                // Genau die geprüften Endpunkte: die Quellen des Moduls würden sie sonst neu erzeugen.
                sources.Add(new DefaultEndpointDataSource(endpoints));
                names.UnionWith(endpoints.Select(NameOf).OfType<string>());
            }
            catch (Exception ex)
            {
                app.Logger.LogError(ex, "Modul {ModuleId} konnte nicht eingehängt werden", entry.Id);
                entry.Fail($"Einhängen fehlgeschlagen: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// ASP.NET Core prüft die Routentabelle erst bei der ersten Anfrage, und ein Fehler darin trifft dann alle
    /// Routen. Deshalb hier je Modul, bevor es dazukommt.
    /// </summary>
    private static string? FindError(List<Endpoint> endpoints, HashSet<string> taken, ParameterPolicyFactory policies)
    {
        if (endpoints.Any(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null))
            return "Module dürfen kein AllowAnonymous verwenden.";

        var own = new HashSet<string>();
        foreach (var name in endpoints.Select(NameOf).OfType<string>())
            if (taken.Contains(name) || !own.Add(name))
                return $"Der Endpunktname \"{name}\" ist schon vergeben. Namen müssen über alle Module eindeutig sein.";

        foreach (var pattern in endpoints.OfType<RouteEndpoint>().Select(e => e.RoutePattern))
            foreach (var (parameter, references) in pattern.ParameterPolicies)
                foreach (var reference in references)
                {
                    try
                    {
                        policies.Create(pattern.GetParameter(parameter), reference);
                    }
                    catch (Exception ex)
                    {
                        return $"Route \"{pattern.RawText}\" ist ungültig: {ex.Message}";
                    }
                }

        return null;
    }

    private static string? NameOf(Endpoint endpoint)
        => endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName;

    private static List<Endpoint> BuildEndpoints(IEndpointRouteBuilder app, ModuleEntry entry)
    {
        var routes = new ModuleRoutes(app);
        var group = routes.MapGroup($"/api/{entry.Id}");
        group.RequireAuthorization(policy => policy
            .RequireAuthenticatedUser()
            .AddRequirements(new ModuleAccessRequirement(entry.Id)));
        group.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                return await next(context);
            }
            catch (RejectedException ex)
            {
                return ToProblem(ex);
            }
        });

        entry.Module!.MapEndpoints(group);

        // Erst hier entstehen die Endpunkte, deshalb gehören auch ihre Fehler zum Modul.
        return [.. routes.DataSources.SelectMany(source => source.Endpoints)];
    }

    private static IResult ToProblem(RejectedException ex) => ex.Field is { } field
        ? Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [ex.Message] }, statusCode: ex.Status)
        : Results.Problem(detail: ex.Message, statusCode: ex.Status);

    /// <summary>Sammelt die Routen eines Moduls, ohne sie schon in die Anwendung zu hängen.</summary>
    private sealed class ModuleRoutes(IEndpointRouteBuilder app) : IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider => app.ServiceProvider;

        public ICollection<EndpointDataSource> DataSources { get; } = [];

        public IApplicationBuilder CreateApplicationBuilder() => app.CreateApplicationBuilder();
    }
}
