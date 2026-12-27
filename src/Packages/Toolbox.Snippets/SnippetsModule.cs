using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Abstractions;

namespace Toolbox.Snippets;

public sealed class SnippetsModule : IModule
{
    public string Id => "snippets";

    public void ConfigureServices(IServiceCollection services, IConfiguration config)
    {
        services.AddModuleDbContext<SnippetsDbContext>(Id);
        services.AddScoped<SnippetService>();
        services.AddScoped<ICleanupTask, ExpiredSnippetsCleanup>();
    }

    public void MapEndpoints(RouteGroupBuilder group) => group.MapSnippetEndpoints();

    public void MapTools(ModuleTools tools) => tools.MapSnippetTools();
}
