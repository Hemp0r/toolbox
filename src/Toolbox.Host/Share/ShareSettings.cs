namespace Toolbox.Host.Share;

/// <summary>Öffentliche Adresse und der Port dafür. Ohne Adresse ist nichts öffentlich.</summary>
public sealed class ShareSettings
{
    private const string UrlKey = "Share:Url";
    private const string PortKey = "Share:Port";
    private const int DefaultPort = 8082;

    private ShareSettings(string? address, int port)
    {
        Address = address;
        Port = port;
    }

    /// <summary>Etwa "https://link.example.com", ohne "/" am Ende.</summary>
    public string? Address { get; }

    public int Port { get; }

    public static ShareSettings Read(IConfiguration config)
        => new(
            config[UrlKey] is { Length: > 0 } url ? ParseAddress(url) : null,
            ExtraPort.Read(config, PortKey, DefaultPort));

    public void OpenPort(IWebHostBuilder host, IConfiguration config)
    {
        if (Address is not null)
            ExtraPort.Open(host, config, PortKey, Port);
    }

    private static string ParseAddress(string text)
        // Die Zeichen eigens, weil Uri ein leeres "?", "#" oder "@" übergeht.
        => Uri.TryCreate(text, UriKind.Absolute, out var url)
            && url.Scheme == Uri.UriSchemeHttps
            && url.AbsolutePath == "/"
            && text.IndexOfAny(['?', '#', '@', '\\']) < 0
                ? url.GetLeftPart(UriPartial.Authority)
                : throw new InvalidOperationException(
                    $"Die Einstellung \"{UrlKey}\" muss eine Adresse mit https und ohne Pfad sein, "
                    + $"zum Beispiel https://link.example.com: \"{text}\"");
}
