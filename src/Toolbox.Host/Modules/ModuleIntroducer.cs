using Toolbox.Abstractions;
using Toolbox.Host.Mcp;
using Toolbox.Host.Packages;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Modules;

/// <summary>
/// Nimmt installierte Module in Betrieb und richtet neue ein: startet sie einmal, fragt nach ihren Werkzeugen und gibt diese den Agenten.
/// Im Hintergrund, damit der Kern darauf nicht wartet, und eines nach dem anderen, damit nie alle zugleich Speicher brauchen.
/// </summary>
public sealed class ModuleIntroducer(
    ModuleCatalog catalog, ModuleCalls calls, ModuleProcesses processes, McpTools mcp, ModuleEndpointSource endpoints,
    IServiceProvider services, TimeProvider time, ILogger<ModuleIntroducer> logger) : BackgroundService
{
    private static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LongestRetry = TimeSpan.FromHours(1);

    private readonly Lock _changing = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly Dictionary<string, (TimeSpan Wait, DateTimeOffset At)> _retries = [];

    /// <summary>Sieht gleich nach, etwa weil ein Modul eingeschaltet wurde.</summary>
    public void Wake() => _wake.Release();

    /// <summary>Ab jetzt antwortet dieses Modul unter seiner ID, mit Routen und Werkzeugen. Das bisherige ersetzt es.</summary>
    /// <param name="info">Was es über sich sagt; null, wenn der Kern es erst noch fragen muss. Dafür braucht es <see cref="Wake"/>.</param>
    /// <exception cref="InvalidOperationException">Ein Modul im Kern heißt schon so.</exception>
    public void Show(InstalledModule module, ModuleInfo? info)
    {
        var entry = new ModuleEntry { Id = module.Id, Installed = module };
        var runs = module is { Error: null, Manifest.Run: not null };
        if (module.Error is { } error)
            entry.Fail(error);
        entry.Pending = runs && info is null;
        lock (_changing)
        {
            catalog.Set(entry);
            if (runs && info is not null)
                Accept(entry, info);
            else
                mcp.Remove(module.Id);
            if (runs)
                endpoints.Add(module.Id);
            else
                endpoints.Remove(module.Id);
        }
    }

    /// <summary>Das Modul gibt es nicht mehr. Seinen Prozess beendet der Aufrufer.</summary>
    public void Hide(string moduleId)
    {
        lock (_changing)
        {
            catalog.Remove(moduleId);
            endpoints.Remove(moduleId);
            mcp.Remove(moduleId);
        }
    }

    /// <returns>Warum das Modul mit diesen Werkzeugen nicht laufen darf; null, wenn alles stimmt.</returns>
    public string? FindError(InstalledModule module, ModuleInfo info)
        => info.Tools is null ? $"Die Antwort auf {ModuleProtocol.InfoPath} ist ungültig." : mcp.FindError(module, info.Tools);

    /// <summary>Übernimmt die Werkzeuge eines Moduls. Stimmt daran etwas nicht, läuft das ganze Modul nicht.</summary>
    private void Accept(ModuleEntry entry, ModuleInfo info)
    {
        var error = FindError(entry.Installed!, info);
        if (error is not null)
        {
            logger.LogError("Modul {ModuleId} nicht eingehängt: {Error}", entry.Id, error);
            mcp.Remove(entry.Id);
            entry.Fail(error);
        }
        else
        {
            mcp.Set(entry.Installed!, info.Tools);
        }
        entry.SetupError = null;
        entry.Pending = false;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var wait = FirstRetry;
            // Keine Ausnahme darf hinaus: sie würde den ganzen Host beenden.
            try
            {
                wait = await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                if (stoppingToken.IsCancellationRequested)
                    return;
                logger.LogError(ex, "Neue Module ließen sich nicht einrichten");
            }

            using var due = new CancellationTokenSource(wait, time);
            using var either = CancellationTokenSource.CreateLinkedTokenSource(due.Token, stoppingToken);
            try
            {
                await _wake.WaitAsync(either.Token);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                // Es ist Zeit für den nächsten Versuch.
            }
        }
    }

    /// <returns>Wie lange es bis zum nächsten Versuch dauert.</returns>
    private async Task<TimeSpan> RunOnceAsync(CancellationToken ct)
    {
        foreach (var entry in catalog.Entries.Where(entry => entry.Pending))
        {
            if (_retries.TryGetValue(entry.Id, out var retry) && time.GetUtcNow() < retry.At)
                continue;
            // Für jedes neu: Das Einrichten davor kann Minuten gedauert haben.
            if ((await DisabledAsync(ct)).Contains(entry.Id))
                continue;
            try
            {
                var info = await DescribeAsync(entry, ct);
                lock (_changing)
                {
                    // Inzwischen aktualisiert oder entfernt.
                    if (catalog.Find(entry.Id) != entry)
                        continue;
                    Accept(entry, info);
                }
                if (!entry.IsActive)
                    await processes.StopAsync(entry.Id, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Mitten im Einrichten aktualisiert, entfernt oder abgeschaltet ist kein Fehler.
                if (catalog.Find(entry.Id) != entry || (await DisabledAsync(ct)).Contains(entry.Id))
                    continue;
                var wait = retry.Wait == default ? FirstRetry : retry.Wait * 2;
                wait = wait < LongestRetry ? wait : LongestRetry;
                _retries[entry.Id] = (wait, time.GetUtcNow() + wait);
                entry.SetupError = ex is ModuleStartException or RejectedException
                    ? ex.Message : $"Unerwarteter Fehler: {ex.Message}";
                logger.LogError(ex, "Modul {ModuleId} ließ sich nicht einrichten, nächster Versuch in {Minutes} Minuten",
                    entry.Id, wait.TotalMinutes);
            }
        }

        var disabled = await DisabledAsync(ct);
        var next = catalog.Entries.Where(entry => entry.Pending && !disabled.Contains(entry.Id))
            .Select(entry => _retries.TryGetValue(entry.Id, out var retry) ? retry.At : time.GetUtcNow())
            .DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
        // Ist nichts zu tun, weckt ihn erst das Einschalten eines Moduls.
        if (next == DateTimeOffset.MaxValue)
            return Timeout.InfiniteTimeSpan;
        var left = next - time.GetUtcNow();
        return left > TimeSpan.Zero ? left : TimeSpan.Zero;
    }

    private async Task<ModuleInfo> DescribeAsync(ModuleEntry entry, CancellationToken ct)
    {
        while (true)
            try
            {
                return await calls.InfoAsync(entry.Installed!, ct);
            }
            catch (ModuleStartException) when (processes.StateOf(entry.Id) == ModuleState.Starting)
            {
                // Es braucht nur länger, als ein Nutzer warten würde: Die Daten einzurichten darf 10 Minuten dauern.
            }
    }

    private async Task<IReadOnlySet<string>> DisabledAsync(CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ModuleStates>().DisabledAsync(ct);
    }
}
