using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.Time.Testing;
using Toolbox.Desktop.Platform;
using Toolbox.Desktop.Services;
using Toolbox.Desktop.Tests;

[assembly: AvaloniaTestApplication(typeof(TestApp))]

namespace Toolbox.Desktop.Tests;

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Die Fenster ohne Bildschirm, mit nachgestellter Toolbox, Zwischenablage und Betriebssystem.</summary>
public abstract class UiTest : IDisposable
{
    public static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-24T12:00:00Z", CultureInfo.InvariantCulture);

    private readonly TempDirectory _directory = new();

    private protected FakeToolbox Api { get; } = new();
    private protected FakeClipboard Clipboard { get; } = new();
    private protected FakeSecrets Secrets { get; } = new();
    private protected FakeHotkeys Hotkeys { get; } = new();
    private protected FakeAutostart Autostart { get; } = new();
    protected FakeTimeProvider Clock { get; } = new(Now);
    protected List<Uri> Opened { get; } = [];

    public void Dispose()
    {
        _directory.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Als wäre die App schon einmal eingerichtet worden.</summary>
    protected void SetUp()
    {
        Secrets.Token = FakeToolbox.Token;
        new SettingsStore(_directory.Path).Save(
            new Settings(FakeToolbox.Address, Hotkey.DefaultSend, Hotkey.DefaultLatest));
    }

    protected Settings? SavedSettings => new SettingsStore(_directory.Path).Load();

    /// <summary>Startet die App und führt den Test auf dem UI-Thread aus.</summary>
    protected async Task RunAsync(Func<Shell, Task> test, AppCommand command = AppCommand.Show, bool keepsSecrets = true)
        => await HeadlessUnitTestSession.GetOrStartForAssembly(typeof(UiTest).Assembly).Dispatch(async () =>
        {
            using var shell = new Shell(
                new Connection(new SettingsStore(_directory.Path), Secrets, Api), Clipboard,
                new PlatformServices(Secrets, keepsSecrets, Hotkeys, Autostart), Clock,
                address =>
                {
                    Opened.Add(address);
                    return Task.CompletedTask;
                });
            await shell.StartAsync(command);
            await SettleAsync();
            await test(shell);
            return true;
        }, TestContext.Current.CancellationToken);

    /// <summary>Wartet, bis nichts mehr passiert; die nachgestellte Toolbox antwortet sofort.</summary>
    protected static async Task SettleAsync()
    {
        for (var i = 0; i < 5; i++)
        {
            await Task.Delay(5);
            Dispatcher.UIThread.RunJobs();
        }
    }

    protected static T Find<T>(Window window, string name) where T : Control
        => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    protected static List<Button> Items(Window window)
        => [.. window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("item"))];

    /// <summary>Klickt wirklich mit der Maus auf die Mitte.</summary>
    protected static async Task ClickAsync(Control control)
    {
        var window = (Window)TopLevel.GetTopLevel(control)!;
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        await SettleAsync();
    }

    protected static async Task TypeAsync(TextBox box, string text)
    {
        box.Focus();
        box.SelectAll();
        ((Window)TopLevel.GetTopLevel(box)!).KeyTextInput(text);
        await SettleAsync();
    }

    protected static async Task PressAsync(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        // Escape hat es da schon geschlossen.
        if (window.IsVisible)
            window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        await SettleAsync();
    }

    /// <summary>Als hätte jemand woanders hingeklickt. Ohne Bildschirm meldet nur das Verstecken den Verlust.</summary>
    protected static async Task LoseFocusAsync(Window window)
    {
        window.Hide();
        await SettleAsync();
    }
}
