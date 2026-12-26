using Toolbox.Host.Data;
using Toolbox.Host.Maintenance;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Processes;

public static class ProcessSetup
{
    /// <summary>Alles, um Module im eigenen Prozess laufen zu lassen. Ohne installierte Module tut es nichts.</summary>
    public static IServiceCollection AddModuleProcesses(this IServiceCollection services, ProcessStarter starter)
    {
        services.AddSingleton(starter);
        services.AddSingleton<IModuleLauncher, ProcessLauncher>();
        services.AddSingleton(provider => new ModuleBackups(
            provider.GetRequiredService<DataDirectory>().BackupDirectory, provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ModuleProcesses>();
        services.AddSingleton<DailyModuleBackup>();
        services.AddHostedService(provider => provider.GetRequiredService<ModuleProcesses>());
        services.AddSingleton<ModuleForwarder>();
        services.AddSingleton<ModuleCalls>();
        services.AddSingleton<ModuleEndpointSource>();
        services.AddSingleton<ModuleIntroducer>();
        services.AddHostedService(provider => provider.GetRequiredService<ModuleIntroducer>());
        return services;
    }
}
