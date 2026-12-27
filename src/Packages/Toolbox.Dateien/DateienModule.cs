using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Toolbox.Abstractions;

namespace Toolbox.Dateien;

/// <summary>Nimmt Dateien für ein paar Tage an. Der Upload kommt in Teilen, damit er durch jeden Proxy passt.</summary>
public sealed class DateienModule : IModule
{
    public string Id => "dateien";

    public void ConfigureServices(IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton(FileSettings.Read(config));
        services.AddSingleton(provider => new FileStore(
            Path.Combine(provider.GetRequiredService<ModulePaths>().Data, "dateien")));
        // Freie Bytes auf der Platte dieses Ordners; ein Test gibt sie vor.
        services.AddKeyedSingleton<Func<string, long>>(
            Id, (_, _) => directory => new DriveInfo(directory).AvailableFreeSpace);
        services.AddModuleDbContext<DateienDbContext>(Id);
        services.AddScoped<FileService>();
        services.AddScoped<ICleanupTask, FileCleanup>();
    }

    public void MapEndpoints(RouteGroupBuilder group) => group.MapFileEndpoints();

    public void MapTools(ModuleTools tools) => tools.MapFileTools();
}
