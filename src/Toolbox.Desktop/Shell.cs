using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Toolbox.Desktop.Platform;
using Toolbox.Desktop.Services;
using Toolbox.Desktop.ViewModels;
using Toolbox.Desktop.Views;

namespace Toolbox.Desktop;

/// <summary>Verbindet Fenster, Tastenkürzel und Aufträge. Alles hier läuft auf dem UI-Thread.</summary>
public sealed class Shell : IDisposable
{
    // Ein Klick auf das Symbol nimmt dem offenen Fenster zuerst den Fokus und schließt es damit.
    private static readonly TimeSpan SameClick = TimeSpan.FromMilliseconds(300);

    private readonly Connection _connection;
    private readonly PlatformServices _platform;
    private readonly TimeProvider _time;
    private readonly IBrowser _browser;
    private readonly Shortcuts _shortcuts;
    private readonly Actions _actions;
    private readonly CancellationTokenSource _stopping = new();
    private long? _panelClosed;

    // Was der Nutzer selbst schließen muss, der Reihe nach.
    private readonly List<Notice> _staying = [];

    public Shell(
        Connection connection, IClipboard clipboard, PlatformServices platform, TimeProvider time,
        IBrowser browser)
    {
        (_connection, _platform, _time, _browser) = (connection, platform, time, browser);
        _shortcuts = new Shortcuts(platform.Hotkeys);
        _actions = new Actions(() => connection.Toolbox, clipboard, () => _shortcuts.Latest);
        platform.Hotkeys.Pressed += action => Dispatcher.UIThread.Post(
            () => _ = ExecuteAsync(action == HotkeyAction.Send ? AppCommand.Send : AppCommand.Latest));
    }

    /// <summary>Wo das Symbol sitzt, sobald es eines gibt; null, wenn das System es nicht sagt.</summary>
    public Func<PixelRect?> TrayArea { get; set; } = () => null;

    public PanelWindow? Panel { get; private set; }
    public SetupWindow? Setup { get; private set; }
    public NoticeWindow? Notice { get; private set; }

    /// <summary>Ohne Auftrag erscheint kein Fenster, denn so startet die App auch beim Anmelden am Rechner.</summary>
    /// <param name="listen">Ab hier steht fest, ob die App eingerichtet ist; weitere Aufträge dürfen kommen.</param>
    public async Task StartAsync(AppCommand command, Action listen)
    {
        var error = await _connection.LoadAsync();
        if (_connection.Toolbox is null)
            ShowSetup(error);
        else
            RegisterShortcuts();
        listen();
        if (command != AppCommand.Show)
            await ExecuteAsync(command);
    }

    public async Task ExecuteAsync(AppCommand command)
    {
        if (command == AppCommand.Show)
        {
            ShowPanel();
            return;
        }

        try
        {
            var notice = await (command == AppCommand.Send
                ? _actions.SendAsync(_stopping.Token)
                : _actions.FetchLatestAsync(_stopping.Token));
            ShowNotice(notice);
            if (_connection.Toolbox is null)
                ShowSetup();
            else if (!notice.IsError && Panel?.DataContext is PanelViewModel panel)
                await panel.LoadAsync(latestCopied: true);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
            // Die App wird gerade beendet.
        }
    }

    /// <summary>Der Klick auf das Symbol.</summary>
    public void TogglePanel()
    {
        if (Panel is not null)
            Panel.Close();
        else if (_panelClosed is not { } closed || _time.GetElapsedTime(closed) > SameClick)
            ShowPanel();
    }

    /// <summary>Solange die App nicht eingerichtet ist, erscheint stattdessen die Einrichtung.</summary>
    public void ShowPanel()
    {
        if (_connection.Toolbox is null)
        {
            ShowSetup();
            return;
        }
        if (Panel is not null)
        {
            Panel.Activate();
            return;
        }

        var model = new PanelViewModel(_connection, _actions, _shortcuts, _time, ShowNotice, _stopping.Token);
        Panel = new PanelWindow { DataContext = model, DismissNotice = DismissNotice };
        Panel.WebsiteRequested += () => _ = _browser.OpenAsync(_connection.Settings!.Address);
        Panel.ReconnectRequested += () => ShowSetup(model.Status);
        Panel.SettingsRequested += () => ShowSetup();
        Panel.Closed += (_, _) =>
        {
            Panel = null;
            _panelClosed = _time.GetTimestamp();
        };
        Placement.KeepAtTray(Panel, TrayArea);
        Panel.Show();
        Panel.Activate();
        _ = model.LoadAsync();
    }

    public void ShowSetup(string? error = null)
    {
        if (Setup is not null)
        {
            Setup.Activate();
            return;
        }

        // Sonst löst das Drücken einer schon benutzten Kombination sie aus, statt sie einzutragen.
        _shortcuts.Clear();
        var model = new SetupViewModel(_connection, _platform, _browser, _time, error);
        var window = new SetupWindow(_stopping.Token) { DataContext = model, DismissNotice = DismissNotice };
        var connected = false;
        window.Connected += () =>
        {
            if (_stopping.IsCancellationRequested)
                return;
            connected = true;
            if (Setup == window)
                window.Close();
            else if (Setup is null)
                // Schon geschlossen, aber da lief das Speichern bereits.
                RegisterShortcuts();
            SetAutostart(model.StartAtLogin);
            if (model.SignedIn is { } signedIn)
                ShowSignIn(signedIn);
            else if (model.Token.Length > 0)
                // Vielleicht ein anderes Konto als das im Hinweis.
                DropSignIns();
        };
        window.FailedAfterClosing += message =>
        {
            if (!_stopping.IsCancellationRequested)
                // Bleibt, denn es kann nötig sein, ein übriges Token zu widerrufen.
                ShowSignIn(new Notice(
                    "Nicht verbunden", message, IsError: true, Stays: true, IsSignIn: true,
                    Remains: message.Contains(Connection.RevokeHint) && Settings.ParseAddress(model.Address) is { } address
                        ? OldToken(address)
                        : null));
        };
        window.Closed += (_, _) =>
        {
            Setup = null;
            if (_stopping.IsCancellationRequested || _connection.Toolbox is null)
                return;
            RegisterShortcuts();
            if (connected)
                ShowPanel();
        };
        Setup = window;
        Setup.Show();
        Setup.Activate();
    }

    /// <summary>Ersetzt den vorigen Hinweis. Einer, der bleiben soll, wartet und kommt danach wieder.</summary>
    public void ShowNotice(Notice notice)
    {
        if (notice.Stays)
        {
            _staying.Add(notice);
            if (Notice is not null)
                return;
        }
        OpenNotice(notice);
    }

    /// <summary>Bleibt übrig, wenn eine neuere Anmeldung den Hinweis ersetzt, der von diesem Token sprach.</summary>
    public static Notice OldToken(Uri address) => new(
        "Altes Token widerrufen",
        $"Auf {address.GetLeftPart(UriPartial.Authority)} gilt möglicherweise noch ein altes Token dieses Rechners. Widerrufe "
            + "es dort unter „Tokens“. Lass das stehen, mit dem du dich zuletzt verbunden hast.",
        IsError: false, Stays: true);

    /// <summary>Nur das neueste Ergebnis stimmt, und es kommt vor allem anderen, was noch wartet.</summary>
    private void ShowSignIn(Notice notice)
    {
        DropSignIns();
        _staying.Insert(0, notice);
        // Einer, der von selbst verschwindet, wäre sonst weg, bevor ihn jemand liest.
        if (Notice is null or { DataContext: Notice { Stays: true } })
            OpenNotice(notice);
    }

    private void DropSignIns()
    {
        foreach (var old in _staying.Where(n => n.IsSignIn).ToList())
        {
            _staying.Remove(old);
            if (old.Remains is { } remains && !_staying.Contains(remains))
                _staying.Add(remains);
        }
        if (Notice is { DataContext: Notice { IsSignIn: true } } shown)
            shown.Close();
    }

    /// <returns>false, wenn keiner auf den Nutzer wartet.</returns>
    private bool DismissNotice()
    {
        if (Notice is not { DataContext: Notice { Stays: true } } shown)
            return false;
        shown.Close();
        return true;
    }

    private void OpenNotice(Notice notice)
    {
        var previous = Notice;
        var window = new NoticeWindow { DataContext = notice };
        Notice = window;
        window.ReconnectRequested += () =>
        {
            window.Close();
            ShowSetup(notice.Detail);
        };
        window.Closed += (_, _) =>
        {
            if (Notice != window)
                return;
            Notice = null;
            _staying.Remove(notice);
            // Erst danach: beim Beenden schließen sich alle Fenster, und dann soll keines mehr aufgehen.
            Dispatcher.UIThread.Post(() =>
            {
                if (Notice is null && _staying.Count > 0 && !_stopping.IsCancellationRequested)
                    OpenNotice(_staying[0]);
            });
        };
        previous?.Close();
        Placement.KeepBeside(window, Panel, TrayArea);
        window.Show();
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _platform.Hotkeys.Dispose();
    }

    private void RegisterShortcuts()
    {
        if (_shortcuts.Register(_connection.Settings!) is { } error)
            ShowNotice(new Notice("Tastenkombination nicht verfügbar", error, IsError: true));
    }

    private void SetAutostart(bool enabled)
    {
        try
        {
            if (_platform.Autostart.Supported)
                _platform.Autostart.Enabled = enabled;
        }
        catch (IOException ex)
        {
            ShowNotice(new Notice("Start beim Anmelden nicht geändert", ex.Message, IsError: true));
        }
    }
}
