using Toolbox.Abstractions;
using Toolbox.Host.Mcp;
using Toolbox.Host.Processes;

namespace Toolbox.Host.Modules;

/// <summary>
/// Richtet neue Module im eigenen Prozess ein: startet sie einmal, fragt nach ihren Werkzeugen und gibt diese den Agenten.
/// Im Hintergrund, damit der Kern darauf nicht wartet, und eines nach dem anderen, damit nie alle zugleich Speicher brauchen.
/// </summary>
public sealed class ModuleIntroducer(
    ModuleCatalog catalog, ModuleCalls calls, ModuleProcesses processes, McpTools mcp, IServiceProvider services,
    TimeProvider time, ILogger<ModuleIntroducer> logger) : BackgroundService
{
    private static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LongestRetry = TimeSpan.FromHours(1);

    private readonly SemaphoreSlim _wake = new(0);
    private readonly Dictionary<string, (TimeSpan Wait, DateTimeOffset At)> _retries = [];

    /// <summary>Sieht gleich nach, etwa weil ein Modul eingeschaltet wurde.</summary>
    public void Wake() => _wake.Release();

    /// <summary>Übernimmt die Werkzeuge eines Moduls. Stimmt daran etwas nicht, läuft das ganze Modul nicht.</summary>
    public void Accept(ModuleEntry entry, ModuleInfo info)
    {
        string? error;
        try
        {
            error = McpTools.FindError(entry.Id, info.Tools.Select(tool => tool?.Name));
            if (error is null)
                mcp.Add(entry.Installed!, info.Tools);
        }
        catch (Exception ex)
        {
            error = $"Einhängen fehlgeschlagen: {ex.Message}";
        }
        if (error is not null)
        {
            logger.LogError("Modul {ModuleId} nicht eingehängt: {Error}", entry.Id, error);
            entry.Fail(error);
        }
        entry.SetupError = null;
        entry.Pending = false;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (catalog.Entries.Any(entry => entry.Pending))
        {
            var wait = FirstRetry;
            // Keine Ausnahme darf hinaus: sie würde den ganzen Host beenden.
            try
            {
                wait = await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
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
                Accept(entry, await DescribeAsync(entry, ct));
                if (!entry.IsActive)
                    await processes.StopAsync(entry.Id, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // Mitten im Einrichten abgeschaltet ist kein Fehler.
                if ((await DisabledAsync(ct)).Contains(entry.Id))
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
