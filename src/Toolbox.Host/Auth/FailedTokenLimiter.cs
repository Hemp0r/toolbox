using System.Net;
using System.Net.Sockets;

namespace Toolbox.Host.Auth;

/// <summary>
/// Zählt fehlgeschlagene Token-Anmeldungen je Absender, im Speicher und nur für eine Minute.
/// Ein Absender ist eine IPv4-Adresse oder ein IPv6-Netz /64, denn ein solches gehört meist einem allein.
/// </summary>
public sealed class FailedTokenLimiter(TimeProvider time)
{
    private const int MaxFailures = 10;

    // Ist die Grenze erreicht, weicht der älteste Eintrag, damit neue Fehlversuche weiter zählen.
    private const int MaxEntries = 10_000;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Lock _lock = new();
    private readonly Dictionary<IPAddress, (DateTimeOffset Start, int Failures)> _windows = [];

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

    public bool IsBlocked(IPAddress? address)
    {
        var key = Key(address);
        lock (_lock)
            return _windows.TryGetValue(key, out var window)
                && !Expired(window.Start, time.GetUtcNow())
                && window.Failures >= MaxFailures;
    }

    public void RecordFailure(IPAddress? address)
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
                _windows[key] = Expired(window.Start, now) ? (now, 1) : (window.Start, window.Failures + 1);
                return;
            }

            if (_windows.Count >= MaxEntries)
                RemoveOldest();
            _windows.Add(key, (now, 1));
            _oldest.Enqueue(key);
        }
    }

    private void RemoveOldest() => _windows.Remove(_oldest.Dequeue());

    private static IPAddress Key(IPAddress? address)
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
