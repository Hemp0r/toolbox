using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Toolbox.Host.Packages;

/// <summary>Wohin eine Anfrage darf, auch nach jeder Weiterleitung.</summary>
public sealed class NetworkReach
{
    private readonly string? _own;
    private readonly bool _anywhere;

    private NetworkReach(string? own, bool anywhere) => (_own, _anywhere) = (own, anywhere);

    /// <summary>Für Pakete, die ein Admin selbst hochlädt oder die mit dem Image kamen.</summary>
    public static NetworkReach Anywhere { get; } = new(null, true);

    /// <summary>Nicht ins Heimnetz und nicht zum Server selbst.</summary>
    public static NetworkReach Internet { get; } = new(null, false);

    /// <summary>
    /// Dazu genau dieser Host mit diesem Port, denn seine Adresse hat jemand selbst eingetragen. Der Rest des Heimnetzes bleibt
    /// zu: Ein eigener Git-Server spiegelt womöglich fremde Repositories.
    /// </summary>
    public static NetworkReach InternetAnd(Uri own) => new(HostOf(own), false);

    internal bool MayGoHome(Uri url) => _anywhere || _own == HostOf(url);

    internal static string HostOf(Uri url) => $"{url.IdnHost}:{url.Port}".ToLowerInvariant();
}

/// <summary>Was nicht zum Internet gehört: das Heimnetz, der Server selbst und alles, was nur dort gilt.</summary>
public static class HomeNetwork
{
    // Alles, was laut IANA nicht weltweit erreichbar ist.
    private static readonly IPNetwork[] NotGlobal =
    [
        .. new[]
        {
            "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.0.0.0/24",
            "192.0.2.0/24", "192.88.99.0/24", "192.168.0.0/16", "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/3",
            // Darin liegt auch Teredo.
            "2001::/23", "2001:db8::/32",
        }.Select(IPNetwork.Parse),
    ];

    private static readonly IPNetwork Global6 = IPNetwork.Parse("2000::/3");
    private static readonly IPNetwork Nat64 = IPNetwork.Parse("64:ff9b::/96");
    private static readonly IPNetwork SixToFour = IPNetwork.Parse("2002::/16");

    /// <remarks>
    /// Geräte zu Hause haben oft auch eine IPv6-Adresse, die im Internet gilt. Die erkennt der Kern nur, wenn er im selben Netz
    /// steht.
    /// </remarks>
    public static bool Contains(IPAddress address)
    {
        if (Unpack(address) is { } inner)
            return Contains(inner);
        return address.AddressFamily == AddressFamily.InterNetworkV6 && !Global6.Contains(address)
            || NotGlobal.Any(network => network.Contains(address))
            || IsNeighbor(address);
    }

    /// <summary>Verbindungen, die nie ins Heimnetz führen.</summary>
    /// <param name="resolve">Wie <see cref="Dns.GetHostAddressesAsync(string, CancellationToken)"/>.</param>
    /// <param name="connect">Verbindet mit genau dieser IP.</param>
    public static Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>> StayOut(
        Func<string, CancellationToken, Task<IPAddress[]>> resolve, Func<IPEndPoint, CancellationToken, ValueTask<Stream>> connect)
        => async (context, ct) =>
        {
            var target = context.DnsEndPoint;
            var found = await resolve(target.Host, ct);
            var allowed = found.Where(address => !Contains(address)).ToList();
            if (allowed.Count == 0)
                throw found.Length > 0 ? new HomeNetworkException() : new SocketException((int)SocketError.HostNotFound);
            for (var i = 0; ; i++)
                try
                {
                    return await connect(new IPEndPoint(allowed[i], target.Port), ct);
                }
                catch (SocketException) when (i < allowed.Count - 1)
                {
                    // Vielleicht hat der Server kein IPv6.
                }
        };

    public static async ValueTask<Stream> ConnectAsync(IPEndPoint target, CancellationToken ct)
    {
        var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(target, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <returns>Die IPv4-Adresse, die in dieser steckt; null, wenn es keine ist.</returns>
    private static IPAddress? Unpack(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return null;
        if (address.IsIPv4MappedToIPv6)
            return address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        return Nat64.Contains(address) ? new IPAddress(bytes.AsSpan(12, 4))
            : SixToFour.Contains(address) ? new IPAddress(bytes.AsSpan(2, 4)) : null;
    }

    /// <summary>Ob der Server selbst in diesem Netz steht.</summary>
    private static bool IsNeighbor(IPAddress address)
        => NetworkInterface.GetAllNetworkInterfaces()
            .SelectMany(network => network.GetIPProperties().UnicastAddresses)
            .Any(own => own.Address.AddressFamily == address.AddressFamily && own.PrefixLength > 0
                && HasPrefix(own.Address.GetAddressBytes(), address.GetAddressBytes(), own.PrefixLength));

    private static bool HasPrefix(byte[] own, byte[] other, int length)
    {
        var whole = length / 8;
        return own.AsSpan(0, whole).SequenceEqual(other.AsSpan(0, whole))
            && (length % 8 is not (> 0 and var rest) || (own[whole] ^ other[whole]) >> (8 - rest) == 0);
    }
}

/// <summary>Der Name führt ins Heimnetz, und dorthin darf diese Verbindung nicht.</summary>
internal sealed class HomeNetworkException() : IOException("The address is in the home network.");
