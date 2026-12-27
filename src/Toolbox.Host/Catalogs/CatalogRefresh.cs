namespace Toolbox.Host.Catalogs;

/// <summary>Fragt den Katalog einmal am Tag. Installiert wird davon nichts.</summary>
public sealed class CatalogRefresh(CatalogSource source, TimeProvider time) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    private static readonly TimeSpan AfterError = TimeSpan.FromHours(1);

    // Scheitert inzwischen eine Abfrage von Hand, ist früher wieder eine fällig.
    private static readonly TimeSpan AtMost = AfterError;

    // So lange hat der Start Vorrang, wenn es schon eine Liste gibt.
    private static readonly TimeSpan AfterStart = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!source.Enabled)
            return;
        var earliest = time.GetUtcNow() + AfterStart;
        try
        {
            while (true)
            {
                // Nach jedem Warten neu, denn dazwischen kann ein Admin gefragt haben.
                var now = time.GetUtcNow();
                if (DueAt(now, earliest) is var due && due > now)
                    await Task.Delay(due - now < AtMost ? due - now : AtMost, time, stoppingToken);
                else
                    await source.RefreshAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private DateTimeOffset DueAt(DateTimeOffset now, DateTimeOffset earliest)
    {
        if (source.AskedAt is { } asked && source.State.Error is not null)
            return asked + AfterError;
        if (source.State.FetchedAt is not { } fetched)
            return now;
        // Aus der Zukunft: Die Uhr ging einmal falsch.
        var next = fetched > now ? now : fetched + Interval;
        return next > earliest ? next : earliest;
    }
}
