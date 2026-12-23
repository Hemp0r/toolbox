namespace Toolbox.Host.Auth;

/// <summary>Zählt fehlgeschlagene Token-Anmeldungen je Adresse, im Speicher und nur für eine Minute.</summary>
public sealed class FailedTokenLimiter(TimeProvider time)
{
    private const int MaxFailures = 10;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, (DateTimeOffset Start, int Failures)> _windows = [];
    private DateTimeOffset _nextSweep;

    /// <summary>Gemerkte Adressen.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
                return _windows.Count;
        }
    }

    public bool IsBlocked(string address)
    {
        lock (_lock)
            return _windows.TryGetValue(address, out var window)
                && !Expired(window.Start, time.GetUtcNow())
                && window.Failures >= MaxFailures;
    }

    public void RecordFailure(string address)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            Sweep(now);
            _windows[address] = _windows.TryGetValue(address, out var window) && !Expired(window.Start, now)
                ? (window.Start, window.Failures + 1)
                : (now, 1);
        }
    }

    // Höchstens einmal je Fenster, damit viele Adressen nicht jeden Fehlversuch teuer machen.
    private void Sweep(DateTimeOffset now)
    {
        if (now < _nextSweep)
            return;

        foreach (var (address, window) in _windows)
            if (Expired(window.Start, now))
                _windows.Remove(address);
        _nextSweep = now + Window;
    }

    private static bool Expired(DateTimeOffset start, DateTimeOffset now) => now - start >= Window;
}
