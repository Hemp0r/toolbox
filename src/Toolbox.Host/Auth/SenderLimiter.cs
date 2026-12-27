using System.Net;
using System.Net.Sockets;

namespace Toolbox.Host.Auth;

/// <summary>Höchstens 10 fehlgeschlagene Token-Anmeldungen je Absender und Minute.</summary>
public sealed class FailedTokenLimiter(TimeProvider time) : SenderLimiter(time)
{
    private const int MaxFailures = 10;

    public bool IsBlocked(IPAddress? address) => Current(address) >= MaxFailures;

    public void RecordFailure(IPAddress? address) => Record(address);
}

/// <summary>Höchstens 20 Anfragen je Absender und Minute an die Anmeldung, denn jede kann Authelia fragen.</summary>
public sealed class LoginLimiter(TimeProvider time) : SenderLimiter(time)
{
    private const int MaxRequests = 20;

    /// <summary>Zählt und prüft in einem Schritt, sonst kämen gleichzeitige Anfragen durch.</summary>
    public bool TryEnter(IPAddress? address) => Record(address) <= MaxRequests;
}

/// <summary>Höchstens 60 Anfragen je Absender und Minute an den öffentlichen Port.</summary>
public sealed class PublicLimiter(TimeProvider time) : SenderLimiter(time)
{
    private const int MaxRequests = 60;

    public bool TryEnter(IPAddress? address) => Record(address) <= MaxRequests;
}

/// <summary>
/// Zählt je Absender, im Speicher und nur für eine Minute.
/// Ein Absender ist eine IPv4-Adresse oder ein IPv6-Netz /64, denn ein solches gehört meist einem allein.
/// </summary>
public abstract class SenderLimiter(TimeProvider time)
{
    // Ist die Grenze erreicht, weicht der älteste Eintrag, damit neue Anfragen weiter zählen.
    private const int MaxEntries = 10_000;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<IPAddress, (DateTimeOffset Start, int Count)> _windows = [];

    // Dieselben Schlüssel, je einmal, in der Reihenfolge ihres Fensterbeginns: kein Durchsuchen nötig.
    private readonly Queue<IPAddress> _oldest = new();

    /// <summary>Gemerkte Absender.</summary>
    public int Count
    {
        get
        {
            lock (_lock)
                return _windows.Count;
        }
    }

    protected int Current(IPAddress? address)
    {
        var key = Key(address);
        lock (_lock)
            return _windows.TryGetValue(key, out var window) && !Expired(window.Start, time.GetUtcNow())
                ? window.Count
                : 0;
    }

    /// <returns>Der neue Stand in der laufenden Minute, dieser Aufruf eingerechnet.</returns>
    protected int Record(IPAddress? address)
    {
        var key = Key(address);
        lock (_lock)
        {
            var now = time.GetUtcNow();
            while (_oldest.TryPeek(out var first) && Expired(_windows[first].Start, now))
                RemoveOldest();

            if (_windows.TryGetValue(key, out var window))
            {
                // Abgelaufen, aber noch da, kann ein Eintrag nur sein, wenn die Uhr zurückgestellt wurde.
                window = Expired(window.Start, now) ? (now, 1) : (window.Start, window.Count + 1);
                _windows[key] = window;
                return window.Count;
            }

            if (_windows.Count >= MaxEntries)
                RemoveOldest();
            _windows.Add(key, (now, 1));
            _oldest.Enqueue(key);
            return 1;
        }
    }

    private void RemoveOldest() => _windows.Remove(_oldest.Dequeue());

    /// <summary>Wer für uns derselbe Absender ist, hat denselben Schlüssel.</summary>
    internal static IPAddress Key(IPAddress? address)
    {
        if (address is null)
            return IPAddress.None;
        if (address.IsIPv4MappedToIPv6)
            return address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address;

        // Die hinteren 64 Bit fallen weg, und mit den Bytes auch die Scope-ID.
        var bytes = address.GetAddressBytes();
        bytes.AsSpan(8).Clear();
        return new IPAddress(bytes);
    }

    private static bool Expired(DateTimeOffset start, DateTimeOffset now) => now - start >= Window;
}
