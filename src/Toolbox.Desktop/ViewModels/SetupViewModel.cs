using Toolbox.Desktop.Platform;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.ViewModels;

/// <summary>Einrichtung und Einstellungen.</summary>
public sealed class SetupViewModel : ViewModel
{
    private readonly Connection _connection;

    /// <param name="error">Warum die gespeicherte Einrichtung nicht genügt, falls es dafür einen Grund gibt.</param>
    public SetupViewModel(Connection connection, PlatformServices platform, string? error = null)
    {
        _connection = connection;
        Address = connection.Settings?.Address.GetLeftPart(UriPartial.Authority) ?? "";
        Send = connection.Settings?.Send ?? Hotkey.DefaultSend;
        Latest = connection.Settings?.Latest ?? Hotkey.DefaultLatest;
        TokenPlaceholder = connection.Toolbox is null ? "tbx_…" : "unverändert";
        TokenHint = "Auf der Webseite unter „Tokens“ erstellen. " + (platform.KeepsSecrets
            ? "Es landet im Schlüsselbund deines Systems."
            : "Hier gibt es keinen Schlüsselbund, deshalb gilt es nur, bis du die App beendest.");
        HotkeysSupported = platform.Hotkeys.Supported;
        AutostartSupported = platform.Autostart.Supported;
        // Beim ersten Einrichten vorgeschlagen, danach so, wie es ist.
        StartAtLogin = connection.Settings is null || platform.Autostart.Enabled;
        Error = error;
    }

    public string Address { get; set => Set(ref field, value); }
    public string Token { get; set => Set(ref field, value); } = "";
    public string TokenPlaceholder { get; }
    public string TokenHint { get; }
    public Hotkey Send { get; set => Set(ref field, value); }
    public Hotkey Latest { get; set => Set(ref field, value); }
    public bool HotkeysSupported { get; }
    public bool AutostartSupported { get; }
    public bool StartAtLogin { get; set => Set(ref field, value); }
    public string? Error { get; private set => Set(ref field, value); }
    public bool IsBusy { get; private set => Set(ref field, value); }

    /// <summary>Erklärt, warum die gedrückte Kombination nicht geht, oder räumt die Erklärung wieder weg.</summary>
    public void CheckHotkey(Hotkey pressed) => Error = pressed.IsUsable
        ? null
        : $"{Shortcuts.Display(pressed)} benutzen schon das System oder andere Apps. Nimm eine andere mit zwei "
            + $"Zusatztasten, zum Beispiel {Shortcuts.Display(Hotkey.DefaultSend)}.";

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
}
