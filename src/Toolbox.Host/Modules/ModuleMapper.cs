using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing.Patterns;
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
        // Je öffentlichem Weg das Modul, das ihn angemeldet hat.
        var publicPaths = new Dictionary<string, string>();
        var policies = app.Services.GetRequiredService<ParameterPolicyFactory>();

        var forwarder = app.Services.GetRequiredService<ModuleForwarder>();
        var calls = app.Services.GetRequiredService<ModuleCalls>();
        var introducer = app.Services.GetRequiredService<ModuleIntroducer>();

        foreach (var entry in catalog.Entries.Where(e => e.IsActive))
        {
            try
            {
                if (entry.Installed is { } installed)
                {
                    if (installed.Manifest?.Run is null)
                        continue;
                    // Nur ein Blick in eine Datei. Fehlt sie, ist das Modul neu, und der Kern richtet es im Hintergrund ein.
                    if (calls.KnownInfoAsync(installed, CancellationToken.None).GetAwaiter().GetResult() is { } info)
                        introducer.Accept(entry, info);
                    else
                        entry.Pending = true;
                    sources.Add(new DefaultEndpointDataSource(BuildEndpoints(app, entry, installed, forwarder)));
                    continue;
                }

                var endpoints = BuildEndpoints(app, entry);
                var publicEndpoints = BuildPublicEndpoints(app, entry);
                var tools = new ModuleTools();
                entry.Module!.MapTools(tools);
                var error = FindError(endpoints, publicEndpoints, names, policies)
                    ?? FindPublicError(publicEndpoints, publicPaths)
                    ?? McpTools.FindError(entry.Id, tools.All.Select(tool => tool.Name));
                if (error is not null)
                {
                    app.Logger.LogError("Modul {ModuleId} nicht eingehängt: {Error}", entry.Id, error);
                    entry.Fail(error);
                    continue;
                }

                mcp.Add(entry.Id, tools);
                // Genau die geprüften Endpunkte: die Quellen des Moduls würden sie sonst neu erzeugen.
                sources.Add(new DefaultEndpointDataSource(endpoints));
                publicRoutes.Add(publicEndpoints);
                foreach (var endpoint in publicEndpoints)
                    publicPaths.TryAdd(PathOf(endpoint.RoutePattern), entry.Id);
                names.UnionWith(endpoints.Concat(publicEndpoints).Select(NameOf).OfType<string>());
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
    private static string? FindError(
        List<Endpoint> endpoints, List<RouteEndpoint> publicEndpoints, HashSet<string> taken, ParameterPolicyFactory policies)
    {
        if (endpoints.Any(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null))
            return "Module dürfen kein AllowAnonymous verwenden.";

        List<Endpoint> all = [.. endpoints, .. publicEndpoints];
        var own = new HashSet<string>();
        foreach (var name in all.Select(NameOf).OfType<string>())
            if (taken.Contains(name) || !own.Add(name))
                return $"Der Endpunktname \"{name}\" ist schon vergeben. Namen müssen über alle Module eindeutig sein.";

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
                        return $"Route \"{pattern.RawText}\" ist ungültig: {ex.Message}";
                    }
                }

        return null;
    }

    private static string? FindPublicError(List<RouteEndpoint> endpoints, Dictionary<string, string> taken)
    {
        foreach (var endpoint in endpoints)
        {
            // Beides wäre ein Irrtum: Am öffentlichen Port wird niemand angemeldet, und nur dort gibt es die Route.
            if (endpoint.Metadata.Any(data => data is IAllowAnonymous or IAuthorizeData or AuthorizationPolicy
                or IAuthorizationRequirementData))
                return "Öffentliche Routen dürfen weder AllowAnonymous noch RequireAuthorization verwenden.";
            if (taken.TryGetValue(PathOf(endpoint.RoutePattern), out var other))
                return $"Den öffentlichen Weg \"{endpoint.RoutePattern.RawText}\" hat schon das Modul \"{other}\" angemeldet.";
        }
        return null;
    }

    /// <summary>
    /// Der Weg ohne Schreibweise, Namen und Regeln der Parameter. Zwei Module mit demselben Weg kämen sich in die
    /// Quere, auch wenn sich nur die Regeln oder die Methoden unterscheiden.
    /// </summary>
    private static string PathOf(RoutePattern pattern)
        => string.Join('/', pattern.PathSegments.Select(segment => string.Concat(segment.Parts.Select(part => part switch
        {
            RoutePatternLiteralPart literal => literal.Content.ToLowerInvariant(),
            RoutePatternSeparatorPart separator => separator.Content,
            RoutePatternParameterPart { IsCatchAll: true } => "{*}",
            _ => "{}",
        }))));

    private static string? NameOf(Endpoint endpoint)
        => endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName;

    private static List<Endpoint> BuildEndpoints(IEndpointRouteBuilder app, ModuleEntry entry)
    {
        var routes = new ModuleRoutes(app);
        var group = MapGroup(routes, new ModuleRoute(entry.Id));
        group.AnswerRejections();

        entry.Module!.MapEndpoints(group);

        // Erst hier entstehen die Endpunkte, deshalb gehören auch ihre Fehler zum Modul.
        return [.. routes.DataSources.SelectMany(source => source.Endpoints)];
    }

    /// <summary>Alles unter /api/&lt;id&gt; geht an den Prozess, mit derselben Zugriffsprüfung davor.</summary>
    private static List<Endpoint> BuildEndpoints(
        IEndpointRouteBuilder app, ModuleEntry entry, InstalledModule module, ModuleForwarder forwarder)
    {
        var routes = new ModuleRoutes(app);
        MapGroup(routes, new ModuleRoute(module.Id, Isolated: true))
            .Map("/{**path}", http =>
            {
                // Dass seine Werkzeuge nicht stimmen, zeigt sich manchmal erst nach dem Einhängen.
                if (entry.IsActive)
                    return forwarder.ForwardAsync(http, module);
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            });
        return [.. routes.DataSources.SelectMany(source => source.Endpoints)];
    }

    private static RouteGroupBuilder MapGroup(ModuleRoutes routes, ModuleRoute route)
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

        var routes = new ModuleRoutes(app);
        var group = routes.MapGroup("");
        // ASP.NET Core führt die Endpunkte aller Routentabellen in einer Liste, aus der auch /docs entsteht.
        group.ExcludeFromDescription();
        group.AddEndpointFilter(PublicSite.HideNotFound);
        group.AnswerRejections();
        module.MapPublicEndpoints(group);
        return [.. routes.DataSources.SelectMany(source => source.Endpoints).Cast<RouteEndpoint>()];
    }

    /// <summary>Sammelt die Routen eines Moduls, ohne sie schon in die Anwendung zu hängen.</summary>
    private sealed class ModuleRoutes(IEndpointRouteBuilder app) : IEndpointRouteBuilder
    {
        public IServiceProvider ServiceProvider => app.ServiceProvider;

        public ICollection<EndpointDataSource> DataSources { get; } = [];

        public IApplicationBuilder CreateApplicationBuilder() => app.CreateApplicationBuilder();
    }
}
