using Toolbox.Abstractions;
using Toolbox.Host.Modules;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Maintenance;

/// <summary>
/// Führt alle <see cref="ICleanupTask"/> beim Start und dann stündlich aus. Module im eigenen Prozess räumen nur so oft auf,
/// wie sie es angeben, denn jedes Mal muss der Kern sie dafür wecken.
/// </summary>
public sealed class CleanupService(
    CleanupTasks tasks,
    ModuleCatalog catalog,
    ModuleCalls calls,
    DailyModuleBackup backup,
    IServiceProvider services,
    TimeProvider time,
    ILogger<CleanupService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    private static readonly TimeSpan TaskTimeout = TimeSpan.FromMinutes(10);

    // Aufgaben, die ihr Zeitlimit überschritten haben.
    private readonly Dictionary<ServiceDescriptor, Task> _overdue = new(ReferenceEqualityComparer.Instance);

    // Wann ein Modul im eigenen Prozess zuletzt an der Reihe war.
    private readonly Dictionary<string, DateTimeOffset> _cleaned = [];

    public async Task RunOnceAsync(CancellationToken ct)
    {
        await RunTasksAsync(ct);
        // Zuerst sichern: Danach fehlt, was das Modul wegräumt.
        await backup.RunAsync(ct);
        await CleanInstalledAsync(ct);
    }

    private async Task RunTasksAsync(CancellationToken ct)
    {
        foreach (var registration in tasks.Registrations)
        {
            var module = catalog.OwnerOf(registration);
            if (module is { IsActive: false })
                continue;

            var name = registration.ImplementationType?.FullName
                ?? registration.ImplementationInstance?.GetType().FullName ?? "(Factory)";
            var owner = module?.Id ?? "Kern";

            if (_overdue.TryGetValue(registration, out var previous) && !previous.IsCompleted)
            {
                logger.LogError("Aufräumaufgabe {Task} von {Owner} läuft noch und wird nicht erneut gestartet",
                    name, owner);
                continue;
            }

            // Keine Ausnahme darf hinaus: sie würde den ganzen Host beenden.
            try
            {
                if (module is not null && await IsDisabledAsync(module.Id, ct))
                    continue;
                await RunWithTimeoutAsync(registration, name, owner, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Aufräumaufgabe {Task} von {Owner} fehlgeschlagen", name, owner);
            }
        }
    }

    /// <summary>Eines nach dem anderen, damit nie alle zugleich Speicher brauchen.</summary>
    private async Task CleanInstalledAsync(CancellationToken ct)
    {
        foreach (var module in catalog.Entries.Where(entry => entry is { IsActive: true, Pending: false }).Select(entry => entry.Installed))
        {
            if (module?.Manifest?.CleanupHours is not { } hours)
                continue;
            var now = time.GetUtcNow();
            // Etwas früher, sonst rutschte es wegen ein paar Sekunden eine ganze Stunde weiter.
            if (_cleaned.TryGetValue(module.Id, out var last) && now - last < TimeSpan.FromHours(hours) - TimeSpan.FromMinutes(5))
                continue;
            try
            {
                if (await IsDisabledAsync(module.Id, ct))
                    continue;
                await calls.CleanupAsync(module, ct);
                // Erst jetzt: Was scheitert, ist in einer Stunde wieder dran und nicht erst in ein paar Tagen.
                _cleaned[module.Id] = now;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Aufräumen von Modul {ModuleId} fehlgeschlagen", module.Id);
            }
        }
    }

    private async Task<bool> IsDisabledAsync(string moduleId, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<ModuleStates>().DisabledAsync(ct)).Contains(moduleId);
    }

    private async Task RunWithTimeoutAsync(
        ServiceDescriptor registration, string name, string owner, CancellationToken ct)
    {
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        // Task.Run, damit auch eine Aufgabe, die ohne await blockiert, das Zeitlimit nicht umgeht.
        var run = Task.Run(async () =>
        {
            // Erst wenn die Aufgabe fertig ist; vorher gehören ihr Token und Scope.
            using (cancel)
                await tasks.RunAsync(registration, services, cancel.Token);
        }, CancellationToken.None);

        try
        {
            await run.WaitAsync(TaskTimeout, time, CancellationToken.None);
        }
        catch (TimeoutException) when (!run.IsCompleted)
        {
            _overdue[registration] = run;
            logger.LogError("Aufräumaufgabe {Task} von {Owner} läuft länger als {Minutes} Minuten, "
                + "es geht ohne sie weiter", name, owner, TaskTimeout.TotalMinutes);
            try
            {
                _ = cancel.CancelAsync();
            }
            catch (ObjectDisposedException)
            {
                // Gerade eben doch noch fertig geworden.
            }
            _ = run.ContinueWith(
                late => logger.LogError(late.Exception, "Aufräumaufgabe {Task} von {Owner} fehlgeschlagen",
                    name, owner),
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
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
