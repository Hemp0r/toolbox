using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Toolbox.Abstractions;

/// <summary>Einstiegspunkt eines Moduls. Pro Modulordner genau eine Implementierung.</summary>
public interface IModule
{
    /// <summary>Gleich dem Ordnernamen, z. B. "snippets" für /api/snippets.</summary>
    string Id { get; }

    void ConfigureServices(IServiceCollection services, IConfiguration config);

    void MapEndpoints(RouteGroupBuilder group);
}
