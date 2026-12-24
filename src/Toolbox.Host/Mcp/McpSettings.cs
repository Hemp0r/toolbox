using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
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
        var port = DefaultPort;
        if (config[PortKey] is { } text
            && (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535))
            throw new InvalidOperationException($"Die Einstellung \"{PortKey}\" ist kein Port: \"{text}\"");

        var section = config.GetSection(NetworksKey);
        if (section.Value is { Length: > 0 })
            throw new InvalidOperationException(
                $"Die Einstellung \"{NetworksKey}\" ist eine Liste, zum Beispiel \"{NetworksKey}:0\".");

        return new McpSettings(port, [.. section.GetChildren().Select(entry => Parse(entry.Path, entry.Value))]);
    }

    /// <summary>Öffnet den MCP-Port zusätzlich zu den Ports, die schon eingestellt sind.</summary>
    public void OpenPort(IWebHostBuilder host, IConfiguration config)
    {
        if (!Enabled)
            return;

        var urls = Split(config[WebHostDefaults.ServerUrlsKey]);
        var httpPorts = Split(config[WebHostDefaults.HttpPortsKey]);
        var httpsPorts = Split(config[WebHostDefaults.HttpsPortsKey]);
        if (urls.Any(url => BindingAddress.Parse(url).Port == Port)
            || (urls.Length == 0 && httpPorts.Concat(httpsPorts).Contains($"{Port}")))
            throw new InvalidOperationException(
                $"Die Einstellung \"{PortKey}\" braucht einen eigenen Port, {Port} benutzt schon die normale API.");

        // Sind Adressen eingestellt, übergeht Kestrel die Ports.
        if (urls.Length == 0 && httpPorts.Length + httpsPorts.Length > 0)
        {
            host.UseSetting(WebHostDefaults.HttpPortsKey, string.Join(';', [.. httpPorts, $"{Port}"]));
            return;
        }
        // Ohne jede Angabe gilt sonst die Vorgabe von Kestrel.
        string[] normal = urls.Length > 0 ? urls : ["http://localhost:5000"];
        host.UseSetting(WebHostDefaults.ServerUrlsKey, string.Join(';', [.. normal, $"http://+:{Port}"]));
    }

    private static string[] Split(string? list)
        => list?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];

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
