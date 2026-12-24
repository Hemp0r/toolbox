using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Toolbox.Desktop.Platform;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop;

public sealed class App : Application
{
    /// <summary>Womit das Programm gestartet wurde; null in Tests, dann entstehen nur die Stile.</summary>
    public AppStart? Start { get; init; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (Start is { } start && ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            _ = RunAsync(start, desktop);
        base.OnFrameworkInitializationCompleted();
    }

    private async Task RunAsync(AppStart start, IClassicDesktopStyleApplicationLifetime desktop)
    {
        // Bleibt unsichtbar; die Zwischenablage und der Browser sind nur über ein Fenster zu erreichen.
        var owner = new Window();
        var platform = PlatformServices.Create();
        var shell = new Shell(
            new Connection(new SettingsStore(start.Directory), platform.Secrets, Connection.CreateHandler()),
            new AvaloniaClipboard(owner), platform, TimeProvider.System, address => owner.Launcher.LaunchUriAsync(address));
        var stopping = new CancellationTokenSource();
        desktop.Exit += (_, _) =>
        {
            stopping.Cancel();
            shell.Dispose();
        };

        TrayIcon.SetIcons(this, [CreateTrayIcon(shell, desktop)]);
        // Am Mac startet ein zweites Öffnen kein zweites Programm, sondern meldet sich hier.
        if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
            activatable.Activated += (_, e) =>
            {
                if (e.Kind == ActivationKind.Reopen)
                    shell.ShowPanel();
            };

        await shell.StartAsync(start.Command);
        // Erst jetzt: vorher ist unklar, ob die App eingerichtet ist. Aufträge warten so lange.
        try
        {
            await start.Instance.ListenAsync(
                command => Dispatcher.UIThread.Post(() => _ = shell.ExecuteAsync(command)), stopping.Token);
        }
        catch (Exception ex)
        {
            shell.ShowNotice(new Notice("Befehle „send“ und „latest“ gehen gerade nicht", ex.Message, IsError: true));
        }
    }

    private static TrayIcon CreateTrayIcon(Shell shell, IClassicDesktopStyleApplicationLifetime desktop)
    {
        var icon = new TrayIcon
        {
            ToolTipText = "Toolbox",
            Icon = new WindowIcon(AssetLoader.Open(new Uri(OperatingSystem.IsMacOS()
                ? "avares://toolbox-desktop/Assets/menubar.png"
                : "avares://toolbox-desktop/Assets/icon.png"))),
            Menu =
            [
                Item("Toolbox öffnen", shell.ShowPanel),
                new NativeMenuItemSeparator(),
                Item("Zwischenablage senden", () => _ = shell.ExecuteAsync(AppCommand.Send)),
                Item("Neuestes Snippet holen", () => _ = shell.ExecuteAsync(AppCommand.Latest)),
                new NativeMenuItemSeparator(),
                Item("Einstellungen", () => shell.ShowSetup()),
                Item("Beenden", () => desktop.Shutdown()),
            ],
        };
        // Die Farbe bestimmt dann die Menüleiste, hell oder dunkel.
        MacOSProperties.SetIsTemplateIcon(icon, true);
        // Unter Windows und Linux öffnet der Klick das Fenster und die rechte Taste das Menü. Am Mac meldet
        // Avalonia keinen Klick; dort öffnet er immer das Menü.
        icon.Clicked += (_, _) => shell.TogglePanel();
        return icon;
    }

    private static NativeMenuItem Item(string text, Action action)
    {
        var item = new NativeMenuItem(text);
        item.Click += (_, _) => action();
        return item;
    }
}

/// <param name="Directory">Der Ordner für Einstellungen, Sperre und Pipe.</param>
public sealed record AppStart(SingleInstance Instance, string Directory, AppCommand Command);
