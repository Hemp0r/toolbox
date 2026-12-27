namespace Toolbox.Host.Catalogs;

/// <summary>Fragt jede Quelle einmal am Tag, jede zu ihrer Zeit. Installiert wird davon nichts.</summary>
/// <param name="sources">Alle, die gerade gefragt werden sollen.</param>
public sealed class CatalogRefresh(Func<IReadOnlyList<CatalogSource>> sources, TimeProvider time) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    private static readonly TimeSpan AfterError = TimeSpan.FromHours(1);

    // Inzwischen kann eine Abfrage von Hand gescheitert oder eine Quelle dazugekommen sein.
    private static readonly TimeSpan AtMost = AfterError;

    // So lange hat der Start Vorrang, wenn es schon eine Liste gibt.
    private static readonly TimeSpan AfterStart = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var earliest = time.GetUtcNow() + AfterStart;
        try
        {
            while (true)
            {
                // Nach jedem Warten neu, denn dazwischen kann ein Admin gefragt haben.
                var now = time.GetUtcNow();
                var next = now + AtMost;
                foreach (var source in sources())
                {
                    // Darauf wartet hier niemand: Eine langsame Quelle hält die anderen nicht auf.
                    if (!source.Running.IsCompleted)
                        continue;
                    var due = DueAt(source, now, earliest);
                    if (due <= now)
                        _ = source.RefreshAsync(CancellationToken.None);
                    else if (due < next)
                        next = due;
                }
                await Task.Delay(next - now, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private static DateTimeOffset DueAt(CatalogSource source, DateTimeOffset now, DateTimeOffset earliest)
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
