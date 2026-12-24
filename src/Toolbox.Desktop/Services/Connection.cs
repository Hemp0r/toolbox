using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Toolbox.Client;

namespace Toolbox.Desktop.Services;

/// <summary>Die eingerichtete Toolbox: Einstellungen, Token und der passende Client.</summary>
public sealed class Connection(SettingsStore store, ISecretStore secrets, Func<Uri, HttpMessageHandler> handler)
{
    /// <summary>Damit beginnt der Satz, wenn eine Meldung von einem übrigen Token handelt.</summary>
    public const string RevokeHint = "Widerrufe auf der Webseite";

    private const int MaxComputerName = 80;

    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromMinutes(5);

    private string? _token;

    /// <summary>Was im Schlüsselbund steht; null, wenn nichts, oder wenn die App es nicht weiß.</summary>
    private string? _secret;

    private Task? _check;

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

    /// <param name="token">null für das Abholen eines Tokens: das geht ohne Anmeldung.</param>
    public static HttpClient CreateHttpClient(HttpMessageHandler handler, Uri address, string? token) => new(handler)
    {
        BaseAddress = address,
        Timeout = TimeSpan.FromSeconds(10),
        DefaultRequestHeaders = { Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token) },
    };

    /// <summary>Der Name, wie ihn die Toolbox annimmt: ohne unsichtbare Zeichen und nicht zu lang.</summary>
    public static string ComputerName(string name)
    {
        var clean = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
            if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format)
                && clean.Length + rune.Utf16SequenceLength <= MaxComputerName)
                clean.Append(rune.ToString());
        return clean.ToString().Trim() is { Length: > 0 } text ? text : "Unbekannter Rechner";
    }

    /// <returns>Die Meldung zum Anzeigen; null, wenn nichts schiefging.</returns>
    public async Task<string?> LoadAsync()
    {
        Settings = store.Load();
        if (Settings is null)
            return null;
        try
        {
            // Der Schlüsselbund kann nachfragen und dabei lange warten.
            _secret = await Task.Run(secrets.Read);
            if (TokenFor(Settings.Address, _secret) is { } token)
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
        if (Check(address, send, latest, out var settings) is { } problem)
            return problem;

        token = token.Trim();
        if (token.Length == 0 && _token is not null)
        {
            if (settings.Address != Settings?.Address)
                return "Für eine andere Adresse ist das Token noch einmal nötig.";
            token = _token;
        }
        return await UseIfAcceptedAsync(settings, token, ct);
    }

    /// <summary>
    /// Holt das Token über den Browser: dort bestätigt man das Verbinden, und die App bekommt dafür einen
    /// Einmalcode, den nur sie eintauschen kann.
    /// </summary>
    /// <param name="opening">Der Schlüsselbund ist geprüft, jetzt kommt der Browser.</param>
    /// <param name="confirmed">Der Code ist da. Ab jetzt bricht <paramref name="ct"/> nichts mehr ab.</param>
    /// <returns>Die Meldung zum Anzeigen; null, wenn es geklappt hat.</returns>
    public async Task<string?> SignInAsync(
        string address, Hotkey send, Hotkey latest, IBrowser browser, TimeProvider time, Action opening, Action confirmed,
        CancellationToken ct)
    {
        // Vor dem Browser: danach gäbe es schon ein Token, das niemand benutzt.
        if (Check(address, send, latest, out var settings) is { } problem)
            return problem;
        try
        {
            // Der Schlüsselbund kann nachfragen und dabei lange warten. Wer abbricht und es noch einmal versucht,
            // soll nicht noch eine zweite Frage bekommen.
            if (_check is null or { IsCompleted: true })
                _check = Task.Run(secrets.Check, CancellationToken.None);
            await _check.WaitAsync(ct);
        }
        catch (SecretStoreException ex)
        {
            return ex.Message;
        }

        opening();
        var name = ComputerName(Environment.MachineName);
        using var timeout = new CancellationTokenSource(ConfirmTimeout, time);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            using var answer = new BrowserAnswer();
            if (!await browser.OpenAsync(answer.ConfirmAddress(settings.Address, name)))
                return "Der Browser ließ sich nicht öffnen. Trage stattdessen ein Token von Hand ein.";
            var code = await answer.CodeAsync(waiting.Token);
            confirmed();
            var error = await RedeemAsync(settings, code, answer.Verifier, name);
            await answer.ShowAsync(error, Settings?.Account);
            return error;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return "Im Browser kam fünf Minuten lang keine Bestätigung. Versuche es noch einmal.";
        }
        catch (SocketException)
        {
            return "Die Antwort des Browsers lässt sich hier nicht empfangen. Trage stattdessen ein Token von Hand ein.";
        }
    }

    // Ohne Abbruch: sonst bliebe ein Token gültig, von dem niemand weiß.
    private async Task<string?> RedeemAsync(Settings settings, string code, string verifier, string name)
    {
        string? error;
        try
        {
            using var http = CreateHttpClient(handler(settings.Address), settings.Address, token: null);
            var created = await new ToolboxClient(http).RedeemConnectCodeAsync(code, verifier, CancellationToken.None);
            error = await UseIfAcceptedAsync(settings, created.Token, CancellationToken.None);
        }
        catch (ToolboxException ex) when (ex.Error is ToolboxError.Rejected or ToolboxError.TooManyRequests)
        {
            // Dann ist sicher keines entstanden.
            return ex.Message;
        }
        catch (ToolboxException ex)
        {
            error = ex.Error == ToolboxError.Unreachable ? Explanation.Of(ex) : ex.Message;
        }
        // Selbst widerrufen kann die App nicht, das geht nur mit Browser-Sitzung.
        return error is null ? null : $"{error} {RevokeHint} unter „Tokens“ den neuesten Eintrag "
            + $"„Desktop-App ({name})“, falls er dort steht.";
    }

    /// <returns>Die Meldung zum Anzeigen; null, wenn die Angaben in Ordnung sind.</returns>
    private static string? Check(string address, Hotkey send, Hotkey latest, out Settings settings)
    {
        settings = null!;
        if (Settings.ParseAddress(address) is not { } uri)
            return "Die Adresse muss mit https:// beginnen.";
        if (!send.IsUsable || !latest.IsUsable)
            return "Diese Tastenkombination ist schon überall vergeben.";
        if (send == latest)
            return "Beide Tastenkombinationen sind gleich.";
        settings = new Settings(uri, send, latest);
        return null;
    }

    private async Task<string?> UseIfAcceptedAsync(Settings settings, string token, CancellationToken ct)
    {
        // Vor dem Senden: wer hier versehentlich ein Passwort einfügt, soll es nicht verschicken.
        if (TokenError(token) is { } error)
            return error;

        try
        {
            using var http = CreateHttpClient(handler(settings.Address), settings.Address, token);
            var toolbox = new ToolboxClient(http);
            await toolbox.ListSnippetsAsync(1, 1, ct);
            // Auf dem Weg über den Browser kann auch jemand anders mit seinem Konto bestätigt haben.
            var account = (await toolbox.GetMeAsync(ct)).Name;
            if (string.IsNullOrWhiteSpace(account))
                return "Die Toolbox sagt nicht, zu welchem Konto das Token gehört.";
            settings = settings with { Account = account };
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
        var secret = Secret(settings.Address, token);
        // Ohne vorher zu lesen: das kann eine Nachfrage auslösen, und einen gesperrten Eintrag soll ja gerade ein
        // neuer ersetzen.
        var changed = secret != _secret;
        if (changed)
            secrets.Write(secret);
        try
        {
            if (changed && secrets.Read() != secret)
                throw new SecretStoreException(SecretStoreCheck.NotKept);
            store.Save(settings);
        }
        catch (Exception ex) when (changed && ex is IOException or SecretStoreException)
        {
            Restore();
            throw;
        }
        _secret = secret;
    }

    // In der Datei steht noch die alte Adresse, und die soll weiter funktionieren.
    private void Restore()
    {
        try
        {
            if (_secret is null)
                secrets.Delete();
            else
                secrets.Write(_secret);
        }
        catch (SecretStoreException)
        {
            // Was vorher schiefging, ist wichtiger.
            _secret = null;
        }
    }

    private void Use(Settings settings, string token)
    {
        _token = token;
        Settings = settings;
        Toolbox = new ToolboxClient(CreateHttpClient(handler(settings.Address), settings.Address, token));
    }
}
