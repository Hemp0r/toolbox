using Toolbox.Abstractions;

namespace Toolbox.Host.Maintenance;

/// <summary>Führt alle <see cref="ICleanupTask"/> beim Start und dann stündlich aus.</summary>
public sealed class CleanupService(IServiceScopeFactory scopes, TimeProvider time, ILogger<CleanupService> logger)
    : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    public async Task RunOnceAsync(CancellationToken ct)
    {
        // Keine Ausnahme darf hinaus: sie würde den ganzen Host beenden.
        try
        {
            int count;
            await using (var scope = scopes.CreateAsyncScope())
                count = scope.ServiceProvider.GetServices<ICleanupTask>().Count();

            for (var index = 0; index < count; index++)
                await RunTaskAsync(index, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Aufräumaufgaben konnten nicht erzeugt werden");
        }
    }

    /// <summary>Eigener Scope je Aufgabe, damit keine den DbContext oder Fehler einer anderen erbt.</summary>
    private async Task RunTaskAsync(int index, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var task = scope.ServiceProvider.GetServices<ICleanupTask>().ElementAt(index);
        try
        {
            await task.RunAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Aufräumaufgabe {Task} fehlgeschlagen", task.GetType().FullName);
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
