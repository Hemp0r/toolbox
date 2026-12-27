using Toolbox.Host.Data;
using Toolbox.Host.Maintenance;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;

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
        services.AddSingleton<ModuleRoles>();
        services.AddSingleton<ModuleForwarder>();
        services.AddSingleton<ModuleCalls>();
        services.AddSingleton<ModuleEndpointSource>();
        services.AddSingleton<ModuleIntroducer>();
        services.AddHostedService(provider => provider.GetRequiredService<ModuleIntroducer>());
        return services;
    }

    /// <summary>Alles, um Module im Betrieb zu installieren und zu entfernen.</summary>
    /// <param name="imageDirectory">Wo die Pakete liegen, die mit dem Image kamen.</param>
    /// <param name="allowUpload">Ob Admins eigene Pakete hochladen dürfen, also eigenen Code auf den Server bringen.</param>
    public static IServiceCollection AddModulePackages(
        this IServiceCollection services, ModuleStorage storage, string? imageDirectory, bool allowUpload)
    {
        services.AddSingleton(storage);
        services.AddSingleton(provider => new PackageDownloads(
            PackageDownloads.CreateHandler(), provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton(provider => new PackageStore(
            storage, imageDirectory, provider.GetRequiredService<ILogger<PackageStore>>()));
        services.AddSingleton(provider => new PackageUploads(
            storage, provider.GetRequiredService<PackageStore>(), allowUpload, provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<PackageViews>();
        services.AddSingleton<FirstInstall>();
        // Nach den Prozessen: Beendet wird rückwärts, und ein abgebrochener Auftrag braucht sie noch.
        services.AddSingleton<ModuleInstaller>();
        services.AddHostedService(provider => provider.GetRequiredService<ModuleInstaller>());
        services.AddSingleton<ImageUpdates>();
        services.AddHostedService(provider => provider.GetRequiredService<ImageUpdates>());
        return services;
    }
}
