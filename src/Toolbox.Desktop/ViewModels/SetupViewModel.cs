using Avalonia.Input;
using Toolbox.Desktop.Platform;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.ViewModels;

/// <summary>Einrichtung und Einstellungen.</summary>
public sealed class SetupViewModel : ViewModel
{
    // Geht auf jedem System.
    private static readonly Hotkey Example = new(KeyModifiers.Control | KeyModifiers.Shift, Key.X);

    private readonly Connection _connection;
    private readonly IBrowser _browser;
    private readonly TimeProvider _time;
    private readonly bool _isConnected;
    private CancellationTokenSource? _waiting;

    /// <param name="error">Warum die gespeicherte Einrichtung nicht genügt, falls es dafür einen Grund gibt.</param>
    public SetupViewModel(
        Connection connection, PlatformServices platform, IBrowser browser, TimeProvider time, string? error = null)
    {
        (_connection, _browser, _time) = (connection, browser, time);
        _isConnected = connection.Toolbox is not null && error is null;
        Address = connection.Settings?.Address.GetLeftPart(UriPartial.Authority) ?? "";
        Send = connection.Settings?.Send ?? Hotkey.DefaultSend;
        Latest = connection.Settings?.Latest ?? Hotkey.DefaultLatest;
        TokenPlaceholder = connection.Toolbox is null ? "tbx_…" : T($"unchanged");
        ConnectText = connection.Toolbox is null ? T($"Connect with token") : T($"Save");
        HotkeysSupported = platform.Hotkeys.Supported;
        AutostartSupported = platform.Autostart.Supported;
        // Beim ersten Einrichten vorgeschlagen, danach so, wie es ist.
        StartAtLogin = connection.Settings is null || platform.Autostart.Enabled;
        Error = error;
        TokenFirst = _isConnected;
        Account = _isConnected && connection.Settings?.Account is { } account ? T($"Connected as {account}") : null;
    }

    /// <summary>Mit wessen Konto die App verbunden ist; null, wenn sie es nicht ist.</summary>
    public string? Account { get; }

    public string Address { get; set => Set(ref field, value); }

    public string Token
    {
        get;
        set
        {
            Set(ref field, value);
            TokenFirst = _isConnected || value.Length > 0;
        }
    } = "";

    /// <summary>
    /// Was Enter tut und hervorgehoben ist: mit dem Token verbinden oder im Browser anmelden. Wer schon
    /// verbunden ist, will meist nur eine Einstellung ändern.
    /// </summary>
    public bool TokenFirst { get; private set => Set(ref field, value); }

    /// <summary>Die Beschriftung zu <see cref="ConnectAsync"/>.</summary>
    public string ConnectText { get; }

    public string TokenPlaceholder { get; }
    public string TokenHint { get; } =
        T($"Only needed if you do not sign in with the browser. It is stored in the keychain of your system.");
    public Hotkey Send { get; set => Set(ref field, value); }
    public Hotkey Latest { get; set => Set(ref field, value); }
    public bool HotkeysSupported { get; }
    public bool AutostartSupported { get; }
    public bool StartAtLogin { get; set => Set(ref field, value); }
    public string? Error { get; private set => Set(ref field, value); }
    public bool IsBusy { get; private set => Set(ref field, value); }

    /// <summary>Die App prüft den Schlüsselbund oder wartet auf die Bestätigung im Browser. Das lässt sich abbrechen.</summary>
    public bool IsWaiting { get; private set => Set(ref field, value); }

    /// <summary>Worauf sie dabei wartet.</summary>
    public string? WaitingText { get; private set => Set(ref field, value); }

    /// <summary>Erklärt, warum die gedrückte Kombination nicht geht, oder räumt die Erklärung wieder weg.</summary>
    public void CheckHotkey(Hotkey pressed) => Error = pressed.IsUsable
        ? null
        : T($"{Shortcuts.Display(pressed)} types a character or already belongs to the system or other apps. Choose another one with two modifier keys, for example {Shortcuts.Display(Example)}.");

    /// <returns>true, wenn die Toolbox Adresse und Token angenommen hat und beides gespeichert ist.</returns>
    public async Task<bool> ConnectAsync(CancellationToken ct)
    {
        if (IsBusy)
            return false;
        IsBusy = true;
        try
        {
            Error = await _connection.ConnectAsync(Address, Token, Send, Latest, ct);
            return Error is null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Was nach der Anmeldung im Browser zu wissen ist; null, solange sie nicht geklappt hat.</summary>
    public Notice? SignedIn { get; private set; }

    /// <returns>true, wenn die App danach verbunden und alles gespeichert ist.</returns>
    public async Task<bool> SignInAsync(CancellationToken ct)
    {
        if (IsBusy)
            return false;
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _waiting = waiting;
        var previous = _isConnected ? _connection.Settings?.Address : null;
        Error = null;
        WaitingText = T($"Checking the keychain …");
        IsBusy = IsWaiting = true;
        try
        {
            Error = await _connection.SignInAsync(
                Address, Send, Latest, _browser, _time, () => WaitingText = T($"Confirm in the browser …"), () => IsWaiting = false, waiting.Token);
            if (Error is null)
                SignedIn = DescribeSignIn(_connection.Settings!, previous);
            return Error is null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            _waiting = null;
            IsBusy = IsWaiting = false;
        }
    }

    public void CancelSignIn() => _waiting?.Cancel();

    /// <param name="previous">Die Adresse, zu der das ersetzte Token gehört; null, wenn es keines gab.</param>
    private static Notice DescribeSignIn(Settings settings, Uri? previous)
    {
        var detail = T($"If this is not your account, sign in again under “Settings”.");
        // Ob es noch gilt, weiß die App nicht, und widerrufen kann sie es nicht.
        if (previous == settings.Address)
            detail += " " + T($"The previous token may still be valid. You can revoke it on the website under “Tokens”.");
        else if (previous is not null)
            detail += " " + T($"The previous token may still be valid on {previous.GetLeftPart(UriPartial.Authority)}. You can revoke it there under “Tokens”.");
        return new Notice(T($"Connected as {settings.Account}"), detail, IsError: false, Stays: true, IsSignIn: true,
            Remains: previous is null ? null : Shell.OldToken(previous));
    }
}
