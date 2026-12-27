using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Toolbox.Desktop.Platform;
using Toolbox.Desktop.Services;
using Toolbox.Desktop.Views;

namespace Toolbox.Desktop;

public sealed class App : Application
{
    /// <summary>Womit das Programm gestartet wurde; null in Tests, dann entstehen nur die Stile.</summary>
    public AppStart? Start { get; init; }

    /// <summary>Warum die App nicht starten kann; dann zeigt sie nur das.</summary>
    public string? Failure { get; init; }

    /// <summary>Tests setzen hier etwas anderes ein.</summary>
    public Func<PlatformServices> CreatePlatform { get; init; } = PlatformServices.Create;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (Start is { } start)
                _ = RunOrFailAsync(start, desktop);
            else if (Failure is { } failure)
                ShowFailure(failure, desktop);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private async Task RunOrFailAsync(AppStart start, IClassicDesktopStyleApplicationLifetime desktop)
    {
        try
        {
            await RunAsync(start, desktop);
        }
        catch (Exception ex)
        {
            // Nur die Art des Fehlers: in seiner Meldung könnte etwas Vertrauliches stehen.
            var message = T($"There was an unexpected error at startup ({ex.GetType().Name}).");
            Console.Error.WriteLine(message);
            try
            {
                ShowFailure(message, desktop);
            }
            catch (Exception)
            {
                // Sonst bliebe ein Prozess ohne Symbol, der jeden weiteren Start verhindert.
                Environment.Exit(1);
            }
        }
    }

    private async Task RunAsync(AppStart start, IClassicDesktopStyleApplicationLifetime desktop)
    {
        // Bleibt unsichtbar; die Zwischenablage und der Browser sind nur über ein Fenster zu erreichen.
        var owner = new Window();
        var platform = CreatePlatform();
        var shell = new Shell(
            new Connection(new SettingsStore(start.Directory), platform.Secrets, Connection.CreateHandler),
            new AvaloniaClipboard(owner, platform.ClipboardChanges), platform, TimeProvider.System, new AvaloniaBrowser(owner));
        var stopping = new CancellationTokenSource();
        desktop.Exit += (_, _) =>
        {
            stopping.Cancel();
            shell.Dispose();
        };

        var tray = platform.ShowTray(shell.TogglePanel,
        [
            new TrayEntry(T($"Open Toolbox"), shell.ShowPanel),
            null,
            new TrayEntry(T($"Send clipboard"), () => _ = shell.ExecuteAsync(AppCommand.Send)),
            new TrayEntry(T($"Get latest snippet"), () => _ = shell.ExecuteAsync(AppCommand.Latest)),
            null,
            new TrayEntry(T($"Settings"), () => shell.ShowSetup()),
            new TrayEntry(T($"Quit"), () => desktop.Shutdown()),
        ]);
        shell.TrayArea = () => tray.Area;
        desktop.Exit += (_, _) => tray.Dispose();
        // Am Mac startet ein zweites Öffnen kein zweites Programm, sondern meldet sich hier.
        if (this.TryGetFeature<IActivatableLifetime>() is { } activatable)
            activatable.Activated += (_, e) =>
            {
                if (e.Kind == ActivationKind.Reopen)
                    shell.ShowPanel();
            };

        await shell.StartAsync(start.Command, () => _ = start.Instance.ListenAsync(
            command => Dispatcher.UIThread.Post(() => _ = shell.ExecuteAsync(command)),
            // Ohne den Pfad aus der Meldung des Systems: mit ihm lässt sich hier nichts anfangen.
            _ => Dispatcher.UIThread.Post(() => shell.ShowNotice(new Notice(
                T($"Commands do not arrive"), T($"Another start, “send” and “latest” do not work right now."), IsError: true))),
            stopping.Token));
    }

    /// <summary>Sagt, warum die App nicht starten kann, und beendet sie.</summary>
    private static void ShowFailure(string message, IClassicDesktopStyleApplicationLifetime desktop)
    {
        var window = new NoticeWindow { DataContext = new Notice(T($"The Toolbox app does not start"), message, IsError: true) };
        window.Closed += (_, _) => desktop.Shutdown(1);
        Placement.KeepAtTray(window, () => null);
        window.Show();
    }
}

/// <param name="Directory">Der Ordner für Einstellungen, Sperre und Pipe.</param>
public sealed record AppStart(SingleInstance Instance, string Directory, AppCommand Command);
