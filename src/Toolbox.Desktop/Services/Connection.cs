using System.Net.Http.Headers;
using Toolbox.Client;

namespace Toolbox.Desktop.Services;

/// <summary>Die eingerichtete Toolbox: Einstellungen, Token und der passende Client.</summary>
public sealed class Connection(SettingsStore store, ISecretStore secrets, Func<Uri, HttpMessageHandler> handler)
{
    private string? _token;

    public Settings? Settings { get; private set; }

    /// <summary>null, solange Adresse oder Token fehlen.</summary>
    public ToolboxClient? Toolbox { get; private set; }

    /// <summary>
    /// Das Token geht nur an die Toolbox: keine Weiterleitungen, und ohne Verschlüsselung (nur bei localhost
    /// erlaubt) auch kein Proxy, denn der läse es mit.
    /// </summary>
    public static HttpMessageHandler CreateHandler(Uri address) => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = address.Scheme == Uri.UriSchemeHttps,
        // Die App läuft wochenlang; so merkt sie, wenn die Adresse umzieht.
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    public static HttpClient CreateHttpClient(HttpMessageHandler handler, Uri address, string token) => new(handler)
    {
        BaseAddress = address,
        Timeout = TimeSpan.FromSeconds(10),
        DefaultRequestHeaders = { Authorization = new AuthenticationHeaderValue("Bearer", token) },
    };

    /// <returns>Die Meldung zum Anzeigen; null, wenn nichts schiefging.</returns>
    public async Task<string?> LoadAsync()
    {
        Settings = store.Load();
        if (Settings is null)
            return null;
        try
        {
            // Der Schlüsselbund kann nachfragen und dabei lange warten.
            if (TokenFor(Settings.Address, await Task.Run(secrets.Read)) is { } token)
                Use(Settings, token);
            return null;
        }
        catch (SecretStoreException ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Prüft Adresse und Token an der Toolbox und speichert sie nur, wenn sie stimmen.</summary>
    /// <param name="token">Leer lässt das gespeicherte, aber nur für dieselbe Adresse.</param>
    /// <returns>Die Meldung zum Anzeigen; null, wenn es geklappt hat.</returns>
    public async Task<string?> ConnectAsync(
        string address, string token, Hotkey send, Hotkey latest, CancellationToken ct)
    {
        if (Settings.ParseAddress(address) is not { } uri)
            return "Die Adresse muss mit https:// beginnen.";
        if (!send.IsUsable || !latest.IsUsable)
            return "Diese Tastenkombination ist schon überall vergeben.";
        if (send == latest)
            return "Beide Tastenkombinationen sind gleich.";

        token = token.Trim();
        if (token.Length == 0 && _token is not null)
        {
            if (uri != Settings?.Address)
                return "Für eine andere Adresse ist das Token noch einmal nötig.";
            token = _token;
        }
        // Vor dem Senden: wer hier versehentlich ein Passwort einfügt, soll es nicht verschicken.
        if (TokenError(token) is { } error)
            return error;

        try
        {
            using var http = CreateHttpClient(handler(uri), uri, token);
            await new ToolboxClient(http).ListSnippetsAsync(1, 1, ct);

            var settings = new Settings(uri, send, latest);
            await Task.Run(() => Save(settings, token), ct);
            Use(settings, token);
            return null;
        }
        catch (ToolboxException ex)
        {
            return ex.Error == ToolboxError.NotSignedIn
                ? "Das Token ist falsch oder abgelaufen. Erstelle auf der Webseite ein neues."
                : Explanation.Of(ex);
        }
        catch (SecretStoreException ex)
        {
            return ex.Message;
        }
        catch (IOException)
        {
            return "Die Einstellungen ließen sich nicht speichern.";
        }
    }

    private static string? TokenError(string token)
        => token.Length == 0 ? "Das Token fehlt."
            : !token.StartsWith("tbx_", StringComparison.Ordinal) ? "Ein Token beginnt mit „tbx_“."
            : !token.All(c => c is > ' ' and <= '~') ? "Das Token enthält ungültige Zeichen."
            : null;

    // Adresse und Token stehen zusammen in einem Eintrag: so passt das Token auch nach einem Absturz mitten im
    // Speichern nie zu einer anderen Adresse. Leerzeichen kommen in beiden nicht vor.
    private static string Secret(Uri address, string token) => $"{address.AbsoluteUri} {token}";

    /// <returns>null, wenn das gespeicherte Token zu einer anderen Adresse gehört oder keines ist.</returns>
    private static string? TokenFor(Uri address, string? secret)
        => secret?.Split(' ') is [var saved, var token] && saved == address.AbsoluteUri && TokenError(token) is null
            ? token
            : null;

    private void Save(Settings settings, string token)
    {
        var previous = secrets.Read();
        secrets.Write(Secret(settings.Address, token));
        try
        {
            store.Save(settings);
        }
        catch (IOException)
        {
            // In der Datei steht noch die alte Adresse, und die soll weiter funktionieren.
            if (previous is null)
                secrets.Delete();
            else
                secrets.Write(previous);
            throw;
        }
    }

    private void Use(Settings settings, string token)
    {
        _token = token;
        Settings = settings;
        Toolbox = new ToolboxClient(CreateHttpClient(handler(settings.Address), settings.Address, token));
    }
}
