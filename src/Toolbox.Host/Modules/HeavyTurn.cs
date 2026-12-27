using Toolbox.Abstractions;

namespace Toolbox.Host.Modules;

/// <summary>
/// Der eine Platz zum Rechnen, für Module im Kern und im eigenen Prozess zusammen: Der Container hat 768 MB, das reicht nur für
/// eine schwere Aufgabe zugleich.
/// </summary>
public sealed class HeavyTurn(TimeProvider time)
{
    /// <summary>Vom Eintreffen bis zum Anfang der Antwort. Cloudflare wartet nur 100 Sekunden darauf.</summary>
    internal static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(90);

    // Wer später drankäme, hätte kaum noch Zeit zum Rechnen.
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim _turn = new(1);

    /// <returns>Gibt den Platz beim ersten Aufruf von <c>Dispose</c> zurück, weitere schaden nicht.</returns>
    /// <exception cref="RejectedException">503: Nach 30 Sekunden war er noch immer belegt.</exception>
    public async Task<IDisposable> EnterAsync(CancellationToken ct)
    {
        using var waiting = new CancellationTokenSource(MaxWait, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(waiting.Token, ct);
        try
        {
            // Nur so, nicht mit "Task.WaitAsync": Das gäbe zwar auf, der Platz ginge später aber an niemanden.
            await _turn.WaitAsync(either.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RejectedException(
                T($"Toolbox is busy right now. Try again in a moment."),
                StatusCodes.Status503ServiceUnavailable);
        }
        return new Place(_turn);
    }

    private sealed class Place(SemaphoreSlim turn) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                turn.Release();
        }
    }
}
