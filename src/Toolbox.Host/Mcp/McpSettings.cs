using System.Net;
using IPNetwork = System.Net.IPNetwork;

namespace Toolbox.Host.Mcp;

/// <summary>Port und erlaubte Adressen für KI-Agenten. Ohne erlaubte Adresse ist MCP aus.</summary>
public sealed class McpSettings
{
    private const string NetworksKey = "Mcp:AllowedNetworks";
    private const string PortKey = "Mcp:Port";
    private const int DefaultPort = 8081;

    private readonly IReadOnlyList<IPNetwork> _networks;

    private McpSettings(int port, IReadOnlyList<IPNetwork> networks)
    {
        Port = port;
        _networks = networks;
    }

    public int Port { get; }

    public bool Enabled => _networks.Count > 0;

    /// <param name="address">Die Adresse der Verbindung; fehlt sie, ist sie nicht erlaubt.</param>
    public bool Allows(IPAddress? address) => address is not null && _networks.Any(n => n.Contains(address));

    public static McpSettings Read(IConfiguration config)
    {
        var port = ExtraPort.Read(config, PortKey, DefaultPort);
        var section = config.GetSection(NetworksKey);
        if (section.Value is { Length: > 0 })
            throw new InvalidOperationException(
                $"Die Einstellung \"{NetworksKey}\" ist eine Liste, zum Beispiel \"{NetworksKey}:0\".");

        return new McpSettings(port, [.. section.GetChildren().Select(entry => Parse(entry.Path, entry.Value))]);
    }

    public void OpenPort(IWebHostBuilder host, IConfiguration config)
    {
        if (Enabled)
            ExtraPort.Open(host, config, PortKey, Port);
    }

    private static IPNetwork Parse(string key, string? entry)
    {
        var network = IPAddress.TryParse(entry, out var address)
            ? new IPNetwork(address, address.GetAddressBytes().Length * 8)
            : IPNetwork.TryParse(entry, out var parsed)
                ? parsed
                : throw new InvalidOperationException(
                    $"Die Einstellung \"{key}\" ist keine Adresse und kein Netz wie 192.168.1.0/24: \"{entry}\"");
        if (network.PrefixLength == 0)
            throw new InvalidOperationException($"Die Einstellung \"{key}\" würde jede Adresse erlauben: \"{entry}\"");
        if (network.BaseAddress.IsIPv4MappedToIPv6)
            throw new InvalidOperationException($"Die Einstellung \"{key}\" bitte als IPv4 angeben: \"{entry}\"");
        return network;
    }
}
