using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Abstractions;

namespace Toolbox.Tests;

/// <summary>Beschreibt sich, wie der Test es will.</summary>
internal sealed class DescribedModule(string id, RequestDelegate answer) : IModule, IStartupFilter
{
    public string Id => id;

    public void ConfigureServices(IServiceCollection services, IConfiguration config)
        => services.AddSingleton<IStartupFilter>(this);

    public void MapEndpoints(RouteGroupBuilder group) => group.MapGet("/ping", () => "pong");

    public void MapTools(ModuleTools tools)
    {
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(rest => http => http.Request.Path == ModuleProtocol.OpenApiPath ? answer(http) : rest(http));
        next(app);
    };
}
