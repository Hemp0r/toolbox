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
        TokenPlaceholder = connection.Toolbox is null ? "tbx_…" : "unverändert";
        ConnectText = connection.Toolbox is null ? "Mit Token verbinden" : "Speichern";
        HotkeysSupported = platform.Hotkeys.Supported;
        AutostartSupported = platform.Autostart.Supported;
        // Beim ersten Einrichten vorgeschlagen, danach so, wie es ist.
        StartAtLogin = connection.Settings is null || platform.Autostart.Enabled;
        Error = error;
        TokenFirst = _isConnected;
    }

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
        "Nur nötig, wenn du dich nicht im Browser anmeldest. Es landet im Schlüsselbund deines Systems.";
    public Hotkey Send { get; set => Set(ref field, value); }
    public Hotkey Latest { get; set => Set(ref field, value); }
    public bool HotkeysSupported { get; }
    public bool AutostartSupported { get; }
    public bool StartAtLogin { get; set => Set(ref field, value); }
    public string? Error { get; private set => Set(ref field, value); }
    public bool IsBusy { get; private set => Set(ref field, value); }

    /// <summary>Die App wartet auf die Bestätigung im Browser.</summary>
    public bool IsWaiting { get; private set => Set(ref field, value); }

    /// <summary>Erklärt, warum die gedrückte Kombination nicht geht, oder räumt die Erklärung wieder weg.</summary>
    public void CheckHotkey(Hotkey pressed) => Error = pressed.IsUsable
        ? null
        : $"{Shortcuts.Display(pressed)} tippt ein Zeichen oder gehört schon dem System oder anderen Apps. Nimm eine "
            + $"andere mit zwei Zusatztasten, zum Beispiel {Shortcuts.Display(Example)}.";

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

    /// <summary>Die Anmeldung im Browser hat ein Token ersetzt, das vermutlich noch gilt.</summary>
    public bool ReplacedToken { get; private set; }

    /// <returns>true, wenn die App danach verbunden und alles gespeichert ist.</returns>
    public async Task<bool> SignInAsync(CancellationToken ct)
    {
        if (IsBusy)
            return false;
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _waiting = waiting;
        Error = null;
        IsBusy = IsWaiting = true;
        try
        {
            Error = await _connection.SignInAsync(
                Address, Send, Latest, _browser, _time, () => IsWaiting = false, waiting.Token);
            ReplacedToken = _isConnected && Error is null;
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
}
