using Toolbox.Host.Catalogs;
using Toolbox.Host.Data;
using Toolbox.Host.Maintenance;
using Toolbox.Host.Modules;
using Toolbox.Host.Packages;
using Toolbox.Host.Share;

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
        services.AddSingleton<OperatorSettings>();
        services.AddHostedService<OperatorSettingsCheck>();
        services.AddSingleton<ModuleProcesses>();
        services.AddSingleton<DailyModuleBackup>();
        services.AddHostedService(provider => provider.GetRequiredService<ModuleProcesses>());
        services.AddSingleton<ModuleRoles>();
        services.AddSingleton<ModuleForwarder>();
        services.AddSingleton<ModuleCalls>();
        services.AddSingleton<ModuleEndpointSource>();
        services.AddSingleton<PublicRoutes>();
        services.AddSingleton<ModuleIntroducer>();
        services.AddHostedService(provider => provider.GetRequiredService<ModuleIntroducer>());
        return services;
    }

    /// <summary>Der Katalog der Toolbox und fremde Repositories. Braucht <see cref="AddModulePackages"/>.</summary>
    /// <param name="toolbox">null: ausgeschaltet.</param>
    /// <param name="allowCommunity">Ob Admins fremde Repositories eintragen dürfen, also fremden Code auf den Server bringen.</param>
    public static IServiceCollection AddCatalog(this IServiceCollection services, Uri? toolbox, bool allowCommunity)
    {
        services.AddSingleton(provider => new CatalogSources(
            toolbox, allowCommunity, provider.GetRequiredService<ModuleStorage>(), provider.GetRequiredService<HttpsDownload>(),
            provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<ReservedIds>();
        services.AddSingleton<CatalogPackages>();
        services.AddSingleton<CatalogViews>();
        services.AddHostedService(provider =>
        {
            var sources = provider.GetRequiredService<CatalogSources>();
            return new CatalogRefresh(() => sources.Active, provider.GetRequiredService<TimeProvider>());
        });
        return services;
    }

    /// <summary>Alles, um Module im Betrieb zu installieren und zu entfernen.</summary>
    /// <param name="imageDirectory">Wo die Pakete liegen, die mit dem Image kamen.</param>
    /// <param name="allowUpload">Ob Admins eigene Pakete hochladen dürfen, also eigenen Code auf den Server bringen.</param>
    public static IServiceCollection AddModulePackages(
        this IServiceCollection services, ModuleStorage storage, string? imageDirectory, bool allowUpload)
    {
        services.AddSingleton(storage);
        services.AddSingleton(provider => new HttpsDownload(
            HttpsDownload.CreateHandler(mayGoHome: true), HttpsDownload.CreateHandler(mayGoHome: false),
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<PackageDownloads>();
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
