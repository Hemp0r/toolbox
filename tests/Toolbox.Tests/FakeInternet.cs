using System.Collections.Concurrent;
using System.Net;
using Toolbox.Host.Packages;

namespace Toolbox.Tests;

/// <summary>Namen, unter denen Server im Test von außen erreichbar scheinen. Verbunden wird immer mit diesem Rechner.</summary>
internal sealed class FakeInternet
{
    /// <summary>Gehört GitHub. Angefragt wird sie nie.</summary>
    public static readonly IPAddress Public = IPAddress.Parse("140.82.121.3");

    private readonly ConcurrentDictionary<string, IPAddress> _hosts = new();
    private readonly ConcurrentQueue<string> _lookups = new();

    /// <summary>Gibt dem Server diesen Namen, oder dem Namen eine neue IP.</summary>
    /// <returns>Seine Adresse unter dem Namen.</returns>
    public Uri Host(string name, FakeCatalog server, IPAddress? address = null)
    {
        _hosts[name] = address ?? Public;
        return new UriBuilder(server.Address) { Host = name }.Uri;
    }

    public int Lookups(string name) => _lookups.Count(host => host == name);

    public async Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct)
    {
        _lookups.Enqueue(host);
        return _hosts.TryGetValue(host, out var address) ? [address] : await Dns.GetHostAddressesAsync(host, ct);
    }

    public static ValueTask<Stream> ConnectAsync(IPEndPoint target, CancellationToken ct)
        => HomeNetwork.ConnectAsync(new IPEndPoint(IPAddress.Loopback, target.Port), ct);
}
