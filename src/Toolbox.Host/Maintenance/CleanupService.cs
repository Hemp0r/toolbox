using Toolbox.Abstractions;
using Toolbox.Host.Modules;

namespace Toolbox.Host.Maintenance;

/// <summary>Führt alle <see cref="ICleanupTask"/> beim Start und dann stündlich aus.</summary>
public sealed class CleanupService(
    CleanupTasks tasks,
    ModuleCatalog catalog,
    IServiceProvider services,
    TimeProvider time,
    ILogger<CleanupService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    public async Task RunOnceAsync(CancellationToken ct)
    {
        foreach (var registration in tasks.Registrations)
        {
            var module = catalog.OwnerOf(registration);
            if (module is { IsActive: false })
                continue;

            // Keine Ausnahme darf hinaus: sie würde den ganzen Host beenden.
            try
            {
                await tasks.RunAsync(registration, services, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Aufräumaufgabe {Task} von {Owner} fehlgeschlagen",
                    registration.ImplementationType?.FullName ?? "(Factory oder Instanz)", module?.Id ?? "Kern");
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        do
            await RunOnceAsync(stoppingToken);
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
