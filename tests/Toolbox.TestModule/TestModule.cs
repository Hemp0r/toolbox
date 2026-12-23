using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Toolbox.Abstractions;

namespace Toolbox.TestModule;

/// <summary>Das Verhalten hängt vom Namen des Ordners ab, in dem die DLL liegt.</summary>
public sealed class TestModule : IModule
{
    private readonly string _folder =
        Path.GetFileName(Path.GetDirectoryName(typeof(TestModule).Assembly.Location))!;

    public string Id => _folder == "mismatch" ? "other" : _folder;

    public void ConfigureServices(IServiceCollection services, IConfiguration config)
    {
        services.AddKeyedSingleton<object>(Id, "registered");
        services.TryAddSingleton(TimeProvider.System);

        if (Id == "throws")
            throw new InvalidOperationException("Testfehler in ConfigureServices");
    }

    public void MapEndpoints(RouteGroupBuilder group)
    {
        var ping = group.MapGet("/ping", () => "pong");

        if (Id == "anonymous")
            ping.AllowAnonymous();
    }
}
