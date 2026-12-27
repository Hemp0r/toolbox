using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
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

/// <summary>Der UI-Thread der Tests. Was in der App nur dort laufen darf, muss es auch hier.</summary>
internal static class UiThread
{
    public static Task RunAsync(Func<Task> test)
        => HeadlessUnitTestSession.GetOrStartForAssembly(typeof(UiThread).Assembly).Dispatch(async () =>
        {
            await test();
            return true;
        }, TestContext.Current.CancellationToken);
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
    private protected FakeBrowser Browser { get; } = new();

    public void Dispose()
    {
        _directory.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Als wäre die App schon einmal eingerichtet worden.</summary>
    protected void SetUp()
    {
        Secrets.Token = FakeToolbox.Secret;
        new SettingsStore(_directory.Path).Save(
            new Settings(FakeToolbox.Address, Hotkey.DefaultSend, Hotkey.DefaultLatest));
    }

    protected Settings? SavedSettings => new SettingsStore(_directory.Path).Load();

    /// <summary>Was der Nutzer in seinem System eingestellt hat, das Liebste zuerst.</summary>
    protected string[] SystemLanguages { get; set; } = ["de-DE"];

    /// <summary>Startet die App und führt den Test auf dem UI-Thread aus.</summary>
    protected Task RunAsync(Func<Shell, Task> test, AppCommand command = AppCommand.Show)
        => UiThread.RunAsync(async () =>
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = Texts.Languages.Choose(SystemLanguages);
            using var shell = new Shell(
                new Connection(new SettingsStore(_directory.Path), Secrets, _ => Api), Clipboard,
                new PlatformServices(Secrets, Hotkeys, Autostart), Clock, Browser);
            Listening = false;
            var started = shell.StartAsync(command, () => Listening = true);
            await UntilAsync(() => Listening);
            await test(shell);
            await started;
        });

    /// <summary>Ab da nimmt die App Aufträge weiterer Starts an.</summary>
    protected bool Listening { get; private set; }

    /// <summary>Lässt die App weiterlaufen, bis es so weit ist.</summary>
    protected static async Task UntilAsync(
        Func<bool> condition, [CallerArgumentExpression(nameof(condition))] string? expected = null)
    {
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
                return;
            Assert.True(Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(15), $"Nicht eingetreten: {expected}");
            await Task.Delay(1);
        }
    }

    protected static T Find<T>(Window window, string name) where T : Control
        => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    protected static List<Button> Items(Window window)
        => [.. window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("item"))];

    /// <summary>Klickt wirklich mit der Maus auf die Mitte.</summary>
    protected static void Click(Control control)
    {
        // Erst danach steht fest, wo es liegt.
        Dispatcher.UIThread.RunJobs();
        var window = (Window)TopLevel.GetTopLevel(control)!;
        var center = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
    }

    protected static void Type(TextBox box, string text)
    {
        box.Focus();
        box.SelectAll();
        ((Window)TopLevel.GetTopLevel(box)!).KeyTextInput(text);
    }

    protected static void Press(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        Dispatcher.UIThread.RunJobs();
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        // Escape hat es da schon geschlossen.
        if (window.IsVisible)
            window.KeyRelease(key, modifiers, PhysicalKey.None, null);
    }
}
