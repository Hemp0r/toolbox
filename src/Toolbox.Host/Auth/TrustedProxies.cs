using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using IPNetwork = System.Net.IPNetwork;

namespace Toolbox.Host.Auth;

/// <summary>Übernimmt Absenderadresse und Schema aus den Headern, aber nur von eingetragenen Proxys.</summary>
public static class TrustedProxies
{
    private const string Key = "Proxy:KnownNetworks";

    public static void UseTrustedProxyHeaders(this IApplicationBuilder app, IConfiguration config)
    {
        var networks = Networks(config);
        // Ohne eingetragenes Netz prüft die Middleware den Absender gar nicht und glaubt jedem.
        if (networks.Count == 0)
            return;

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            // Beliebig viele Proxys, solange jeder in einem eingetragenen Netz steht.
            ForwardLimit = null,
        };
        // Die Vorgabe vertraut Loopback.
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var network in networks)
            options.KnownIPNetworks.Add(network);
        app.UseForwardedHeaders(options);
    }

    private static List<IPNetwork> Networks(IConfiguration config)
    {
        var section = config.GetSection(Key);
        if (section.Value is { Length: > 0 })
            throw new InvalidOperationException(
                $"Die Einstellung \"{Key}\" ist eine Liste, zum Beispiel \"{Key}:0\".");

        return section.GetChildren()
            .Select(entry => IPNetwork.TryParse(entry.Value, out var network)
                ? network
                : throw new InvalidOperationException(
                    $"Die Einstellung \"{entry.Path}\" ({Key}) ist kein Netz in CIDR-Schreibweise "
                    + $"wie 172.18.0.0/16: \"{entry.Value}\""))
            .ToList();
    }
}
