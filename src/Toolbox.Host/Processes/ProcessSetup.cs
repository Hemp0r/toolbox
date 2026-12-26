using Toolbox.Host.Modules;

namespace Toolbox.Host.Processes;

public static class ProcessSetup
{
    /// <summary>Alles, um Module im eigenen Prozess laufen zu lassen. Ohne installierte Module tut es nichts.</summary>
    public static IServiceCollection AddModuleProcesses(this IServiceCollection services, ProcessStarter starter)
    {
        services.AddSingleton(starter);
        services.AddSingleton<IModuleLauncher, ProcessLauncher>();
        services.AddSingleton<ModuleProcesses>();
        services.AddHostedService(provider => provider.GetRequiredService<ModuleProcesses>());
        services.AddSingleton<ModuleForwarder>();
        services.AddSingleton<ModuleCalls>();
        services.AddSingleton<ModuleEndpointSource>();
        services.AddSingleton<ModuleIntroducer>();
        services.AddHostedService(provider => provider.GetRequiredService<ModuleIntroducer>());
        return services;
    }
}
