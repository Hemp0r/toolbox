using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace Toolbox.Host;

/// <summary>Ein Port neben dem der normalen API, für einen eigenen Zweck.</summary>
public static class ExtraPort
{
    /// <summary>Liest den Port aus dieser Einstellung.</summary>
    public static int Read(IConfiguration config, string key, int defaultPort)
    {
        if (config[key] is not { } text)
            return defaultPort;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535
            ? port
            : throw new InvalidOperationException($"Die Einstellung \"{key}\" ist kein Port: \"{text}\"");
    }

    /// <summary>
    /// Öffnet den Port zusätzlich zu denen, die schon eingestellt sind. Dazu gehören auch die, die vorher auf
    /// diesem Weg dazukamen.
    /// </summary>
    public static void Open(IWebHostBuilder host, IConfiguration config, string key, int port)
    {
        var urls = Split(config[WebHostDefaults.ServerUrlsKey]);
        var httpPorts = Split(config[WebHostDefaults.HttpPortsKey]);
        var httpsPorts = Split(config[WebHostDefaults.HttpsPortsKey]);
        if (urls.Any(url => BindingAddress.Parse(url).Port == port)
            || (urls.Length == 0 && httpPorts.Concat(httpsPorts).Contains($"{port}")))
            throw new InvalidOperationException(
                $"Die Einstellung \"{key}\" braucht einen eigenen Port, {port} ist schon vergeben.");

        // Sind Adressen eingestellt, übergeht Kestrel die Ports.
        if (urls.Length == 0 && httpPorts.Length + httpsPorts.Length > 0)
        {
            host.UseSetting(WebHostDefaults.HttpPortsKey, string.Join(';', [.. httpPorts, $"{port}"]));
            return;
        }
        // Ohne jede Angabe gilt sonst die Vorgabe von Kestrel.
        string[] normal = urls.Length > 0 ? urls : ["http://localhost:5000"];
        host.UseSetting(WebHostDefaults.ServerUrlsKey, string.Join(';', [.. normal, $"http://+:{port}"]));
    }

    private static string[] Split(string? list)
        => list?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
}
