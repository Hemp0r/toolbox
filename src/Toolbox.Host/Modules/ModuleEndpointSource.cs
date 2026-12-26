using Microsoft.Extensions.Primitives;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Modules;

/// <summary>
/// Die Routen der installierten Module. Sie kommen und gehen im Betrieb. Alles unter /api/&lt;id&gt; geht an den Prozess, mit
/// derselben Zugriffsprüfung davor wie bei Modulen im Kern.
/// </summary>
public sealed class ModuleEndpointSource(IServiceProvider services) : EndpointDataSource
{
    private readonly Lock _changing = new();
    private readonly Dictionary<string, IReadOnlyList<Endpoint>> _modules = [];

    private volatile IReadOnlyList<Endpoint> _endpoints = [];
    private volatile CancellationTokenSource _changed = new();

    public override IReadOnlyList<Endpoint> Endpoints => _endpoints;

    public override IChangeToken GetChangeToken() => new CancellationChangeToken(_changed.Token);

    /// <summary>Welche Version antwortet, steht erst bei der Anfrage fest. Deshalb bleiben die Routen bei einem Update.</summary>
    public void Add(string moduleId)
    {
        lock (_changing)
            if (_modules.TryAdd(moduleId, Build(moduleId)))
                Publish();
    }

    public void Remove(string moduleId)
    {
        lock (_changing)
            if (_modules.Remove(moduleId))
                Publish();
    }

    private void Publish()
    {
        _endpoints = [.. _modules.Values.SelectMany(endpoints => endpoints)];
        // Erst das neue Zeichen: Wer das alte hört, holt sich gleich das nächste.
        var before = _changed;
        _changed = new CancellationTokenSource();
        before.Cancel();
    }

    private IReadOnlyList<Endpoint> Build(string moduleId)
    {
        var routes = new ModuleRoutes(services);
        ModuleMapper.MapGroup(routes, new ModuleRoute(moduleId, Isolated: true)).Map("/{**path}", ForwardAsync);
        return [.. routes.DataSources.SelectMany(source => source.Endpoints)];

        Task ForwardAsync(HttpContext http)
        {
            // Dass seine Werkzeuge nicht stimmen, zeigt sich manchmal erst nach dem Einhängen.
            if (services.GetRequiredService<ModuleCatalog>().Find(moduleId) is { IsActive: true, Installed: { } module })
                return services.GetRequiredService<ModuleForwarder>().ForwardAsync(http, module);
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }
    }
}

/// <summary>Sammelt die Routen eines Moduls, ohne sie schon in die Anwendung zu hängen.</summary>
internal sealed class ModuleRoutes(IServiceProvider services) : IEndpointRouteBuilder
{
    public IServiceProvider ServiceProvider => services;

    public ICollection<EndpointDataSource> DataSources { get; } = [];

    public IApplicationBuilder CreateApplicationBuilder() => new ApplicationBuilder(services);
}
