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
    public static string RevokeHint => T($"On the website, revoke");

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
        DefaultRequestHeaders =
        {
            Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token),
            // Damit Meldungen der Toolbox zu denen der App passen.
            AcceptLanguage = { new StringWithQualityHeaderValue(CultureInfo.CurrentUICulture.Name) },
        },
    };

    /// <summary>Der Name, wie ihn die Toolbox annimmt: ohne unsichtbare Zeichen und nicht zu lang.</summary>
    public static string ComputerName(string name)
    {
        var clean = new StringBuilder();
        foreach (var rune in name.EnumerateRunes())
            if (Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format)
                && clean.Length + rune.Utf16SequenceLength <= MaxComputerName)
                clean.Append(rune.ToString());
        return clean.ToString().Trim() is { Length: > 0 } text ? text : T($"Unknown computer");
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
                return T($"The token is needed again for a different address.");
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
                return T($"The browser could not be opened. Enter a token by hand instead.");
            var code = await answer.CodeAsync(waiting.Token);
            confirmed();
            var error = await RedeemAsync(settings, code, answer.Verifier, name);
            await answer.ShowAsync(error, Settings?.Account);
            return error;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return T($"There was no confirmation in the browser for five minutes. Try again.");
        }
        catch (SocketException)
        {
            return T($"The answer of the browser cannot be received here. Enter a token by hand instead.");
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
        return error is null ? null : T($"{error} {RevokeHint} the newest entry “Desktop-App ({name})” under “Tokens” if it is there.");
    }

    /// <returns>Die Meldung zum Anzeigen; null, wenn die Angaben in Ordnung sind.</returns>
    private static string? Check(string address, Hotkey send, Hotkey latest, out Settings settings)
    {
        settings = null!;
        if (Settings.ParseAddress(address) is not { } uri)
            return T($"The address must start with https://.");
        if (!send.IsUsable || !latest.IsUsable)
            return T($"This shortcut is already taken everywhere.");
        if (send == latest)
            return T($"Both shortcuts are the same.");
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
                return T($"Toolbox does not say which account the token belongs to.");
            settings = settings with { Account = account };
            await Task.Run(() => Save(settings, token), ct);
            Use(settings, token);
            return null;
        }
        catch (ToolboxException ex)
        {
            return ex.Error == ToolboxError.NotSignedIn
                ? T($"The token is wrong or has expired. Create a new one on the website.")
                : Explanation.Of(ex);
        }
        catch (SecretStoreException ex)
        {
            return ex.Message;
        }
        catch (IOException)
        {
            return T($"The settings could not be saved.");
        }
    }

    private static string? TokenError(string token)
        => token.Length == 0 ? T($"The token is missing.")
            : !token.StartsWith("tbx_", StringComparison.Ordinal) ? T($"A token starts with “tbx_”.")
            : !token.All(c => c is > ' ' and <= '~') ? T($"The token contains invalid characters.")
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
